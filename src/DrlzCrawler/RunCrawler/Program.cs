using DrlzCrawler;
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
var cli = ParseArgs(args);

using var client = new HttpClient();
var crawler = new DrlzSiteCrawler(client, TimeSpan.FromMilliseconds(cli.DelayMs));
var repository = new MedicineRepository(cli.ConnectionString);

if (cli.BackfillInteractionFacts)
{
    var backfillRunner = new DrlzInteractionBackfillRunner(crawler, repository, new DrlzInteractionBackfillOptions
    {
        MaxConcurrency = cli.Concurrency,
        MaxMedicines = cli.MaxMedicines
    });

    await backfillRunner.RunAsync();
    return;
}

var runner = new DrlzCrawlRunner(crawler, repository, new DrlzCrawlOptions
{
    MaxConcurrency = cli.Concurrency,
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
        }
    }
    return options;
}

class CliOptions
{
    public int? MaxMedicines { get; set; }
    public int Concurrency { get; set; } = 2;
    public int DelayMs { get; set; } = 300;
    public string? ConnectionString { get; set; }
    public bool Force { get; set; }
    public bool BackfillInteractionFacts { get; set; }
}
