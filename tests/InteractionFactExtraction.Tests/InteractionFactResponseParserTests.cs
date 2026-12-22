using InteractionFactExtraction;

namespace InteractionFactExtraction.Tests;

public class InteractionFactResponseParserTests
{
    private const string SourceText =
        "Рифампіцин значно знижує концентрацію препарату в плазмі крові. " +
        "Застосування з кетоконазолом підвищує ризик побічних ефектів.";

    [Test]
    public void Parse_ValidResponse_ProducesFactsWithLlmExtractionMethod()
    {
        var json = """
        [
          {"otherDrug": "Рифампіцин", "evidenceQuote": "Рифампіцин значно знижує концентрацію препарату в плазмі крові.", "severity": "NotRecommended", "effectDescription": "Знижує концентрацію"},
          {"otherDrug": "Кетоконазол", "evidenceQuote": "Застосування з кетоконазолом підвищує ризик побічних ефектів.", "severity": "UseWithCaution", "effectDescription": "Підвищує ризик побічних ефектів"}
        ]
        """;

        var facts = InteractionFactResponseParser.Parse(json, SourceText);

        Assert.That(facts, Has.Count.EqualTo(2));
        Assert.That(facts[0].OtherDrugName, Is.EqualTo("рифампіцин"));
        Assert.That(facts[0].Severity, Is.EqualTo("NotRecommended"));
        Assert.That(facts[0].ExtractionMethod, Is.EqualTo("Llm"));
        Assert.That(facts[0].EvidenceQuote, Is.Not.Empty);
        Assert.That(facts[1].OtherDrugName, Is.EqualTo("кетоконазол"));
        Assert.That(facts[1].Severity, Is.EqualTo("UseWithCaution"));
    }

    [Test]
    public void Parse_FabricatedEvidenceQuoteNotInSourceText_DropsThatFact()
    {
        var json = """
        [{"otherDrug": "Варфарин", "evidenceQuote": "Цього речення взагалі немає у вихідному тексті.", "severity": "Contraindicated", "effectDescription": "Вигадано"}]
        """;

        var facts = InteractionFactResponseParser.Parse(json, SourceText);

        Assert.That(facts, Is.Empty);
    }

    [Test]
    public void Parse_UnrecognizedSeverityValue_NormalizesToUnknown()
    {
        var json = """
        [{"otherDrug": "Рифампіцин", "evidenceQuote": "Рифампіцин значно знижує концентрацію препарату в плазмі крові.", "severity": "СуперНебезпечно", "effectDescription": "Щось"}]
        """;

        var facts = InteractionFactResponseParser.Parse(json, SourceText);

        Assert.That(facts, Has.Count.EqualTo(1));
        Assert.That(facts[0].Severity, Is.EqualTo("Unknown"));
        Assert.That(facts[0].SeverityRaw, Is.EqualTo("СуперНебезпечно"));
    }

    [Test]
    public void Parse_OneMalformedEntryAmongValidOnes_SkipsOnlyThatEntry()
    {
        var json = """
        [
          {"otherDrug": "Рифампіцин", "evidenceQuote": "Рифампіцин значно знижує концентрацію препарату в плазмі крові.", "severity": "NotRecommended", "effectDescription": "ok"},
          {"evidenceQuote": "Застосування з кетоконазолом підвищує ризик побічних ефектів.", "severity": "UseWithCaution"},
          {"otherDrug": "Кетоконазол", "evidenceQuote": "Застосування з кетоконазолом підвищує ризик побічних ефектів.", "severity": "UseWithCaution", "effectDescription": "ok"}
        ]
        """;

        var facts = InteractionFactResponseParser.Parse(json, SourceText);

        Assert.That(facts, Has.Count.EqualTo(2));
        Assert.That(facts.Select(f => f.OtherDrugName), Is.EqualTo(new[] { "рифампіцин", "кетоконазол" }));
    }

    [Test]
    public void Parse_EmptyArray_ProducesNoFacts()
    {
        Assert.That(InteractionFactResponseParser.Parse("[]", SourceText), Is.Empty);
    }

    [Test]
    public void Parse_ResponseWrappedInMarkdownFence_StillExtractsTheArray()
    {
        var json = "```json\n[{\"otherDrug\": \"Рифампіцин\", \"evidenceQuote\": \"Рифампіцин значно знижує концентрацію препарату в плазмі крові.\", \"severity\": \"NotRecommended\", \"effectDescription\": \"ok\"}]\n```";

        var facts = InteractionFactResponseParser.Parse(json, SourceText);

        Assert.That(facts, Has.Count.EqualTo(1));
    }

    [Test]
    public void Parse_NotValidJsonAtAll_ReturnsEmptyRatherThanThrowing()
    {
        Assert.That(InteractionFactResponseParser.Parse("this is not json", SourceText), Is.Empty);
    }
}
