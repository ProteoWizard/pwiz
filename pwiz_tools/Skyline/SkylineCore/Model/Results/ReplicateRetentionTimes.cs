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
using System.Drawing;
using System.Linq;
using pwiz.Common.Collections;
using pwiz.Skyline.Model.RetentionTimes;
using pwiz.Skyline.Model.Themes;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// The bars of the Retention Times - Replicate Comparison graph for a selected node, with no
    /// drawing in it, so any user interface can draw them: for each replicate, where each
    /// transition's (or each precursor's) peak starts and ends, its apex, and its width at half
    /// maximum, as Skyline draws them with its default "All" value.
    /// </summary>
    public class ReplicateRetentionTimes
    {
        public enum GraphStatus
        {
            Ok,
            NoResults,
            NoSelection
        }

        public ReplicateRetentionTimes(SrmDocument document)
        {
            Document = document;
            Status = GraphStatus.NoSelection;
            ReplicateNames = ImmutableList<string>.EMPTY;
            Series = ImmutableList<RetentionTimeSeries>.EMPTY;
        }

        public SrmDocument Document { get; }

        /// <summary>Which of a precursor's transitions show: all, the MS1 or product ones, or the precursor's own peak.</summary>
        public TransitionDisplay Transitions { get; set; }

        public GraphStatus Status { get; private set; }
        public ImmutableList<string> ReplicateNames { get; private set; }
        public ImmutableList<RetentionTimeSeries> Series { get; private set; }

        /// <summary>True when the series are of several peptides, as when a protein or several peptides are selected.</summary>
        public bool ShowsPeptides { get; private set; }

        /// <summary>Fills in a series for each precursor of the peptides, in the color of its peptide.</summary>
        public void CalculatePeptides(IEnumerable<IdentityPath> peptidePaths)
        {
            Calculate(null);
            if (Status == GraphStatus.NoResults)
                return;
            ShowsPeptides = true;
            Status = GraphStatus.Ok;
            var series = new List<RetentionTimeSeries>();
            foreach (var selection in peptidePaths.Take(GraphSelection.MAX_PEPTIDES_DISPLAYED)
                         .Select(path => GraphSelection.Create(Document, path)).Where(selection => selection != null))
            {
                series.AddRange(selection.Peptide.TransitionGroups.Select(group => GetPrecursorSeries(selection, group))
                    .Select(s => new RetentionTimeSeries(s.Label, selection.Peptide.Color, s.IdentityPath, false, s.Ranges)));
            }
            Series = ImmutableList.ValueOf(series);
        }

        /// <summary>Fills in the series for the selected node, as <see cref="GraphSelection"/> reads it.</summary>
        public void Calculate(IdentityPath selectedPath)
        {
            Series = ImmutableList<RetentionTimeSeries>.EMPTY;
            ShowsPeptides = false;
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

            var series = new List<RetentionTimeSeries>();
            var peptide = selection.Peptide;
            var precursor = selection.Precursor;
            if (precursor != null && Transitions == TransitionDisplay.Total)
            {
                series.Add(GetPrecursorSeries(selection, precursor));
            }
            else if (precursor != null)
            {
                var colors = ColorScheme.CurrentColorScheme.TransitionColors;
                int iColor = 0;
                foreach (var transition in Transitions.GetTransitions(Document.Settings, precursor))
                {
                    bool isSelected = ReferenceEquals(transition, selection.SelectedTransition);
                    var color = isSelected ? ColorScheme.ChromGraphItemSelected : colors[iColor % colors.Count];
                    iColor++;
                    var ranges = TransitionChromInfoData.GetTransitionChromInfoDatas(measuredResults, peptide, precursor, transition)
                        .Select(datas => RetentionTimeRange.Mean(datas.Where(data => data.OptimizationStep == 0)
                                                                     .Select(data => data.GetRetentionTimes())));
                    series.Add(new RetentionTimeSeries(GraphNodeStyle.GetTitle(transition), color,
                        new IdentityPath(selection.GetPrecursorPath(precursor), transition.Id), isSelected, ranges));
                }
            }
            else
            {
                foreach (var group in peptide.TransitionGroups)
                    series.Add(GetPrecursorSeries(selection, group));
            }
            Series = ImmutableList.ValueOf(series);
            Status = GraphStatus.Ok;
        }

        /// <summary>A precursor's own peaks, one series, in its color among the peptide's precursors.</summary>
        private RetentionTimeSeries GetPrecursorSeries(GraphSelection selection, TransitionGroupDocNode group)
        {
            var peptide = selection.Peptide;
            var colors = ColorScheme.CurrentColorScheme.PrecursorColors;
            int countLabelTypes = Document.Settings.PeptideSettings.Modifications.CountLabelTypes;
            var color = colors[GraphNodeStyle.GetColorIndex(peptide, group, countLabelTypes) % colors.Count];
            var ranges = TransitionGroupChromInfoData.GetTransitionGroupChromInfoDatas(Document.Settings.MeasuredResults, peptide, group)
                .Select(datas => RetentionTimeRange.Mean(datas.Where(data => data.OptimizationStep == 0)
                                                             .Select(data => data.GetRetentionTimes())));
            return new RetentionTimeSeries(GraphNodeStyle.GetTitle(group), color, selection.GetPrecursorPath(group), false, ranges);
        }
    }

    /// <summary>Where a peak starts and ends, its apex and its width at half maximum.</summary>
    public class RetentionTimeRange
    {
        public RetentionTimeRange(double start, double end, double retentionTime, double fwhm)
        {
            Start = start;
            End = end;
            RetentionTime = retentionTime;
            Fwhm = fwhm;
        }

        public double Start { get; }
        public double End { get; }
        public double RetentionTime { get; }
        public double Fwhm { get; }

        /// <summary>
        /// The mean of the peaks of a replicate's files, or null when none has one. A missing width
        /// counts as zero, as Skyline counts it.
        /// </summary>
        public static RetentionTimeRange Mean(IEnumerable<RetentionTimeValues> values)
        {
            var present = values.Where(value => value != null).ToList();
            if (present.Count == 0)
                return null;
            return new RetentionTimeRange(present.Average(v => v.StartRetentionTime), present.Average(v => v.EndRetentionTime),
                                          present.Average(v => v.RetentionTime), present.Average(v => v.Fwhm ?? 0));
        }
    }

    /// <summary>One series of bars, a range or none for each replicate.</summary>
    public class RetentionTimeSeries
    {
        public RetentionTimeSeries(string label, Color color, IdentityPath identityPath, bool isSelected,
                                   IEnumerable<RetentionTimeRange> ranges)
        {
            Label = label;
            Color = color;
            IdentityPath = identityPath;
            IsSelected = isSelected;
            Ranges = ImmutableList.ValueOf(ranges);
        }

        public string Label { get; }
        public Color Color { get; }
        public IdentityPath IdentityPath { get; }
        public bool IsSelected { get; }
        public ImmutableList<RetentionTimeRange> Ranges { get; }
    }
}
