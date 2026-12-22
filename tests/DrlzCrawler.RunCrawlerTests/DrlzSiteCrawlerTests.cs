using DrlzCrawler;
using MedicinesData;

namespace DrlzCrawler.RunCrawlerTests;

public class DrlzSiteCrawlerTests
{
    [Test]
    public async Task ObtainInstructionUrlsAsync_DiscoversAllPublishedInstructions()
    {
        var crawler = new DrlzSiteCrawler();
        var urls = await crawler.ObtainInstructionUrlsAsync();

        // Sanity check on scale, not an exact count (the site adds/removes instructions over time).
        Assert.That(urls.Count, Is.GreaterThan(5000));
        Assert.That(urls, Has.Some.Contains("/instruktsiia"));
    }

    [Test]
    public async Task ObtainMedicineDetailsAsync_ParsesRegistrationMetadataAndInteractionSection()
    {
        var crawler = new DrlzSiteCrawler();
        var medicine = await crawler.ObtainMedicineDetailsAsync(
            "https://drlz.com.ua/lz/dyroton-ua-7679-01-03/instruktsiia");

        Assert.That(medicine.Source, Is.EqualTo("drlz"));
        Assert.That(medicine.Name, Does.Contain("Диротон"));
        Assert.That(medicine.InternationalName, Is.EqualTo("Lisinopril"));
        Assert.That(medicine.Manufacturer, Does.Contain("Гедеон Ріхтер"));
        Assert.That(medicine.AtcCode, Does.Contain("C09AA03"));
        Assert.That(medicine.ActiveSubstance, Is.Not.Null.And.Not.Empty);
        Assert.That(medicine.Cooperation, Is.Not.Null.And.Not.Empty);
    }

    [Test]
    public async Task ObtainMedicineDetailsAsync_HandlesShortInteractionSection()
    {
        var crawler = new DrlzSiteCrawler();
        var medicine = await crawler.ObtainMedicineDetailsAsync(
            "https://drlz.com.ua/lz/zipelor-forte-ua-16107-01-02/instruktsiia");

        Assert.That(medicine.Cooperation, Does.Contain("Дослідження з вивчення взаємодії не проводили"));
    }

    [Test]
    public async Task ExtractInteractionFactsAsync_ParsesItrunharsTwoInteractionTables()
    {
        var crawler = new DrlzSiteCrawler();
        var facts = await crawler.ExtractInteractionFactsAsync(
            "https://www.drlz.com.ua/lz/itrunhar-ua-2248-01-01/instruktsiia");

        // Table 1 (drugs affecting itraconazole's own levels): rifampicin is "not recommended".
        Assert.That(facts, Has.Some.Matches<InteractionFact>(
            f => f.OtherDrugName.Contains("рифампіцин") && f.Severity == "NotRecommended"));

        // Table 2 (drugs itraconazole affects): indinavir is "use with caution".
        Assert.That(facts, Has.Some.Matches<InteractionFact>(
            f => f.OtherDrugName.Contains("індинавір") && f.Severity == "UseWithCaution"));

        // A row listing several drugs in one cell must become several individual facts.
        Assert.That(facts, Has.Some.Matches<InteractionFact>(f => f.OtherDrugName.Contains("дарунавір")));
        Assert.That(facts, Has.Some.Matches<InteractionFact>(f => f.OtherDrugName.Contains("ритонавір")));
    }

    [TestCase("Рифампіцин перорально 600 мг 1 раз на добу", new[] { "рифампіцин" })]
    [TestCase("Кларитроміцин перорально 500 мг 2 рази на добу", new[] { "кларитроміцин" })]
    [TestCase("Карбамазепін, фенобарбітал", new[] { "карбамазепін", "фенобарбітал" })]
    [TestCase("Оксикодон в/в 0,1 мг/кг", new[] { "оксикодон" })]
    [TestCase("Оксикодон перорально 10 мг,", new[] { "оксикодон" })]
    [TestCase(
        "Кобіцистат, дарунавір (підсилений), елвітегравір (підсилений ритонавіром), ритонавір",
        new[] { "кобіцистат", "дарунавір (підсилений)", "елвітегравір (підсилений ритонавіром)", "ритонавір" })]
    public void SplitDrugNames_StripsDoseAndRouteThenSplitsOutsideParens(string cell, string[] expected)
    {
        Assert.That(DrlzSiteCrawler.SplitDrugNames(cell), Is.EqualTo(expected));
    }

    [TestCase("Протипоказано", "Contraindicated")]
    [TestCase("Не рекомендовано", "NotRecommended")]
    [TestCase("Застосовувати з обережністю", "UseWithCaution")]
    [TestCase("Якийсь незнайомий текст", "Unknown")]
    public void ClassifySeverity_StemMatchesTheThreeKnownClassifications(string raw, string expected)
    {
        Assert.That(DrlzSiteCrawler.ClassifySeverity(raw), Is.EqualTo(expected));
    }
}
