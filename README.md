# ireu - Find (US Based) REUs for International Students

## [ireu.koirala.xyz](https://ireu.koirala.xyz)

- This program scrapes from a list of NSF-Funded REUs to determine eligibility for International Students.
- Currently, the result is stored in a `web/nsf_results.html` file.
- The data is gathered from the `data/nsf_reusites.csv` from the official [NSF website](https://www.nsf.gov/funding/initiatives/reu/search).
- Current REU list ~491 REUs (though not all of the pages seem to be available)
- Why F# ? because I hate myself

## Sample Results
For a total of 491 REUs,

| Classification               | Count |
|------------------------------|-------|
| `Yes`                        | 24   |
| `No`                         | 417   |
| `Unclear`                    | 1   |
| `Error`                      | 49  |

## Notes and TODOs

- The classifier is limited to F-1/J-1 students **at US institutions**. Foreign nationals at *non-US* institutions might be ineligible.

- Similarly, there are also a bunch of REU lists as Google Sheets online. My hope is to increase the source from the NSF's `.csv` file to those as well. If you are an international student and already have a spreadsheet of REUs you've found, PLEASE send it to me. It will be extremely helpful and I shall provide appropriate credits.

- I am having to manually download the `nsf_reusites.csv` file from NSF's website which is slow and tedious. My guess is the eligibility status is not changing soon, so running the scrape once a semester seems like a good idea.

- In case of misclassification, the `scripts/override.py` script can be used to manually override entries. The overriden entry is also saved in the `data/manual_changelog.csv` file for future reproduction and it automatically adjusts the HTML and CSV results. To use the override script,
  
  ``
  python override.py <site-website> <Yes|No|Unclear>
  ``
  
  Optionally, if you want to apply the changes from the `data/manual_changelog.csv` to your existing `data/nsf_results.csv` you can,
  
  ``
  python override.py --bulk
``

## How it works

```
read CSV  ->  scrape  ->  classify (regex)  ->  classify (LLM fallback)  ->  write CSV
```

1. **Scrape**: Start from the main page (under the header `Site Website` in the `.csv` file) and if needed subpages with keywords like eligibility/FAQ/details. A regex probe stops the crawl early once the answer is found, so most sites need just 1–2 requests.
2. **Classify**: Use rule-based classifier matches from a list of regex patterns and returns `Yes`, `No`, or `Unclear`. The exact wording is stored as evidence.
3. **LLM classify**:  `Unclear` sites are sent to Gemini 2.5 Flash-Lite as a fallback.

## Setup

Install dependencies:

```bash
dotnet add package Fsharp.Data Scriban HtmlAgilityPack
```

To run the program, simply:

```bash
dotnet run
```

To enable the LLM fallback, set a [Google AI Studio](https://aistudio.google.com/) key:

```bash
export GEMINI_API_KEY=your_key_here
```

Consider adding a contact email in the user-agent string:

```bash
export DEV_EMAIL=you@org.com
```

## Output

The result is stored in a `nsf_results.csv` as follows:

| Column | Meaning |
|--------|---------|
| `Title` | Program title |
| `Site Website` | Program URL |
| `International Eligible` | `Yes` \| `No` \| `Unclear` \| `Error`
| `Evidence` | Matched snippet or Error message (LLM verdicts prefixed `[LLM]`) |
| `Source` | `regex`, `llm` or `manual` |

## Contact

anaya [at] koirala [dot] xyz

[My Website](https://koirala.xyz)
