using MedicinesData;

namespace DrlzCrawler;

public class DrlzInteractionBackfillOptions
{
    public int MaxConcurrency { get; init; } = 2;
    public int MaxRetries { get; init; } = 3;
    public int? MaxMedicines { get; init; }
}

/// Backfills InteractionFacts for drlz medicines already stored before that field existed. Unlike
/// CleanInteractionText's DB-only cleanup (MozDocsCrawler), the table markup this needs was never
/// persisted — CollectSectionText flattens it into Cooperation's plain text — so each medicine's
/// instruction page has to be re-fetched live. Deliberately facts-only: doesn't touch Cooperation
/// or any other field while it's re-fetching anyway (see RunCrawler/Program.cs for why).
public class DrlzInteractionBackfillRunner
{
    private readonly DrlzSiteCrawler crawler;
    private readonly MedicineRepository repository;
    private readonly DrlzInteractionBackfillOptions options;
    private readonly SemaphoreSlim throttle;

    public DrlzInteractionBackfillRunner(
        DrlzSiteCrawler crawler, MedicineRepository repository, DrlzInteractionBackfillOptions? options = null)
    {
        this.crawler = crawler;
        this.repository = repository;
        this.options = options ?? new DrlzInteractionBackfillOptions();
        throttle = new SemaphoreSlim(this.options.MaxConcurrency);
    }

    public async Task RunAsync()
    {
        var medicines = await repository.GetUrlsBySourceAsync("drlz");
        Console.WriteLine($"Found {medicines.Count} already-stored drlz medicines.");

        var toProcess = options.MaxMedicines is int cap ? medicines.Take(cap).ToList() : medicines;
        Console.WriteLine($"Backfilling interaction facts for {toProcess.Count} medicines.");

        var counters = new Counters();
        await Task.WhenAll(toProcess.Select(medicine => ProcessMedicineAsync(medicine, counters)));

        Console.WriteLine(
            $"Done. Updated: {counters.Updated}, with at least one fact: {counters.WithFacts}, failed: {counters.Failed}.");
    }

    private async Task ProcessMedicineAsync(Medicine medicine, Counters counters)
    {
        await throttle.WaitAsync();
        try
        {
            List<InteractionFact>? facts = null;
            for (var attempt = 1; attempt <= options.MaxRetries; attempt++)
            {
                try
                {
                    facts = await crawler.ExtractInteractionFactsAsync(medicine.Url);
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

            if (facts == null)
            {
                Interlocked.Increment(ref counters.Failed);
                Console.WriteLine($"  FAILED: {medicine.Url}");
                return;
            }

            await repository.UpdateInteractionFactsAsync(medicine.Id, facts);
            if (facts.Count > 0)
            {
                Interlocked.Increment(ref counters.WithFacts);
            }

            var done = Interlocked.Increment(ref counters.Updated);
            if (done % 10 == 0)
            {
                Console.WriteLine($"  ...processed {done} medicines so far");
            }
        }
        finally
        {
            throttle.Release();
        }
    }

    private class Counters
    {
        public int Updated;
        public int WithFacts;
        public int Failed;
    }
}
