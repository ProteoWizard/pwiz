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

using System;
using System.Collections.Generic;
using System.Linq;
using pwiz.Skyline.Model.DocSettings;

namespace pwiz.Skyline.Model.Irt
{
    /// <summary>
    /// The line from the retention times a document measured for the peptides of an iRT standard to their iRT values,
    /// by which other peptides can be calibrated on the scale of that standard.
    /// </summary>
    public class StandardRegression
    {
        private StandardRegression(string standardName, RegressionLine regression, List<Tuple<DbIrtPeptide, PeptideDocNode>> matchedPeptides)
        {
            StandardName = standardName;
            Regression = regression;
            MatchedPeptides = matchedPeptides;
        }

        public string StandardName { get; }
        public RegressionLine Regression { get; }
        /// <summary>The peptides of the standard the document measured, each with its peptide in the document.</summary>
        public List<Tuple<DbIrtPeptide, PeptideDocNode>> MatchedPeptides { get; }

        /// <summary>The first peptide with each modified sequence that has a measured retention time, decoys left out.</summary>
        public static Dictionary<Target, PeptideDocNode> GetMeasuredPeptides(SrmDocument document)
        {
            var docPeptides = new Dictionary<Target, PeptideDocNode>();
            foreach (var nodePep in document.Peptides.Where(nodePep => nodePep.PercentileMeasuredRetentionTime.HasValue && !nodePep.IsDecoy))
            {
                if (!docPeptides.ContainsKey(nodePep.ModifiedTarget))
                    docPeptides[nodePep.ModifiedTarget] = nodePep;
            }
            return docPeptides;
        }

        /// <summary>A regression for each standard the document measured enough of the peptides of.</summary>
        public static IEnumerable<StandardRegression> FindAll(IDictionary<Target, PeptideDocNode> docPeptides, IEnumerable<IrtStandard> standards)
        {
            foreach (var standard in standards.Where(standard => standard.Peptides.Count > 0))
            {
                var pepMatches = new List<Tuple<DbIrtPeptide, PeptideDocNode>>();
                foreach (var pep in standard.Peptides)
                {
                    if (docPeptides.TryGetValue(pep.GetNormalizedModifiedSequence(), out var nodePep))
                        pepMatches.Add(Tuple.Create(pep, nodePep));
                }
                if (IrtRegression.TryGet<RegressionLine>(
                        pepMatches.Select(pep => (double) pep.Item2.PercentileMeasuredRetentionTime.Value).ToList(),
                        pepMatches.Select(pep => pep.Item1.Irt).ToList(),
                        RCalcIrt.MinStandardCount(standard.Peptides.Count), out var regressionLine))
                {
                    yield return new StandardRegression(standard.Name, (RegressionLine) regressionLine, pepMatches);
                }
            }
        }
    }
}
