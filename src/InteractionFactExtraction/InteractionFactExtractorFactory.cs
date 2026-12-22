namespace InteractionFactExtraction;

// LLM_PROVIDER / LLM_ENDPOINT / LLM_API_KEY / LLM_MODEL is a deliberately new, separate env-var
// convention — not an extension of MedicineRepository's single MOZDOCS_MONGO_CONNECTION pattern.
// A future reader shouldn't go looking for one unified connection-string name; this feature
// genuinely needs several independent knobs.
//
// No silent no-op default: a misconfigured or absent provider throws here, at startup, rather than
// quietly returning an always-empty extractor. A multi-thousand-medicine backfill run against a
// broken config must fail loudly immediately — not complete looking exactly like a successful run
// that simply found nothing, which is the one ambiguity this whole feature exists to avoid.
public static class InteractionFactExtractorFactory
{
    public static IInteractionFactExtractor Create(
        string? provider = null, string? endpoint = null, string? apiKey = null, string? model = null)
    {
        provider ??= Environment.GetEnvironmentVariable("LLM_PROVIDER");
        endpoint ??= Environment.GetEnvironmentVariable("LLM_ENDPOINT");
        apiKey ??= Environment.GetEnvironmentVariable("LLM_API_KEY");
        model ??= Environment.GetEnvironmentVariable("LLM_MODEL");

        // Provider is checked first — it's the one decision that determines which of the other
        // variables are even relevant (LLM_ENDPOINT only matters for azure-openai).
        if (string.IsNullOrWhiteSpace(provider))
        {
            throw new InvalidOperationException(
                "LLM_PROVIDER is not set. Supported values: \"openai\", \"azure-openai\". " +
                "Set LLM_PROVIDER, LLM_API_KEY, LLM_MODEL (and LLM_ENDPOINT for azure-openai) " +
                "before running an LLM-backed command.");
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("LLM_API_KEY is not set.");
        }

        if (string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException("LLM_MODEL is not set (the model name, or Azure deployment name).");
        }

        return provider.Trim().ToLowerInvariant() switch
        {
            "openai" => new OpenAiChatCompletionsExtractor(new HttpClient(), apiKey, model),
            "azure-openai" => CreateAzureOpenAi(endpoint, apiKey, model),
            _ => throw new InvalidOperationException(
                $"Unrecognized LLM_PROVIDER \"{provider}\". Supported values: \"openai\", \"azure-openai\"."),
        };
    }

    private static AzureOpenAiChatCompletionsExtractor CreateAzureOpenAi(string? endpoint, string apiKey, string deploymentName)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            throw new InvalidOperationException(
                "LLM_ENDPOINT is not set (required for azure-openai, e.g. https://{resource}.openai.azure.com).");
        }

        return new AzureOpenAiChatCompletionsExtractor(new HttpClient(), endpoint, deploymentName, apiKey);
    }
}
