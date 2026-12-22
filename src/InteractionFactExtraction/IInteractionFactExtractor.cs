using MedicinesData;

namespace InteractionFactExtraction;

// Text-in/facts-out, with no dependency on Medicine, HTML, or any particular source site — mirrors
// the split MedicinesData.InteractionMatching already uses (ExtractSubstanceNames(Medicine) vs.
// IsSubstanceMatch(string, ...)): pull primitives out of a Medicine at the call site, operate on
// primitives here. Implementations are provider-specific (see InteractionFactExtractorFactory);
// this interface itself knows nothing about which LLM vendor is behind it.
public interface IInteractionFactExtractor
{
    // sourceMedicineName is load-bearing, not decorative: the prompt uses it explicitly to tell the
    // model which side of the text is "this drug" vs. "the other drug," since interactionText is
    // always written from sourceMedicineName's own leaflet's point of view.
    Task<IReadOnlyList<InteractionFact>> ExtractAsync(
        string sourceMedicineName, string interactionText, CancellationToken cancellationToken = default);
}
