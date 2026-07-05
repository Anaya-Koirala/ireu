module ireu.Scraper

open System
open System.Net.Http
open HtmlAgilityPack

open ireu
open ireu.Classifier

let private MAX_CONN_PER_SERVER = 2
let private POOLED_CONN_LIFETIME_MIN = 1.0
let private TIMEOUT_SEC = 15.0
let private SUBLINK_COUNT = 15
let private SEMAPHORE_MAX_COUNT = 20
let private SEMAPHORE_INITIAL_COUNT = 10
let private DEV_EMAIL =
    Environment.GetEnvironmentVariable "DEV_EMAIL"
    |> Option.ofObj
    |> Option.defaultValue "unknown"

let subpageKeywords =
    [
        "eligib"
        "international"
        "visa"
        "faq"
        "frequently"
        "apply"
        "require"
        "who can"
        "who should"
        "qualif"
        "overview"
        "admission"
        "criteria"
        "citizen"
        "about"
        "information"
    ]

let httpClient =
    let handler = new SocketsHttpHandler()
    handler.MaxConnectionsPerServer <- MAX_CONN_PER_SERVER
    handler.PooledConnectionLifetime <- TimeSpan.FromMinutes POOLED_CONN_LIFETIME_MIN

    let c = new HttpClient(handler)
    c.DefaultRequestHeaders.Add("User-Agent", $"iREU-Scraper/1.0 (Find REUs eligible for international students; %s{DEV_EMAIL})")
    c.Timeout <- TimeSpan.FromSeconds TIMEOUT_SEC
    c

let fetchHtml (url: string) : Async<string option> =
    async {
        try
            use! resp = httpClient.GetAsync url |> Async.AwaitTask

            if not resp.IsSuccessStatusCode then
                return None
            else
                let! html =
                    resp.Content.ReadAsStringAsync()
                    |> Async.AwaitTask
                return Some html
        with
        | _ -> return None
    }

/// Collect visible text from a node, skipping <script> and <style> subtrees.
let rec private gatherText (n: HtmlNode) : string =
    match n.Name.ToLowerInvariant() with
    | "script" | "style" -> ""
    | _ ->
        n.ChildNodes
        |> Seq.map (fun c ->
            if c.NodeType = HtmlNodeType.Text then c.InnerText
            else gatherText c)
        |> String.concat " "

/// Extract body text and relevant subpage links in a single DOM pass.
let parseHtml (baseUrl: string) (html: string) : string * string list =
    let doc = HtmlDocument()
    doc.LoadHtml html
    let baseUri = Uri baseUrl

    let text =
        match doc.DocumentNode.SelectSingleNode "//body" with
        | null -> ""
        | body -> gatherText body

    let basePath = baseUri.AbsolutePath.TrimEnd '/'

    let anchors =
        match doc.DocumentNode.SelectNodes "//a[@href]" with
        | null -> Seq.empty
        | ns -> ns :> seq<HtmlNode>

    let links =
        anchors
        |> Seq.choose (fun a ->
            let h = a.GetAttributeValue("href", "")
            let linkText = a.InnerText.ToLowerInvariant()
            if h = "" then None
            else
                let hLower = h.ToLowerInvariant()
                let relevant =
                    subpageKeywords
                    |> List.exists (fun (kw: string) -> linkText.Contains kw || hLower.Contains kw)

                if not relevant then
                    None
                else
                    try
                        let resolved = Uri(baseUri, h)

                        if
                            resolved.Host = baseUri.Host &&
                            (resolved.Scheme = "http" || resolved.Scheme = "https") &&
                            not (resolved.AbsolutePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                        then
                            Some(resolved.ToString())
                        else
                            None
                    with
                    | _ -> None)
        |> Seq.distinct
        // Prioritise links that are in the same root page
        |> Seq.sortByDescending (
        fun url ->
            let path = Uri(url).AbsolutePath.TrimEnd '/'
            if path.StartsWith(basePath, StringComparison.OrdinalIgnoreCase) then
                1
            else
                0
        )
        |> Seq.truncate SUBLINK_COUNT
        |> Seq.toList

    text, links

//    1. Fetch the main page; keep its text.
//    2. If the probe is already confident (Yes/No), stop.
//    3. Otherwise fetch keyword-matched subpages one at a time, keeping
//       each page's text, and stop as soon as the probe is confident.
//    4. Store all collected text in `pageText`
let scrape (reu: REU) : Async<REU * int> =
    async {
        match! fetchHtml reu.website with
        | None ->
            return REU.withError (sprintf "Failed to fetch %s" reu.website) reu, 0
        | Some html ->
            let mainText, rawSubpageUrls = parseHtml reu.website html
            // Drop links that point back to the main page itself
            let baseNorm = (Uri reu.website).AbsoluteUri.TrimEnd '/'
            let subpageUrls =
                rawSubpageUrls
                |> List.filter (fun u -> (Uri u).AbsoluteUri.TrimEnd '/' <> baseNorm)

            let isConfident text =
                match classifyText text with
                | (Yes | No), _ -> true
                | _             -> false

            let rec walk urls (acc: string list) (fetched: int) =
                async {
                    match urls with
                    | [] -> return acc, fetched
                    | url :: rest ->
                        match! fetchHtml url with
                        | None -> return! walk rest acc (fetched + 1)
                        | Some subHtml ->
                            let subText, _ = parseHtml url subHtml
                            let acc' = subText :: acc
                            if isConfident subText
                            then return acc', fetched + 1
                            else return! walk rest acc' (fetched + 1)
                }

            if isConfident mainText then
                return { reu with pageText = Some mainText }, 0
            else
                let! collected, fetched = walk subpageUrls [ mainText ] 0
                printfn "%s: %d subpage link(s) found, %d visited" reu.title subpageUrls.Length fetched
                let combined = collected |> List.rev |> String.concat "\n\n"
                return { reu with pageText = Some combined }, fetched
    }

let scrapeAll (entries: REU list) : REU list =
    let semaphore = new Threading.SemaphoreSlim( SEMAPHORE_INITIAL_COUNT ,  SEMAPHORE_MAX_COUNT )

    let throttled reu =
        async {
            do! semaphore.WaitAsync() |> Async.AwaitTask
            try
                let! result, subpagesVisited = scrape reu
                printfn "  (%d subpage(s)) %s" subpagesVisited reu.title
                return result
            finally
                semaphore.Release() |> ignore
        }

    printfn "Scraping %d REU sites (concurrency=%d, max subpages=%d, early exit)...\n" entries.Length  SEMAPHORE_MAX_COUNT SUBLINK_COUNT

    entries
    |> List.map throttled
    |> Async.Parallel
    |> Async.RunSynchronously
    |> Array.toList
