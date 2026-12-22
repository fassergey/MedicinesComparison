using InteractionFactExtraction;
using MedicinesData;

namespace DrlzCrawler;

public record DrlzLlmInteractionBackfillOptions
{
    // Deliberately 1, not 2 like the other runners: an LLM deployment's rate limit is typically a
    // per-minute token bucket (e.g. Azure OpenAI's default quota tiers), not a per-request cap —
    // running concurrent requests just burns through that budget in a burst and converts into
    // retries, it doesn't add real throughput. DelayMs is what actually paces this safely.
    public int MaxConcurrency { get; init; } = 1;
    public int MaxRetries { get; init; } = 3;
    // Bounds the number of distinct Cooperation texts processed (≈ LLM calls), not the number of
    // medicines updated — see RunAsync's grouping. A smoke test like --max-medicines 2 means "spend
    // at most 2 calls," which can still update more than 2 medicines if duplicates land in that set.
    public int? MaxMedicines { get; init; }
    public bool Force { get; init; }
    // Self-throttle between requests so this stays under the configured deployment's rate limit in
    // the common case, rather than relying on retry-with-backoff to recover from 429s after the
    // fact — the default (6.5s ≈ a little over 60s/10) is sized for a 10-requests-per-minute
    // deployment; lower it if the actual configured deployment has more headroom.
    public int DelayMs { get; init; } = 6500;
}

/// Extracts interaction facts from each drlz medicine's own prose Cooperation text (already stored
/// — no live fetch needed, unlike DrlzInteractionBackfillRunner's table pass) via an
/// IInteractionFactExtractor. Skips medicines whose LlmInteractionFactsCheckedAt is already set
/// (the "has this medicine's prose been through an LLM pass at all" marker — deliberately not
/// "does it have an Llm-tagged fact," since most prose legitimately has nothing to extract and that
/// must stay distinguishable from "never attempted") unless Force is set.
///
/// Groups candidates by exact Cooperation text before calling the extractor: many drlz medicines
/// are generic equivalents that share byte-identical regulatory boilerplate (confirmed: ~31% of a
/// real candidate set were exact duplicates of another medicine's text), and reusing one extraction
/// result across every medicine with that same text is free — same input, same output, no loss of
/// confidence — unlike any length- or phrase-based "skip this, it's probably nothing" heuristic,
/// which real data showed is unsafe (some short texts do name a real interaction).
public class DrlzLlmInteractionBackfillRunner
{
    private readonly IInteractionFactExtractor extractor;
    private readonly MedicineRepository repository;
    private readonly DrlzLlmInteractionBackfillOptions options;
    private readonly SemaphoreSlim throttle;

    public DrlzLlmInteractionBackfillRunner(
        IInteractionFactExtractor extractor, MedicineRepository repository, DrlzLlmInteractionBackfillOptions? options = null)
    {
        this.extractor = extractor;
        this.repository = repository;
        this.options = options ?? new DrlzLlmInteractionBackfillOptions();
        throttle = new SemaphoreSlim(this.options.MaxConcurrency);
    }

    public async Task RunAsync()
    {
        var medicines = await repository.GetCooperationBySourceAsync("drlz");
        Console.WriteLine($"Found {medicines.Count} already-stored drlz medicines.");

        var candidates = medicines
            .Where(m => !string.IsNullOrWhiteSpace(m.Cooperation))
            .Where(m => options.Force || m.LlmInteractionFactsCheckedAt == null)
            .ToList();
        var skipped = medicines.Count - candidates.Count;

        var groups = candidates.GroupBy(m => m.Cooperation).ToList();
        var groupsToProcess = options.MaxMedicines is int cap ? groups.Take(cap).ToList() : groups;
        var medicinesInScope = groupsToProcess.Sum(g => g.Count());

        Console.WriteLine(
            $"{skipped} already checked or have no Cooperation text. {candidates.Count} candidates share " +
            $"{groups.Count} distinct texts; processing {groupsToProcess.Count} texts covering {medicinesInScope} medicines.");

        var counters = new Counters();
        await Task.WhenAll(groupsToProcess.Select(group => ProcessGroupAsync(group, counters)));

        Console.WriteLine(
            $"Done. LLM calls made: {counters.CallsMade}, medicines updated: {counters.Processed}, " +
            $"with at least one fact: {counters.WithFacts}, failed: {counters.Failed}.");
    }

    private async Task ProcessGroupAsync(IGrouping<string, Medicine> group, Counters counters)
    {
        var representative = group.First();
        IReadOnlyList<InteractionFact>? extracted = null;

        await throttle.WaitAsync();
        try
        {
            for (var attempt = 1; attempt <= options.MaxRetries; attempt++)
            {
                try
                {
                    extracted = await extractor.ExtractAsync(representative.Name, representative.Cooperation);
                    break;
                }
                catch (Exception) when (attempt < options.MaxRetries)
                {
                    // A rate-limit rejection needs to wait out a meaningful slice of the quota's
                    // renewal window, not a short fixed backoff — scale with DelayMs, not a constant.
                    await Task.Delay(TimeSpan.FromMilliseconds(options.DelayMs * attempt));
                }
                catch (Exception)
                {
                    // last attempt failed; fall through and record as a failure below.
                }
            }

            Interlocked.Increment(ref counters.CallsMade);

            // Paces LLM calls to stay under the configured deployment's rate limit in the common
            // case (see DelayMs's doc comment) — held before releasing the throttle, so the next
            // queued group can't start its call until this one's pacing delay has elapsed. The
            // per-medicine writes below aren't LLM calls, so they don't need this delay.
            await Task.Delay(options.DelayMs);
        }
        finally
        {
            throttle.Release();
        }

        if (extracted == null)
        {
            foreach (var medicine in group)
            {
                Interlocked.Increment(ref counters.Failed);
                Console.WriteLine($"  FAILED: {medicine.Name} ({medicine.Id})");
            }

            return;
        }

        foreach (var medicine in group)
        {
            // Re-read immediately before writing rather than trusting the bulk-fetch snapshot from
            // the start of the run — shrinks the window in which a concurrent main-crawl UpsertAsync
            // on this same medicine (table-parsing path) could be clobbered or clobber this.
            var currentFacts = await repository.GetInteractionFactsAsync(medicine.Id);
            var preserved = currentFacts.Where(f => f.ExtractionMethod != "Llm").ToList();
            var merged = preserved.Concat(extracted).ToList();

            await repository.UpdateLlmInteractionFactsAsync(medicine.Id, merged, DateTime.UtcNow);

            if (extracted.Count > 0)
            {
                Interlocked.Increment(ref counters.WithFacts);
            }

            var done = Interlocked.Increment(ref counters.Processed);
            if (done % 10 == 0)
            {
                Console.WriteLine($"  ...updated {done} medicines so far ({counters.CallsMade} LLM calls made)");
            }
        }
    }

    private class Counters
    {
        public int Processed;
        public int WithFacts;
        public int Failed;
        public int CallsMade;
    }
}
