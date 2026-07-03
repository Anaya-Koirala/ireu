namespace ireu

type Eligibility =
    | Yes
    | No
    | Unclear

type Source =
    | FromRegex
    | FromLLM
    | Unclassified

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
    error         : string option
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
        error         = None
    }

    let isUnclear (r: REU) : bool =
        r.eligibility = Unclear && r.error.IsNone
