module ireu.HtmlReport

open System
open System.IO
open System.Collections.Generic
open Scriban
open Scriban.Runtime
open ireu

let private sourceStr =
    function
    | FromRegex    -> "Source: Regex"
    | FromLLM      -> "Source: LLM"
    | FromManual   -> "Source: Manual"
    | Unclassified -> ""

let private toItem (r: REU) : obj =
    let evidence = r.evidence |> Option.defaultValue ""
    let d = Dictionary<string, obj>()
    d["title"]       <- r.title
    d["website"]     <- r.website
    d["eligible"]    <- Eligibility.toString r.eligibility
    d["evidence"]    <- evidence
    d["source"]      <- sourceStr r.source
    d["error"]       <- (if r.eligibility = Error then evidence else "")
    d["institution"] <- r.institution
    d["location"]    <- r.siteLocation
    d["areas"]       <- r.researchAreas
    d["keywords"]    <- r.keywords
    d["award"]       <- r.awardNumber
    d["search"] <-
        ([ r.title; r.website; r.institution; r.siteLocation
           r.researchAreas; r.keywords; r.awardNumber; evidence ]
         |> String.concat " ").ToLowerInvariant()
    d

let writeHTML (templatePath: string) (outPath: string) (results: REU list) =
    let items = List<obj>(results |> List.map toItem)

    let model = ScriptObject()
    model.Add("items", items)
    model.Add("total", results.Length)
    model.Add("scraped_date", DateTime.Now.ToString("MMMM d, yyyy"))

    let ctx = TemplateContext()
    ctx.PushGlobal model

    let templateText = File.ReadAllText templatePath
    let tmpl = Template.Parse(templateText, templatePath)

    if tmpl.HasErrors then
        for m in tmpl.Messages do eprintfn "  [template] %s" (m.ToString())

    File.WriteAllText(outPath, tmpl.Render ctx)
    printfn "HTML report written to %s" outPath

/// Rebuild the REU list from the results CSV (verdicts) and the source CSV
/// (nsf_reusites.csv metadata: location, research areas, ...) and render it.
let writeHTMLFromCSV (templatePath: string) (outPath: string) (resultsPath: string) (sourcePath: string) =
    Csv.readResults resultsPath sourcePath
    |> writeHTML templatePath outPath
