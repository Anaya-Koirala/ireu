module ireu.Csv

open System.IO
open FSharp.Data
open ireu

let private eligibilityStr =
    function
    | Yes     -> "Yes"
    | No      -> "No"
    | Unclear -> "Unclear"

let private sourceStr =
    function
    | FromRegex    -> "regex"
    | FromLLM      -> "llm"
    | Unclassified -> ""

let private csvEscape (s: string) =
    let t = s.Trim()
    if t.Contains "," || t.Contains "\"" || t.Contains "\n" then
        "\"" + t.Replace("\"", "\"\"") + "\""
    else
        t

let readCSV (filename: string) : REU list =
    let file = CsvFile.Load(__SOURCE_DIRECTORY__ + "/" + filename, hasHeaders = true)
    let headers = file.Headers |> Option.defaultValue [||] |> Set.ofArray

    let get (row: CsvRow) (col: string) =
        if headers.Contains col then
            match row.GetColumn col with
            | null -> ""
            | v -> v.Trim()
        else ""

    file.Rows
    |> Seq.map (fun row ->
        { REU.create (get row "Title") (get row "Site Website") with
            institution   = get row "Institution"
            siteLocation  = get row "Site Location (State/Territory/International)"
            researchAreas = get row "Research Areas"
            keywords      = get row "Research Topics/Keywords"
            awardNumber   = get row "NSF Award Number" })
    |> Seq.filter (fun r -> r.website.Trim() <> "")
    |> Seq.toList

let writeCSV (results: REU list) (filename: string) =
    let csvPath = __SOURCE_DIRECTORY__ + "/" + filename
    let header = "Title,Site Website,International Eligible,Evidence,Source,Error"

    let rows =
        results
        |> List.map (fun r ->
            [ r.title
              r.website
              eligibilityStr r.eligibility
              r.evidence |> Option.defaultValue ""
              sourceStr r.source
              r.error |> Option.defaultValue "" ]
            |> List.map csvEscape
            |> String.concat ",")

    File.WriteAllLines(csvPath, header :: rows)
    printfn "Results written to %s" csvPath
