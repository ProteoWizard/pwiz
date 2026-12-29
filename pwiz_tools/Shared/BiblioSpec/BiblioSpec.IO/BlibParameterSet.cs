/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace pwiz.BiblioSpec.IO
{
    /// <summary>
    /// One <c>ParameterSets</c> row: parameters a search tool processed data with, as a JSON
    /// object, and what they apply to. What the object holds depends on <see cref="ParameterType"/>.
    /// </summary>
    public sealed record BlibParameterSet
    {
        /// <summary><see cref="ParameterType"/>: the parameters are <see cref="ExtractionParameters"/>.</summary>
        public const string TYPE_EXTRACTION_PARAMETERS = @"ExtractionParameters";

        /// <summary>The JSON is not looked at until its values are asked for.</summary>
        public BlibParameterSet(string parameterType, string json)
        {
            ParameterType = parameterType;
            Json = json;
        }

        public BlibParameterSet(ExtractionParameters extractionParameters)
        {
            ParameterType = TYPE_EXTRACTION_PARAMETERS;
            Json = extractionParameters.ToJson();
        }

        public string ParameterType { get; }
        public string Json { get; }

        /// <summary>The source file the set applies to, or null for every file.</summary>
        public long? SpectrumSourceId { get; init; }
        /// <summary>The <c>RefSpectra</c> row whose precursor the set applies to, or null for every precursor.</summary>
        public long? RefSpectraId { get; init; }
        /// <summary>The MS level the set applies to, or null for every level.</summary>
        public int? MsLevel { get; init; }
    }

    /// <summary>
    /// The parameter sets that apply to one source file, or to individual precursors in it. Where
    /// more than one applies, the most specific is used: one for the precursor before one for every
    /// precursor, then one for the file before one for every file, then one for the MS level before
    /// one for every level.
    /// </summary>
    public sealed class BlibFileParameters
    {
        private readonly ILookup<(long? RefSpectraId, bool IsForFile, int? MsLevel), BlibParameterSet> _extractionSets;

        public BlibFileParameters(IEnumerable<BlibParameterSet> parameterSets)
        {
            ParameterSets = parameterSets.ToArray();
            _extractionSets = ParameterSets.Where(set => set.ParameterType == BlibParameterSet.TYPE_EXTRACTION_PARAMETERS)
                .ToLookup(set => (set.RefSpectraId, set.SpectrumSourceId.HasValue, set.MsLevel));
        }

        public IReadOnlyList<BlibParameterSet> ParameterSets { get; }

        /// <summary>Whether any extraction parameters are for an individual precursor.</summary>
        public bool HasPrecursorExtractionParameters
        {
            get { return _extractionSets.Any(group => group.Key.RefSpectraId.HasValue); }
        }

        /// <summary>
        /// The extraction parameters for spectra of <paramref name="msLevel"/>, for the precursor of
        /// the <c>RefSpectra</c> row <paramref name="refSpectraId"/> or, when it is null, for every
        /// precursor. Null when there are none. Throws if more than one set applies equally, or as
        /// <see cref="ExtractionParameters.FromJson"/> does.
        /// </summary>
        public ExtractionParameters FindExtractionParameters(int msLevel, long? refSpectraId = null)
        {
            return (refSpectraId.HasValue ? FindPrecursorExtractionParameters(msLevel, refSpectraId.Value) : null)
                   ?? FindExactExtractionParameters(msLevel, null);
        }

        /// <summary>
        /// Like <see cref="FindExtractionParameters"/>, but null when the only parameters that apply
        /// to the precursor are those for every precursor.
        /// </summary>
        public ExtractionParameters FindPrecursorExtractionParameters(int msLevel, long refSpectraId)
        {
            return FindExactExtractionParameters(msLevel, refSpectraId);
        }

        private ExtractionParameters FindExactExtractionParameters(int msLevel, long? refSpectraId)
        {
            foreach (bool isForFile in new[] { true, false })
            {
                foreach (int? level in new int?[] { msLevel, null })
                {
                    var sets = _extractionSets[(refSpectraId, isForFile, level)].ToArray();
                    if (sets.Length > 1)
                        throw new InvalidDataException(@"A library has more than one set of extraction parameters for the same source file, precursor and MS level");
                    if (sets.Length == 1)
                        return ExtractionParameters.FromJson(sets[0].Json);
                }
            }
            return null;
        }

        /// <summary>
        /// The extraction parameters for every precursor or, when there are none, those of the first
        /// precursor that has any. For values that have to be the same for the whole file.
        /// </summary>
        public ExtractionParameters FindFirstExtractionParameters(int msLevel)
        {
            var parameters = FindExtractionParameters(msLevel);
            if (parameters != null)
                return parameters;
            var first = ParameterSets.FirstOrDefault(set => set.ParameterType == BlibParameterSet.TYPE_EXTRACTION_PARAMETERS &&
                                                            (set.MsLevel ?? msLevel) == msLevel);
            return first == null ? null : ExtractionParameters.FromJson(first.Json);
        }
    }
}
