module ireu.LLMClassifier

open System
open System.Net.Http
open System.Text
open System.Text.Json

open ireu

//  Used only when the regex classifier returns Unclear.
//  Sends collected page text to Gemini 2.5 Flash-Lite and asks for a
//  strict JSON verdict: yes | no | unclear, plus short evidence.
let private model = "gemini-2.5-flash-lite"

// Gemini tier 1 limits.
let private requestsPerMinute = 55        // real cap 59, slight margin
let private tokensPerMinute   = 4_000_000 // 4M TPM hard limit
let private requestsPerDay    = 92        // RPD hard limit

// Token budget per request: min of (TPM/RPM) and (TPM/RPD daily spread).
// TPM/RPM gives burst budget; TPM/RPD gives daily-spread budget.
// Take the smaller to respect both limits, minus 200 for the output + system prompt.
let private tokensPerRequest =
    min (tokensPerMinute / requestsPerMinute)
        (tokensPerMinute / requestsPerDay)
    - 200

// ~4 chars per token for English text.
let private maxChars = tokensPerRequest * 4

let private apiKey =
    Environment.GetEnvironmentVariable "GEMINI_API_KEY"
    |> Option.ofObj
    |> Option.defaultValue ""

let private endpoint =
    sprintf "https://generativelanguage.googleapis.com/v1beta/models/%s:generateContent?key=%s" model apiKey

let private truncate (s: string) =
    if s.Length <= maxChars then s
    else s.Substring(0, maxChars)

let private systemPrompt =
    """You decide whether international students on F-1 or J-1 visas, enrolled at a US institution, are eligible for an NSF REU program, based ONLY on the page text provided.

Answer with exactly one of: "yes", "no", "unclear".

Critical Rules, in priority order:
1. EVIDENCE REQUIRED: The "evidence" field MUST always contain a verbatim quote from the text. If you cannot find explicit eligibility language, you MUST answer "unclear" with empty evidence.
2. Default to "no". Only answer "yes" if the text explicitly and unambiguously states that international students, F-1/J-1 visa holders, or foreign nationals are eligible. Vague language like "all students welcome" or "open to everyone" is NOT sufficient.
3. Answer "yes" only if the text explicitly says: international or foreign students are welcome/eligible, citizenship is not required, eligibility is regardless of citizenship, or the program sponsors J-1 visas. You must quote this exact language as evidence.
4. Answer "no" if the text requires US citizenship, permanent residency, or explicitly excludes international/foreign students.
5. Answer "no" if the text is silent on international student eligibility (no explicit mention at all). Silence means "no" evidence of eligibility.
6. Funding source, NSF sponsorship, research topics, application deadlines, stipends, housing, and general program descriptions are NOT eligibility statements. Ignore them.
7. A restriction that ONLY excludes foreign nationals at NON-US institutions may imply F-1/J-1 students at US schools are eligible, but ONLY if paired with explicit language about international eligibility.

Reply with ONLY a JSON object, no markdown, no prose:
{"eligible":"yes|no|unclear","evidence":"<verbatim quote, max 20 words, or empty string if no explicit evidence found>"}"""

let private httpClient =
    let c = new HttpClient()
    c.Timeout <- TimeSpan.FromSeconds 30.0
    c

/// Build the Gemini request JSON body.
let private buildBody (pageText: string) : string =
    let payload =
        {| system_instruction =
            {| parts = [| {| text = systemPrompt |} |] |}
           contents =
            [| {| role = "user"
                  parts = [| {| text = truncate pageText |} |] |} |]
           generationConfig =
            {| temperature = 0.0
               maxOutputTokens = 100
               responseMimeType = "application/json" |} |}
    JsonSerializer.Serialize payload

// The Gemini envelope contains a text part which is the verdict JSON.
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

        use verdict = JsonDocument.Parse text
        let elig =
            verdict.RootElement.GetProperty("eligible").GetString()
            |> Option.ofObj
            |> Option.defaultValue ""
        let evidence =
            match verdict.RootElement.TryGetProperty "evidence" with
            | true, v -> v.GetString() |> Option.ofObj |> Option.map (fun e -> "[LLM] " + e)
            | _       -> None

        match elig.Trim().ToLowerInvariant() with
        | "yes"     -> Verdict (Yes,     evidence)
        | "no"      -> Verdict (No,      evidence)
        | "unclear" -> Verdict (Unclear, evidence)
        | other     -> Failed (sprintf "Unexpected verdict: %s" other)
    with ex ->
        Failed (sprintf "Parse error: %s" ex.Message)

let private classifyWithLLM (pageText: string) : Async<LLMResult> =
    let rec attempt (n: int) : Async<LLMResult> =
        async {
            try
                let body = buildBody pageText
                use req = new HttpRequestMessage(HttpMethod.Post, endpoint)
                req.Content <- new StringContent(body, Encoding.UTF8, "application/json")

                use! resp = httpClient.SendAsync req |> Async.AwaitTask
                if int resp.StatusCode = 429 && n < 5 then
                    let waitMs = 2000 * (pown 2 n)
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

    async {
        if apiKey = "" || String.IsNullOrWhiteSpace pageText then
            return Verdict (Unclear, None)
        else
            return! attempt 0
    }

let classifyAll (enabled: bool) (reus: REU list) : REU list =
    if not enabled then reus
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
                    let! llmResult =
                        match reu.pageText with
                        | Some text when REU.isUnclear reu -> classifyWithLLM text
                        | _ -> async { return Verdict (Unclear, None) }

                    let result =
                        match reu.pageText with
                        | Some text when REU.isUnclear reu ->
                            match llmResult with
                            | Verdict (Unclear, _)     -> 
                                printfn "  [Unclear] %s" reu.title
                                reu
                            | Verdict (elig, evidence) -> 
                                let status = match elig with Yes -> "Yes" | No -> "No" | _ -> "Unclear"
                                printfn "  [%s] %s%s" status reu.title (match evidence with Some e -> sprintf " — %s" e | None -> "")
                                { reu with eligibility = elig; evidence = evidence; source = FromLLM }
                            | Failed msg               -> 
                                printfn "  [Error] %s — %s" reu.title msg
                                { reu with error = Some msg }
                        | _ -> reu

                    if REU.isUnclear reu then 
                        do! Async.Sleep pacingMs
                    return result
                finally
                    semaphore.Release() |> ignore
            })
        |> Async.Parallel
        |> Async.RunSynchronously
        |> Array.toList
