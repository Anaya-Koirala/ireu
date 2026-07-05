module ireu.HtmlReport

open System.IO
open System.Collections.Generic
open Scriban
open Scriban.Runtime
open ireu

let private eligStr =
    function
    | Yes     -> "Yes"
    | No      -> "No"
    | Unclear -> "Unclear"
    | Error   -> "Error"

let private sourceStr =
    function
    | FromRegex    -> "Source: Regex"
    | FromLLM      -> "Source: LLM"
    | FromManual   -> "Source: Manual"
    | Unclassified -> ""

let writeHTML (templatePath: string) (outPath: string) (results: REU list) =
    let items = List<obj>()
    for r in results do
        let evidence = r.evidence |> Option.defaultValue ""
        let d = Dictionary<string, obj>()
        d["title"]       <- r.title
        d["website"]     <- r.website
        d["eligible"]    <- eligStr r.eligibility
        d["evidence"]    <- evidence
        d["source"]      <- sourceStr r.source
        d["error"]       <- (if r.eligibility = Error then evidence else "")
        d["institution"] <- r.institution
        d["location"]    <- r.siteLocation
        d["areas"]       <- r.researchAreas
        d["keywords"]    <- r.keywords
        d["award"]       <- r.awardNumber
        d["search"] <-
            ([ r.title; r.website; r.institution; r.siteLocation; r.researchAreas; r.keywords; r.awardNumber; evidence ]
             |> String.concat " ").ToLowerInvariant()
        items.Add d

    let model = ScriptObject()
    model.Add("items", items)
    model.Add("total", results.Length)

    let ctx = TemplateContext()
    ctx.PushGlobal model

    let templateText = File.ReadAllText templatePath
    let tmpl = Template.Parse(templateText, templatePath)

    if tmpl.HasErrors then
        for m in tmpl.Messages do eprintfn "  [template] %s" (m.ToString())

    let html = tmpl.Render ctx
    File.WriteAllText(outPath, html)
    printfn "HTML report written to %s" outPath
