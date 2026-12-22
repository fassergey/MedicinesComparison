using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MedicinesData
{
    // Matches an InteractionFact.OtherDrugName (scraped from one medicine's own leaflet table)
    // against another medicine's ActiveSubstance field, to decide whether a doctor's two selected
    // medicines should be flagged as a known interaction. Neither source's ActiveSubstance is a
    // clean substance name — both are composition sentences, in two different shapes — so matching
    // requires extracting the actual substance name(s) first.
    public static class InteractionMatching
    {
        // drlz: "діюча речовина: ітраконазол; 1 капсула містить ...". The clause is cleanly
        // delimited by "речовина:" and the next ";" — confirmed against real stored data.
        private static readonly Regex DrlzCompositionClause =
            new(@"діюч\w+\s+речовин\w*\s*:?\s*(?<name>.+?)\s*;", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // mozdocs: "1 ампула містить: 100 мг X" / "1 мл містить X (Y) 125 мг" / "... містять X - 1.0 г".
        // Confirmed against real stored data that dose numbers can appear either before or after the
        // substance name, so the dose tokens are stripped out rather than relied on as a boundary.
        private static readonly Regex MozdocsContainsClause =
            new(@"містит\w*\s*:?\s*(?<rest>[^;]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex DoseToken =
            new(@"\d[\d.,]*\s*(мг|г|мл|мкг|кг|%)\.?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ParenthesizedAltName =
            new(@"^(?<outside>[^()]*)\((?<inside>[^()]+)\)(?<after>.*)$", RegexOptions.Compiled);

        private static readonly Regex MultiSubstanceSeparator =
            new(@"\s*(?:,|\+|\bта\b)\s*", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex EdgePunctuation = new(@"^[\s\-–,:;]+|[\s\-–,:;]+$", RegexOptions.Compiled);

        // Best-effort: extracts the candidate active-substance name(s) out of a Medicine's
        // ActiveSubstance field, whichever of the two known composition-sentence shapes it's in.
        // Imperfect by nature (free Ukrainian prose, inconsistent word order on the mozdocs side) —
        // this only needs to be good enough for a stem-based match, not an exact one.
        public static List<string> ExtractSubstanceNames(Medicine medicine)
        {
            var text = medicine?.ActiveSubstance;
            if (string.IsNullOrWhiteSpace(text))
            {
                return new List<string>();
            }

            var drlzMatch = DrlzCompositionClause.Match(text);
            if (drlzMatch.Success)
            {
                return SplitCandidate(drlzMatch.Groups["name"].Value);
            }

            var mozdocsMatch = MozdocsContainsClause.Match(text);
            if (mozdocsMatch.Success)
            {
                return ExtractFromMozdocsClause(mozdocsMatch.Groups["rest"].Value);
            }

            // Unrecognized shape (or already a clean name) — fall back to the raw text.
            return SplitCandidate(text);
        }

        // A pragmatic stem/prefix match, not an exact one: Ukrainian nouns decline (e.g.
        // "емоксипін" vs. the genitive "емоксипіну"), so an exact-string comparison would miss
        // real matches. Requires the shorter candidate's near-complete length to overlap, to avoid
        // two genuinely different words with a short shared root matching by coincidence.
        public static bool IsSubstanceMatch(string otherDrugName, IEnumerable<string> candidateSubstances)
        {
            if (string.IsNullOrWhiteSpace(otherDrugName) || candidateSubstances == null)
            {
                return false;
            }

            var a = otherDrugName.Trim().ToLowerInvariant();
            foreach (var candidate in candidateSubstances)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                var b = candidate.Trim().ToLowerInvariant();
                var minLen = Math.Min(a.Length, b.Length);
                if (minLen < 5)
                {
                    continue;
                }

                var sharedPrefixLen = SharedPrefixLength(a, b);
                if (sharedPrefixLen >= 5 && sharedPrefixLen >= minLen - 2)
                {
                    return true;
                }
            }

            return false;
        }

        private static List<string> ExtractFromMozdocsClause(string rest)
        {
            var withoutDose = DoseToken.Replace(rest, " ");
            var parenMatch = ParenthesizedAltName.Match(withoutDose);

            var candidates = new List<string>();
            if (parenMatch.Success)
            {
                candidates.AddRange(SplitCandidate(parenMatch.Groups["outside"].Value));
                candidates.AddRange(SplitCandidate(parenMatch.Groups["inside"].Value));
                candidates.AddRange(SplitCandidate(parenMatch.Groups["after"].Value));
            }
            else
            {
                candidates.AddRange(SplitCandidate(withoutDose));
            }

            return candidates;
        }

        private static List<string> SplitCandidate(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return new List<string>();
            }

            return MultiSubstanceSeparator.Split(raw)
                .Select(Clean)
                .Where(s => s.Length >= 3)
                .ToList();
        }

        private static string Clean(string value) =>
            EdgePunctuation.Replace(value, "").Trim().ToLowerInvariant();

        private static int SharedPrefixLength(string a, string b)
        {
            var max = Math.Min(a.Length, b.Length);
            var i = 0;
            while (i < max && a[i] == b[i])
            {
                i++;
            }

            return i;
        }
    }
}
