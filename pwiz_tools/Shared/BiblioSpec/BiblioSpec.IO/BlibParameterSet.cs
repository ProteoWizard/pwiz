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
    /// One <c>ParameterSets</c> row: parameters a search tool processed source files with, as a
    /// JSON object. What the object holds depends on <see cref="ParameterType"/>.
    /// </summary>
    public sealed class BlibParameterSet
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
    }

    /// <summary>
    /// One <c>SpectrumSourceFileParameterSets</c> row: a parameter set of a source file, and which
    /// of the file's spectra it applies to.
    /// </summary>
    public sealed class BlibFileParameterSet
    {
        public BlibFileParameterSet(BlibParameterSet parameterSet, int? msLevel = null)
        {
            ParameterSet = parameterSet;
            MsLevel = msLevel;
        }

        public BlibParameterSet ParameterSet { get; }
        /// <summary>The MS level the set applies to, or null for every level the file has no other set of the same type for.</summary>
        public int? MsLevel { get; }
    }

    /// <summary>
    /// The parameter sets of one source file. A file can have any number, and files processed the
    /// same way can share them.
    /// </summary>
    public sealed class BlibFileParameters
    {
        public BlibFileParameters(IEnumerable<BlibFileParameterSet> parameterSets)
        {
            ParameterSets = parameterSets.ToArray();
        }

        public IReadOnlyList<BlibFileParameterSet> ParameterSets { get; }

        /// <summary>
        /// The extraction parameters for spectra of <paramref name="msLevel"/>: the ones given for
        /// that level, or else the ones given for every level, or null when there are neither. Throws
        /// if there is more than one set for the level, or as <see cref="ExtractionParameters.FromJson"/> does.
        /// </summary>
        public ExtractionParameters FindExtractionParameters(int msLevel)
        {
            var parameterSets = ParameterSets.Where(set => set.ParameterSet.ParameterType == BlibParameterSet.TYPE_EXTRACTION_PARAMETERS)
                .ToLookup(set => set.MsLevel);
            var levelSets = parameterSets[parameterSets.Contains(msLevel) ? msLevel : null].ToArray();
            if (levelSets.Length > 1)
                throw new InvalidDataException(@"A source file has more than one set of extraction parameters for the same MS level");
            return levelSets.Length == 0 ? null : ExtractionParameters.FromJson(levelSets[0].ParameterSet.Json);
        }
    }
}
