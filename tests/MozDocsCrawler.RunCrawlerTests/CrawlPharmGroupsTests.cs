using System.Threading.Tasks;
using NUnit.Framework;
using Crawler;

namespace MozDocsCrawler.RunCrawlerTests
{
    public class CrawlPharmGroupsTests
    {
        [SetUp]
        public void Setup()
        {
        }

        [Test]
        public void Test1()
        {
            var crawler = new CrawlPharmGroups();
            var groups = crawler.ObtainPharmGroups();
            Assert.Pass();
        }

        [TestCase(
            "Взаємодія з іншими лікарськими засобами. Не рекомендується поєднувати з розчинами.",
            "Не рекомендується поєднувати з розчинами.")]
        [TestCase(
            "Взаємодія з іншими лікарськими засобами та інші види взаємодій.",
            "")]
        [TestCase(
            "Взаємодія з|із| іншими лікарськими засобами та інші види взаємодій. Текст.",
            "Текст.")]
        [TestCase(
            "Взаємодія з іншими лікарським засобами та інші види взаємодій. Текст з друкарською помилкою.",
            "Текст з друкарською помилкою.")]
        [TestCase(
            "Взаємодія зіншими лікарськими засобами. Виявляє синергізм.",
            "Виявляє синергізм.")]
        [TestCase(
            "Взаємодія з лікарськими засобами. При одночасному застосуванні рівень зменшується.",
            "При одночасному застосуванні рівень зменшується.")]
        [TestCase(
            "Взаємодія поки що невідома.",
            "Взаємодія поки що невідома.")]
        public void CleanInteractionText_StripsHeadingDespiteTypos(string raw, string expected)
        {
            Assert.That(CrawlPharmGroups.CleanInteractionText(raw), Is.EqualTo(expected));
        }

        [Test]
        public async Task ObtainMedicineDetailsAsync_CapturesInteractionTextSplitAcrossSiblingParagraphs()
        {
            var crawler = new CrawlPharmGroups();
            var medicine = await crawler.ObtainMedicineDetailsAsync("https://mozdocs.kiev.ua/likiview.php?id=13418");

            // The source page splits this medicine's interaction section across two <p> tags; the
            // cytochrome P450 sentence only appears in the second one.
            Assert.That(medicine.Cooperation, Does.Contain("цитохром"));
        }

        [Test]
        public async Task ObtainMedicineDetailsAsync_CapturesLongInteractionSectionWithManySubheadings()
        {
            var crawler = new CrawlPharmGroups();
            var medicine = await crawler.ObtainMedicineDetailsAsync("https://mozdocs.kiev.ua/likiview.php?id=24536");

            // This medicine's interaction section is a dozen+ sibling <p> tags (plain sub-headings
            // like "Метаболічні взаємодії" plus their content paragraphs), ending right before a <br>
            // that precedes the next real section ("Фармакологічні властивості"). Check both the near
            // start and the near end of that span to confirm nothing is cut short.
            Assert.That(medicine.Cooperation, Does.Contain("Метаболічні взаємодії"));
            Assert.That(medicine.Cooperation, Does.Contain("Несумісність"));
            Assert.That(medicine.Cooperation, Does.Not.Contain("Фармакологічні властивості"));
        }

        [Test]
        public async Task ObtainMedicineDetailsAsync_StopsAtBoldHeadingWithNoBrSeparator()
        {
            var crawler = new CrawlPharmGroups();
            var medicine = await crawler.ObtainMedicineDetailsAsync("https://mozdocs.kiev.ua/likiview.php?id=7469");

            // No <br> at all separates these three sibling <p> tags on the source page: the
            // interaction heading, a plain continuation paragraph, then the next section's heading
            // ("Умови та термін зберігання."), which is bold from its very first character. The
            // continuation paragraph must be included; the next section must not be.
            Assert.That(medicine.Cooperation, Does.Contain("Клінічно значуща взаємодія"));
            Assert.That(medicine.Cooperation, Does.Not.Contain("Умови та термін зберігання"));
        }

        [Test]
        public async Task ObtainMedicineDetailsAsync_CapturesManyPlainParagraphsWithNoBrOrBoldAtAll()
        {
            var crawler = new CrawlPharmGroups();
            var medicine = await crawler.ObtainMedicineDetailsAsync("https://mozdocs.kiev.ua/likiview.php?id=8842");

            // Eight sibling <p> tags, none bold, none separated by <br> anywhere in the whole span —
            // only the known-heading match on "Умови та термін зберігання." (the ninth sibling) can
            // stop this one.
            Assert.That(medicine.Cooperation, Does.Contain("холестираміну"));
            Assert.That(medicine.Cooperation, Does.Contain("варфарином"));
            Assert.That(medicine.Cooperation, Does.Contain("Пацієнти, які отримували"));
            Assert.That(medicine.Cooperation, Does.Not.Contain("Умови та термін зберігання"));
        }

        [Test]
        public async Task ObtainMedicineDetailsAsync_FindsInteractionSectionEvenWhenShort()
        {
            var crawler = new CrawlPharmGroups();
            var medicine = await crawler.ObtainMedicineDetailsAsync("https://mozdocs.kiev.ua/likiview.php?id=24037");

            Assert.That(medicine.Cooperation, Does.Contain("глюкокортикоїдів"));
        }
    }
}
