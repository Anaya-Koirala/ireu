open System.IO
open ireu
open ireu.Csv
open ireu.Scraper
open ireu.HtmlReport

let ROOT = Path.Combine(__SOURCE_DIRECTORY__, "..")
let INPUT_CSV    = Path.Combine(ROOT, "data", "nsf_reusites.csv")
let OUTPUT_CSV   = Path.Combine(ROOT, "data", "nsf_results.csv")
let OUTPUT_HTML  = Path.Combine(ROOT, "web",  "nsf_results.html")
let TEMPLATE     = Path.Combine(ROOT, "web",  "nsf_template.html")

let ENABLE_LLM = true

let logResults (results: REU list) : REU list =
    let statusOf (r: REU) =
        match r.eligibility with
        | Yes     -> "Yes"
        | No      -> "No"
        | Unclear -> "Unclear"
        | Error   -> "Error"
    results |> List.iter (fun r -> printfn "  [%s] %s" (statusOf r) r.title)
    results

let printSummary (results: REU list) =
    let count f = results |> List.filter f |> List.length
    let yesCount = count (fun r -> r.eligibility = Yes)
    let noCount = count (fun r -> r.eligibility = No)
    let unclearCount = count (fun r -> r.eligibility = Unclear)
    let errorCount = count (fun r -> r.eligibility = Error)
    let llmCount = count (fun r -> r.source = FromLLM)
    
    printfn "\n=== Summary ===\n"
    printfn "  Eligible: %3d" yesCount
    printfn "  Not Eligible: %3d" noCount
    printfn "  Unclear: %3d" unclearCount
    printfn "  Errors: %3d" errorCount
    printfn "  Total: %3d" results.Length
    printfn "  Classified by LLM: %3d\n" llmCount

[<EntryPoint>]
let main _ =
    let entries = readCSV INPUT_CSV
    printfn "Loaded %d REU entries from %s.\n" entries.Length INPUT_CSV
    let results =
        entries
        |> scrapeAll
        |> Classifier.classifyAll
        |> LLMClassifier.classifyAll ENABLE_LLM
        |> logResults

    writeCSV results OUTPUT_CSV
    writeHTML TEMPLATE OUTPUT_HTML results
    printSummary results
    0
