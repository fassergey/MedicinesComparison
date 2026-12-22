using DrlzCrawler;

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
}
