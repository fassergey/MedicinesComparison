using InteractionFactExtraction;

namespace InteractionFactExtraction.Tests;

// Explicit "" (not null) is passed for whichever value is under test, to bypass the env-var
// fallback entirely — these must never depend on (or be flaky because of) the actual machine's
// environment variables.
public class InteractionFactExtractorFactoryTests
{
    [Test]
    public void Create_NoProvider_ThrowsNamingProvider()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            InteractionFactExtractorFactory.Create(provider: "", apiKey: "key", model: "model"));

        Assert.That(ex!.Message, Does.Contain("LLM_PROVIDER"));
    }

    [Test]
    public void Create_NoApiKey_ThrowsNamingApiKey()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            InteractionFactExtractorFactory.Create(provider: "openai", apiKey: "", model: "model"));

        Assert.That(ex!.Message, Does.Contain("LLM_API_KEY"));
    }

    [Test]
    public void Create_NoModel_ThrowsNamingModel()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            InteractionFactExtractorFactory.Create(provider: "openai", apiKey: "key", model: ""));

        Assert.That(ex!.Message, Does.Contain("LLM_MODEL"));
    }

    [Test]
    public void Create_UnrecognizedProvider_ThrowsNamingTheBadValue()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            InteractionFactExtractorFactory.Create(provider: "not-a-real-provider", apiKey: "key", model: "model"));

        Assert.That(ex!.Message, Does.Contain("not-a-real-provider"));
    }

    [Test]
    public void Create_AzureOpenAiWithNoEndpoint_ThrowsNamingEndpoint()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            InteractionFactExtractorFactory.Create(provider: "azure-openai", endpoint: "", apiKey: "key", model: "deployment"));

        Assert.That(ex!.Message, Does.Contain("LLM_ENDPOINT"));
    }

    [Test]
    public void Create_OpenAiWithEverythingSet_ReturnsOpenAiExtractor()
    {
        var extractor = InteractionFactExtractorFactory.Create(provider: "openai", apiKey: "key", model: "gpt-4o-mini");

        Assert.That(extractor, Is.InstanceOf<OpenAiChatCompletionsExtractor>());
    }

    [Test]
    public void Create_AzureOpenAiWithEverythingSet_ReturnsAzureExtractor()
    {
        var extractor = InteractionFactExtractorFactory.Create(
            provider: "azure-openai", endpoint: "https://my-resource.openai.azure.com", apiKey: "key", model: "deployment");

        Assert.That(extractor, Is.InstanceOf<AzureOpenAiChatCompletionsExtractor>());
    }

    [Test]
    public void Create_ProviderValueIsCaseInsensitive()
    {
        var extractor = InteractionFactExtractorFactory.Create(provider: "OpenAI", apiKey: "key", model: "gpt-4o-mini");

        Assert.That(extractor, Is.InstanceOf<OpenAiChatCompletionsExtractor>());
    }
}
