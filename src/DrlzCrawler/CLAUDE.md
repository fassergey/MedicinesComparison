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

# One-off, network-bound backfill of InteractionFacts for medicines crawled before that field
# existed (see "Interaction-fact table parsing" below) — facts-only, doesn't touch Cooperation.
# Unlike mozdocs' --clean-cooperation, this needs the network: the table markup was never
# persisted, so it must be re-read from the live page, not reconstructed from anything stored.
dotnet run --project RunCrawler/RunCrawler.csproj -- \
  --backfill-interaction-facts [--max-medicines N] [--concurrency N] [--delay-ms N] [--connection "mongodb://..."]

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

## Interaction-fact table parsing

See root `CLAUDE.md`'s "Structured interaction facts" section for the feature-level picture (what
it's for, how rare it is, how matching works). This is the scraping side of it.

- `DrlzSiteCrawler.GetSectionSiblings(heading)` is the one boundary-detection walk shared by
  `CollectSectionText` (plain text, unchanged) and `ExtractInteractionFacts` (structured tables) —
  don't fork a second copy of this walk; any future boundary fix only has to happen here once.
- `ExtractInteractionFacts` finds every `<table>` under those siblings and hands each one to
  `ParseInteractionTable`. **A medicine can have two tables** (confirmed: Itrunhar's "Таблиця 1" /
  "Таблиця 2", one per interaction direction) — the header-row-skip flag and current-drug-class
  state reset **per table**, not per section, or the second table's own header row gets misparsed
  as a bogus data row.
- Row shape is detected purely by `<td>` count: a category-header row is physically one `<td>`
  (colspan is just an attribute, HtmlAgilityPack still sees one node) and updates the current drug
  class; a 3-`<td>` row is the table's header the first time it's seen, a data row every time after.
  Anything else is skipped rather than guessed at.
- `SplitDrugNames` strips dose/route/frequency text (`DoseOrRouteToken`) **before** splitting a
  multi-drug cell on commas, and splits only on commas outside parentheses — getting this order
  backwards breaks on real rows like `"Оксикодон в/в 0,1 мг/кг"` (a Ukrainian decimal-comma dose)
  and `"...(підсилений ритонавіром), ..."` (a comma-free parenthetical, but a naive split still has
  to not be fooled by nested punctuation). Both methods are `public static` specifically so
  `DrlzSiteCrawlerTests` can unit-test them directly without a live fetch — same convention as
  `MozDocsCrawler`'s `CrawlPharmGroups.CleanInteractionText`.
- `ClassifySeverity` stem-matches the classification cell against the three known phrases
  (`Протипоказ\w*` / `Не рекомендован\w*` / `обережніст\w*`) and logs + tags `"Unknown"` for
  anything else — the 3-phrase set is confirmed from a small sample, not guaranteed exhaustive.
- `ExtractInteractionFactsAsync` (public) re-fetches only the instruction page for the backfill path
  (`DrlzInteractionBackfillRunner`, in this same `Crawler` project — not inlined in `RunCrawler`, so
  the planned admin panel can reuse it directly, same reasoning as the `Crawler`/CLI split itself).
