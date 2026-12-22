using System;
using System.Collections.Generic;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace MedicinesData
{
    // Tolerate stored fields the current class doesn't declare (e.g. a running process with an
    // older build of this class hitting documents written by a newer one) instead of a hard crash.
    [BsonIgnoreExtraElements]
    public class Medicine
    {
        public ObjectId Id { get; set; }
        public string Url { get; set; }
        // "mozdocs" or "drlz" — which site this record was scraped from.
        public string Source { get; set; }
        public string Name { get; set; }
        public string InternationalName { get; set; }
        public string Manufacturer { get; set; }
        public string DosageForm { get; set; }
        public string PackagingForm { get; set; }
        public string ActiveSubstance { get; set; }
        public string PharmGroup { get; set; }
        public string Indications { get; set; }
        public string ShelfLife { get; set; }
        public string RegistrationNumber { get; set; }
        public string RegistrationValidity { get; set; }
        public string AtcCode { get; set; }
        public string MozOrder { get; set; }
        public string Cooperation { get; set; }
        // Structured interaction facts parsed from this medicine's own leaflet — currently only
        // drlz populates this (see DrlzSiteCrawler.ExtractInteractionFacts and, for prose,
        // InteractionFactExtraction's LLM-backed extractors); most medicines have no leaflet table
        // and no LLM pass has found anything either, so this is null/empty far more often than not.
        // Absence here must never be read as "no known interaction" — see root CLAUDE.md.
        public List<InteractionFact> InteractionFacts { get; set; }
        // Set unconditionally (whether the LLM pass found 0 facts or many) the moment an LLM
        // extraction attempt completes for this medicine's Cooperation text — the actual skip/resume
        // marker for the LLM backfill. Deliberately NOT inferred from whether InteractionFacts
        // contains an "Llm"-tagged entry: most prose legitimately has nothing to extract, so "zero
        // facts" and "never attempted" must stay distinguishable, or every re-run would re-pay to
        // reprocess every medicine whose leaflet genuinely has nothing in it, forever.
        public DateTime? LlmInteractionFactsCheckedAt { get; set; }
    }

    // One row of a leaflet's own interaction table, naming a single other drug/substance this
    // medicine's leaflet documents an effect with. A table row listing several drugs becomes
    // several InteractionFacts sharing the same EffectDescription/Severity/DrugClass.
    public class InteractionFact
    {
        // Verbatim table-cell text before cleanup, e.g. "Рифампіцин перорально 600 мг 1 раз на добу".
        public string OtherDrugRaw { get; set; }
        // Cleaned: dose/route/frequency stripped, lowercased — the actual matching key.
        public string OtherDrugName { get; set; }
        // The colspan category-header text in effect for this row, if any (e.g. "Протиепілептичні засоби").
        public string DrugClass { get; set; }
        public string EffectDescription { get; set; }
        // Verbatim classification text as scraped (e.g. "Застосовувати з обережністю").
        public string SeverityRaw { get; set; }
        // Normalized tag: "Contraindicated" | "NotRecommended" | "UseWithCaution" | "Unknown".
        // A plain string, not an enum, matching this codebase's existing convention of
        // extensible string-keyed classification (FieldByLabel, OtherSectionHeadings) — the
        // 3-phrase classification set is confirmed from a small sample, not guaranteed exhaustive.
        public string Severity { get; set; }
        // "Table" | "Llm" — which extraction path produced this fact. Null/missing on facts stored
        // before this field existed is implicitly "Table", the only method that ran until now; no
        // migration needed. This is a real trust distinction, not bookkeeping: a table fact is a
        // direct read of the leaflet's own structured classification, while an Llm fact is a
        // language model's interpretation of prose, checked only in that its EvidenceQuote really
        // appears in the source text — which doesn't catch a correctly-quoted sentence paired with a
        // mischaracterized severity or an invented effect detail. The web app must render these
        // differently, not identically — see Index.razor.
        public string ExtractionMethod { get; set; }
        // The verbatim source sentence(s) an Llm fact's extraction was based on (empty for Table
        // facts, where the whole row already *is* the evidence). Always shown in the UI for Llm
        // facts so a doctor can judge the extraction against its actual source, rather than trusting
        // an invisible field.
        public string EvidenceQuote { get; set; }
    }
}
