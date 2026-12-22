using System.Net.Http.Headers;
using System.Net.Http.Json;
using MedicinesData;

namespace InteractionFactExtraction;

// Direct OpenAI API — billed separately from any Azure subscription. See
// AzureOpenAiChatCompletionsExtractor for the Azure-hosted equivalent; the two are deliberately
// separate classes, not one with a provider switch, because the request shape genuinely differs
// (Bearer auth vs. api-key header, model-in-body vs. deployment-in-URL-path, no api-version query
// parameter here vs. a mandatory one there).
public sealed class OpenAiChatCompletionsExtractor : IInteractionFactExtractor
{
    private const string Endpoint = "https://api.openai.com/v1/chat/completions";

    private readonly HttpClient httpClient;
    private readonly string apiKey;
    private readonly string model;

    public OpenAiChatCompletionsExtractor(HttpClient httpClient, string apiKey, string model)
    {
        this.httpClient = httpClient;
        this.apiKey = apiKey;
        this.model = model;
    }

    // Separated from ExtractAsync specifically so it's unit-testable without a network call —
    // this is the configuration-sensitive part (URL, headers, body shape) that's easy to get wrong
    // and that a live call can't protect against, since a live call just uses whatever's configured.
    public HttpRequestMessage BuildRequest(string prompt)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Content = JsonContent.Create(new
        {
            model,
            messages = new[] { new { role = "user", content = prompt } },
            temperature = 0,
        });
        return request;
    }

    public async Task<IReadOnlyList<InteractionFact>> ExtractAsync(
        string sourceMedicineName, string interactionText, CancellationToken cancellationToken = default)
    {
        var prompt = InteractionFactPrompt.Build(sourceMedicineName, interactionText);
        using var request = BuildRequest(prompt);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        var rawContent = await ChatCompletionsResponseReader.ReadMessageContentAsync(response, cancellationToken);
        return InteractionFactResponseParser.Parse(rawContent, interactionText);
    }
}
