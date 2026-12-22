using System.Text.Json;
using MedicinesData;

namespace InteractionFactExtraction;

// Shared by every provider implementation — parses the model's raw JSON-array text (already
// extracted from whatever envelope that provider's response shape wraps it in) into
// InteractionFacts. Pure and deterministic given its inputs, so it's unit-testable without a
// network call or a live API key, unlike the actual HTTP round-trip.
public static class InteractionFactResponseParser
{
    private static readonly HashSet<string> KnownSeverities = new(StringComparer.Ordinal)
    {
        "Contraindicated", "NotRecommended", "UseWithCaution", "Unknown"
    };

    // Drops anything that can't be trusted: a malformed entry, or one whose EvidenceQuote doesn't
    // actually appear in the source text. That check catches a fabricated quote, but not a
    // correctly-quoted sentence paired with a mischaracterized severity or an invented effect
    // description — see InteractionFact's own doc comment on ExtractionMethod for why that residual
    // risk is exactly why LLM facts must be rendered differently from table facts in the UI.
    public static List<InteractionFact> Parse(string rawJsonContent, string sourceText)
    {
        var facts = new List<InteractionFact>();

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(ExtractJsonArray(rawJsonContent));
        }
        catch (JsonException)
        {
            return facts;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return facts;
            }

            foreach (var entry in document.RootElement.EnumerateArray())
            {
                var fact = TryParseEntry(entry, sourceText);
                if (fact != null)
                {
                    facts.Add(fact);
                }
            }
        }

        return facts;
    }

    private static InteractionFact? TryParseEntry(JsonElement entry, string sourceText)
    {
        if (entry.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var otherDrug = GetString(entry, "otherDrug");
        var evidenceQuote = GetString(entry, "evidenceQuote");
        var severityRaw = GetString(entry, "severity");
        var effectDescription = GetString(entry, "effectDescription");

        if (string.IsNullOrWhiteSpace(otherDrug) || string.IsNullOrWhiteSpace(evidenceQuote))
        {
            return null;
        }

        if (!QuoteAppearsInSource(evidenceQuote, sourceText))
        {
            return null;
        }

        return new InteractionFact
        {
            OtherDrugRaw = otherDrug,
            OtherDrugName = otherDrug.Trim().ToLowerInvariant(),
            DrugClass = null,
            EffectDescription = effectDescription ?? string.Empty,
            SeverityRaw = severityRaw ?? string.Empty,
            Severity = NormalizeSeverity(severityRaw),
            ExtractionMethod = "Llm",
            EvidenceQuote = evidenceQuote,
        };
    }

    private static string NormalizeSeverity(string? severityRaw) =>
        severityRaw != null && KnownSeverities.Contains(severityRaw) ? severityRaw : "Unknown";

    private static bool QuoteAppearsInSource(string quote, string sourceText)
    {
        var normalizedQuote = NormalizeWhitespace(quote);
        var normalizedSource = NormalizeWhitespace(sourceText);
        return normalizedQuote.Length > 0 &&
            normalizedSource.Contains(normalizedQuote, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeWhitespace(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    // Models sometimes wrap the array in a markdown fence or add stray text around it despite
    // instructions not to — find the outermost [...] span defensively rather than trust raw output.
    private static string ExtractJsonArray(string rawContent)
    {
        var start = rawContent.IndexOf('[');
        var end = rawContent.LastIndexOf(']');
        return start >= 0 && end > start ? rawContent[start..(end + 1)] : rawContent;
    }
}
