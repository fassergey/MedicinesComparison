using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Common;
using HtmlAgilityPack;
using MedicinesUrlCrawler;

namespace Crawler
{
    public class CrawlPharmGroups
    {
        // The interaction paragraph on the source page restates its own heading before the actual
        // content (e.g. "Взаємодія з іншими лікарськими засобами та інші види взаємодій. <real text>").
        // The UI already shows that heading as a label, so strip it here to avoid showing it twice.
        //
        // Matched by word STEM (e.g. "лікарськ\w*" rather than the literal "лікарськими") rather than
        // exact spelling: the source pages are independently authored by many manufacturers and
        // sometimes misspell the heading's grammatical endings (e.g. "лікарським" instead of
        // "лікарськими") — stemming absorbs that whole class of typo without enumerating every variant.
        // "іншими" and the space before it are both optional since some pages drop the word entirely
        // ("Взаємодія з лікарськими засобами") or run it into "з" with no space ("Взаємодія зіншими...").
        // This deliberately does NOT try to match every sentence that merely starts with "Взаємодія" —
        // short standalone findings like "Взаємодія поки що невідома." (interaction not yet known) are
        // themselves the useful content, not a restated heading, and are left alone.
        private static readonly Regex InteractionHeadingPrefix = new(
            @"^Взаємод\w*\s+з(?:\|із\|)?\s*(?:інш\w*\s+)?лікарськ\w*\s+засоб\w*(?:\s+та\s+інш\w*\s+вид\w*\s+взаємод\w*)?[.:]?\s*",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string CleanInteractionText(string raw) =>
            string.IsNullOrEmpty(raw) ? raw : InteractionHeadingPrefix.Replace(raw, string.Empty, 1).Trim();

        // Canonical headings of OTHER narrative sections on a medicine page, used to recognize where
        // the interaction section ends. Sections aren't consistently ordered across medicines and
        // <br> separators appear inconsistently (sometimes inside a section, sometimes missing
        // between two different sections entirely), so neither position nor <br> alone is reliable —
        // recognizing the next section's own heading text is the most robust signal available.
        // Stemmed the same way as the interaction heading, for the same typo-tolerance reasons.
        private static readonly Regex[] OtherSectionHeadings =
        {
            new(@"^Умови\w*\s+(та\s+термін\s+)?збер\w*", RegexOptions.IgnoreCase),
            new(@"^Термін\s+придатност\w*", RegexOptions.IgnoreCase),
            new(@"^Фармакологічн\w*\s+властив\w*", RegexOptions.IgnoreCase),
            new(@"^Фармакодинамік\w*", RegexOptions.IgnoreCase),
            new(@"^Фармакокінетик\w*", RegexOptions.IgnoreCase),
            new(@"^Фармацевтичн\w*\s+характеристик\w*", RegexOptions.IgnoreCase),
            new(@"^Здатність\s+впливати\s+на\s+швидкість", RegexOptions.IgnoreCase),
            new(@"^Побічн\w*\s+ді\w*", RegexOptions.IgnoreCase),
            new(@"^Протипоказ\w*", RegexOptions.IgnoreCase),
            new(@"^Передозуванн\w*", RegexOptions.IgnoreCase),
            new(@"^Особливост\w*\s+застосуванн\w*", RegexOptions.IgnoreCase),
            new(@"^Спосіб\s+застосуванн\w*", RegexOptions.IgnoreCase),
            new(@"^Показанн\w*", RegexOptions.IgnoreCase),
            new(@"^Упаковк\w*", RegexOptions.IgnoreCase),
            new(@"^Категорі\w*\s+відпуск\w*", RegexOptions.IgnoreCase),
        };

        private static bool IsOtherSectionHeading(string text) =>
            OtherSectionHeadings.Any(pattern => pattern.IsMatch(text));

        // Maps the Ukrainian label text shown on a medicine's page to the Medicine property it fills.
        private static readonly Dictionary<string, Action<Medicine, string>> FieldByLabel = new()
        {
            ["Назва"] = (m, v) => m.Name = v,
            ["Міжнародна непатентована назва"] = (m, v) => m.InternationalName = v,
            ["Виробник"] = (m, v) => m.Manufacturer = v,
            ["Лікарська форма"] = (m, v) => m.DosageForm = v,
            ["Форма випуску"] = (m, v) => m.PackagingForm = v,
            ["Діючі речовини"] = (m, v) => m.ActiveSubstance = v,
            ["Фармакотерапевтична група"] = (m, v) => m.PharmGroup = v,
            ["Показання"] = (m, v) => m.Indications = v,
            ["Термін придатності"] = (m, v) => m.ShelfLife = v,
            ["Номер реєстраційного посвідчення"] = (m, v) => m.RegistrationNumber = v,
            ["Термін дії посвідчення"] = (m, v) => m.RegistrationValidity = v,
            ["АТ код"] = (m, v) => m.AtcCode = v,
            ["Наказ МОЗ"] = (m, v) => m.MozOrder = v,
        };

        private readonly HttpClient client;
        private readonly TimeSpan requestDelay;

        static CrawlPharmGroups()
        {
            Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        }

        public CrawlPharmGroups(HttpClient httpClient = null, TimeSpan? requestDelay = null)
        {
            client = httpClient ?? new HttpClient();
            this.requestDelay = requestDelay ?? TimeSpan.FromMilliseconds(300);
        }

        public IEnumerable<PharmGroup> ObtainPharmGroups()
        {
            var document = LoadPageAsync(Constants.SiteUrl).GetAwaiter().GetResult();

            var pharmGroupLinks = document.DocumentNode.SelectNodes(Constants.PharmGroupXPathSelector);
            if (pharmGroupLinks == null)
            {
                return Enumerable.Empty<PharmGroup>();
            }

            // The same group can be linked from more than one place in the nested menu; keep it once per URL.
            return pharmGroupLinks
                .Select(a => new PharmGroup
                {
                    Id = new MongoDB.Bson.ObjectId(),
                    Name = CleanText(a.InnerText),
                    Url = ResolveUrl(a.Attributes[Constants.HrefAttribute].Value)
                })
                .GroupBy(g => g.Url)
                .Select(g => g.First())
                .ToList();
        }

        /// Walks every results page of a pharm group (the site paginates at 30 medicines per page)
        /// and returns the full, deduplicated set of medicine detail-page URLs for that group.
        public async Task<IReadOnlyCollection<string>> ObtainMedicineLinksAsync(PharmGroup pharmGroup)
        {
            var links = new HashSet<string>();

            var firstPage = await LoadPageAsync(pharmGroup.Url);
            AddMedicineLinks(firstPage, links);

            var totalPages = GetTotalPages(firstPage);
            for (var page = 2; page <= totalPages; page++)
            {
                var pageDocument = await LoadPageAsync($"{pharmGroup.Url}&page={page}");
                AddMedicineLinks(pageDocument, links);
            }

            return links;
        }

        public async Task<Medicine> ObtainMedicineDetailsAsync(string url)
        {
            var document = await LoadPageAsync(url);

            var medicine = new Medicine
            {
                Url = url,
                Source = "mozdocs",
                Cooperation = CleanInteractionText(SelectInteractionText(document))
            };

            foreach (var (label, value) in ExtractLabeledFields(document))
            {
                if (FieldByLabel.TryGetValue(label, out var assign))
                {
                    assign(medicine, value);
                }
            }

            return medicine;
        }

        private async Task<HtmlDocument> LoadPageAsync(string url)
        {
            var bytes = await client.GetByteArrayAsync(url);
            var html = Encoding.GetEncoding(Constants.SiteEncoding).GetString(bytes);

            var document = new HtmlDocument();
            document.LoadHtml(html);

            await Task.Delay(requestDelay);
            return document;
        }

        private static void AddMedicineLinks(HtmlDocument document, HashSet<string> links)
        {
            var medicineLinks = document.DocumentNode.SelectNodes(Constants.MedicineLinkXPathSelector);
            if (medicineLinks == null)
            {
                return;
            }

            foreach (var a in medicineLinks)
            {
                links.Add(ResolveUrl(a.Attributes[Constants.HrefAttribute].Value));
            }
        }

        private static int GetTotalPages(HtmlDocument document)
        {
            var countNode = document.DocumentNode.SelectSingleNode(Constants.ResultsCountXPathSelector);
            if (countNode == null)
            {
                return 1;
            }

            var digits = new string(countNode.InnerText.Where(char.IsDigit).ToArray());
            if (!int.TryParse(digits, out var total) || total <= 0)
            {
                return 1;
            }

            return (int)Math.Ceiling(total / (double)Constants.MedicineListPageSize);
        }

        private static IEnumerable<(string Label, string Value)> ExtractLabeledFields(HtmlDocument document)
        {
            var labelSpans = document.DocumentNode.SelectNodes(Constants.LabelSpanXPathSelector);
            if (labelSpans == null)
            {
                yield break;
            }

            foreach (var span in labelSpans)
            {
                var label = CleanText(span.InnerText)?.TrimEnd(':', ' ', ' ');
                var valueCell = span.ParentNode?.SelectSingleNode("following-sibling::td[1]");
                if (string.IsNullOrEmpty(label) || valueCell == null)
                {
                    continue;
                }

                yield return (label, CleanText(valueCell.InnerText));
            }
        }

        // The interaction section is sometimes split across several sibling <p> tags on the source
        // page — the heading paragraph, then one or more plain continuation/sub-heading paragraphs —
        // rather than being self-contained in one <p>; a single SelectSingleNode on the heading
        // paragraph alone silently truncates the text. Walk forward collecting sibling <p>s until any
        // ONE of three independent signals says "this is the next section, not a continuation":
        //   1. A <br> — the page's own separator, but observed both between AND (inconsistently)
        //      within a section, so it's a hint, not proof, on its own.
        //   2. The paragraph's very FIRST child node (not the first element — leading plain text
        //      before a bolded word doesn't count) is a <b>/<i>/<strong>/<em>: a genuine heading is
        //      bold from its first character, whereas body text randomly italicizing a word or
        //      phrase part-way through (e.g. "... <i>in vitro</i> ...") is not.
        //   3. The paragraph's text matches a known OTHER section's heading (see
        //      OtherSectionHeadings) — sections aren't consistently ordered across medicines, so this
        //      doesn't assume any particular "next" section, just recognizes whichever one shows up.
        private static readonly HashSet<string> HeadingElementNames = new() { "b", "i", "strong", "em" };

        private static string SelectInteractionText(HtmlDocument document)
        {
            var anchor = document.DocumentNode.SelectSingleNode(Constants.CooperationXPathSelector);
            if (anchor == null)
            {
                return null;
            }

            var parts = new List<string> { anchor.InnerText };
            for (var sibling = anchor.NextSibling; sibling != null; sibling = sibling.NextSibling)
            {
                if (sibling.NodeType == HtmlNodeType.Text || sibling.NodeType == HtmlNodeType.Comment)
                {
                    continue; // whitespace/formatting between tags
                }

                if (sibling.Name == "br")
                {
                    break;
                }

                if (sibling.Name != "p")
                {
                    break; // left the flowing-paragraph area entirely (e.g. a table) — stop rather than guess
                }

                if (StartsWithHeadingMarkup(sibling))
                {
                    break;
                }

                var text = CleanText(sibling.InnerText);
                if (string.IsNullOrEmpty(text))
                {
                    continue; // stray empty paragraph (e.g. "&nbsp;") — not a boundary
                }

                if (IsOtherSectionHeading(text))
                {
                    break;
                }

                parts.Add(sibling.InnerText);
            }

            return CleanText(string.Join(" ", parts));
        }

        private static bool StartsWithHeadingMarkup(HtmlNode paragraph) =>
            paragraph.ChildNodes.Count > 0
            && paragraph.ChildNodes[0].NodeType == HtmlNodeType.Element
            && HeadingElementNames.Contains(paragraph.ChildNodes[0].Name);

        private static string SelectText(HtmlDocument document, string xpath)
        {
            var node = document.DocumentNode.SelectSingleNode(xpath);
            return node == null ? null : CleanText(node.InnerText);
        }

        private static string CleanText(string text) =>
            HtmlEntity.DeEntitize(text)?.Trim();

        private static string ResolveUrl(string href) =>
            new Uri(new Uri(Constants.SiteUrl + "/"), href).ToString();
    }
}
