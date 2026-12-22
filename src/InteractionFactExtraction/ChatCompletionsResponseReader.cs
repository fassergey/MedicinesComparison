using System.Text.Json;

namespace InteractionFactExtraction;

// The one piece that's genuinely identical between OpenAI and Azure OpenAI: both wrap their answer
// in the same choices[0].message.content shape. Everything else (auth header, URL shape, the
// mandatory api-version query parameter on Azure) differs enough that each provider builds its own
// request — see OpenAiChatCompletionsExtractor / AzureOpenAiChatCompletionsExtractor.
internal static class ChatCompletionsResponseReader
{
    public static async Task<string> ReadMessageContentAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        response.EnsureSuccessStatusCode();

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using (stream.ConfigureAwait(false))
        {
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            return document.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString() ?? string.Empty;
        }
    }
}
