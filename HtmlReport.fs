module ireu.HtmlReport

open System.IO
open System.Collections.Generic
open Scriban
open Scriban.Runtime
open ireu

let private templateFile = "nsf_template.html"

let private eligStr =
    function
    | Yes     -> "Yes"
    | No      -> "No"
    | Unclear -> "Unclear"

let private sourceStr =
    function
    | FromRegex    -> "Source: Regex"
    | FromLLM      -> "Source: LLM"
    | Unclassified -> ""

let writeHTML (results: REU list) (filename: string) =
    let items = List<obj>()
    for r in results do
        let evidence = r.evidence |> Option.defaultValue ""

        let d = Dictionary<string, obj>()
        d["title"]       <- r.title
        d["website"]     <- r.website
        d["eligible"]    <- eligStr r.eligibility
        d["evidence"]    <- evidence
        d["source"]      <- sourceStr r.source
        d["error"]       <- r.error |> Option.defaultValue ""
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

    let templatePath = __SOURCE_DIRECTORY__ + "/" + templateFile
    let templateText = File.ReadAllText templatePath
    let tmpl = Template.Parse(templateText, templatePath)

    if tmpl.HasErrors then
        for m in tmpl.Messages do eprintfn "  [template] %s" (m.ToString())

    let html = tmpl.Render ctx

    let outPath = __SOURCE_DIRECTORY__ + "/" + filename
    File.WriteAllText(outPath, html)
    printfn "HTML report written to %s" outPath
