using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Xml.Linq;
using HtmlAgilityPack;
using MedicinesUrlCrawler;

namespace DrlzCrawler;

public class DrlzSiteCrawler
{
    private const string SitemapIndexUrl = "https://drlz.com.ua/sitemap.xml";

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
        ["vzaiemodiia-z-inshymy-likarskymy-zasobamy-ta-inshi-vydy"] = (m, v) => m.Cooperation = v,
    };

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
    }

    // Collects every sibling element's text after the heading until the next <h2> (the next
    // section) — not just <p>, since a section may also contain a <ul> of bullet points etc.
    private static string? CollectSectionText(HtmlNode heading)
    {
        var parts = new List<string>();
        for (var sibling = heading.NextSibling; sibling != null; sibling = sibling.NextSibling)
        {
            if (sibling.NodeType != HtmlNodeType.Element)
            {
                continue;
            }

            if (sibling.Name == "h2")
            {
                break;
            }

            parts.Add(sibling.InnerText);
        }

        return parts.Count == 0 ? null : CleanText(string.Join(" ", parts));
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
