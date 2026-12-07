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

using System;
using System.Collections.Generic;
using System.Linq;
using pwiz.Common.Collections;
using pwiz.Skyline.Model.DocSettings.Extensions;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// How many transitions, or precursors with full-scan MS/MS, a scheduled method would measure
    /// at each time, for the document's scheduling window and for other windows to compare, as the
    /// Retention Times Scheduling graph shows them.
    /// </summary>
    public class RetentionTimeScheduling
    {
        // The time between the points of a curve, in minutes
        private const double STEP = 0.01;

        public RetentionTimeScheduling(SrmDocument document)
        {
            Document = document;
            OtherWindows = ImmutableList<double>.EMPTY;
            Curves = ImmutableList<SchedulingCurve>.EMPTY;
        }

        public SrmDocument Document { get; }

        /// <summary>Windows in minutes to draw beside the document's own.</summary>
        public ImmutableList<double> OtherWindows { get; set; }
        /// <summary>How many transitions of a precursor count when the method measures only its primary ones; 0 for all.</summary>
        public int PrimaryTransitionCount { get; set; }

        /// <summary>Whether the curves count precursors, as with full-scan MS/MS, rather than transitions.</summary>
        public bool CountsPrecursors => Document.Settings.TransitionSettings.FullScan.IsEnabledMsMs;

        /// <summary>The document's window first, then the others; empty when nothing can be scheduled.</summary>
        public ImmutableList<SchedulingCurve> Curves { get; private set; }

        /// <summary>The window in minutes the document schedules with, or null when it cannot.</summary>
        public static double? GetSchedulingWindow(SrmDocument document)
        {
            var predict = document.Settings.PeptideSettings.Prediction;
            if (document.Settings.HasResults && predict.UseMeasuredRTs)
                return predict.MeasuredRTWindow;
            return predict.RetentionTime?.TimeWindow;
        }

        public void Calculate()
        {
            var curves = new List<SchedulingCurve>();
            var window = GetSchedulingWindow(Document);
            var curve = MakeCurve(Document, window);
            if (curve != null)
                curves.Add(curve);
            foreach (double otherWindow in OtherWindows)
            {
                if (otherWindow == window)
                    continue;
                var settings = Document.Settings.ChangePeptidePrediction(p => p.ChangeMeasuredRTWindow(otherWindow));
                if (settings.PeptideSettings.Prediction.RetentionTime != null)
                {
                    settings = settings.ChangePeptidePrediction(p =>
                        p.ChangeRetentionTime(p.RetentionTime.ChangeTimeWindow(otherWindow)));
                }
                curve = MakeCurve(Document.ChangeSettings(settings), otherWindow);
                if (curve != null)
                    curves.Add(curve);
            }
            Curves = ImmutableList.ValueOf(curves);
        }

        private SchedulingCurve MakeCurve(SrmDocument document, double? window)
        {
            if (!window.HasValue)
                return null;
            var predict = document.Settings.PeptideSettings.Prediction;
            bool fullScan = document.Settings.TransitionSettings.FullScan.IsEnabledMsMs;
            var schedules = new List<PrecursorScheduleBase>();
            foreach (var peptide in document.Molecules)
            {
                foreach (var group in peptide.TransitionGroups)
                {
                    double? retentionTime = predict.PredictRetentionTime(document, peptide, group, null,
                        ExportSchedulingAlgorithm.Average, false, out var timeWindow);
                    if (!retentionTime.HasValue)
                        continue;
                    var primaryGroup = PrimaryTransitionCount > 0 ? peptide.GetPrimaryResultsGroup(group) : null;
                    schedules.Add(new PrecursorScheduleBase(group, primaryGroup, retentionTime.Value, timeWindow,
                        fullScan, null, PrimaryTransitionCount, 0));
                }
            }
            if (schedules.Count == 0)
                return null;
            double minTime = schedules.Min(schedule => schedule.StartTime) - 1;
            double maxTime = schedules.Max(schedule => schedule.EndTime) + 1;
            int stepCount = (int)Math.Floor((maxTime - minTime) / STEP) + 1;
            var counts = new int[stepCount];
            foreach (var schedule in schedules)
            {
                int first = Math.Max(0, (int)Math.Ceiling((schedule.StartTime - minTime) / STEP));
                int last = Math.Min(stepCount - 1, (int)Math.Floor((schedule.EndTime - minTime) / STEP));
                for (int i = first; i <= last; i++)
                    counts[i] += schedule.TransitionCount;
            }
            return new SchedulingCurve(window.Value,
                Enumerable.Range(0, stepCount).Select(i => minTime + STEP * i), counts.Select(count => (double)count));
        }
    }

    /// <summary>The count at each time for one scheduling window.</summary>
    public class SchedulingCurve
    {
        public SchedulingCurve(double window, IEnumerable<double> times, IEnumerable<double> counts)
        {
            Window = window;
            Times = ImmutableList.ValueOf(times);
            Counts = ImmutableList.ValueOf(counts);
        }

        /// <summary>The scheduling window in minutes.</summary>
        public double Window { get; }
        public ImmutableList<double> Times { get; }
        public ImmutableList<double> Counts { get; }
    }
}
