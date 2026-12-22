using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using HtmlAgilityPack;
using MedicinesData;

namespace DrlzCrawler;

public class DrlzSiteCrawler
{
    private const string SitemapIndexUrl = "https://drlz.com.ua/sitemap.xml";
    private const string InteractionHeadingId = "vzaiemodiia-z-inshymy-likarskymy-zasobamy-ta-inshi-vydy";

    // Maps a stable <h2 id="..."> on the instruction page to the Medicine property it fills.
    // These ids are generated from the (standardized, regulator-mandated) Ukrainian section headings
    // and were confirmed identical across multiple, unrelated medicines.
    private static readonly Dictionary<string, Action<Medicine, string>> SectionByHeadingId = new()
    {
        ["sklad"] = (m, v) => m.ActiveSubstance = v,
        ["farmakoterapevtychna-hrupa"] = (m, v) => m.PharmGroup = v,
        ["pokazannia"] = (m, v) => m.Indications = v,
        ["termin-prydatnosti"] = (m, v) => m.ShelfLife = v,
        ["upakovka"] = (m, v) => m.PackagingForm = v,
        [InteractionHeadingId] = (m, v) => m.Cooperation = v,
    };

    // Dose/route/frequency phrases that can appear anywhere around a drug name in an interaction
    // table's first column (e.g. "Рифампіцин перорально 600 мг 1 раз на добу") — stripped before
    // splitting the cell into individual drug names, never after, since splitting first would shear
    // a Ukrainian decimal-comma dose (e.g. "0,1 мг/кг") in half.
    private static readonly Regex DoseOrRouteToken = new(
        @"\d[\d.,]*\s*(мг|г|мл|мкг|кг|%)(/\w+)?\b" +
        @"|\d+\s*раз(?:и)?\s+на\s+добу" +
        @"|\bперорально\b|\bвнутрішньовенно\b|\bв/в\b|\bсублінгвально\b|\bпідшкірно\b" +
        @"|\bвнутрішньом'язово\b|\bодноразово\b|\bраз(?:и)?\s+на\s+добу\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex CollapseWhitespace = new(@"\s{2,}", RegexOptions.Compiled);
    private static readonly Regex EdgePunctuation = new(@"^[\s,;\-–]+|[\s,;\-–]+$", RegexOptions.Compiled);

    private readonly HttpClient client;
    private readonly TimeSpan requestDelay;

    public DrlzSiteCrawler(HttpClient? httpClient = null, TimeSpan? requestDelay = null)
    {
        client = httpClient ?? new HttpClient();
        this.requestDelay = requestDelay ?? TimeSpan.FromMilliseconds(300);
    }

    /// The site's sitemap.xml index lists a dedicated sitemap of every published instruction page —
    /// a medicine with no published instruction has no interaction data anyway, so this is both the
    /// complete and the relevant discovery set (no pharm-group tree or pagination math needed).
    public async Task<IReadOnlyCollection<string>> ObtainInstructionUrlsAsync()
    {
        var indexLocs = await GetSitemapLocsAsync(SitemapIndexUrl);
        var instructionSitemaps = indexLocs.Where(url => url.Contains("instruktsii"));

        var urls = new HashSet<string>();
        foreach (var sitemapUrl in instructionSitemaps)
        {
            foreach (var loc in await GetSitemapLocsAsync(sitemapUrl))
            {
                urls.Add(loc);
            }
        }

        return urls;
    }

    public async Task<Medicine> ObtainMedicineDetailsAsync(string instructionUrl)
    {
        var medicine = new Medicine { Url = instructionUrl, Source = "drlz" };

        var instructionDocument = await LoadPageAsync(instructionUrl);
        ParseInstructionSections(instructionDocument, medicine);

        // The instruction page's own URL is always "{registrationUrl}/instruktsiia".
        var registrationUrl = instructionUrl[..instructionUrl.LastIndexOf("/instruktsiia", StringComparison.Ordinal)];
        var registrationDocument = await LoadPageAsync(registrationUrl);
        ParseRegistrationJsonLd(registrationDocument, medicine);

        return medicine;
    }

    private async Task<List<string>> GetSitemapLocsAsync(string url)
    {
        var xml = await client.GetStringAsync(url);
        await Task.Delay(requestDelay);

        var document = XDocument.Parse(xml);
        var ns = document.Root!.Name.Namespace;
        return document.Descendants(ns + "loc").Select(e => e.Value).ToList();
    }

    private async Task<HtmlDocument> LoadPageAsync(string url)
    {
        var html = await client.GetStringAsync(url);
        await Task.Delay(requestDelay);

        var document = new HtmlDocument();
        document.LoadHtml(html);
        return document;
    }

    private static void ParseInstructionSections(HtmlDocument document, Medicine medicine)
    {
        foreach (var (headingId, assign) in SectionByHeadingId)
        {
            var heading = document.DocumentNode.SelectSingleNode($"//h2[@id='{headingId}']");
            var text = heading == null ? null : CollectSectionText(heading);
            if (!string.IsNullOrEmpty(text))
            {
                assign(medicine, text);
            }
        }

        var h1 = document.DocumentNode.SelectSingleNode("//h1");
        if (h1 != null)
        {
            medicine.Name = CleanText(h1.InnerText);
        }

        // Not expressible through the one-heading-to-one-string SectionByHeadingId dictionary above
        // (same reason the h1 case above lives outside it) — this heading needs both the plain text
        // (already handled by the loop, into Cooperation) and, separately, any structured table data.
        var interactionHeading = document.DocumentNode.SelectSingleNode($"//h2[@id='{InteractionHeadingId}']");
        if (interactionHeading != null)
        {
            medicine.InteractionFacts = ExtractInteractionFacts(interactionHeading);
        }
    }

    // Collects every sibling element after the heading until the next <h2> (the next section) —
    // shared by CollectSectionText (plain text) and ExtractInteractionFacts (structured tables),
    // so a future fix to this boundary detection only has to be made once.
    private static IEnumerable<HtmlNode> GetSectionSiblings(HtmlNode heading)
    {
        for (var sibling = heading.NextSibling; sibling != null; sibling = sibling.NextSibling)
        {
            if (sibling.NodeType != HtmlNodeType.Element)
            {
                continue;
            }

            if (sibling.Name == "h2")
            {
                yield break;
            }

            yield return sibling;
        }
    }

    // Collects every sibling element's text after the heading until the next <h2> (the next
    // section) — not just <p>, since a section may also contain a <ul> of bullet points etc.
    private static string? CollectSectionText(HtmlNode heading)
    {
        var parts = GetSectionSiblings(heading).Select(sibling => sibling.InnerText).ToList();
        return parts.Count == 0 ? null : CleanText(string.Join(" ", parts));
    }

    // Some leaflets (confirmed: itraconazole-class antifungals) publish the interaction section's
    // content as one or two genuinely structured <table>s instead of prose — rare, not the general
    // case, but when present it's parseable without NLP: 3 columns (other drug name(s), effect,
    // severity classification), with category-header rows (a single wide <td>) grouping drugs by
    // class. Most medicines have no table at all, so this returns an empty list far more often
    // than not — that's expected, not a bug; see root CLAUDE.md for why an empty result here must
    // never be read as "no known interaction."
    private static List<InteractionFact> ExtractInteractionFacts(HtmlNode heading)
    {
        var facts = new List<InteractionFact>();
        foreach (var sibling in GetSectionSiblings(heading))
        {
            foreach (var table in GetTables(sibling))
            {
                facts.AddRange(ParseInteractionTable(table));
            }
        }

        return facts;
    }

    private static IEnumerable<HtmlNode> GetTables(HtmlNode node)
    {
        if (node.Name == "table")
        {
            yield return node;
        }

        var descendants = node.SelectNodes(".//table");
        if (descendants == null)
        {
            yield break;
        }

        foreach (var table in descendants)
        {
            yield return table;
        }
    }

    // Each table's header-row-skip and current-drug-class state resets per table (a medicine can
    // have two tables — one per interaction direction — each with its own header row; treating the
    // whole section as one flat row stream would misparse the second table's header as a bogus
    // data row).
    private static List<InteractionFact> ParseInteractionTable(HtmlNode table)
    {
        var facts = new List<InteractionFact>();
        var rows = table.SelectNodes(".//tr");
        if (rows == null)
        {
            return facts;
        }

        string? currentDrugClass = null;
        var headerSkipped = false;

        foreach (var row in rows)
        {
            var cells = row.SelectNodes("./td");
            if (cells == null || cells.Count == 0)
            {
                continue;
            }

            // A category-header row renders as a single <td colspan="..."> — physically one <td>
            // node regardless of the colspan value, so counting cells is enough to detect it.
            if (cells.Count == 1)
            {
                currentDrugClass = CleanText(cells[0].InnerText);
                continue;
            }

            if (cells.Count != 3)
            {
                continue; // Unrecognized row shape — skip rather than guess at column meaning.
            }

            if (!headerSkipped)
            {
                headerSkipped = true;
                continue; // This table's own 3-column header row.
            }

            var rawDrugCell = CleanText(cells[0].InnerText) ?? string.Empty;
            var effect = CleanText(cells[1].InnerText) ?? string.Empty;
            var severityRaw = CleanText(cells[2].InnerText) ?? string.Empty;
            var severity = ClassifySeverity(severityRaw);

            foreach (var drugName in SplitDrugNames(rawDrugCell))
            {
                facts.Add(new InteractionFact
                {
                    OtherDrugRaw = rawDrugCell,
                    OtherDrugName = drugName,
                    DrugClass = currentDrugClass,
                    EffectDescription = effect,
                    SeverityRaw = severityRaw,
                    Severity = severity,
                    ExtractionMethod = "Table",
                    EvidenceQuote = string.Empty,
                });
            }
        }

        return facts;
    }

    // A single cell can list several drugs, e.g. "Кобіцистат, дарунавір (підсилений), ритонавір".
    // Dose/route text is stripped first (over the whole cell, not per-piece, since the strip regex
    // already only matches dose-shaped substrings), then the remainder is split on commas that sit
    // outside parentheses — a plain comma-split would also cut a parenthetical's own comma or a
    // Ukrainian decimal-comma dose in half.
    public static IEnumerable<string> SplitDrugNames(string cellText)
    {
        var withoutDose = CollapseWhitespace.Replace(DoseOrRouteToken.Replace(cellText, " "), " ").Trim();

        foreach (var piece in SplitOutsideParens(withoutDose, ','))
        {
            var cleaned = EdgePunctuation.Replace(piece, string.Empty).Trim();
            if (cleaned.Length >= 2)
            {
                yield return cleaned.ToLowerInvariant();
            }
        }
    }

    private static IEnumerable<string> SplitOutsideParens(string text, char separator)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '(':
                    depth++;
                    break;
                case ')':
                    depth = Math.Max(0, depth - 1);
                    break;
                default:
                    if (text[i] == separator && depth == 0)
                    {
                        yield return text[start..i];
                        start = i + 1;
                    }

                    break;
            }
        }

        yield return text[start..];
    }

    // The classification set is confirmed from a small real sample, not guaranteed exhaustive —
    // stem-matched (not exact) the same way CleanInteractionText/OtherSectionHeadings work in the
    // mozdocs scraper, and anything unrecognized is logged rather than silently miscategorized.
    public static string ClassifySeverity(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "Unknown";
        }

        if (Regex.IsMatch(raw, @"Протипоказ\w*", RegexOptions.IgnoreCase))
        {
            return "Contraindicated";
        }

        if (Regex.IsMatch(raw, @"Не\s+рекомендован\w*", RegexOptions.IgnoreCase))
        {
            return "NotRecommended";
        }

        if (Regex.IsMatch(raw, @"обережніст\w*", RegexOptions.IgnoreCase))
        {
            return "UseWithCaution";
        }

        Console.WriteLine($"Warning: unrecognized interaction severity classification text: \"{raw}\"");
        return "Unknown";
    }

    // Backfill path: re-fetches only the instruction page (not the registration page) and extracts
    // just the structured facts, for medicines already stored before this field existed — the table
    // markup was never persisted (CollectSectionText flattens it into Cooperation's plain text), so
    // it has to be re-read from the live site rather than reconstructed from anything already stored.
    public async Task<List<InteractionFact>> ExtractInteractionFactsAsync(string instructionUrl)
    {
        var document = await LoadPageAsync(instructionUrl);
        var heading = document.DocumentNode.SelectSingleNode($"//h2[@id='{InteractionHeadingId}']");
        return heading == null ? new List<InteractionFact>() : ExtractInteractionFacts(heading);
    }

    // The registration page carries a schema.org/Drug JSON-LD block with clean, structured
    // metadata — more reliable than scraping the page's own label/value HTML tables.
    private static void ParseRegistrationJsonLd(HtmlDocument document, Medicine medicine)
    {
        var scriptNode = document.DocumentNode.SelectSingleNode("//script[@type='application/ld+json']");
        if (scriptNode == null)
        {
            return;
        }

        using var json = JsonDocument.Parse(scriptNode.InnerText);
        if (!json.RootElement.TryGetProperty("@graph", out var graph))
        {
            return;
        }

        foreach (var node in graph.EnumerateArray())
        {
            if (!node.TryGetProperty("about", out var drug))
            {
                continue;
            }

            medicine.Name = GetString(drug, "name") ?? medicine.Name;
            medicine.InternationalName = GetString(drug, "nonProprietaryName");
            medicine.DosageForm = GetString(drug, "dosageForm") ?? medicine.DosageForm;

            if (drug.TryGetProperty("manufacturer", out var manufacturers) && manufacturers.ValueKind == JsonValueKind.Array)
            {
                var names = manufacturers.EnumerateArray().Select(m => GetString(m, "name")).Where(n => n != null);
                medicine.Manufacturer = string.Join("; ", names);
            }

            if (drug.TryGetProperty("code", out var codes) && codes.ValueKind == JsonValueKind.Array)
            {
                var values = codes.EnumerateArray().Select(c => GetString(c, "codeValue")).Where(v => v != null);
                medicine.AtcCode = string.Join(", ", values);
            }

            return;
        }
    }

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string? CleanText(string text) =>
        HtmlEntity.DeEntitize(text)?.Trim();
}
