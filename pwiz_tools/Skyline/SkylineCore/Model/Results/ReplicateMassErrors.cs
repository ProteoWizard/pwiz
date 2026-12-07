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
using pwiz.Skyline.Model.Themes;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// The bars of the Mass Errors - Replicate Comparison graph for a selected node, with no
    /// drawing in it, so any user interface can draw them: the mass error in ppm of each
    /// transition of a precursor, or of each precursor of a peptide, in each replicate, side by side.
    /// </summary>
    public class ReplicateMassErrors
    {
        public enum GraphStatus
        {
            Ok,
            NoResults,
            NoSelection
        }

        public ReplicateMassErrors(SrmDocument document)
        {
            Document = document;
            Status = GraphStatus.NoSelection;
            ReplicateNames = ImmutableList<string>.EMPTY;
            Series = ImmutableList<ReplicateSeries>.EMPTY;
        }

        public SrmDocument Document { get; }

        public GraphStatus Status { get; private set; }
        public ImmutableList<string> ReplicateNames { get; private set; }
        public ImmutableList<ReplicateSeries> Series { get; private set; }

        /// <summary>Fills in the series for the selected node, as <see cref="GraphSelection"/> reads it.</summary>
        public void Calculate(IdentityPath selectedPath)
        {
            Series = ImmutableList<ReplicateSeries>.EMPTY;
            var measuredResults = Document.Settings.MeasuredResults;
            if (measuredResults == null)
            {
                Status = GraphStatus.NoResults;
                return;
            }
            ReplicateNames = ImmutableList.ValueOf(measuredResults.Chromatograms.Select(chrom => chrom.Name));
            var selection = GraphSelection.Create(Document, selectedPath);
            if (selection == null)
            {
                Status = GraphStatus.NoSelection;
                return;
            }

            var series = new List<ReplicateSeries>();
            var peptide = selection.Peptide;
            var precursor = selection.Precursor;
            if (precursor != null)
            {
                var colors = ColorScheme.CurrentColorScheme.TransitionColors;
                int iColor = 0;
                foreach (var transition in precursor.Transitions)
                {
                    bool isSelected = ReferenceEquals(transition, selection.SelectedTransition);
                    var color = isSelected ? ColorScheme.ChromGraphItemSelected : colors[iColor % colors.Count];
                    iColor++;
                    var values = TransitionChromInfoData.GetTransitionChromInfoDatas(measuredResults, peptide, precursor, transition)
                        .Select(datas => Mean(datas.Where(data => data.OptimizationStep == 0)
                                                   .Select(data => data.ChromInfo?.MassError)));
                    series.Add(new ReplicateSeries(GraphNodeStyle.GetTitle(transition), color,
                        new IdentityPath(selection.GetPrecursorPath(precursor), transition.Id), isSelected, values));
                }
            }
            else
            {
                var colors = ColorScheme.CurrentColorScheme.PrecursorColors;
                int countLabelTypes = Document.Settings.PeptideSettings.Modifications.CountLabelTypes;
                foreach (var group in peptide.TransitionGroups)
                {
                    var color = colors[GraphNodeStyle.GetColorIndex(peptide, group, countLabelTypes) % colors.Count];
                    var values = TransitionGroupChromInfoData.GetTransitionGroupChromInfoDatas(measuredResults, peptide, group)
                        .Select(datas => Mean(datas.Where(data => data.OptimizationStep == 0)
                                                   .Select(data => data.ChromInfo?.MassError)));
                    series.Add(new ReplicateSeries(GraphNodeStyle.GetTitle(group), color,
                        selection.GetPrecursorPath(group), false, values));
                }
            }
            Series = ImmutableList.ValueOf(series);
            Status = GraphStatus.Ok;
        }

        // A replicate with several files shows the mean of their errors
        private static double? Mean(IEnumerable<float?> values)
        {
            var present = values.OfType<float>().ToList();
            if (present.Count == 0)
                return null;
            return present.Average();
        }
    }
}
