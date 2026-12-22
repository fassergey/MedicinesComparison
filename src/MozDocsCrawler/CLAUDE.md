# MozDocsCrawler

Scraper for mozdocs.kiev.ua. See the repo-root `CLAUDE.md` for the shared data model, MongoDB, and
why this crawler is kept separate from the web app and from `DrlzCrawler`.

## Commands

```bash
cd src/MozDocsCrawler
dotnet build MozDocsCrawler.slnx -c Debug

# No flags = full, unbounded crawl of the whole site (multi-hour).
dotnet run --project RunCrawler/RunCrawler.csproj -- \
  [--max-groups N] [--max-medicines N] [--concurrency N] [--delay-ms N] \
  [--connection "mongodb://..."] [--force] [--clean-cooperation]
# --force              re-fetch medicines already stored (normally skipped — the crawl is resumable)
# --clean-cooperation  one-off, network-free pass that re-applies CleanInteractionText to every
#                       already-stored medicine (for fixing up text after a parsing-logic change)

# Test project lives at the repo root's tests/ folder, not alongside this source:
dotnet test ../../tests/MozDocsCrawler.RunCrawlerTests/MozDocsCrawler.RunCrawlerTests.csproj
# makes real HTTP calls to mozdocs.kiev.ua, not mocked
```

## Structure

The crawling logic lives in `Crawler/` — a plain class library with **no** CLI/console code,
deliberately kept separate from `RunCrawler/` (the console app) so another front end (e.g. the
planned admin panel) can reference `Crawler` directly without depending on a console-app project.
`RunCrawler/Program.cs` is just a thin CLI wrapper: argument parsing + wiring `Crawler.CrawlPharmGroups`
and `Crawler.CrawlRunner` to a `MedicineRepository`.

## `Crawler/CrawlPharmGroups.cs` — all HTML fetching/parsing

Key things that aren't obvious from a quick read:

- The site serves **windows-1251**, declared via the HTTP `Content-Type` header. `LoadPageAsync`
  fetches raw bytes and decodes explicitly with `Encoding.GetEncoding("windows-1251")` after
  registering `CodePagesEncodingProvider` — plain `HttpClient.GetStringAsync` mojibakes this content.
- Pharm groups nest up to 4 levels deep (`ul-menu0` → `ul-menu1/2/3`) in the homepage's menu, but
  all of it is present in a single HTML response — the `//` descendant selector in
  `Common/Constants.cs` deliberately walks all nesting levels in one request (~184 groups).
- **The pharm-group tree is still not a complete catalog.** Some groups are real, valid listing
  pages (confirmed: `phgroup=40`, 760 medicines, including a real registered drug) but aren't
  linked from the homepage menu at all, so they're never discovered. The site's alphabetical name
  index (`liki.php?nav=1&letter=X`) catches most of those, but itself skips 4 Ukrainian letters
  (Ґ, Є, Ї, Щ) entirely — confirmed via real medicines in the dataset starting with "Є" that the
  letter index could never have found. Neither source alone is complete, and no letter-index
  discovery has been built yet — this is a real coverage gap, worth fixing if asked to improve
  discovery coverage.
- A group's medicine list paginates at 30/page. `GetTotalPages` reads the page's own
  "Знайдено: N" (found: N) count and computes `ceil(N/30)` rather than parsing the pager widget,
  which can be windowed/truncated at high page counts.
- The same medicine can appear under multiple groups — medicine URLs are deduped globally
  (`CrawlRunner`) before detail pages are fetched, so nothing is fetched or stored twice.
- Medicine detail pages repeat the same `<span style="color:green">Label:</span></td><td>Value</td>`
  markup for every metadata field. `FieldByLabel` maps the exact Ukrainian label text to a `Medicine`
  property generically, instead of one XPath constant per field.
- **Extracting the interaction section is the hardest part of this scraper**, because the site has
  no consistent markup for "where a section ends" — three independent, real inconsistencies were
  found and fixed, and `SelectInteractionText` checks for all three on every sibling node after the
  heading paragraph, stopping at whichever fires first:
  1. A `<br>` — the page's own separator, but seen both between sections *and* (inconsistently)
     inside one, so it's a hint, not proof, alone.
  2. A paragraph that's bold from its *literal first character* (checked via the true first child
     node, not the first element child) — a genuine heading is bold from character one; body text
     that merely italicizes a word or phrase part-way through (e.g. `"... <i>in vitro</i> ..."`) is
     not, and must not be mistaken for one.
  3. A paragraph matching the known-heading list `OtherSectionHeadings` (storage conditions,
     pharmacological properties, side effects, contraindications, overdose, indications, packaging,
     etc. — stemmed, same reasoning as below) — catches sections with no `<br>` and no bold at all.
  This list is not exhaustive by construction; if a future screenshot shows another cut-off or
  bled-together section, add the missing heading pattern here first before assuming the bug is
  elsewhere.
- The "Взаємодія з іншими лікарськими засобами" heading is sometimes itself restated at the start
  of the content (the UI already shows it as a label, so `CleanInteractionText` strips it), and real
  medicines have been found with typos in that exact heading: wrong grammatical endings
  ("лікарським" instead of "лікарськими"), a missing word ("іншими" dropped entirely), and a missing
  space ("зіншими" run together). The regex matches by word **stem** (`лікарськ\w*`, not the literal
  `лікарськими`) specifically to absorb this whole class of typo rather than enumerating variants.
  Short standalone findings that merely *start* with "Взаємодія" but aren't a restated heading
  (e.g. "Взаємодія поки що невідома." — interaction not yet known) are deliberately left alone, since
  the sentence itself is the useful content, not noise to strip.

## `Crawler/CrawlRunner.cs` — orchestration

Discovers all groups → all medicine URLs (deduped), then fetches medicine details with bounded
concurrency (`SemaphoreSlim`), a fixed per-request delay (politeness toward the source site), and
retry-with-backoff. Resumable by design — `MedicineRepository.ExistsAsync` skips URLs already stored
unless `--force`.
