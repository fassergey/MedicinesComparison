# DrlzCrawler

Scraper for drlz.com.ua (the State Register of Medicines). See the repo-root `CLAUDE.md` for the
shared data model, MongoDB, and why this crawler is kept separate from the web app and from
`MozDocsCrawler`.

## Commands

```bash
cd src/DrlzCrawler
dotnet build DrlzCrawler.slnx -c Debug

# No flags = full crawl of every published instruction page (~10,850, multi-hour: 2 requests/medicine).
dotnet run --project RunCrawler/RunCrawler.csproj -- \
  [--max-medicines N] [--concurrency N] [--delay-ms N] [--connection "mongodb://..."] [--force]

# Test project lives at the repo root's tests/ folder, not alongside this source:
dotnet test ../../tests/DrlzCrawler.RunCrawlerTests/DrlzCrawler.RunCrawlerTests.csproj  # also hits the real site
```

## Structure

Structurally the same split as `MozDocsCrawler` (`Crawler` library + `RunCrawler` thin CLI), but the
site itself is dramatically simpler to scrape, so the logic is much shorter:

- Discovery (`DrlzSiteCrawler.ObtainInstructionUrlsAsync`) reads `sitemap.xml` → the `instruktsii`
  sub-sitemap → every published instruction-page URL directly. No pagination math, no category tree,
  no orphaned-group problem like mozdocs has.
- Each medicine needs **two page fetches**: the registration page (`/lz/{slug}`) carries a clean
  `schema.org/Drug` JSON-LD block (name, INN, manufacturer, dosage form, ATC code) — parsed directly
  as JSON rather than scraped from HTML; the instruction page (`/lz/{slug}/instruktsiia`) has the
  actual clinical content.
- The instruction page's sections are real `<h2 id="...">` elements with **stable, semantic ids**
  (confirmed identical across unrelated medicines) — e.g. `id="vzaiemodiia-z-inshymy-likarskymy-
  zasobamy-ta-inshi-vydy"` for interactions. `CollectSectionText` just walks siblings until the next
  `<h2>`. None of `MozDocsCrawler`'s boundary-detection complexity is needed here, and the heading is
  never restated inside its own content, so no `CleanInteractionText`-equivalent stripping is needed
  either. `SectionByHeadingId` maps each stable id to the `Medicine` property it fills.
- Content is plain UTF-8; no `CodePagesEncodingProvider` dance.
