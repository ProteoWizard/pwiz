/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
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
using System.Linq;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;

namespace pwiz.Skyline.Model.Irt
{
    /// <summary>
    /// The iRT values of the peptides of an iRT database, as retention times.
    /// </summary>
    public sealed class IrtDbRetentionTimeProvider : IRetentionTimeProvider
    {
        private readonly TargetMap<DbIrtPeptide> _dictSequenceToPeptide;

        public IrtDbRetentionTimeProvider(string name, IrtDb irtDb)
        {
            Name = name;
            _dictSequenceToPeptide = new TargetMap<DbIrtPeptide>(irtDb.ReadPeptides().ToDictionary(peptide => peptide.ModifiedTarget));
        }

        public string Name { get; }

        public double? GetRetentionTime(Target sequence)
        {
            return _dictSequenceToPeptide.TryGetValue(sequence, out var peptide) ? peptide.Irt : null;
        }

        public TimeSource? GetTimeSource(Target sequence)
        {
            return _dictSequenceToPeptide.TryGetValue(sequence, out var peptide) ? (TimeSource?) peptide.TimeSource : null;
        }

        public IEnumerable<MeasuredRetentionTime> PeptideRetentionTimes
        {
            get { return _dictSequenceToPeptide.Select(p => new MeasuredRetentionTime(p.Key, p.Value.Irt, true)); }
        }
    }
}
