using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MedicinesUrlCrawler;

namespace Crawler
{
    public class CrawlOptions
    {
        public int MaxConcurrency { get; init; } = 2;
        public int MaxRetries { get; init; } = 3;
        public int? MaxGroups { get; init; }
        public int? MaxMedicines { get; init; }
        public bool ForceRefresh { get; init; }
    }

    /// Orchestrates a full, resumable crawl: discovers every pharm group and its medicines,
    /// then fetches medicine details with bounded concurrency, skipping ones already stored.
    public class CrawlRunner
    {
        private readonly CrawlPharmGroups crawler;
        private readonly MedicineRepository repository;
        private readonly CrawlOptions options;
        private readonly SemaphoreSlim throttle;

        public CrawlRunner(CrawlPharmGroups crawler, MedicineRepository repository, CrawlOptions options = null)
        {
            this.crawler = crawler;
            this.repository = repository;
            this.options = options ?? new CrawlOptions();
            throttle = new SemaphoreSlim(this.options.MaxConcurrency);
        }

        public async Task RunAsync()
        {
            var groups = crawler.ObtainPharmGroups().ToList();
            if (options.MaxGroups is int maxGroups)
            {
                groups = groups.Take(maxGroups).ToList();
            }
            Console.WriteLine($"Discovered {groups.Count} pharm groups to crawl.");

            var medicineUrls = new HashSet<string>();
            foreach (var (group, index) in groups.Select((g, i) => (g, i)))
            {
                var links = await crawler.ObtainMedicineLinksAsync(group);
                var added = links.Count(medicineUrls.Add);
                Console.WriteLine(
                    $"[{index + 1}/{groups.Count}] {group.Name}: {links.Count} medicines ({added} new, {medicineUrls.Count} unique so far)");

                if (options.MaxMedicines is int earlyCap && medicineUrls.Count >= earlyCap)
                {
                    break;
                }
            }

            var urlsToProcess = options.MaxMedicines is int cap
                ? medicineUrls.Take(cap).ToList()
                : medicineUrls.ToList();
            Console.WriteLine($"Total unique medicines to process: {urlsToProcess.Count}");

            var counters = new Counters();
            await Task.WhenAll(urlsToProcess.Select(url => ProcessMedicineAsync(url, counters)));

            var totalInDb = await repository.CountAsync();
            Console.WriteLine(
                $"Done. Fetched: {counters.Fetched}, skipped (already stored): {counters.Skipped}, failed: {counters.Failed}. "
                + $"Total medicines now in database: {totalInDb}");
        }

        private async Task ProcessMedicineAsync(string url, Counters counters)
        {
            await throttle.WaitAsync();
            try
            {
                if (!options.ForceRefresh && await repository.ExistsAsync(url))
                {
                    Interlocked.Increment(ref counters.Skipped);
                    return;
                }

                Medicine medicine = null;
                for (var attempt = 1; attempt <= options.MaxRetries; attempt++)
                {
                    try
                    {
                        medicine = await crawler.ObtainMedicineDetailsAsync(url);
                        break;
                    }
                    catch (Exception) when (attempt < options.MaxRetries)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt));
                    }
                    catch (Exception)
                    {
                        // last attempt failed; fall through and record as a failure below.
                    }
                }

                if (medicine == null)
                {
                    Interlocked.Increment(ref counters.Failed);
                    Console.WriteLine($"  FAILED: {url}");
                    return;
                }

                await repository.UpsertAsync(medicine);
                var done = Interlocked.Increment(ref counters.Fetched);
                if (done % 10 == 0)
                {
                    Console.WriteLine($"  ...fetched {done} medicines so far");
                }
            }
            finally
            {
                throttle.Release();
            }
        }

        private class Counters
        {
            public int Fetched;
            public int Skipped;
            public int Failed;
        }
    }
}
