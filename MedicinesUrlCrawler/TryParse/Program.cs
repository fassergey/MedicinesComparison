using System;
using System.Net.Http;
using System.Threading.Tasks;
using Crawler;
using MedicinesUrlCrawler;

namespace TryParse
{
    class Program
    {
        // Usage: dotnet run -- [--max-groups N] [--max-medicines N] [--concurrency N] [--delay-ms N] [--connection "..."] [--force]
        // No limits = a full crawl of the whole site. Safe to re-run: already-stored medicines are skipped unless --force is set.
        // dotnet run -- --clean-cooperation [--connection "..."] : one-off, network-free pass that re-applies
        // CrawlPharmGroups.CleanInteractionText to every already-stored medicine (for fixing up text after a
        // parsing-logic change, without re-crawling the whole site).
        static async Task Main(string[] args)
        {
            var cli = ParseArgs(args);
            var repository = new MedicineRepository(cli.ConnectionString);

            if (cli.CleanCooperation)
            {
                await CleanStoredCooperationAsync(repository);
                return;
            }

            using var client = new HttpClient();
            var crawler = new CrawlPharmGroups(client, TimeSpan.FromMilliseconds(cli.DelayMs));

            var runner = new CrawlRunner(crawler, repository, new CrawlOptions
            {
                MaxConcurrency = cli.Concurrency,
                MaxGroups = cli.MaxGroups,
                MaxMedicines = cli.MaxMedicines,
                ForceRefresh = cli.Force
            });

            await runner.RunAsync();
        }

        private static async Task CleanStoredCooperationAsync(MedicineRepository repository)
        {
            var medicines = await repository.GetAllCooperationAsync();
            Console.WriteLine($"Checking {medicines.Count} stored medicines for a duplicated interaction heading...");

            var updated = 0;
            foreach (var medicine in medicines)
            {
                var cleaned = CrawlPharmGroups.CleanInteractionText(medicine.Cooperation);
                if (cleaned == medicine.Cooperation)
                {
                    continue;
                }

                await repository.UpdateCooperationAsync(medicine.Id, cleaned);
                updated++;
            }

            Console.WriteLine($"Done. Updated {updated} of {medicines.Count} medicines.");
        }

        private static CliOptions ParseArgs(string[] args)
        {
            var options = new CliOptions();
            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--max-groups" when i + 1 < args.Length:
                        options.MaxGroups = int.Parse(args[++i]);
                        break;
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
                    case "--clean-cooperation":
                        options.CleanCooperation = true;
                        break;
                }
            }
            return options;
        }

        private class CliOptions
        {
            public int? MaxGroups { get; set; }
            public int? MaxMedicines { get; set; }
            public int Concurrency { get; set; } = 2;
            public int DelayMs { get; set; } = 300;
            public string ConnectionString { get; set; }
            public bool Force { get; set; }
            public bool CleanCooperation { get; set; }
        }
    }
}
