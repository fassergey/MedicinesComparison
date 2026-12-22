using System.Net.Http.Json;
using MedicinesData;

namespace InteractionFactExtraction;

// Azure OpenAI Service — billed against the Azure subscription hosting the resource (e.g. a
// Visual Studio subscription's Azure credit), not a separate provider account. Deliberately a
// separate class from OpenAiChatCompletionsExtractor, not a provider switch inside one class: Azure
// requires an "api-key" header (not "Authorization: Bearer"), identifies the model via a deployment
// name baked into the URL path (not a "model" field in the body), and requires a mandatory
// "api-version" query parameter with no direct-OpenAI equivalent. Getting any of these wrong inside
// a shared class with an if/else is exactly the kind of mistake that only surfaces at the one call
// site that costs money, mid-backfill — keeping them separate makes each one's request shape
// independently, trivially unit-testable.
public sealed class AzureOpenAiChatCompletionsExtractor : IInteractionFactExtractor
{
    private readonly HttpClient httpClient;
    private readonly string endpoint;
    private readonly string deploymentName;
    private readonly string apiKey;
    private readonly string apiVersion;

    public AzureOpenAiChatCompletionsExtractor(
        HttpClient httpClient, string endpoint, string deploymentName, string apiKey, string apiVersion = "2024-10-21")
    {
        this.httpClient = httpClient;
        this.endpoint = endpoint.TrimEnd('/');
        this.deploymentName = deploymentName;
        this.apiKey = apiKey;
        this.apiVersion = apiVersion;
    }

    // Separated from ExtractAsync specifically so it's unit-testable without a network call — see
    // OpenAiChatCompletionsExtractor's identical reasoning. Assert against this method, not a live
    // call, to catch a wrong header/URL/query-parameter before it costs money.
    public HttpRequestMessage BuildRequest(string prompt)
    {
        var url = $"{endpoint}/openai/deployments/{deploymentName}/chat/completions?api-version={apiVersion}";
        var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("api-key", apiKey);
        request.Content = JsonContent.Create(new
        {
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
