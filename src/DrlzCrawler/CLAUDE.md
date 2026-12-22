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

# One-off backfill of LLM-extracted facts from already-stored prose (see "LLM-based interaction
# extraction" below) — no live site fetch needed, only an LLM API call per medicine. Costs real
# money; requires LLM_PROVIDER/LLM_API_KEY/LLM_MODEL (and LLM_ENDPOINT for azure-openai) set as
# environment variables first, or it fails fast with a clear error rather than running.
# --concurrency/--delay-ms default to 1 / 6500ms here specifically (not the 2/300ms the other two
# modes default to) — sized for a typical small per-minute LLM deployment quota (confirmed: a fresh
# Azure OpenAI GlobalStandard deployment's default quota was 10 requests/minute). Pass explicit
# values if the actual configured deployment has more headroom.
dotnet run --project RunCrawler/RunCrawler.csproj -- \
  --backfill-llm-interaction-facts [--max-medicines N] [--concurrency N] [--delay-ms N] [--force] [--connection "mongodb://..."]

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

## LLM-based interaction extraction

See root `CLAUDE.md`'s "Second extraction path: LLM-sourced facts from prose" for the feature-level
picture (why it exists, the trust distinction from table facts, the skip/resume design). This is
the drlz-specific orchestration side; the provider-agnostic extraction itself lives in the sibling
`src/InteractionFactExtraction/` project — that's the one seam where the two projects'
responsibilities touch, and it's deliberate: this crawler decides *which* medicines and *when*,
`InteractionFactExtraction` decides *how* to call whichever LLM is configured.

- `DrlzLlmInteractionBackfillRunner` reads each medicine's already-stored `Cooperation` text via
  `MedicineRepository.GetCooperationBySourceAsync("drlz")` — **no live fetch to drlz.com.ua at all**,
  unlike `DrlzInteractionBackfillRunner`'s table pass. Only the LLM API call is network I/O.
- Skip/resume is driven by `Medicine.LlmInteractionFactsCheckedAt`, not by whether a medicine has an
  `"Llm"`-tagged fact — most prose legitimately has nothing to extract, so "found nothing" and
  "never attempted" have to stay distinguishable or every re-run re-pays to reprocess them all.
- Immediately before writing (not relying on the run's initial bulk-fetch snapshot), the runner
  re-reads that one medicine's current `InteractionFacts` via
  `MedicineRepository.GetInteractionFactsAsync`, strips any existing `"Llm"`-tagged entries (so
  `--force` *replaces* a prior LLM batch rather than duplicating it — easy to get backwards), keeps
  everything else untouched, and writes the merge plus the checked-at timestamp in one atomic call
  (`UpdateLlmInteractionFactsAsync`). This narrows, but doesn't eliminate, the window against a
  concurrent main-crawl `UpsertAsync` on the same medicine — see root `CLAUDE.md`'s operational
  hazard note; **don't run the main crawl and this backfill concurrently.**
- `InteractionFactExtractorFactory.Create()` is called in `RunCrawler/Program.cs` before anything
  else when `--backfill-llm-interaction-facts` is passed, and its exception (if `LLM_PROVIDER` etc.
  aren't set) is left to surface as a startup failure — deliberately no `try`/fallback here.
- `DrlzLlmInteractionBackfillRunner.RunAsync` groups candidates by **exact** `Cooperation` text
  before calling the extractor, not per medicine — confirmed on a real run that ~31% of candidates
  are byte-identical duplicates (generic equivalents sharing the same regulatory boilerplate), and
  reusing one extraction result across every medicine with that same text loses nothing (same
  input, same output) unlike any length/phrase-based "this is probably nothing" heuristic, which
  real data showed is unsafe — a 121-char text that looked short-and-boring on a naive check turned
  out to state a real citicoline/levodopa interaction. `--max-medicines` bounds the number of
  distinct texts processed (≈ LLM calls), not the number of medicines updated.
- `OpenAiChatCompletionsExtractor` and `AzureOpenAiChatCompletionsExtractor`
  (`src/InteractionFactExtraction/`) are separate classes, not one with a provider branch: Azure
  requires an `api-key` header (not `Authorization: Bearer`), a deployment name baked into the URL
  path (not a `model` field in the body), and a mandatory `api-version` query parameter with no
  direct-OpenAI equivalent. Don't "simplify" these back into one class — that's exactly the kind of
  change that only breaks at the one call site that costs money, mid-backfill.
