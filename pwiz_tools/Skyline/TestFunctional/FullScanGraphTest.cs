/*
 * Original author: Don Marsh <donmarsh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.Chemistry;
using pwiz.MSGraph;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Controls.Graphs;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.EditUI;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestUtil;
using System.Collections.Generic;
using System.Globalization;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Hibernate;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.SettingsUI;

namespace pwiz.SkylineTestFunctional
{
    [TestClass]
    public class FullScanGraphTest : AbstractFunctionalTestEx
    {
        [TestMethod]
        public void TestFullScanGraph()
        {
            Run(@"TestData\Results\BlibDriftTimeTest.zip");
        }

        protected override void DoTest()
        {
            var y4 = "y4";
            var y4Annotated = "y4" + TextUtil.SEPARATOR_SPACE + string.Format(@"({0})",string.Format(Resources.AbstractSpectrumGraphItem_GetLabel_rank__0__, 9));

            var ionsAnnotated = new[]
            {
                "y1" + TextUtil.SEPARATOR_SPACE + string.Format(@"({0})",string.Format(Resources.AbstractSpectrumGraphItem_GetLabel_rank__0__, 1)),
                "y1++" + TextUtil.SEPARATOR_SPACE + string.Format(@"({0})",string.Format(Resources.AbstractSpectrumGraphItem_GetLabel_rank__0__, 2)),
                "y5++" + TextUtil.SEPARATOR_SPACE + string.Format(@"({0})",string.Format(Resources.AbstractSpectrumGraphItem_GetLabel_rank__0__, 3)),
                "y7" + TextUtil.SEPARATOR_SPACE + string.Format(@"({0})",string.Format(Resources.AbstractSpectrumGraphItem_GetLabel_rank__0__, 6)),
                "y11" + TextUtil.SEPARATOR_SPACE + string.Format(@"({0})",string.Format(Resources.AbstractSpectrumGraphItem_GetLabel_rank__0__, 21))
            };

            var expectedPropertiesPrecursor = new Dictionary<string, object> {
                {"FileName","ID12692_01_UCA168_3727_040714.mzML"},
                {"ReplicateName","ID12692_01_UCA168_3727_040714"},
                {"RetentionTime",33.05.ToString(CultureInfo.CurrentCulture)},
                {"IonMobility",3.477.ToString(CultureInfo.CurrentCulture) + " msec"},
                {"ObservedIonMobility", string.Format(GraphsResources.GraphFullScan_ToolTip_ObservedValueWithErrorFormat,
                    (3.377).ToString(CultureInfo.CurrentCulture), (-2.9).ToString(CultureInfo.CurrentCulture)) + " msec"},
                {"IsolationWindow","50:2000 (-975:+975)"},
                {"PeakRetentionTime",32.95.ToString(CultureInfo.CurrentCulture)},
                {"IonMobilityRange",TextUtil.AppendColon(0.069.ToString(CultureInfo.CurrentCulture)) + 13.8.ToString(CultureInfo.CurrentCulture)},
                {"IonMobilityFilterRange",TextUtil.AppendColon(3.152.ToString(CultureInfo.CurrentCulture)) + 3.651.ToString(CultureInfo.CurrentCulture)},
                {"ScanId","1.0.309201 - 1.0.309400"},
                {"MSLevel","1"},
                {"Instrument",new Dictionary<string, object> {
                        {"InstrumentModel","Waters instrument model"},
                        {"InstrumentManufacturer","Waters"}
                    }
                },
                {"DataPoints",105373.ToString(@"N0", CultureInfo.CurrentCulture)},
                {"MzCount",45751.ToString(@"N0", CultureInfo.CurrentCulture)},
                {"IsCentroided",FullScanPropertiesRes.False},
                {"Polarity",FullScanPropertiesRes.Polarity_Positive},
                {"idotp",0.84.ToString(CultureInfo.CurrentCulture)}
            };
            var expectedPropertiesProduct = new Dictionary<string, object> {
                {"FileName","ID12692_01_UCA168_3727_040714.mzML"},
                {"ReplicateName","ID12692_01_UCA168_3727_040714"},
                {"RetentionTime", (33.1).ToString(CultureInfo.CurrentCulture)},
                {"IonMobility", (3.326).ToString(CultureInfo.CurrentCulture) + " msec"},
                {"ObservedIonMobility", string.Format(GraphsResources.GraphFullScan_ToolTip_ObservedValueWithErrorFormat,
                    (3.37).ToString(CultureInfo.CurrentCulture), (1.33).ToString(CultureInfo.CurrentCulture)) + " msec"},
                {"IsolationWindow","50:2000 (-975:+975)"},
                {"PeakRetentionTime",33.03.ToString(CultureInfo.CurrentCulture)},
                {"IonMobilityRange", TextUtil.AppendColon(0.069.ToString(CultureInfo.CurrentCulture)) + 13.8.ToString(CultureInfo.CurrentCulture)},
                {"IonMobilityFilterRange",TextUtil.AppendColon(3.152.ToString(CultureInfo.CurrentCulture)) + 3.651.ToString(CultureInfo.CurrentCulture)},
                {"ScanId","2.0.309601 - 2.0.309800"},
                {"MSLevel","1"},
                {"Instrument",new Dictionary<string, object> {
                        {"InstrumentModel","Waters instrument model"},
                        {"InstrumentManufacturer","Waters"}
                    }
                },
                {"DataPoints",67630.ToString(@"N0", CultureInfo.CurrentCulture)},
                {"MzCount",31378.ToString(@"N0", CultureInfo.CurrentCulture)},
                {"IsCentroided",FullScanPropertiesRes.False},
                {"Polarity",FullScanPropertiesRes.Polarity_Positive},
                { "dotp", 0.81.ToString(CultureInfo.CurrentCulture) }
            };

            var expectedPropertiesProduct2 = new Dictionary<string, object>
            {
                { "FileName", "ID12692_01_UCA168_3727_040714.mzML" },
                { "ReplicateName", "ID12692_01_UCA168_3727_040714" },
                { "RetentionTime", (32.96).ToString(CultureInfo.CurrentCulture) },
                { "IonMobility", (5.716).ToString(CultureInfo.CurrentCulture) + " msec" },
                { "ObservedIonMobility", string.Format(GraphsResources.GraphFullScan_ToolTip_ObservedValueWithErrorFormat,
                    (5.811).ToString(CultureInfo.CurrentCulture), (1.65).ToString(CultureInfo.CurrentCulture)) + " msec" },
                { "IsolationWindow", "50:2000 (-975:+975)" },
                { "PeakRetentionTime", 33.03.ToString(CultureInfo.CurrentCulture) },
                {
                    "IonMobilityRange",
                    TextUtil.AppendColon((0.069).ToString(CultureInfo.CurrentCulture)) + (13.8).ToString(CultureInfo.CurrentCulture)
                },
                {
                    "IonMobilityFilterRange",
                    TextUtil.AppendColon((5.423).ToString(CultureInfo.CurrentCulture)) +
                    (6.161).ToString(CultureInfo.CurrentCulture)
                },
                { "ScanId", "2.0.308201 - 2.0.308400" },
                { "MSLevel", "1" },
                {
                    "Instrument", new Dictionary<string, object>
                    {
                        { "InstrumentModel", "Waters instrument model" },
                        { "InstrumentManufacturer", "Waters" }
                    }
                },
                { "DataPoints", 60587.ToString(@"N0", CultureInfo.CurrentCulture) },
                { "MzCount", 29876.ToString(@"N0", CultureInfo.CurrentCulture) },
                { "IsCentroided", FullScanPropertiesRes.False },
                { "Polarity", FullScanPropertiesRes.Polarity_Positive },
                { "dotp", 0.51.ToString(CultureInfo.CurrentCulture) }
            };

            Settings.Default.TransformTypeChromatogram = TransformChrom.interpolated.ToString();
            // Force legacy stick-only initial state for the full-scan IM view so the
            // existing test expectations (single-pane stick intensity ranges, tooltip
            // row counts, etc.) still apply. New 3-button (Stick/Heatmap/Mobilogram)
            // defaults are exercised explicitly elsewhere.
            Settings.Default.SumScansFullScan = true;
            Settings.Default.ShowHeatmapFullScan = false;
            Settings.Default.ShowMobilogramFullScan = false;
            OpenDocument("BlibDriftTimeTest.sky");
            ImportResults("ID12692_01_UCA168_3727_040714" + ExtensionTestContext.ExtMz5);
            FindNode("453");
            WaitForGraphs();

            CloseSpectrumGraph();

            // Check ion mobility details display
            var expectedIonMobility =
                IonMobilityFilter.GetIonMobilityFilter(3.48, eIonMobilityUnits.drift_time_msec, null, null);
            for (var loop = 0; loop < 4; loop++)
            {
                bool wantCCS = loop < 2;
                bool wantIM = loop % 2 == 0;
                RunUI(() => SkylineWindow.ShowIonMobility = wantIM);
                RunUI(() => SkylineWindow.ShowCollisionCrossSection = wantCCS);
                WaitForGraphs();
                var graphChrom = SkylineWindow.GetGraphChrom("ID12692_01_UCA168_3727_040714");
                var pane = graphChrom.GraphPane as MSGraphPane;
                var annotation = pane?.GetAnnotationLabelStrings().First() ?? string.Empty;
                AssertEx.AreEqual(wantIM, annotation.Contains(ChromGraphItem.FormatIonMobilityValue(expectedIonMobility)),
                    "did not find expected IMS information display");
                AssertEx.AreEqual(wantCCS, annotation.Contains(ChromGraphItem.FormatCollisionCrossSectionValue(expectedIonMobility)),
                    " did not find expected CCS information display");
            }
            // Simulate click on a peak in GraphChromatogram form.
            ClickChromatogram(32.95, 134.6);
            TestScale(452, 456, 0, 250);
            ClickChromatogram(33.23, 27.9);
            TestScale(452, 456, 0, 400);
            WaitForOpenForm<GraphFullScan>();   // For localization testing

            // Check arrow navigation.
            ClickForward(33.25, 0);
            TestScale(452, 456, 0, 200);
            ClickBackward(33.23, 27.9);
            TestScale(452, 456, 0, 400);

            // Check scan type selection.
            SetScanType(ChromSource.fragment, 33.24, 27.9);
            TestScale(453, 457, 0, 80);
            SetScanType(ChromSource.ms1, 33.23, 27.9);
            TestScale(452, 456, 0, 400);

            // Check filtered spectrum.
            SetFilter(true);
            TestScale(452, 456, 0, 40);
            SetFilter(false);
            TestScale(452, 456, 0, 400);

            // Check zoomed spectrum.
            SetZoom(false);
            TestScale(0, 2000, 0, 5100);
            SetZoom(true);
            TestScale(452, 456, 0, 400);

            // Test cursor-tracking tooltip on spectrum (2 lines: m/z + intensity).
            TestTooltip(false);
            // Verify a specific m/z value in the zoomed spectrum (452-456 range).
            TestTooltip(453.3, null, 453.2979, 18);

            // Switch to dual-pane mode (stick + heatmap) and check heatmap Y-axis (ion mobility).
            SetSpectrum(false);
            TestHeatMapScale(452, 456, 2.61, 4.34);
            WaitForOpenForm<GraphFullScan>();   // For localization testing

            // Show mobilogram overlay alongside heatmap.
            SetMobilogram(true);
            // PauseTest(@"4-pane mobilogram view — take screenshots as desired");
            // Test the summarized mobilogram tooltip content returned by the helper
            // (ion mobility + summed intensity), not every interactive UI tooltip variant
            // (the UI tooltip can add a Transition row when hovering a per-transition curve).
            TestMobilogramTooltip();
            // Verify a point inside the filter band (3.152-3.651) has non-zero summed intensity.
            TestMobilogramTooltip(3.4);
            SetMobilogram(false);

            // Test Copy Data output for heatmap - should have 3 columns (m/z, ion mobility, intensity)
            // not 100+ columns from separate intensity curves (issue #3953)
            // In dual-pane mode (stick+heatmap), find the heatmap pane (last pane)
            var graphData = CopyGraphDataToolStripMenuItem.GetGraphData(SkylineWindow.GraphFullScan.ZedGraphControl.MasterPane);
            AssertEx.IsTrue(graphData.Panes.Count >= 1, "Expected at least 1 pane");
            // Heatmap pane is the last one (in dual-pane: index 1; in single-pane: index 0)
            var heatmapPaneData = graphData.Panes[graphData.Panes.Count - 1];
            AssertEx.AreEqual(1, heatmapPaneData.DataFrames.Count, "Expected 1 DataFrame in heatmap pane");
            var dataFrame = heatmapPaneData.DataFrames[0];
            AssertEx.AreEqual(3, dataFrame.ColumnCount, "Heatmap Copy Data should have 3 columns");
            AssertEx.IsTrue(dataFrame.RowCount > 100, "Heatmap should have substantial data rows");

            // Verify data values are physically reasonable by spot-checking rows
            foreach (var i in new[] { 0, dataFrame.RowCount / 2, dataFrame.RowCount - 1 })
            {
                var row = dataFrame.GetRow(i);
                AssertEx.AreEqual(3, row.Length);
                var mz = (double) row[0];
                var ionMobility = (double) row[1];
                var intensity = (double) row[2];
                AssertEx.IsTrue(mz > 0, "m/z should be positive");
                AssertEx.IsTrue(ionMobility > 0, "Ion mobility should be positive");
                AssertEx.IsTrue(intensity >= 0, "Intensity should be non-negative");
            }

            // Check a couple specific points
            void VerifyHeatMapRow(int rowIndex, double expectedMz, double expectedIm, double expectedIntensity)
            {
                var row = dataFrame.GetRow(rowIndex);
                AssertEx.AreEqual(expectedMz, (double)row[0], 0.0001, "m/z");
                AssertEx.AreEqual(expectedIm, (double)row[1], 0.0001, "IM");
                AssertEx.AreEqual(expectedIntensity, (double)row[2], 0.0001, "intensity");
            }
            VerifyHeatMapRow(55355, 621.3006, 5.31291, 14);
            VerifyHeatMapRow(1, 95.984268, 0.068998, 6);

            // Check filtered heatmap.
            SetFilter(true);
            TestHeatMapScale(452, 456, 3.2, 3.8);
            SetZoom(false);
            TestHeatMapScale(0, 2000, 3.2, 3.8);
            SetFilter(false);
            TestHeatMapScale(0, 2000, 0, 15);

            // Test cursor-tracking tooltip on heatmap (3 lines: m/z + drift time + intensity).
            TestTooltip(true);
            // Verify a specific (m/z, ion mobility) in the unzoomed heatmap.
            TestTooltip(447, 3.5, 447.2277, 3.45, 21);
            SetZoom(true);
            TestHeatMapScale(452, 456, 2.61, 4.34);

            // Regression: switching scan type from MS1 to MS/MS in heatmap+magnify mode used
            // to leave the Y axis inverted (yMin > yMax) and the IM filter band missing,
            // because GetIonMobilityFilterRange only matched the originally-clicked transition
            // index, which pointed to a precursor (ms1) rather than any fragment transition.
            // After the fix, the Y axis should be a valid range and the IM band should be drawn.
            SetScanType(ChromSource.fragment, 33.24, 27.9);
            RunUI(() =>
            {
                Assert.IsTrue(SkylineWindow.GraphFullScan.YAxisMin < SkylineWindow.GraphFullScan.YAxisMax,
                    "Heatmap Y axis is inverted/degenerate after switching to MS/MS in magnify mode " +
                    "(yMin={0}, yMax={1})",
                    SkylineWindow.GraphFullScan.YAxisMin, SkylineWindow.GraphFullScan.YAxisMax);
                Assert.IsTrue(SkylineWindow.GraphFullScan.HasIonMobilityFilterBand,
                    "IM filter band not drawn in MS/MS heatmap with magnify on");
            });
            // Restore precursor view for the remaining tests.
            SetScanType(ChromSource.ms1, 33.23, 27.9);
            TestHeatMapScale(452, 456, 2.61, 4.34);

            // Check click on ion label — return to stick-only view so the remaining
            // assertions (single-pane Y-axis, label click) see the same layout the
            // pre-3-button test was written against.
            SetSpectrum(true);
            SetHeatmap(false);
            SetZoom(false);
            SetScanType(ChromSource.fragment, 33.23, 27.9);
            ClickFullScan(517, 1000);

            //test mass error in un-annotated spectrum
            TestAnnotations(new[] {y4});
            RunUI(() => SkylineWindow.SetShowMassError(true));
            TestAnnotations((new [] { new StringBuilder(y4).AppendLine().Append(string.Format(Resources.GraphSpectrum_MassErrorFormat_ppm,
                "", -43.5)).ToString() }));
            RunUI(() => SkylineWindow.SetShowMassError(false));
            TestAnnotations(new[] { y4 });

            TestScale(516, 520, 0, 80);

            var noVendorCentroidedMessage = ShowDialog<MessageDlg>(() =>
                SkylineWindow.GraphFullScan.SetPeakTypeSelection(MsDataFileScanHelper.PeakType.centroided));
            OkDialog(noVendorCentroidedMessage, noVendorCentroidedMessage.OkDialog);

            SetShowAnnotations(true);
            TestAnnotations(new []{ y4Annotated });
            RunUI(() => SkylineWindow.SetShowMassError(true));
            TestAnnotations(new []{new StringBuilder(y4Annotated).AppendLine().Append(
                        string.Format(Resources.GraphSpectrum_MassErrorFormat_ppm,"+", 155.5)).ToString()});
            RunUI(() => SkylineWindow.SetShowMassError(false));
            SetZoom(false);
            TestAnnotations(ionsAnnotated);
            ClickFullScan(618, 120);
            RunUI(() => SkylineWindow.GraphFullScan.SetMzScale(new MzRange(500, 700)));
            TestScale(500, 700, 0, 1050.5);
            SetShowAnnotations(false);
            TestAnnotations(new[] { "y5" });

            // Check split graph
            ShowSplitChromatogramGraph(true);
            SetZoom(true);

            ClickChromatogram(33.11, 15.055, PaneKey.PRODUCTS);
            TestScale(529, 533, 0, 50);
            TestPropertySheet(expectedPropertiesProduct);
            TestMs1ShowsPrecursorObservedIonMobility();
            ClickChromatogram(33.06, 68.8, PaneKey.PRECURSORS);
            TestScale(452, 456, 0, 300);
            TestPropertySheet(expectedPropertiesPrecursor);

            //test sync m/z scale
            RunUI(() => SkylineWindow.ShowGraphSpectrum(true));
            WaitForGraphs();
            RunUI(() => SkylineWindow.SynchMzScale(SkylineWindow.GraphFullScan));  // Sync from the full scan viewer to the library match
            WaitForGraphs();
            Assert.AreEqual(SkylineWindow.GraphFullScan.Range, SkylineWindow.GraphSpectrum.Range);
            var testRange = new MzRange(100, 200);
            RunUI(() => SkylineWindow.GraphSpectrum.SetMzScale(testRange));
            RunUI(() => SkylineWindow.SynchMzScale(SkylineWindow.GraphSpectrum)); // Sync from the library match to the full scan viewer
            WaitForGraphs();
            Assert.AreEqual(SkylineWindow.GraphSpectrum.Range, SkylineWindow.GraphFullScan.Range);
            Assert.AreEqual(testRange, SkylineWindow.GraphFullScan.Range);

            RunUI(() => SkylineWindow.SynchMzScale(SkylineWindow.GraphSpectrum, false)); // Sync from the library match to the full scan viewer
            //annotations are not shown in the offscreen mode
            TestSpecialIonsAnnotations();
            TestIonMatchToleranceUnitSetting();
            TestFormatWithPercentError();

            // we need to increase the ion match tolerance to have sufficient number of peaks for dotp calculation.
            var transitionSettingsUI = ShowDialog<TransitionSettingsUI>(SkylineWindow.ShowTransitionSettingsUI);
            RunUI(() => transitionSettingsUI.SelectedTab = TransitionSettingsUI.TABS.Library);

            RunUI(() =>
            {
                transitionSettingsUI.IonMatchToleranceUnits = MzTolerance.Units.ppm;
                transitionSettingsUI.IonMatchTolerance = 50.0;
            });
            OkDialog(transitionSettingsUI, transitionSettingsUI.OkDialog);
            WaitForDocumentLoaded();
            FindNode(679.38.ToString(CultureInfo.CurrentCulture));
            WaitForGraphs();
            ClickChromatogram(32.96, 17, PaneKey.PRODUCTS);
            TestPropertySheet(expectedPropertiesProduct2);
        }

        /// <summary>
        /// Verifies cursor-tracking tooltip produces correctly structured output
        /// with the expected labels and parseable numeric values.
        /// </summary>
        private static void TestTooltip(bool isHeatMap)
        {
            TableDesc table = null;
            int expectedRows = isHeatMap ? 3 : 2;
            RunUI(() => table = SkylineWindow.GraphFullScan.TestGetTooltipTable());
            Assert.IsNotNull(table, "Tooltip returned null");
            Assert.AreEqual(expectedRows, table.Count,
                string.Format("Expected {0} rows, got: {1}", expectedRows, table));

            Assert.AreEqual(GraphsResources.GraphFullScan_ToolTip_mz, table[0][0].Text);
            Assert.IsTrue(double.TryParse(table[0][1].Text, out _), "m/z value not parseable: " + table[0][1].Text);

            Assert.AreEqual(GraphsResources.GraphFullScan_ToolTip_Intensity, table[expectedRows - 1][0].Text);
            Assert.IsTrue(double.TryParse(table[expectedRows - 1][1].Text, out _),
                "Intensity value not parseable: " + table[expectedRows - 1][1].Text);

            if (isHeatMap)
                Assert.IsTrue(double.TryParse(table[1][1].Text, out _),
                    "Ion mobility value not parseable: " + table[1][1].Text);
        }

        /// <summary>
        /// Verifies tooltip for a specific data coordinate returns expected values.
        /// For spectrum: x is m/z, y is ignored (pass null for imExpected).
        /// For heatmap: x is m/z, y is ion mobility (pass non-null imExpected).
        /// </summary>
        private static void TestTooltip(double searchX, double? searchY,
            double mzExpected, double intensityExpected)
        {
            TestTooltip(searchX, searchY, mzExpected, null, intensityExpected);
        }

        private static void TestTooltip(double searchX, double? searchY,
            double mzExpected, double? imExpected, double intensityExpected)
        {
            TableDesc table = null;
            double sy = searchY ?? double.NaN;
            RunUI(() => table = SkylineWindow.GraphFullScan.TestGetTooltipTable(searchX, sy));
            Assert.IsNotNull(table,
                string.Format("Tooltip returned null at ({0}, {1})", searchX, sy));

            int expectedRows = imExpected.HasValue ? 3 : 2;
            Assert.AreEqual(expectedRows, table.Count,
                string.Format("Expected {0} rows, got: {1}", expectedRows, table));

            Assert.AreEqual(GraphsResources.GraphFullScan_ToolTip_mz, table[0][0].Text);
            Assert.IsTrue(double.TryParse(table[0][1].Text, out var mz));
            AssertEx.AreEqual(mzExpected, mz, 0.01,
                string.Format("m/z (full tooltip: {0})", table));

            Assert.AreEqual(GraphsResources.GraphFullScan_ToolTip_Intensity, table[expectedRows - 1][0].Text);
            Assert.IsTrue(double.TryParse(table[expectedRows - 1][1].Text, out var intensity));
            AssertEx.AreEqual(intensityExpected, intensity, 1,
                string.Format("Intensity (full tooltip: {0})", table));

            if (imExpected.HasValue)
            {
                Assert.IsTrue(double.TryParse(table[1][1].Text, out var im));
                AssertEx.AreEqual(imExpected.Value, im, 0.01,
                    string.Format("Ion mobility (full tooltip: {0})", table));
            }
        }

        private static void ClickFullScan(double x, double y)
        {
            RunUI(() => SkylineWindow.GraphFullScan.TestMouseClick(x, y));
        }

        /// <summary>
        /// Test x-axis (m/z) and y-axis scale. In dual-pane mode, y-axis checks use the stick
        /// pane (intensity). Use TestHeatMapScale for heatmap y-axis (ion mobility) checks.
        /// </summary>
        private static void TestScale(double xMin, double xMax, double yMin, double yMax)
        {
            RunUI(() =>
            {
                var graph = SkylineWindow.GraphFullScan;
                double xAxisMin = graph.XAxisMin;
                double xAxisMax = graph.XAxisMax;
                // In dual-pane, check stick pane Y (intensity); in single-pane, check GraphPane Y
                double yAxisMin = graph.IsDualPaneMode ? graph.StickYAxisMin : graph.YAxisMin;
                double yAxisMax = graph.IsDualPaneMode ? graph.StickYAxisMax : graph.YAxisMax;

                Assert.IsTrue(xMin - xAxisMin >= 0 &&
                              xMin - xAxisMin < (xMax - xMin)/4,
                              "Expected x minimum {0}, got {1}", xMin, xAxisMin);
                Assert.IsTrue(xAxisMax - xMax >= 0 &&
                              xAxisMax - xMax < (xMax - xMin)/4,
                              "Expected x maximum {0}, got {1}", xMax, xAxisMax);
                Assert.IsTrue(yMin - yAxisMin >= 0 &&
                              yMin - yAxisMin < (yMax - yMin)/4,
                              "Expected y minimum {0}, got {1}", yMin, yAxisMin);
                Assert.IsTrue(yAxisMax - yMax >= 0 &&
                              yAxisMax - yMax < (yMax - yMin)/4,
                              "Expected y maximum {0}, got {1}", yMax, yAxisMax);
            });
        }

        /// <summary>
        /// Test heatmap pane y-axis (ion mobility) scale in dual-pane mode.
        /// </summary>
        private static void TestHeatMapScale(double xMin, double xMax, double yMin, double yMax)
        {
            RunUI(() =>
            {
                var graph = SkylineWindow.GraphFullScan;
                double xAxisMin = graph.XAxisMin;
                double xAxisMax = graph.XAxisMax;
                double yAxisMin = graph.YAxisMin;
                double yAxisMax = graph.YAxisMax;

                Assert.IsTrue(xMin - xAxisMin >= 0 &&
                              xMin - xAxisMin < (xMax - xMin)/4,
                              "Expected x minimum {0}, got {1}", xMin, xAxisMin);
                Assert.IsTrue(xAxisMax - xMax >= 0 &&
                              xAxisMax - xMax < (xMax - xMin)/4,
                              "Expected x maximum {0}, got {1}", xMax, xAxisMax);
                Assert.IsTrue(yMin - yAxisMin >= 0 &&
                              yMin - yAxisMin < (yMax - yMin)/4,
                              "Expected y minimum {0}, got {1}", yMin, yAxisMin);
                Assert.IsTrue(yAxisMax - yMax >= 0 &&
                              yAxisMax - yMax < (yMax - yMin)/4,
                              "Expected y maximum {0}, got {1}", yMax, yAxisMax);
            });
        }

        private static void ClickForward(double x, double y)
        {
            RunUI(() => SkylineWindow.GraphFullScan.ChangeScan(1));
            CheckFullScanSelection(x, y);
        }

        private static void ClickBackward(double x, double y)
        {
            RunUI(() => SkylineWindow.GraphFullScan.ChangeScan(-1));
            CheckFullScanSelection(x, y);
        }

        private static void SetScanType(ChromSource source, double x, double y)
        {
            RunUI(() => SkylineWindow.GraphFullScan.SelectScanType(source));
            CheckFullScanSelection(x, y);
        }

        private static void SetShowAnnotations(bool isChecked)
        {
            RunUI(() => SkylineWindow.GraphFullScan.SetShowAnnotations(isChecked));
        }

        private static void TestAnnotations(string[] annotationText)
        {
            var graphLabels = SkylineWindow.GraphFullScan.IonLabels;
            Assert.IsTrue(annotationText.All(txt => graphLabels.Contains(txt)));
        }

        private void TestLibraryMatchAnnotations(string[] annotationText)
        {
            var ionLabels = SkylineWindow.GraphSpectrum.IonLabels.ToHashSet();
            Assert.IsTrue(annotationText.All(txt => ionLabels.Contains(txt)));
        }
        private static void SetFilter(bool isChecked)
        {
            RunUI(() => SkylineWindow.GraphFullScan.SetFilter(isChecked));
        }

        private static void SetZoom(bool isChecked)
        {
            RunUI(() => SkylineWindow.GraphFullScan.SetZoom(isChecked));
        }

        private static void SetSpectrum(bool isChecked)
        {
            RunUI(() => SkylineWindow.GraphFullScan.SetSpectrum(isChecked));
        }

        private static void SetMobilogram(bool isChecked)
        {
            RunUI(() => SkylineWindow.GraphFullScan.SetMobilogram(isChecked));
        }

        private static void SetHeatmap(bool isChecked)
        {
            RunUI(() => SkylineWindow.GraphFullScan.SetHeatmap(isChecked));
        }

        /// <summary>
        /// Verifies mobilogram tooltip produces a 2-row table with correct labels and parseable values.
        /// </summary>
        private static void TestMobilogramTooltip()
        {
            TableDesc table = null;
            RunUI(() => table = SkylineWindow.GraphFullScan.TestGetMobilogramTooltipTable());
            Assert.IsNotNull(table, "Mobilogram tooltip returned null");
            Assert.AreEqual(2, table.Count, string.Format("Expected 2 rows, got: {0}", table));
            Assert.IsTrue(double.TryParse(table[0][1].Text, out _),
                "Ion mobility value not parseable: " + table[0][1].Text);
            Assert.AreEqual(GraphsResources.GraphFullScan_ToolTip_Summed_Intensity, table[1][0].Text);
            Assert.IsTrue(double.TryParse(table[1][1].Text, out _),
                "Summed intensity not parseable: " + table[1][1].Text);
        }

        /// <summary>
        /// Verifies mobilogram tooltip at a specific ion mobility value returns non-zero intensity.
        /// </summary>
        private static void TestMobilogramTooltip(double imValue)
        {
            TableDesc table = null;
            RunUI(() => table = SkylineWindow.GraphFullScan.TestGetMobilogramTooltipTable(imValue));
            Assert.IsNotNull(table, string.Format("Mobilogram tooltip returned null at IM={0}", imValue));
            Assert.IsTrue(double.TryParse(table[1][1].Text, out var intensity));
            Assert.IsTrue(intensity > 0,
                string.Format("Expected non-zero summed intensity near IM={0}", imValue));
        }

        // The observed-line tooltip and properties pane share this formatter. A percent error
        // too small to show must read as zero (not "-0"), a small but real error must stay
        // visible, and a zero target (no ground truth) renders the value alone.
        private static void TestFormatWithPercentError()
        {
            var culture = CultureInfo.CurrentCulture;
            string zeroPct = (0.0).ToString(Formats.PercentError, culture);

            const double tinyObservedIm = 1.0, tinyTargetIm = 1.00004; // ~ -0.004%
            Assert.AreEqual(string.Format(GraphsResources.GraphFullScan_ToolTip_ObservedValueWithErrorFormat,
                    tinyObservedIm.ToString(Formats.IonMobility, culture), zeroPct),
                GraphFullScan.FormatWithPercentError(tinyObservedIm, tinyTargetIm, Formats.IonMobility));

            const double observedIm = 33.79, targetIm = 33.805; // ~ -0.044%
            double imPct = 100.0 * (observedIm - targetIm) / targetIm;
            AssertEx.Contains(GraphFullScan.FormatWithPercentError(observedIm, targetIm, Formats.IonMobility),
                imPct.ToString(Formats.PercentError, culture));

            const double observedCcs = 260.88, targetCcs = 261;
            double ccsPct = 100.0 * (observedCcs - targetCcs) / targetCcs;
            AssertEx.Contains(GraphFullScan.FormatWithPercentError(observedCcs, targetCcs, Formats.CCS),
                ccsPct.ToString(Formats.PercentError, culture));

            Assert.AreEqual(observedIm.ToString(Formats.IonMobility, culture),
                GraphFullScan.FormatWithPercentError(observedIm, 0, Formats.IonMobility));
        }

        private void TestSpecialIonsAnnotations()
        {
            var testIon = new MeasuredIon("Reporter_Test", "C31H47N14O4", 679.3899, 679.3899, Adduct.M_PLUS, true);
            //Add special ion to the document settings
            RunUI(() =>
            {
                var settings = SkylineWindow.DocumentUI.Settings;
                var newFilter = settings.TransitionSettings.Filter.ChangeMeasuredIons(new List<MeasuredIon>(new[] { testIon }));
                var newSettings = settings.ChangeTransitionSettings(settings.TransitionSettings.ChangeFilter(newFilter));
                SkylineWindow.ModifyDocument("Set test settings",
                    doc => doc.ChangeSettings(newSettings));
            });


            WaitForDocumentLoaded();
            WaitForGraphs();
            RunUI(SkylineWindow.HideFullScanGraph);
            Settings.Default.ShowSpecialIons = true;
            SetShowAnnotations(true);
            SetZoom(true);
            FindNode("679");
            ClickChromatogram(33.11, 15.055, PaneKey.PRODUCTS);
            RunUI(() => SkylineWindow.GraphFullScan.SetMzScale(new MzRange(670, 680)));
            WaitForGraphs();
            //check that the special ion annotation shows in both library and full scan viewers
            TestAnnotations(new [] {"Reporter_Test+"});
            TestLibraryMatchAnnotations(new[] { "Reporter_Test+" });
            Settings.Default.ShowSpecialIons = false;
        }

        private void TestIonMatchToleranceUnitSetting()
        {
            RunUI(() => {
                SkylineWindow.ShowBIons(true);
                SkylineWindow.ShowCIons(true);
            });

            SetZoom(false);
            ClickChromatogram(33.11, 15.055, PaneKey.PRODUCTS);
            WaitForGraphs();

            // Validate the total number of ions matching the show settings. Only the matched
            // ion list is checked, and not the labels actually painted on the graph: how many
            // of those survive MSGraphPane's culling depends on the pixel size of the chart,
            // which varies with screen resolution, DPI and font metrics.
            RunUI(() => AssertEx.AreEqual(70, SkylineWindow.GraphFullScan.SpectrumInfo.PeaksMatched.Count()));

            var transitionSettingsUI = ShowDialog<TransitionSettingsUI>(SkylineWindow.ShowTransitionSettingsUI);
            RunUI(() => transitionSettingsUI.SelectedTab = TransitionSettingsUI.TABS.Library);

            RunUI(() =>
            {
                var oldTolerance = transitionSettingsUI.IonMatchTolerance;
                transitionSettingsUI.IonMatchToleranceUnits = MzTolerance.Units.ppm;
                Assert.IsTrue(Math.Abs(transitionSettingsUI.IonMatchTolerance/oldTolerance - 1000.0d) < 0.001d);
                transitionSettingsUI.IonMatchTolerance = 10.0;
            });
            OkDialog(transitionSettingsUI, transitionSettingsUI.OkDialog);
            WaitForDocumentLoaded();
            RunUI(() =>
            {
                Assert.AreEqual(new MzTolerance(10, MzTolerance.Units.ppm),
                    SkylineWindow.DocumentUI.Settings.TransitionSettings.Libraries.IonMatchMzTolerance);
            });
            ClickChromatogram(33.11, 15.055, PaneKey.PRODUCTS);
            RunUI(() =>
            {
                SkylineWindow.GraphFullScan.SetMzScale(new MzRange(100, 600));
                SkylineWindow.GraphFullScan.SetIntensityScale(400);
            });
            WaitForGraphs();
            TestScale(100, 600, 0, 400);    // The matched ion count below does not depend on the scale
            RunUI(() => AssertEx.AreEqual(48, SkylineWindow.GraphFullScan.SpectrumInfo.PeaksMatched.Count()));
        }

        /// <summary>
        /// With a fragment chromatogram clicked, switching the Full Scan graph to MS1 shows the
        /// precursor's observed ion mobility - the predicted-abundance-weighted mean over its MS1
        /// isotope channels, as the Document Grid reports it - not the clicked fragment's.
        /// </summary>
        private void TestMs1ShowsPrecursorObservedIonMobility()
        {
            // Computed here from the stored per-transition values, independent of the graph code
            var nodeGroup = SkylineWindow.Document.MoleculeTransitionGroups.Single(g => Math.Floor(g.PrecursorMz) == 453);
            double weightedSum = 0, totalWeight = 0;
            double? targetIm = null;
            foreach (var nodeTran in nodeGroup.Transitions.Where(t => t.IsMs1))
            {
                var chromInfo = nodeTran.Results[0].Single(ci => ci.OptimizationStep == 0);
                targetIm ??= chromInfo.IonMobility.IonMobility.Mobility;
                if (!(chromInfo.ObservedIonMobility > 0))
                    continue;
                weightedSum += chromInfo.ObservedIonMobility.Value * nodeTran.IsotopeDistInfo.Proportion;
                totalWeight += nodeTran.IsotopeDistInfo.Proportion;
            }
            Assert.IsTrue(totalWeight > 0 && targetIm.HasValue);
            var fragmentObservedIm = nodeGroup.Transitions.Where(t => !t.IsMs1)
                .Select(t => t.Results[0].Single(ci => ci.OptimizationStep == 0).ObservedIonMobility).First(im => im > 0);
            var expectedObservedIm = weightedSum / totalWeight;
            // Otherwise this test cannot tell the precursor value from a fragment's
            Assert.AreNotEqual(Math.Round(fragmentObservedIm.Value, 3), Math.Round(expectedObservedIm, 3));

            RunUI(() => SkylineWindow.GraphFullScan.SelectScanType(ChromSource.ms1));
            WaitForConditionUI(() => SkylineWindow.GraphFullScan.IsLoaded);
            WaitForGraphs();
            var msGraph = SkylineWindow.GraphFullScan.MsGraphExtension;
            var propertiesButton = SkylineWindow.GraphFullScan.PropertyButton;
            RunUI(() => propertiesButton.PerformClick());
            WaitForConditionUI(() => msGraph.PropertiesVisible);
            WaitForGraphs();
            string observedIonMobility = null;
            RunUI(() => observedIonMobility = ((FullScanProperties)msGraph.PropertiesSheet.SelectedObject).ObservedIonMobility);
            RunUI(() => propertiesButton.PerformClick());
            WaitForConditionUI(() => !msGraph.PropertiesVisible);
            var expected = GraphFullScan.FormatWithPercentError(expectedObservedIm, targetIm.Value, Formats.IonMobility) + " msec";
            AssertEx.AreEqual(expected, observedIonMobility);
        }

        private void TestPropertySheet(Dictionary<string, object> expectedPropertiesDict)
        {
            var expectedProperties = new FullScanProperties();
            expectedProperties.Deserialize(expectedPropertiesDict);

            Assert.IsTrue(SkylineWindow.GraphFullScan != null && SkylineWindow.GraphFullScan.Visible);
            var msGraph = SkylineWindow.GraphFullScan.MsGraphExtension;

            var propertiesButton = SkylineWindow.GraphFullScan.PropertyButton;
            Assert.IsFalse(propertiesButton.Checked);
            RunUI(() =>
            {
                propertiesButton.PerformClick();

            });
            WaitForConditionUI(() => msGraph.PropertiesVisible);
            WaitForGraphs();
            var currentProperties = WaitForPropertySheet(() => msGraph.PropertiesSheet.SelectedObject, expectedProperties);
            Assert.IsTrue(propertiesButton.Checked);

            // make sure the properties are updated when the spectrum changes
            RunUI(() =>
            {
                SkylineWindow.GraphFullScan.LeftButton?.PerformClick();
            });
            WaitForGraphs();
            WaitForConditionUI(() => SkylineWindow.GraphFullScan.IsLoaded);
            RunUI(() =>
            {
                currentProperties = msGraph.PropertiesSheet.SelectedObject as FullScanProperties;
            });
            
            Assert.IsFalse(currentProperties.IsSameAs(expectedProperties));
            RunUI(() =>
            {
                propertiesButton.PerformClick();

            });
            WaitForConditionUI(() => !msGraph.PropertiesVisible);
            WaitForGraphs();
            Assert.IsFalse(propertiesButton.Checked);
        }
    }
}
