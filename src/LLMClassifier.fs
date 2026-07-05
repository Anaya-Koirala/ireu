module ireu.LLMClassifier

open System
open System.Net.Http
open System.Text
open System.Text.Json

open ireu

//  strict JSON verdict: yes | no | unclear, plus short evidence.
let private model = "gemini-2.5-flash-lite"

// based on Gemini tier 1 limits.
let private requestsPerMinute = 55
let private tokensPerMinute   = 4_000_000
let private requestsPerDay    = 92

// Token budget per request: min of (TPM/RPM) and (TPM/RPD daily spread).
// TPM/RPM gives burst budget; TPM/RPD gives daily-spread budget.
// Take the smaller to respect both limits, minus 200 for the output + system prompt.
let private tokensPerRequest =
    min (tokensPerMinute / requestsPerMinute)
        (tokensPerMinute / requestsPerDay)
    - 200

// ~4 chars per token for English text.
let private maxChars = tokensPerRequest * 4

let private getApiKey () =
    Environment.GetEnvironmentVariable "GEMINI_API_KEY"
    |> Option.ofObj
    |> Option.defaultValue ""

let private getEndpoint () =
    sprintf "https://generativelanguage.googleapis.com/v1beta/models/%s:generateContent?key=%s" model (getApiKey ())

let private truncate (s: string) =
    if s.Length <= maxChars then s
    else s.Substring(0, maxChars)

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

/// Build the plain-text Gemini request from scraped page text.
let private buildBody (pageText: string) : string =
    let payload =
        {| system_instruction =
            {| parts = [| {| text = systemPrompt |} |] |}
           contents =
            [| {| role = "user"
                  parts = [| {| text = truncate pageText |} |] |} |]
           generationConfig =
            {| temperature = 0.0
               maxOutputTokens = 100 |} |}
    JsonSerializer.Serialize payload

/// Build a request that lets Gemini fetch the program URL itself and search
/// the web (url_context + google_search), used as an escalation for sites
/// still Unclear after text classification. Tools cannot be combined with
/// responseMimeType, so the JSON-only format is enforced via the prompt.
let private buildUrlBody (url: string) : string =
    let prompt =
        sprintf "Fetch this NSF REU program page and any linked eligibility/how-to-apply page, searching the web if needed, then classify it: %s\n\nReply in EXACTLY two lines: a VERDICT line and an EVIDENCE line, nothing else." url
    let payload =
        {| system_instruction =
            {| parts = [| {| text = systemPrompt |} |] |}
           contents =
            [| {| role = "user"
                  parts = [| {| text = prompt |} |] |} |]
           tools = [| {| url_context = {| |} |} |]
           generationConfig =
            {| temperature = 0.0
               maxOutputTokens = 200 |} |}
    JsonSerializer.Serialize payload

// The Gemini envelope wraps the model's reply in a text part. That reply is
// two plain-text lines: "VERDICT: ..." and "EVIDENCE: ...". Parse those,
// tolerating extra prose, casing, and missing evidence.
let private lineValue (prefix: string) (text: string) : string option =
    text.Split('\n')
    |> Array.tryPick (fun line ->
        let t = line.Trim()
        if t.ToUpperInvariant().StartsWith(prefix) then
            Some(t.Substring(prefix.Length).Trim())
        else None)

let private readVerdict (text: string) : LLMResult =
    let lower = text.ToLowerInvariant()
    let evidence =
        lineValue "EVIDENCE:" text
        |> Option.map (fun e -> e.Trim())
        |> Option.filter (fun e -> e <> "")
        |> Option.map (fun e -> "[LLM] " + e)

    let verdictWord =
        lineValue "VERDICT:" text
        |> Option.map (fun v -> v.ToLowerInvariant())
        |> Option.defaultValue lower

    if verdictWord.Contains "yes" then Verdict (Yes, evidence)
    elif verdictWord.Contains "unclear" then Verdict (Unclear, evidence)
    elif verdictWord.Contains "no" then Verdict (No, evidence)
    else Failed (sprintf "No verdict found in: %s" (text.Trim()))

let private parseResponse (json: string) : LLMResult =
    try
        use doc = JsonDocument.Parse json
        let text =
            doc.RootElement
               .GetProperty("candidates").[0]
               .GetProperty("content")
               .GetProperty("parts").[0]
               .GetProperty("text")
               .GetString()
            |> Option.ofObj
            |> Option.defaultValue ""
        readVerdict text
    with ex ->
        Failed (sprintf "Parse error: %s" ex.Message)

let private sendBody (body: string) : Async<LLMResult> =
    let rec attempt (n: int) : Async<LLMResult> =
        async {
            try
                use req = new HttpRequestMessage(HttpMethod.Post, getEndpoint ())
                req.Content <- new StringContent(body, Encoding.UTF8, "application/json")

                use! resp = httpClient.SendAsync req |> Async.AwaitTask
                if int resp.StatusCode = 429 && n < 5 then
                    let waitMs = 2000 * pown 2 n
                    do! Async.Sleep waitMs
                    return! attempt (n + 1)
                elif not resp.IsSuccessStatusCode then
                    return Failed (sprintf "LLM API HTTP %d" (int resp.StatusCode))
                else
                    let! json = resp.Content.ReadAsStringAsync() |> Async.AwaitTask
                    return parseResponse json
            with ex ->
                return Failed (sprintf "LLM call failed: %s" ex.Message)
        }
    attempt 0

let private classifyWithLLM (pageText: string) : Async<LLMResult> =
    async {
        if getApiKey () = "" || String.IsNullOrWhiteSpace pageText then
            return Verdict (Unclear, None)
        else
            return! sendBody (buildBody pageText)
    }

// Escalation: let Gemini fetch the URL itself via url_context.
let private classifyWithUrl (url: string) : Async<LLMResult> =
    async {
        if getApiKey () = "" || String.IsNullOrWhiteSpace url then
            return Verdict (Unclear, None)
        else
            return! sendBody (buildUrlBody url)
    }

let classifyAll (enabled: bool) (reus: REU list) : REU list =
    if not enabled then reus
    elif getApiKey () = "" then
        printfn "  WARNING: GEMINI_API_KEY not found - skipping LLM fallback. Unclear sites stay Unclear."
        reus
    else
        let unclearCount = reus |> List.filter REU.isUnclear |> List.length
        printfn "LLM fallback: %d Unclear site(s) to classify..." unclearCount

        let pacingMs = 60000 / requestsPerMinute
        let semaphore = new Threading.SemaphoreSlim(1, 1)

        reus
        |> List.map (fun reu ->
            async {
                do! semaphore.WaitAsync() |> Async.AwaitTask
                try
                    let result =
                        if not (REU.isUnclear reu) then reu
                        else
                            // 1. classify from scraped text
                            let textResult =
                                match reu.pageText with
                                | Some text -> classifyWithLLM text |> Async.RunSynchronously
                                | None -> Verdict (Unclear, None)

                            // 2. if still Unclear, let Gemini fetch the URL itself
                            let finalResult =
                                match textResult with
                                | Verdict (Unclear, _) -> classifyWithUrl reu.website |> Async.RunSynchronously
                                | other -> other

                            match finalResult with
                            | Verdict (Unclear, _) ->
                                printfn "  [Unclear] %s" reu.title
                                reu
                            | Verdict (elig, evidence) ->
                                let status = match elig with Yes -> "Yes" | No -> "No" | _ -> "Unclear"
                                printfn "  [%s] %s%s" status reu.title (match evidence with Some e -> sprintf " — %s" e | None -> "")
                                { reu with eligibility = elig; evidence = evidence; source = FromLLM }
                            | Failed msg ->
                                printfn "  [Error] %s — %s" reu.title msg
                                { reu with eligibility = Error; evidence = Some msg }

                    if REU.isUnclear reu then
                        do! Async.Sleep pacingMs
                    return result
                finally
                    semaphore.Release() |> ignore
            })
        |> Async.Parallel
        |> Async.RunSynchronously
        |> Array.toList
