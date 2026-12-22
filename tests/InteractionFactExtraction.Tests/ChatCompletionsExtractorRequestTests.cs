using System.Net.Http.Json;
using System.Text.Json;
using InteractionFactExtraction;

namespace InteractionFactExtraction.Tests;

// Exercises each provider's BuildRequest directly — no network call, no fake HTTP handler needed.
// This is the configuration-sensitive part that's easy to get wrong and that a live call can't
// protect against (a live call just uses whatever's configured); these assert the two providers'
// genuinely different request shapes stay genuinely different.
public class ChatCompletionsExtractorRequestTests
{
    [Test]
    public void OpenAi_BuildRequest_UsesBearerAuthAndModelInBody()
    {
        var extractor = new OpenAiChatCompletionsExtractor(new HttpClient(), "sk-test-key", "gpt-4o-mini");

        using var request = extractor.BuildRequest("prompt text");

        Assert.That(request.RequestUri!.ToString(), Is.EqualTo("https://api.openai.com/v1/chat/completions"));
        Assert.That(request.Headers.Authorization!.Scheme, Is.EqualTo("Bearer"));
        Assert.That(request.Headers.Authorization!.Parameter, Is.EqualTo("sk-test-key"));
        Assert.That(request.Headers.Contains("api-key"), Is.False);
    }

    [Test]
    public async Task OpenAi_BuildRequest_BodyContainsModelField()
    {
        var extractor = new OpenAiChatCompletionsExtractor(new HttpClient(), "sk-test-key", "gpt-4o-mini");

        using var request = extractor.BuildRequest("prompt text");
        var body = await request.Content!.ReadFromJsonAsync<JsonElement>();

        Assert.That(body.GetProperty("model").GetString(), Is.EqualTo("gpt-4o-mini"));
    }

    [Test]
    public void AzureOpenAi_BuildRequest_UsesApiKeyHeaderNotBearer()
    {
        var extractor = new AzureOpenAiChatCompletionsExtractor(
            new HttpClient(), "https://my-resource.openai.azure.com", "my-deployment", "azure-test-key");

        using var request = extractor.BuildRequest("prompt text");

        Assert.That(request.Headers.Authorization, Is.Null);
        Assert.That(request.Headers.GetValues("api-key").Single(), Is.EqualTo("azure-test-key"));
    }

    [Test]
    public void AzureOpenAi_BuildRequest_UrlContainsDeploymentPathAndApiVersion()
    {
        var extractor = new AzureOpenAiChatCompletionsExtractor(
            new HttpClient(), "https://my-resource.openai.azure.com", "my-deployment", "azure-test-key");

        using var request = extractor.BuildRequest("prompt text");
        var url = request.RequestUri!.ToString();

        Assert.That(url, Does.Contain("/openai/deployments/my-deployment/chat/completions"));
        Assert.That(url, Does.Contain("api-version="));
    }

    [Test]
    public async Task AzureOpenAi_BuildRequest_BodyHasNoModelField()
    {
        var extractor = new AzureOpenAiChatCompletionsExtractor(
            new HttpClient(), "https://my-resource.openai.azure.com", "my-deployment", "azure-test-key");

        using var request = extractor.BuildRequest("prompt text");
        var body = await request.Content!.ReadFromJsonAsync<JsonElement>();

        Assert.That(body.TryGetProperty("model", out _), Is.False);
    }

    [Test]
    public void AzureOpenAi_BuildRequest_TrimsTrailingSlashFromEndpoint()
    {
        var extractor = new AzureOpenAiChatCompletionsExtractor(
            new HttpClient(), "https://my-resource.openai.azure.com/", "my-deployment", "azure-test-key");

        using var request = extractor.BuildRequest("prompt text");

        Assert.That(request.RequestUri!.ToString(), Does.Not.Contain("azure.com//openai"));
    }
}
