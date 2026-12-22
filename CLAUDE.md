# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

Scraper-internal details live in nested files loaded automatically when you're working in that
folder: [`src/MozDocsCrawler/CLAUDE.md`](src/MozDocsCrawler/CLAUDE.md) and
[`src/DrlzCrawler/CLAUDE.md`](src/DrlzCrawler/CLAUDE.md). This file covers what's shared across the
whole repo: the overall product, the shared data model, and the web app.

## What this is

A tool for Ukrainian doctors comparing medicines a patient takes. Two independent scrapers pull drug
reference data (name, active substance, manufacturer, dosage form, and the "Interaction with other
medicines" section) from two different public sources into one shared MongoDB collection, and a web
app lets a doctor pick several medicines and read their interaction sections side by side.

The app surfaces each medicine's full interaction text for the doctor's own judgment — that part is
unchanged — **plus** a narrow, structurally-sourced set of automatic flags (see "Structured
interaction facts" below). It does **not** attempt general automated interaction detection: the
flags only cover the small minority of drlz medicines whose official leaflet happens to publish a
machine-readable interaction table. An unflagged pair is *not* a safety guarantee — always read the
full text too.

## Layout

Source code, tests, and (once any exist) deployment scripts are kept in separate top-level folders —
`src/`, `tests/`, and a future `deploy/`. One unified top-level solution, `MedicinesComparison.slnx`,
spans everything (deliberate and committed — don't let an IDE auto-generate its own stale one at the
root; that's happened before, with broken relative paths each time).

- `src/MedicinesData/` — shared data model (`Medicine`, `MedicineRepository`, `PharmGroup`,
  `InteractionFact`, `InteractionMatching`), used by both crawlers and the web app. Not
  crawler-specific itself, hence its own top-level project.
- `src/InteractionFactExtraction/` — provider-agnostic LLM-backed interaction-fact extraction (see
  "Structured interaction facts" below). Depends only on `MedicinesData`; deliberately its own
  project, not folded into `DrlzCrawler/Crawler`, since prompt engineering/LLM-vendor HTTP plumbing
  is a change-reason unrelated to HTML/table parsing.
- `src/MozDocsCrawler/` — a .NET solution scraping mozdocs.kiev.ua. See its own `CLAUDE.md`.
- `src/DrlzCrawler/` — a .NET solution scraping drlz.com.ua (the State Register of Medicines). See
  its own `CLAUDE.md`.
- `src/MedicinesComparisonWeb/` — a standalone Blazor Server web app.
- `tests/MozDocsCrawler.RunCrawlerTests/`, `tests/DrlzCrawler.RunCrawlerTests/`,
  `tests/InteractionFactExtraction.Tests/` — test projects, named with their crawler's prefix where
  relevant since several sit as siblings in one flat `tests/` folder.

All projects target `net9.0`.

## MongoDB

Connection defaults to `mongodb://localhost:27017`, database `Medicines`, collection `Medicines`.
Every document's `Source` field is `"mozdocs"` or `"drlz"`, set by whichever crawler wrote it.
Override the connection via the `MOZDOCS_MONGO_CONNECTION` env var, a crawler's `--connection` flag,
or the web app's `MongoConnectionString` config key.

`Medicine` has `[BsonIgnoreExtraElements]` — without it, a running process built before a field was
added (e.g. `Source`) crashes outright on documents written by a newer build; this already happened
once. `MedicineRepository.UpsertAsync` does a field-level `$set` update, deliberately never touching
`_id` — a whole-document replace with a client-generated `_id` collides with MongoDB's immutable-`_id`
rule as soon as the same medicine is upserted a second time; only MongoDB itself ever assigns `_id`.

Both crawlers are meant to be triggered manually/periodically, not scheduled — see "Not yet built,
but planned" below for the eventual admin-panel trigger.

## Structured interaction facts

Some drlz leaflets (confirmed: itraconazole-class antifungals) publish their interaction section as
one or two genuinely structured `<table>`s instead of prose — 3 columns (other drug name(s), effect,
severity classification), with category-header rows grouping drugs by class. `DrlzSiteCrawler`
parses these into `Medicine.InteractionFacts` (embedded on the document, one `InteractionFact` per
individual other-drug name) when present.

**This is rare, not general** — spot-checking several real drlz medicines (including warfarin and
rosuvastatin) found a table on only about 1 in 7. Most medicines, and all mozdocs medicines (no
table markup confirmed there), will simply have an empty/null `InteractionFacts`. The web app's
flagged-interactions panel (`Index.razor`) carries an always-visible disclaimer for exactly this
reason — **absence of a flag must never be read as "this combination is safe."**

Matching across a doctor's selected medicines happens at request time in `Index.razor`
(`GetFlaggedInteractions`), not via a separate lookup collection — the selection list is always
doctor-scale, so a small O(n²) cross-check per render is simpler than maintaining a reverse index.
**If a future admin screen needs to browse all known interactions independent of a specific
selection, a reverse-index collection is the first thing to build** — don't duplicate
`InteractionMatching`'s substance-extraction logic to retrofit it later.

Matching relies on `InteractionMatching.ExtractSubstanceNames` (`src/MedicinesData/`), because
neither source's `ActiveSubstance` field is a clean substance name — both are composition sentences,
in two different shapes (drlz: `"діюча речовина: X; ..."`; mozdocs: `"N одиниця містить ... X ... N
мг"`, with dose/substance word order inconsistent even within mozdocs itself) — and matching is a
pragmatic stem/prefix comparison, not exact, to tolerate Ukrainian declension. Both are best-effort;
see the class's own comments before changing either.

Existing drlz medicines crawled before this field existed need a one-off, network-bound backfill
(the table markup was flattened into plain text by `CollectSectionText` and can't be reconstructed
from what's already stored) — see `src/DrlzCrawler/CLAUDE.md` for the `--backfill-interaction-facts`
command.

### Second extraction path: LLM-sourced facts from prose

The table parser only catches leaflets that happen to publish a structured table — a real,
clinically important interaction (clopidogrel + omeprazole, CYP2C19) was found described only as a
prose sentence, invisible to the table parser. `src/InteractionFactExtraction/` adds a second,
provider-agnostic extraction path: an LLM reads a medicine's own `Cooperation` prose and returns
structured facts, validated only in that each fact's `EvidenceQuote` is confirmed to be an actual
substring of the source text (see `InteractionFactResponseParser`) — this catches a fabricated
quote, but **not** a correctly-quoted sentence paired with a mischaracterized severity or an
invented effect description.

**This is a materially weaker guarantee than a table fact**, and `InteractionFact.ExtractionMethod`
(`"Table"` vs. `"Llm"`, missing/null implicitly `"Table"`) exists specifically so the web app can
render the two differently rather than identically — a badge, a distinct LLM-only disclaimer line,
and the evidence quote itself are all shown in `Index.razor` so a doctor can judge an LLM-sourced
flag against its actual source rather than trusting an invisible field.

Concrete provider (Azure OpenAI vs. direct OpenAI vs. something else) is chosen per deployment via
`LLM_PROVIDER`/`LLM_ENDPOINT`/`LLM_API_KEY`/`LLM_MODEL` environment variables — a **new, separate**
convention from `MedicineRepository`'s single `MOZDOCS_MONGO_CONNECTION` pattern, not an extension
of it. `InteractionFactExtractorFactory.Create()` throws immediately if unconfigured rather than
falling back to a silent no-op, specifically so a multi-thousand-medicine backfill run against a
broken config fails loudly at startup instead of completing and looking exactly like a successful
run that simply found nothing.

`Medicine.LlmInteractionFactsCheckedAt` (not `InteractionFacts` contents) is the backfill's
skip/resume marker — most prose genuinely has nothing to extract, so "zero facts found" and "never
attempted" must stay distinguishable, or every re-run would re-process (and re-pay for) every such
medicine forever.

**Known operational hazard, accepted rather than fixed in code**: the main drlz crawl's per-medicine
`UpsertAsync` does a flat `$set` on `InteractionFacts` with no merge logic (it only ever writes
table facts). If the main crawl is ever re-run with `--force` after the LLM backfill has populated
`Llm`-tagged facts on the same medicines, those facts would be silently overwritten, and
`LlmInteractionFactsCheckedAt` would be left stale (still set, implying "checked," even though the
facts it refers to are gone). **Don't run a `--force` main crawl and the LLM backfill against
overlapping medicines without accounting for this** — see `src/DrlzCrawler/CLAUDE.md` for the
backfill's own narrower race-window hedge against a concurrent (not sequential) collision.

## Why there are two scrapers, and why they're separate from the web app

mozdocs.kiev.ua is DNS-filtered on at least one network this project is developed from (confirmed via
a DNSFilter sinkhole response) — `MozDocsCrawler` must be run from a network that can actually reach
the site. drlz.com.ua doesn't have that problem, is UTF-8 (mozdocs is windows-1251), and publishes a
`sitemap.xml` with a complete, authoritative URL list — a much friendlier source, added as a second
crawler rather than a replacement because the two sites don't cover identical catalogs and because
mozdocs' discovery gaps (see `src/MozDocsCrawler/CLAUDE.md`) make it unwise to rely on mozdocs alone.

The web app only ever reads from MongoDB, never calls either source site live — treat "can a crawler
reach its source site" and "does the web app work" as independent concerns.

## Web app (`src/MedicinesComparisonWeb/`)

```bash
cd src/MedicinesComparisonWeb
dotnet build MedicinesComparisonWeb.csproj -c Debug
dotnet run --project MedicinesComparisonWeb.csproj   # defaults to http://localhost:5168
```

- Blazor **Server** (not WebAssembly) — a single page, `Pages/Index.razor`: search-as-you-type over
  `MedicineRepository.SearchAsync`, add medicines to a comparison list, each renders its metadata and
  interaction section side by side.
- `SearchAsync` ranks results in tiers, each checked in order until `limit` is filled: Name-starts-with
  → Name-contains → InternationalName-starts-with → InternationalName-contains →
  ActiveSubstance-starts-with → ActiveSubstance-contains. Without this, a query could surface a
  medicine for no visible reason (a match buried in the middle of its long, prose-y active-substance
  text) ranked above one whose actual name starts with the query — both have been real, confirmed
  cases. Case-insensitive regex, unindexed — fine at current scale, add a text index before relying on
  it at full-catalog size.
- The UI is Ukrainian-only — there was a localization system (`IStringLocalizer`, an English `.resx`,
  and a culture-switching cookie endpoint) but it was removed; don't reintroduce culture-negotiation
  machinery without being asked. The medicine content itself (names, substances, interaction text) is
  always Ukrainian regardless, since that's the source data's language.

## Not yet built, but planned

An admin panel in the web app to trigger a crawl post-Azure-deployment. The `Crawler`/CLI split in
both scrapers exists specifically to unblock this. Two things that don't exist yet and need
deciding/building before that panel is real: (1) auth on the web app — there currently is none, and a
"run crawler" button can't go out without an admin-only gate; (2) a way to see progress — both
crawlers currently only write `Console.WriteLine`, so some persisted run-status record (started,
groups/medicines done, errors) is needed for a UI to poll. Where a crawl actually executes when
triggered (in-process in the web app vs. the web app remotely starting a separately-deployed Azure
Container Apps Job) is also still an open decision — leaning toward the latter to keep a multi-hour
batch job off the web app's own process, but nothing is wired up yet. Once there's anything to deploy
(manifests, pipelines, container build scripts), it belongs in a top-level `deploy/` folder, sibling
to `src/` and `tests/` — not inside any individual project folder.

Also still open, scraper-specific: mozdocs' pharm-group discovery has a real coverage gap (see
`src/MozDocsCrawler/CLAUDE.md`) — no letter-index discovery has been built yet to close it.
