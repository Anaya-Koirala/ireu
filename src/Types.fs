namespace ireu

type Eligibility =
    | Yes
    | No
    | Unclear
    | Error

module Eligibility =

    let toString =
        function
        | Yes     -> "Yes"
        | No      -> "No"
        | Unclear -> "Unclear"
        | Error   -> "Error"

    let ofString (s: string) =
        match s.Trim().ToLowerInvariant() with
        | "yes"   -> Yes
        | "no"    -> No
        | "error" -> Error
        | _       -> Unclear

type Source =
    | FromRegex
    | FromLLM
    | FromManual
    | Unclassified

module Source =

    let toString =
        function
        | FromRegex    -> "regex"
        | FromLLM      -> "llm"
        | FromManual   -> "manual"
        | Unclassified -> ""

    let ofString (s: string) =
        match s.Trim().ToLowerInvariant() with
        | "regex"  -> FromRegex
        | "llm"    -> FromLLM
        | "manual" -> FromManual
        | _        -> Unclassified

type LLMResult =
    | Verdict of Eligibility * string option
    | Failed of string

type REU = {
    title         : string
    website       : string
    eligibility   : Eligibility
    evidence      : string option
    source        : Source
    pageText      : string option
    institution   : string
    siteLocation  : string
    researchAreas : string
    keywords      : string
    awardNumber   : string
}

module REU =

    let create (title: string) (website: string) : REU = {
        title         = title
        website       = website
        eligibility   = Unclear
        evidence      = None
        source        = Unclassified
        pageText      = None
        institution   = ""
        siteLocation  = ""
        researchAreas = ""
        keywords      = ""
        awardNumber   = ""
    }

    let withError (msg: string) (r: REU) : REU =
        { r with eligibility = Error; evidence = Some msg }

    let isUnclear (r: REU) : bool =
        r.eligibility = Unclear
