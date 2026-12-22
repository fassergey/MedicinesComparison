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
app lets a doctor pick several medicines and read their interaction sections side by side. The app
does **not** attempt to automatically flag interactions between selected medicines — it surfaces the
source text and leaves the clinical judgment to the doctor. That's a deliberate scope decision, not a
missing feature.

## Layout

Source code, tests, and (once any exist) deployment scripts are kept in separate top-level folders —
`src/`, `tests/`, and a future `deploy/`. One unified top-level solution, `MedicinesComparison.slnx`,
spans everything (deliberate and committed — don't let an IDE auto-generate its own stale one at the
root; that's happened before, with broken relative paths each time).

- `src/MedicinesData/` — shared data model (`Medicine`, `MedicineRepository`, `PharmGroup`), used by
  both crawlers and the web app. Not crawler-specific itself, hence its own top-level project.
- `src/MozDocsCrawler/` — a .NET solution scraping mozdocs.kiev.ua. See its own `CLAUDE.md`.
- `src/DrlzCrawler/` — a .NET solution scraping drlz.com.ua (the State Register of Medicines). See
  its own `CLAUDE.md`.
- `src/MedicinesComparisonWeb/` — a standalone Blazor Server web app.
- `tests/MozDocsCrawler.RunCrawlerTests/`, `tests/DrlzCrawler.RunCrawlerTests/` — each crawler's test
  project, named with its crawler's prefix since both sit as siblings in one flat `tests/` folder.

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
