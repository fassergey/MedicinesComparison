using DrlzCrawler;
using InteractionFactExtraction;
using MedicinesData;

// Usage: dotnet run -- [--max-medicines N] [--concurrency N] [--delay-ms N] [--connection "..."] [--force]
// No limits = a full crawl of every published instruction page. Safe to re-run: already-stored
// medicines are skipped unless --force is set.
// dotnet run -- --backfill-interaction-facts [--max-medicines N] [--concurrency N] [--delay-ms N]
//   [--connection "..."]: re-fetches every already-stored drlz medicine's instruction page (facts
//   were never persisted for medicines crawled before this field existed, and the table markup
//   can't be reconstructed from anything already stored) and fills in InteractionFacts only —
//   leaves Cooperation and every other field untouched. Unlike mozdocs' --clean-cooperation, this
//   needs network access, so it runs after HttpClient/DrlzSiteCrawler are built below, not before.
// dotnet run -- --backfill-llm-interaction-facts [--max-medicines N] [--concurrency N] [--force]
//   [--connection "..."]: extracts interaction facts from each drlz medicine's already-stored prose
//   Cooperation text via an LLM (no live site fetch needed — the text is already in the database).
//   Costs real money per call; requires LLM_PROVIDER/LLM_API_KEY/LLM_MODEL (and LLM_ENDPOINT for
//   azure-openai) to be set as environment variables, never as a CLI flag (a flag would leak the
//   key into shell history/process listings). Fails fast with a clear error if unconfigured, rather
//   than running and reporting a deceptively "successful" zero-result pass. Separate from
//   --backfill-interaction-facts on purpose, so it's never triggered by accident.
var cli = ParseArgs(args);

if (cli.BackfillLlmInteractionFacts)
{
    var extractor = InteractionFactExtractorFactory.Create();
    var llmRepository = new MedicineRepository(cli.ConnectionString);
    // Concurrency/delay default to DrlzLlmInteractionBackfillOptions's own values (1 / 6.5s, sized
    // for a typical small per-minute LLM rate limit) unless explicitly overridden — very different
    // from the other two modes' defaults below, which is exactly why these are nullable.
    var llmOptions = new DrlzLlmInteractionBackfillOptions { MaxMedicines = cli.MaxMedicines, Force = cli.Force };
    if (cli.Concurrency is int llmConcurrency)
    {
        llmOptions = llmOptions with { MaxConcurrency = llmConcurrency };
    }
    if (cli.DelayMs is int llmDelayMs)
    {
        llmOptions = llmOptions with { DelayMs = llmDelayMs };
    }

    var llmBackfillRunner = new DrlzLlmInteractionBackfillRunner(extractor, llmRepository, llmOptions);

    await llmBackfillRunner.RunAsync();
    return;
}

using var client = new HttpClient();
var crawler = new DrlzSiteCrawler(client, TimeSpan.FromMilliseconds(cli.DelayMs ?? 300));
var repository = new MedicineRepository(cli.ConnectionString);

if (cli.BackfillInteractionFacts)
{
    var backfillRunner = new DrlzInteractionBackfillRunner(crawler, repository, new DrlzInteractionBackfillOptions
    {
        MaxConcurrency = cli.Concurrency ?? 2,
        MaxMedicines = cli.MaxMedicines
    });

    await backfillRunner.RunAsync();
    return;
}

var runner = new DrlzCrawlRunner(crawler, repository, new DrlzCrawlOptions
{
    MaxConcurrency = cli.Concurrency ?? 2,
    MaxMedicines = cli.MaxMedicines,
    ForceRefresh = cli.Force
});

await runner.RunAsync();

static CliOptions ParseArgs(string[] args)
{
    var options = new CliOptions();
    for (var i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--max-medicines" when i + 1 < args.Length:
                options.MaxMedicines = int.Parse(args[++i]);
                break;
            case "--concurrency" when i + 1 < args.Length:
                options.Concurrency = int.Parse(args[++i]);
                break;
            case "--delay-ms" when i + 1 < args.Length:
                options.DelayMs = int.Parse(args[++i]);
                break;
            case "--connection" when i + 1 < args.Length:
                options.ConnectionString = args[++i];
                break;
            case "--force":
                options.Force = true;
                break;
            case "--backfill-interaction-facts":
                options.BackfillInteractionFacts = true;
                break;
            case "--backfill-llm-interaction-facts":
                options.BackfillLlmInteractionFacts = true;
                break;
        }
    }
    return options;
}

class CliOptions
{
    public int? MaxMedicines { get; set; }
    // Nullable, not defaulted here: --backfill-llm-interaction-facts needs very different defaults
    // (1 concurrency, 6.5s delay) from the other two modes (2 concurrency, 300ms delay) — each mode
    // applies its own default in Program.cs only when the CLI didn't explicitly set a value.
    public int? Concurrency { get; set; }
    public int? DelayMs { get; set; }
    public string? ConnectionString { get; set; }
    public bool Force { get; set; }
    public bool BackfillInteractionFacts { get; set; }
    public bool BackfillLlmInteractionFacts { get; set; }
}
