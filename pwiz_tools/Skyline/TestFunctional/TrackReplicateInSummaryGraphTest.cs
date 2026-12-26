/*
 * Original author: Michele Stravs <stravsmi .at. eawag.ch>,
 *                  Eawag
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
 *
 * Copyright 2023 University of Washington - Seattle, WA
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
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Controls.Graphs;
using pwiz.Skyline.Model;
using pwiz.SkylineTestUtil;
using pwiz.Skyline.Properties;

namespace pwiz.SkylineTestFunctional
{
    [TestClass]
    public class TrackReplicateInSummaryGraphTest : AbstractFunctionalTestEx
    {
        private bool _asSmallMolecules;

        [TestMethod]
        public void TestTrackReplicateInSummaryGraph()
        {
            TestFilesZip = @"TestFunctional\MultiSelectPeakAreaGraphTest.zip";
            RunFunctionalTest();
        }

        [TestMethod]
        public void TestTrackReplicateInSummaryGraphAsSmallMolecules()
        {
            if (SkipSmallMoleculeTestVersions())
            {
                return;
            } 
            TestFilesZip = @"TestFunctional\MultiSelectPeakAreaGraphTest.zip";
            _asSmallMolecules = true;
            RunFunctionalTest();
        }

        protected override void DoTest()
        {
            RunUI(() => SkylineWindow.OpenFile(TestFilesDir.GetTestPath("ABSciex4000_Study9-1_Site19_CalCurves only.sky")));
            if (_asSmallMolecules)
            {
                ConvertDocumentToSmallMolecules(RefinementSettings.ConvertToSmallMoleculesMode.formulas,
                    RefinementSettings.ConvertToSmallMoleculesChargesMode.none, true);
            }

            WaitForDocumentLoaded();

            // Show the replicate graphs, deactivate synchronize zoom
            RunUI(() =>
            {
                SkylineWindow.SelectedPath = SkylineWindow.Document.GetPathTo((int)SrmDocument.Level.Molecules, 0);
                SkylineWindow.ShowGraphPeakArea(true);
                SkylineWindow.ShowGraphRetentionTime(true);
                SkylineWindow.ShowMassErrorReplicateComparison();
                Settings.Default.SynchronizeSummaryZooming = false;
            });
            WaitForGraphs();

            var summaries = new[] { SkylineWindow.GraphPeakArea, SkylineWindow.GraphRetentionTime, SkylineWindow.GraphMassError };

            SetAxes(4, 7, summaries);
            CheckTrackTarget(2, summaries);
            CheckNoScroll(4, summaries);
            SetAxes(4, 7, summaries);
            CheckTrackTarget(8, summaries);
            CheckTrackTarget(2, summaries);
            SetAxes(4.3, 12.1, summaries);
            CheckTrackTarget(15, summaries);
            CheckTrackTarget(2, summaries);

            // Choosing from the Replicates drop-down does not go through SkylineWindow.SelectedResultsIndex
            SetAxes(4, 7, summaries);
            CheckTrackDropDown(15, summaries);
            CheckTrackDropDown(2, summaries);
        }

        private void CheckTrackTarget(int position, GraphSummary[] summaries)
        {
            CheckScroll(() => SkylineWindow.SelectedResultsIndex = position, position, summaries);
        }

        private void CheckTrackDropDown(int position, GraphSummary[] summaries)
        {
            CheckScroll(() => SkylineWindow.ComboResults.SelectedIndex = position, position, summaries);
        }

        /// <summary>
        /// Selects a replicate that is out of view, and verifies that each graph scrolls to it without zooming.
        /// </summary>
        private void CheckScroll(Action selectReplicate, int position, GraphSummary[] summaries)
        {
            var rangesBefore = GetXRanges(summaries);
            RunUI(selectReplicate);
            WaitForGraphs();
            var rangesAfter = GetXRanges(summaries);
            for (int i = 0; i < summaries.Length; i++)
            {
                var before = rangesBefore[i];
                var after = rangesAfter[i];
                int xReplicate = position + 1;
                Assert.IsFalse(before.Min <= xReplicate && xReplicate <= before.Max);
                Assert.IsTrue(after.Min <= xReplicate && xReplicate <= after.Max);
                Assert.AreEqual(before.Max - before.Min, after.Max - after.Min, 1e-6);
            }
        }

        /// <summary>
        /// Selects a replicate that is already in view, and verifies that no graph moves.
        /// </summary>
        private void CheckNoScroll(int position, GraphSummary[] summaries)
        {
            var rangesBefore = GetXRanges(summaries);
            RunUI(() => SkylineWindow.SelectedResultsIndex = position);
            WaitForGraphs();
            CollectionAssert.AreEqual(rangesBefore, GetXRanges(summaries));
        }

        private (double Min, double Max)[] GetXRanges(GraphSummary[] summaries)
        {
            return CallUI(() => summaries.Select(summary =>
            {
                var scale = summary.GraphControl.GraphPane.XAxis.Scale;
                return (scale.Min, scale.Max);
            }).ToArray());
        }

        private void SetAxes(double min, double max, GraphSummary[] summaries)
        {
            RunUI(() =>
            {
                foreach (var summary in summaries)
                {
                    summary.GraphControl.GraphPane.XAxis.Scale.Min = min;
                    summary.GraphControl.GraphPane.XAxis.Scale.Max = max;
                }
            });

            WaitForGraphs();
        }

    }
}
