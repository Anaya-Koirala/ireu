module ireu.Scraper

open System
open System.Net.Http
open HtmlAgilityPack

open ireu
open ireu.Classifier

let private MAX_CONN_PER_SERVER = 2
let private POOLED_CONN_LIFETIME_MIN = 1.0
let private TIMEOUT_SEC = 15.0
let private SUBLINK_COUNT = 10
let private CONCURRENCY = 10

let private DEV_EMAIL =
    Environment.GetEnvironmentVariable "DEV_EMAIL"
    |> Option.ofObj
    |> Option.defaultValue "unknown"

let private subpageKeywords =
    [ "eligib"; "international"; "visa"; "faq"; "frequently"; "apply"
      "require"; "who can"; "who should"; "qualif"; "overview"
      "admission"; "criteria"; "citizen"; "about"; "information" ]

let private httpClient =
    let handler = new SocketsHttpHandler()
    handler.MaxConnectionsPerServer <- MAX_CONN_PER_SERVER
    handler.PooledConnectionLifetime <- TimeSpan.FromMinutes POOLED_CONN_LIFETIME_MIN

    let c = new HttpClient(handler)
    c.DefaultRequestHeaders.Add("User-Agent", $"iREU-Scraper/1.0 (Find REUs eligible for international students; %s{DEV_EMAIL})")
    c.Timeout <- TimeSpan.FromSeconds TIMEOUT_SEC
    c

let private fetchHtml (url: string) : Async<string option> =
    async {
        try
            use! resp = httpClient.GetAsync url |> Async.AwaitTask
            if not resp.IsSuccessStatusCode then
                return None
            else
                let! html = resp.Content.ReadAsStringAsync() |> Async.AwaitTask
                return Some html
        with _ ->
            return None
    }

// Collect visible text from a node, skipping <script> and <style> subtrees.
let rec private gatherText (n: HtmlNode) : string =
    match n.Name.ToLowerInvariant() with
    | "script" | "style" -> ""
    | _ ->
        n.ChildNodes
        |> Seq.map (fun c ->
            if c.NodeType = HtmlNodeType.Text then c.InnerText
            else gatherText c)
        |> String.concat " "

let private normUrl (u: Uri) = u.AbsoluteUri.TrimEnd '/'

// Resolve an anchor to a same-host, non-PDF absolute URL, if valid.
let private resolveLink (baseUri: Uri) (href: string) : string option =
    try
        let resolved = Uri(baseUri, href)
        if resolved.Host = baseUri.Host
           && (resolved.Scheme = "http" || resolved.Scheme = "https")
           && not (resolved.AbsolutePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) then
            Some(resolved.ToString())
        else
            None
    with _ ->
        None

// Extract body text and relevant subpage links in a single DOM pass.
let private parseHtml (baseUrl: string) (html: string) : string * string list =
    let doc = HtmlDocument()
    doc.LoadHtml html
    let baseUri = Uri baseUrl
    let basePath = baseUri.AbsolutePath.TrimEnd '/'

    let text =
        match doc.DocumentNode.SelectSingleNode "//body" with
        | null -> ""
        | body -> gatherText body

    let anchors =
        match doc.DocumentNode.SelectNodes "//a[@href]" with
        | null -> Seq.empty
        | ns -> ns :> seq<HtmlNode>

    let matchesKeyword (a: HtmlNode) (href: string) =
        let linkText = a.InnerText.ToLowerInvariant()
        let hLower = href.ToLowerInvariant()
        subpageKeywords |> List.exists (fun kw -> linkText.Contains kw || hLower.Contains kw)

    let links =
        anchors
        |> Seq.choose (fun a ->
            let href = a.GetAttributeValue("href", "")
            if href <> "" && matchesKeyword a href
            then resolveLink baseUri href
            else None)
        |> Seq.distinct
        // Prefer links within the program's own section over site-wide nav.
        |> Seq.sortByDescending (fun url ->
            (Uri url).AbsolutePath.TrimEnd('/').StartsWith(basePath, StringComparison.OrdinalIgnoreCase))
        |> Seq.truncate SUBLINK_COUNT
        |> Seq.toList

    text, links

//  1. Fetch the main page and keep its text.
//  2. If the search already fetches the result then stop.
//  3. Else fetch from the subpages one at a time, appending to the existing page text
let private scrape (reu: REU) : Async<REU> =
    async {
        match! fetchHtml reu.website with
        | None ->
            return REU.withError (sprintf "Failed to fetch %s" reu.website) reu
        | Some html ->
            let mainText, allLinks = parseHtml reu.website html
            let self = normUrl (Uri reu.website)
            let subpageUrls = allLinks |> List.filter (fun u -> normUrl (Uri u) <> self)

            let isConfident text =
                match classifyText text with
                | (Yes | No), _ -> true
                | _ -> false

            if isConfident mainText then
                return { reu with pageText = Some mainText }
            else
                let rec walk urls acc =
                    async {
                        match urls with
                        | [] -> return acc
                        | url :: rest ->
                            match! fetchHtml url with
                            | None -> return! walk rest acc
                            | Some subHtml ->
                                let subText, _ = parseHtml url subHtml
                                if isConfident subText
                                then return subText :: acc
                                else return! walk rest (subText :: acc)
                    }

                let! collected = walk subpageUrls [ mainText ]
                let combined = collected |> List.rev |> String.concat "\n\n"
                return { reu with pageText = Some combined }
    }

let scrapeAll (entries: REU list) : REU list =
    use semaphore = new Threading.SemaphoreSlim(CONCURRENCY)

    let throttled reu =
        async {
            do! semaphore.WaitAsync() |> Async.AwaitTask
            try
                return! scrape reu
            finally
                semaphore.Release() |> ignore
        }

    printfn "Scraping %d REU sites (concurrency=%d, max subpages=%d, early exit)...\n"
        entries.Length CONCURRENCY SUBLINK_COUNT

    entries
    |> List.map throttled
    |> Async.Parallel
    |> Async.RunSynchronously
    |> Array.toList
