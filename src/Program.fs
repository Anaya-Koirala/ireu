open System.IO
open ireu
open ireu.Csv
open ireu.Scraper
open ireu.HtmlReport

let ROOT        = Path.Combine(__SOURCE_DIRECTORY__, "..")
let INPUT_CSV   = Path.Combine(ROOT, "data", "nsf_reusites.csv")
let OUTPUT_CSV  = Path.Combine(ROOT, "data", "nsf_results.csv")
let OUTPUT_HTML = Path.Combine(ROOT, "web",  "nsf_results.html")
let TEMPLATE    = Path.Combine(ROOT, "web",  "nsf_template.html")

let ENABLE_LLM = true

let logResults (results: REU list) : REU list =
    results
    |> List.iter (fun r ->
        printfn "  [%-7s] %s" (Eligibility.toString r.eligibility) r.title)
    results

let printSummary (results: REU list) =
    let count elig = results |> List.filter (fun r -> r.eligibility = elig) |> List.length
    let llmCount = results |> List.filter (fun r -> r.source = FromLLM) |> List.length

    printfn "\n=== Summary ===\n"
    printfn "  Eligible: %3d" (count Yes)
    printfn "  Not Eligible: %3d" (count No)
    printfn "  Unclear: %3d" (count Unclear)
    printfn "  Errors: %3d" (count Error)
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

    // writeHTMLFromCSV TEMPLATE OUTPUT_HTML OUTPUT_CSV INPUT_CSV
    0
