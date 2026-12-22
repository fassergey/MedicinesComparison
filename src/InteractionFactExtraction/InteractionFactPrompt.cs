namespace InteractionFactExtraction;

// Shared by every provider implementation — the prompt text itself doesn't vary by vendor, only
// how it's wrapped into that vendor's request shape (see OpenAiChatCompletionsExtractor /
// AzureOpenAiChatCompletionsExtractor).
public static class InteractionFactPrompt
{
    public static string Build(string sourceMedicineName, string interactionText) =>
        $"""
        You are extracting structured facts from a pharmaceutical leaflet's own "Interaction with
        other medicines" section, written in Ukrainian. The text below is from the leaflet of
        {sourceMedicineName}. Extract ONLY interactions explicitly stated in the text — do not
        infer, guess, or add anything not directly stated.

        For each interaction with a drug or drug class OTHER than {sourceMedicineName} itself,
        output an object with exactly these fields:
        - "otherDrug": the other drug/class name, in Ukrainian, exactly as it appears in the text (do not translate)
        - "evidenceQuote": an exact, verbatim substring copied from the text below (not paraphrased or shortened) that states this interaction
        - "severity": one of exactly these four values: "Contraindicated", "NotRecommended", "UseWithCaution", "Unknown" — use "Unknown" if the text doesn't state a clear severity tier
        - "effectDescription": a short description in Ukrainian of the clinical effect, based only on what the text says

        Respond with ONLY a JSON array of such objects, nothing else — no markdown fences, no
        commentary. If there are no interactions explicitly stated, respond with exactly: []

        ---BEGIN TEXT---
        {interactionText}
        ---END TEXT---
        """;
}
