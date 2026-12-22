using MedicinesUrlCrawler;

namespace DrlzCrawler;

public class DrlzCrawlOptions
{
    public int MaxConcurrency { get; init; } = 2;
    public int MaxRetries { get; init; } = 3;
    public int? MaxMedicines { get; init; }
    public bool ForceRefresh { get; init; }
}

/// Orchestrates a full, resumable crawl: discovers every published instruction URL from the
/// sitemap, then fetches medicine details with bounded concurrency, skipping ones already stored.
public class DrlzCrawlRunner
{
    private readonly DrlzSiteCrawler crawler;
    private readonly MedicineRepository repository;
    private readonly DrlzCrawlOptions options;
    private readonly SemaphoreSlim throttle;

    public DrlzCrawlRunner(DrlzSiteCrawler crawler, MedicineRepository repository, DrlzCrawlOptions? options = null)
    {
        this.crawler = crawler;
        this.repository = repository;
        this.options = options ?? new DrlzCrawlOptions();
        throttle = new SemaphoreSlim(this.options.MaxConcurrency);
    }

    public async Task RunAsync()
    {
        var urls = (await crawler.ObtainInstructionUrlsAsync()).ToList();
        Console.WriteLine($"Discovered {urls.Count} published instruction pages.");

        var urlsToProcess = options.MaxMedicines is int cap ? urls.Take(cap).ToList() : urls;
        Console.WriteLine($"Processing {urlsToProcess.Count} medicines.");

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

            Medicine? medicine = null;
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
