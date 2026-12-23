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

        /// <summary>
        /// Throws <see cref="InvalidDataException"/> for extraction parameters which cannot be read
        /// or contradict each other. Parameters of a type this version does not know are kept as they are.
        /// </summary>
        public BlibParameterSet(string parameterType, string json)
        {
            ParameterType = parameterType;
            Json = json;
            if (parameterType == TYPE_EXTRACTION_PARAMETERS)
                ExtractionParameters = ExtractionParameters.FromJson(json);
        }

        public BlibParameterSet(ExtractionParameters extractionParameters)
        {
            ParameterType = TYPE_EXTRACTION_PARAMETERS;
            Json = extractionParameters.ToJson();
            ExtractionParameters = extractionParameters;
        }

        public string ParameterType { get; }
        public string Json { get; }
        /// <summary>The parameters, or null when they are of another type.</summary>
        public ExtractionParameters ExtractionParameters { get; }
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
        /// <summary>Throws <see cref="InvalidDataException"/> if more than one set of extraction parameters is for the same MS level.</summary>
        public BlibFileParameters(IEnumerable<BlibFileParameterSet> parameterSets)
        {
            ParameterSets = parameterSets.ToArray();
            if (ExtractionParameterSets.GroupBy(set => set.MsLevel).Any(group => group.Count() > 1))
                throw new InvalidDataException(@"A source file has more than one set of extraction parameters for the same MS level");
        }

        public IReadOnlyList<BlibFileParameterSet> ParameterSets { get; }

        /// <summary>
        /// The extraction parameters for spectra of <paramref name="msLevel"/>: the ones given for
        /// that level, or else the ones given for every level, or null when there are neither.
        /// </summary>
        public ExtractionParameters FindExtractionParameters(int msLevel)
        {
            return (ExtractionParameterSets.FirstOrDefault(set => set.MsLevel == msLevel) ??
                    ExtractionParameterSets.FirstOrDefault(set => !set.MsLevel.HasValue))?.ParameterSet.ExtractionParameters;
        }

        private IEnumerable<BlibFileParameterSet> ExtractionParameterSets
        {
            get { return ParameterSets.Where(set => set.ParameterSet.ExtractionParameters != null); }
        }
    }
}
