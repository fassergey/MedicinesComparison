using DrlzCrawler;
using MedicinesUrlCrawler;

// Usage: dotnet run -- [--max-medicines N] [--concurrency N] [--delay-ms N] [--connection "..."] [--force]
// No limits = a full crawl of every published instruction page. Safe to re-run: already-stored
// medicines are skipped unless --force is set.
var cli = ParseArgs(args);

using var client = new HttpClient();
var crawler = new DrlzSiteCrawler(client, TimeSpan.FromMilliseconds(cli.DelayMs));
var repository = new MedicineRepository(cli.ConnectionString);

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
}
