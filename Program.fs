open ireu
open ireu.Csv
open ireu.Scraper
open ireu.HtmlReport

let INPUT_CSV  = "nsf_reusites.csv"
let OUTPUT_CSV = "nsf_results.csv"
let OUTPUT_HTML = "nsf_results.html"
let ENABLE_LLM = true

let logResults (results: REU list) : REU list =
    let statusOf (r: REU) =
        if r.error.IsSome then "!"
        else
            match r.eligibility with
            | Yes     -> "Yes"
            | No      -> "No"
            | Unclear -> "Unclear"
    results |> List.iter (fun r -> printfn "  [%s] %s" (statusOf r) r.title)
    results

let printSummary (results: REU list) =
    let count f = results |> List.filter f |> List.length
    let yesCount = count (fun r -> r.eligibility = Yes)
    let noCount = count (fun r -> r.eligibility = No)
    let unclearCount = count (fun r -> r.eligibility = Unclear && r.error.IsNone)
    let errorCount = count (fun r -> r.error.IsSome)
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
    DotNetEnv.Env.Load() |> ignore
    let entries = readCSV INPUT_CSV
    printfn "Loaded %d REU entries from %s.\n" entries.Length INPUT_CSV
    let results =
        entries
        |> scrapeAll                       // 1. fetch page text (early-exit crawl)
        |> Classifier.classifyAll          // 2. rule-based regex verdict
        |> LLMClassifier.classifyAll ENABLE_LLM  // 3. LLM fallback for `Unclear`(s)
        |> logResults

    writeCSV results OUTPUT_CSV
    writeHTML results OUTPUT_HTML
    printSummary results
    0
