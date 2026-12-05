/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2014 University of Washington - Seattle, WA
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
using System;
using System.Collections.Generic;
using System.Linq;

namespace pwiz.SkylineAlgorithms.GroupComparison
{
    /// <summary>
    /// The observations a fold change is calculated from. Each row has a log2 abundance and
    /// integers saying which feature (transition or peptide), run and subject it is for. A subject
    /// is either in the control group or in the group compared to it.
    /// </summary>
    public class FoldChangeDataSet
    {
        public FoldChangeDataSet(IList<double> abundances, IList<int> features, IList<int> runs, IList<int> subjects, IList<bool> subjectControls)
        {
            if (abundances.Count != features.Count || abundances.Count != subjects.Count || abundances.Count != runs.Count)
            {
                throw new ArgumentException(@"Wrong number of rows");
            }
            Abundances = abundances.ToArray();
            Features = features.ToArray();
            Runs = runs.ToArray();
            Subjects = subjects.ToArray();
            SubjectControls = subjectControls.ToArray();
            if (abundances.Count > 0)
            {
                if (features.Min() < 0 || runs.Min() < 0 || subjects.Min() < 0)
                {
                    throw new ArgumentException(@"Cannot be negative");
                }
                FeatureCount = features.Max() + 1;
                SubjectCount = subjects.Max() + 1;
                RunCount = runs.Max() + 1;
            }
            if (subjectControls.Count != SubjectCount)
            {
                throw new ArgumentException(@"Wrong number of subjects");
            }
        }

        public IList<double> Abundances { get; }
        public IList<int> Features { get; }
        public IList<int> Runs { get; }
        public IList<int> Subjects { get; }
        public IList<bool> SubjectControls { get; }
        public int FeatureCount { get; }
        public int SubjectCount { get; }
        public int RunCount { get; }

        public int RowCount
        {
            get { return Abundances.Count; }
        }

        public bool IsSubjectInControlGroup(int subjectId)
        {
            return SubjectControls[subjectId];
        }

        public bool IsRowInControlGroup(int rowIndex)
        {
            return IsSubjectInControlGroup(Subjects[rowIndex]);
        }

        public ICollection<int> GetFeaturesForRun(int runId)
        {
            var result = new HashSet<int>();
            for (int iRow = 0; iRow < RowCount; iRow++)
            {
                if (Runs[iRow] == runId)
                {
                    result.Add(Features[iRow]);
                }
            }
            return result;
        }
    }
}
