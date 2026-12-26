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
using pwiz.Common.Collections;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.Irt
{
    /// <summary>
    /// How peptides about to be added to an iRT library meet the ones it has: where each one already is, and which of
    /// those differ. A peptide whose value came from an MS/MS scan is to be replaced, one whose value came from a
    /// chromatogram peak kept; the rest that differ are changed.
    /// </summary>
    public class IrtLibraryChanges
    {
        public IrtLibraryChanges(IList<DbIrtPeptide> existingPeptides, IEnumerable<DbIrtPeptide> peptidesNew)
        {
            var targetIndexes = ImmutableList.ValueOf(Enumerable.Range(0, existingPeptides.Count)
                .Where(index => null != existingPeptides[index].ModifiedTarget));
            ExistingIndices = new LibKeyMap<int>(targetIndexes,
                targetIndexes.Select(i => existingPeptides[i].ModifiedTarget.GetLibKey(Adduct.EMPTY).LibraryKey));

            var changed = new List<Target>();
            var overwrite = new List<Target>();
            var keep = new List<Target>();
            foreach (var peptide in peptidesNew)
            {
                if (!ExistingIndices.TryGetValue(peptide.ModifiedTarget, out var peptideIndex))
                    continue;
                var peptideExist = existingPeptides[peptideIndex];
                if (Equals(peptide, peptideExist))
                    continue;

                if (peptide.TimeSource != peptideExist.TimeSource && peptideExist.TimeSource.HasValue)
                {
                    switch (peptideExist.TimeSource.Value)
                    {
                        case (int)TimeSource.scan:
                            overwrite.Add(peptide.ModifiedTarget);
                            continue;
                        case (int)TimeSource.peak:
                            keep.Add(peptide.ModifiedTarget);
                            continue;
                    }
                }

                changed.Add(peptide.ModifiedTarget);
            }

            changed.Sort();
            overwrite.Sort();
            keep.Sort();
            Changed = changed;
            Overwrite = overwrite;
            Keep = keep;
        }

        /// <summary>The index of each peptide the library has, by its modified sequence.</summary>
        public LibKeyMap<int> ExistingIndices { get; }

        /// <summary>The peptides the library has with other values, to be changed.</summary>
        public List<Target> Changed { get; }

        /// <summary>The peptides the library has from MS/MS scans, to be replaced.</summary>
        public List<Target> Overwrite { get; }

        /// <summary>The peptides the library has from chromatogram peaks, to be kept.</summary>
        public List<Target> Keep { get; }
    }
}
