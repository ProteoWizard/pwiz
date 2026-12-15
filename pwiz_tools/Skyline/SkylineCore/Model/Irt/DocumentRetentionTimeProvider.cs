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
using pwiz.Skyline.Model.Results;

namespace pwiz.Skyline.Model.Irt
{
    /// <summary>
    /// The retention times of a document's peptides in one results file: the scheduling time of each modified
    /// sequence, the first peptide with it giving it, all from chromatogram peaks.
    /// </summary>
    public sealed class DocumentRetentionTimeProvider : IRetentionTimeProvider
    {
        private readonly TargetMap<double> _dictPeptideRetentionTime;

        /// <summary>A provider for each results file of the document.</summary>
        public static IEnumerable<IRetentionTimeProvider> GetProviders(SrmDocument document)
        {
            return document.Settings.MeasuredResults.MSDataFileInfos.Select(fileInfo =>
                new DocumentRetentionTimeProvider(document, fileInfo));
        }

        public DocumentRetentionTimeProvider(SrmDocument document, ChromFileInfo fileInfo)
        {
            Name = fileInfo.FilePath.ToString();

            _dictPeptideRetentionTime = new TargetMap<double>(GetRetentionTimesFromDocument(document, fileInfo));
        }

        private static IEnumerable<KeyValuePair<Target, double>> GetRetentionTimesFromDocument(SrmDocument document, ChromFileInfo fileInfo)
        {
            var targets = new HashSet<Target>();
            foreach (var nodePep in document.Molecules)
            {
                var modSeq = document.Settings.GetModifiedSequence(nodePep);
                if (!targets.Add(modSeq))
                    continue;
                var centerTime = nodePep.GetSchedulingTime(fileInfo.FileId);
                if (!centerTime.HasValue)
                    continue;
                yield return new KeyValuePair<Target, double>(modSeq, centerTime.Value);
            }
        }

        public string Name { get; }

        public double? GetRetentionTime(Target sequence)
        {
            return _dictPeptideRetentionTime.TryGetValue(sequence, out var time) ? time : (double?) null;
        }

        public TimeSource? GetTimeSource(Target sequence)
        {
            return TimeSource.peak;
        }

        public IEnumerable<MeasuredRetentionTime> PeptideRetentionTimes
        {
            get
            {
                return _dictPeptideRetentionTime.Select(pepTime => new MeasuredRetentionTime(pepTime.Key, pepTime.Value));
            }
        }
    }
}
