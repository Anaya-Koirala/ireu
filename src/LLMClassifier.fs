module ireu.LLMClassifier

open System
open System.Net.Http
open System.Text
open System.Text.Json

open ireu

let private model = "gemini-2.5-flash-lite"
let private endpoint =
    sprintf "https://generativelanguage.googleapis.com/v1beta/models/%s:generateContent" model

// Gemini tier 1 limits.
let private requestsPerMinute = 55
let private tokensPerMinute   = 4_000_000
let private requestsPerDay    = 92

// Token budget per request: min of burst (TPM/RPM) and daily spread (TPM/RPD),
// minus headroom for the output + system prompt. ~4 chars per token.
let private maxChars = (min (tokensPerMinute / requestsPerMinute) (tokensPerMinute / requestsPerDay) - 200) * 4

let private getApiKey () =
    match Environment.GetEnvironmentVariable "GEMINI_API_KEY" with
    | "" | null -> failwith "\n\nGEMINI_API_KEY environment variable is not set."
    | key -> key

let private truncate (s: string) =
    if s.Length <= maxChars then s else s.Substring(0, maxChars)

let private systemPrompt =
    """You decide whether international students on F-1 or J-1 visas, enrolled at a US institution, are eligible for an NSF REU program.

Critical Rules, in priority order:
1. Default to "no". Only answer "yes" if the text explicitly and unambiguously states that international students, F-1/J-1 visa holders, or foreign nationals are eligible. Vague language like "all students welcome" is NOT sufficient.
2. Answer "yes" only if the text explicitly says: international or foreign students are welcome/eligible, citizenship is not required, eligibility is regardless of citizenship, or the program sponsors J-1 visas.
3. Answer "no" if the text requires US citizenship, permanent residency, or explicitly excludes international/foreign students.
4. Answer "no" if the text is silent on international student eligibility.
5. Answer "unclear" only if the page could not be read or gives no usable information at all.
6. Funding source, NSF sponsorship, research topics, deadlines, stipends, housing, and general descriptions are NOT eligibility statements. Ignore them.
7. A restriction that ONLY excludes foreign nationals at NON-US institutions may imply F-1/J-1 students at US schools are eligible, but ONLY if paired with explicit language about international eligibility.

Reply in EXACTLY two lines, nothing else:
VERDICT: yes|no|unclear
EVIDENCE: <verbatim quote, max 20 words, or empty>"""

let private httpClient =
    let c = new HttpClient()
    c.Timeout <- TimeSpan.FromSeconds 30.0
    c

// Plain-text request from scraped page text.
let private buildBody (pageText: string) : string =
    JsonSerializer.Serialize
        {| system_instruction = {| parts = [| {| text = systemPrompt |} |] |}
           contents = [| {| role = "user"; parts = [| {| text = truncate pageText |} |] |} |]
           generationConfig = {| temperature = 0.0; maxOutputTokens = 100 |} |}

// Escalation request: Gemini fetches the program URL itself via url_context.
let private buildUrlBody (url: string) : string =
    let prompt =
        sprintf "Fetch this NSF REU program page and any linked eligibility/how-to-apply page, then classify it: %s\n\nReply in EXACTLY two lines: a VERDICT line and an EVIDENCE line, nothing else." url
    JsonSerializer.Serialize
        {| system_instruction = {| parts = [| {| text = systemPrompt |} |] |}
           contents = [| {| role = "user"; parts = [| {| text = prompt |} |] |} |]
           tools = [| {| url_context = {| |} |} |]
           generationConfig = {| temperature = 0.0; maxOutputTokens = 200 |} |}

// The reply is two plain-text lines: "VERDICT: ..." and "EVIDENCE: ...".
let private lineValue (prefix: string) (text: string) : string option =
    text.Split '\n'
    |> Array.tryPick (fun line ->
        let t = line.Trim()
        if t.ToUpperInvariant().StartsWith prefix
        then Some(t.Substring(prefix.Length).Trim())
        else None
        )

let private readVerdict (text: string) : LLMResult =
    let evidence =
        lineValue "EVIDENCE:" text
        |> Option.filter (fun e -> e <> "")
        |> Option.map (fun e -> "[LLM] " + e)

    let verdictWord =
        lineValue "VERDICT:" text
        |> Option.map (fun v -> v.ToLowerInvariant())
        |> Option.defaultValue (text.ToLowerInvariant())

    if   verdictWord.Contains "yes"     then Verdict (Yes, evidence)
    elif verdictWord.Contains "unclear" then Verdict (Unclear, evidence)
    elif verdictWord.Contains "no"      then Verdict (No, evidence)
    else Failed (sprintf "No verdict found in: %s" (text.Trim()))

let private parseResponse (json: string) : LLMResult =
    try
        use doc = JsonDocument.Parse json
        doc.RootElement
           .GetProperty("candidates").[0]
           .GetProperty("content")
           .GetProperty("parts").[0]
           .GetProperty("text")
           .GetString()
        |> Option.ofObj
        |> Option.defaultValue ""
        |> readVerdict
    with ex ->
        Failed (sprintf "Parse error: %s" ex.Message)

// POST with retry/backoff on 429.
let private sendBody (body: string) : LLMResult =
    let rec attempt (n: int) : Async<LLMResult> =
        async {
            try
                use req = new HttpRequestMessage(HttpMethod.Post, endpoint)
                req.Headers.Add("x-goog-api-key", getApiKey ())
                req.Content <- new StringContent(body, Encoding.UTF8, "application/json")

                use! resp = httpClient.SendAsync req |> Async.AwaitTask
                if int resp.StatusCode = 429 && n < 5 then
                    do! Async.Sleep(2000 * pown 2 n)
                    return! attempt (n + 1)
                elif not resp.IsSuccessStatusCode then
                    return Failed (sprintf "LLM API HTTP %d" (int resp.StatusCode))
                else
                    let! json = resp.Content.ReadAsStringAsync() |> Async.AwaitTask
                    return parseResponse json
            with ex ->
                return Failed (sprintf "LLM call failed: %s" ex.Message)
        }
    attempt 0 |> Async.RunSynchronously

let private classifyOne (reu: REU) : REU =
    let textResult =
        match reu.pageText with
        | Some text when text.Trim() <> "" -> sendBody (buildBody text)
        | _ -> Verdict (Unclear, None)

    let finalResult =
        match textResult with
        | Verdict (Unclear, _) -> sendBody (buildUrlBody reu.website)
        | other -> other

    match finalResult with
    | Verdict (Unclear, _) ->
        printfn "  [Unclear] %s" reu.title
        reu
    | Verdict (elig, evidence) ->
        printfn "  [%s] %s%s" (Eligibility.toString elig) reu.title
            (evidence |> Option.map (sprintf " - %s") |> Option.defaultValue "")
        { reu with eligibility = elig; evidence = evidence; source = FromLLM }
    | Failed msg ->
        printfn "  [Error] %s - %s" reu.title msg
        { reu with eligibility = Error; evidence = Some msg }

let classifyAll (enabled: bool) (reus: REU list) : REU list =
    if not enabled then reus
    else
        let unclearCount = reus |> List.filter REU.isUnclear |> List.length
        printfn "LLM fallback: %d Unclear site(s) to classify..." unclearCount

        let pacingMs = 60000 / requestsPerMinute

        // Because the endpoint is rate-limited, requests are sent one at a time.
        reus
        |> List.map (fun reu ->
            if not (REU.isUnclear reu) then reu
            else
                let result = classifyOne reu
                Threading.Thread.Sleep pacingMs
                result
            )
