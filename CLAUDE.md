# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

A tool for Ukrainian doctors comparing medicines a patient takes. It scrapes drug reference data
(name, active substance, manufacturer, dosage form, and the "Interaction with other medicines"
section) from the public registry at mozdocs.kiev.ua into MongoDB, and a separate web app lets a
doctor pick several medicines and read their interaction sections side by side. The app does **not**
attempt to automatically flag interactions between selected medicines — it surfaces the source text
and leaves the clinical judgment to the doctor. That's a deliberate scope decision, not a missing
feature.

Two independently deployable projects, sharing one data model and one MongoDB database:

- `MedicinesUrlCrawler/` — a .NET solution containing the scraper
- `MedicinesComparisonWeb/` — a standalone Blazor Server web app (sibling folder, not part of the
  crawler's solution; references `MedicinesUrlCrawler/MedicinesUrlCrawler/MedicinesUrlCrawler.csproj`
  directly)

## Commands

All projects target `net9.0`.

```bash
# Build the crawler solution (Common, MedicinesUrlCrawler, Crawler, TryParse, TryParseTests)
cd MedicinesUrlCrawler
dotnet build MedicinesUrlCrawler.sln -c Debug

# Run the crawler (TryParse). No flags = full, unbounded crawl of the whole site (multi-hour).
dotnet run --project TryParse/TryParse.csproj -- \
  [--max-groups N] [--max-medicines N] [--concurrency N] [--delay-ms N] \
  [--connection "mongodb://..."] [--force] [--clean-cooperation]

# --force          re-fetch medicines already stored (normally skipped — the crawl is resumable)
# --clean-cooperation   one-off, network-free pass that re-applies CleanInteractionText to every
#                        already-stored medicine (for fixing up text after a parsing-logic change)

# Run the single existing test (NUnit) — note: it makes a real HTTP call to mozdocs.kiev.ua, not mocked
dotnet test TryParseTests/TryParseTests.csproj

# Web app
cd ../MedicinesComparisonWeb
dotnet build MedicinesComparisonWeb.csproj -c Debug
dotnet run --project MedicinesComparisonWeb.csproj   # defaults to http://localhost:5168
```

MongoDB connection defaults to `mongodb://localhost:27017`, database `Medicines`, collection
`Medicines`. Override via the `MOZDOCS_MONGO_CONNECTION` env var, the crawler's `--connection` flag,
or the web app's `MongoConnectionString` config key.

## Architecture

### Why the crawler and web app are separate

mozdocs.kiev.ua is DNS-filtered on at least one network this project is developed from (confirmed via
a DNSFilter sinkhole response) — the crawler must be run from a network that can actually reach the
site. The web app is built to never depend on that: it only ever reads from MongoDB, never calls the
source site live. Treat "can the crawler reach mozdocs.kiev.ua" and "does the web app work" as
independent concerns.

### Scraper (`MedicinesUrlCrawler/Crawler/` + `MedicinesUrlCrawler/TryParse/`)

The crawling logic lives in `Crawler/` — a plain class library with **no** CLI/console code, deliberately
kept separate from `TryParse/` (the console app) so another front end (e.g. a future web-based admin
panel that triggers a crawl) can reference `Crawler` directly without depending on a console-app
project. `TryParse/Program.cs` is just a thin CLI wrapper: argument parsing + wiring `Crawler.CrawlPharmGroups`
and `Crawler.CrawlRunner` to a `MedicineRepository`.

- `Crawler/CrawlPharmGroups.cs` — all HTML fetching/parsing. Key things that aren't obvious from a quick read:
  - The site serves **windows-1251**, declared via the HTTP `Content-Type` header. `LoadPageAsync`
    fetches raw bytes and decodes explicitly with `Encoding.GetEncoding("windows-1251")` after
    registering `CodePagesEncodingProvider` — plain `HttpClient.GetStringAsync` mojibakes this content.
  - Pharm groups nest up to 4 levels deep (`ul-menu0` → `ul-menu1/2/3`) in the homepage's menu, but
    all of it is present in a single HTML response (no JS/AJAX needed) — the `//` descendant selector
    in `Common/Constants.cs` deliberately walks all nesting levels in one request (~184 groups), not
    just the 15 top-level ones.
  - A group's medicine list paginates at 30/page. `GetTotalPages` reads the page's own
    "Знайдено: N" (found: N) count and computes `ceil(N/30)` rather than parsing the pager widget,
    which can be windowed/truncated at high page counts.
  - The same medicine can appear under multiple groups — medicine URLs are deduped globally
    (`CrawlRunner`) before detail pages are fetched, so nothing is fetched or stored twice.
  - Medicine detail pages repeat the same `<span style="color:green">Label:</span></td><td>Value</td>`
    markup for every metadata field. `FieldByLabel` maps the exact Ukrainian label text to a `Medicine`
    property generically, instead of one XPath constant per field — add a new field there, not as a
    new constant.
  - The "Взаємодія з іншими лікарськими засобами" (interactions) paragraph restates its own heading
    before the real content, or consists of only the heading (meaning "no data"). `CleanInteractionText`
    strips that heading via regex. Any future change to how that text is parsed should go through this
    method so both live crawling and the `--clean-cooperation` retroactive fixup stay consistent.
- `Crawler/CrawlRunner.cs` — orchestration: discovers all groups → all medicine URLs (deduped), then fetches
  medicine details with bounded concurrency (`SemaphoreSlim`), a fixed per-request delay (politeness
  toward the source site), and retry-with-backoff. Resumable by design — `MedicineRepository.ExistsAsync`
  skips URLs already stored unless `--force`, so an interrupted or incremental crawl is cheap to resume.
  A full crawl is multi-hour; it's meant to be triggered manually/periodically, not scheduled.
- `MedicineRepository.UpsertAsync` (in `MedicinesUrlCrawler/MedicinesUrlCrawler/`) does a field-level
  `$set` update, deliberately never touching `_id`. A whole-document replace with a client-generated
  `_id` collides with MongoDB's immutable-`_id` rule as soon as the same medicine is upserted a second
  time — only MongoDB itself ever assigns `_id`.

**Not yet built, but planned:** an admin panel in the web app to trigger a crawl post-Azure-deployment.
The `Crawler`/`TryParse` split above exists specifically to unblock this. Two things that don't exist
yet and need deciding/building before that panel is real: (1) auth on the web app — there currently is
none, and a "run crawler" button can't go out without an admin-only gate; (2) a way to see progress —
the crawler currently only writes `Console.WriteLine`, so some persisted run-status record (started,
groups/medicines done, errors) is needed for a UI to poll. Where the crawl actually executes when
triggered (in-process in the web app vs. the web app remotely starting a separately-deployed Azure
Container Apps Job) is also still an open decision — leaning toward the latter to keep a multi-hour
batch job off the web app's own process, but nothing is wired up yet.

### Web app (`MedicinesComparisonWeb/`)

- Blazor **Server** (not WebAssembly) — a single page, `Pages/Index.razor`: search-as-you-type over
  `MedicineRepository.SearchAsync` (case-insensitive regex substring match on Name/InternationalName/
  ActiveSubstance — unindexed, fine at current scale, add a text index before relying on it at full
  catalog size), add medicines to a comparison list, each renders its metadata and interaction section
  side by side.
- Localization: `IStringLocalizer<SharedResource>` with `Resources/SharedResource.resx` (Ukrainian,
  the default) and `Resources/SharedResource.en.resx` (English). The default culture is **not**
  auto-detected from the browser — `RequestCultureProviders` in `Program.cs` is cookie-only, so a
  fresh visit is always Ukrainian regardless of browser locale; English is only reached by explicitly
  clicking the switcher. `Shared/LanguageSwitcher.razor` uses plain `<a>` full-page navigation (not
  Blazor's `NavLink`) on purpose — a Blazor Server circuit's culture is fixed once established, so
  switching requires hitting `/Culture/Set?culture=...&redirectUri=...` and a real page reload.
- The medicine content itself (names, substances, interaction text) is always Ukrainian, since that's
  the source data's language — only the app's own UI chrome is translated.
