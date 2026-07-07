module ireu.Csv

open System.IO
open FSharp.Data
open ireu

let private csvEscape (s: string) =
    let t = s.Trim()
    if t.Contains "," || t.Contains "\"" || t.Contains "\n" then
        "\"" + t.Replace("\"", "\"\"") + "\""
    else
        t

let private loadCsv (path: string) =
    let file = CsvFile.Load(path, hasHeaders = true)
    let headers = file.Headers |> Option.defaultValue [||] |> Set.ofArray

    let get (row: CsvRow) (col: string) =
        if headers.Contains col then
            match row.GetColumn col with
            | null -> ""
            | v -> v.Trim()
        else ""

    file.Rows, get

let private normUrl (u: string) =
    let s = u.Trim().ToLowerInvariant()
    let s =
        if   s.StartsWith "https://" then s.Substring 8
        elif s.StartsWith "http://"  then s.Substring 7
        else s
    let s = if s.StartsWith "www." then s.Substring 4 else s
    s.TrimEnd '/'

let private ofSourceRow get row =
    { REU.create (get row "Title") (get row "Site Website") with
        institution   = get row "Institution"
        siteLocation  = get row "Site Location (State/Territory/International)"
        researchAreas = get row "Research Areas"
        keywords      = get row "Research Topics/Keywords"
        awardNumber   = get row "NSF Award Number" }

let readCSV (csvPath: string) : REU list =
    let rows, get = loadCsv csvPath
    rows
    |> Seq.map (ofSourceRow get)
    |> Seq.filter (fun r -> r.website <> "")
    |> Seq.toList

let readResults (resultsPath: string) (sourcePath: string) : REU list =
    let meta =
        readCSV sourcePath
        |> List.map (fun r -> normUrl r.website, r)
        |> Map.ofList

    let rows, get = loadCsv resultsPath
    rows
    |> Seq.map (fun row ->
        let website = get row "Site Website"
        let base' =
            meta
            |> Map.tryFind (normUrl website)
            |> Option.defaultValue (REU.create (get row "Title") website)
        { base' with
            eligibility = Eligibility.ofString (get row "International Eligible")
            evidence    = match get row "Evidence" with "" -> None | e -> Some e
            source      = Source.ofString (get row "Source") })
    |> Seq.filter (fun r -> r.website <> "")
    |> Seq.toList

let writeCSV (results: REU list) (csvPath: string) =
    let header = "Title,Site Website,International Eligible,Evidence,Source"

    let rows =
        results
        |> List.map (fun r ->
            [ r.title
              r.website
              Eligibility.toString r.eligibility
              r.evidence |> Option.defaultValue ""
              Source.toString r.source ]
            |> List.map csvEscape
            |> String.concat ",")

    File.WriteAllLines(csvPath, header :: rows)
    printfn "Results written to %s" csvPath
