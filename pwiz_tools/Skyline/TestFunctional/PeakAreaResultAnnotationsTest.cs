/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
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
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.Collections;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Controls.Graphs;
using pwiz.Skyline.Controls.SeqNode;
using pwiz.Skyline.EditUI;
using pwiz.Skyline.Menus;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util.Extensions;
using pwiz.SkylineTestUtil;
using ZedGraph;

namespace pwiz.SkylineTestFunctional
{
    /// <summary>
    /// Shows and edits the notes and annotations of precursor and transition results
    /// from the Peak Areas - Replicate Comparison graph.
    /// </summary>
    [TestClass]
    public class PeakAreaResultAnnotationsTest : AbstractFunctionalTestEx
    {
        private const string ANNOTATION_NAME = "Problem";
        private const string FLAG_ANNOTATION_NAME = "Outlier";
        private const string PRECURSOR_NOTE = "Bad injection";
        private const string PRECURSOR_PROBLEM = "Clogged emitter";
        private const string TRANSITION_NOTE = "Interference";

        [TestMethod]
        public void TestPeakAreaResultAnnotations()
        {
            TestFilesZip = @"TestFunctional\PeakAreaDotpGraphTest.zip";
            RunFunctionalTest();
        }

        protected override void DoTest()
        {
            RunUI(() =>
            {
                SkylineWindow.OpenFile(TestFilesDir.GetTestPath("ABSciex4000_Study9-1_Site19_CalCurves only.sky"));
                SkylineWindow.AreaNormalizeOption = NormalizeOption.NONE;
                Settings.Default.AreaLogScale = false;
                Settings.Default.ShowLibraryPeakArea = false;
                Settings.Default.PeakAreaDotpDisplay = DotProductDisplayOption.none.ToString();
                SkylineWindow.ShowPeakAreaReplicateComparison();
            });
            AddResultAnnotationDefs();
            FindNode((600.8278).ToString(LocalizationHelper.CurrentCulture) + "++");
            WaitForPaneShowingSelection();
            IdentityPath precursorPath = null;
            RunUI(() => precursorPath = SkylineWindow.SelectedPath);

            // The CPTAC document already annotates some of these results, as its authors did by hand
            VerifyExistingAnnotationsShown(precursorPath);
            ClearResultAnnotations(precursorPath);
            int transitionReplicate = FindTallestReplicate();
            Assert.AreNotEqual(0, transitionReplicate);
            VerifyEditPrecursorNote(precursorPath, 0);
            var transitionPath = VerifyEditTransitionNote(precursorPath, transitionReplicate);
            VerifyUndoTransitionNote(precursorPath, transitionPath, transitionReplicate);
            VerifyGroupedColumnIsReadOnly(precursorPath);
        }

        /// <summary>
        /// Each replicate with an annotated precursor or transition result gets one marker, and its tooltip
        /// shows the stored values.
        /// </summary>
        private void VerifyExistingAnnotationsShown(IdentityPath precursorPath)
        {
            var annotatedReplicates = GetAnnotatedReplicates(precursorPath);
            Assert.AreNotEqual(0, annotatedReplicates.Count, @"Test data no longer has result annotations");
            var replicateIndex = annotatedReplicates.Min();
            var storedValues = GetResultAnnotations(precursorPath, replicateIndex)
                .SelectMany(annotations => annotations.ListAnnotations().Select(kvp => kvp.Value)).ToList();
            RunUI(() =>
            {
                var pane = GetPane();
                Assert.AreEqual(annotatedReplicates.Count, GetMarkers(pane).Count);
                var tipLines = GetTipLines(pane, replicateIndex);
                foreach (var value in storedValues)
                    AssertEx.Contains(tipLines, value);
            });
        }

        /// <summary>
        /// Above the bars, a replicate column stands for the result of the selected precursor, and once it has
        /// a note, hovering there shows it.
        /// </summary>
        private void VerifyEditPrecursorNote(IdentityPath precursorPath, int replicateIndex)
        {
            var markerCount = GetAnnotatedReplicates(precursorPath).Count;
            RunUI(() =>
            {
                var pane = GetPane();
                var location = pane.FindResultLocations(GetPointAboveBars(pane, replicateIndex)).Single();
                Assert.AreEqual(precursorPath, location.NodePath);
                Assert.AreEqual(replicateIndex, location.ReplicateIndex);
                Assert.IsFalse(IsTipShownAt(pane, GetPointAboveBars(pane, replicateIndex)));
            });

            var editNoteDlg = ShowEditNoteDlg(pane => GetPointAboveBars(pane, replicateIndex),
                MenusResources.PeakAreasContextMenu_BuildAreaGraphMenu_Edit_Precursor_Note);
            RunUI(() =>
            {
                editNoteDlg.NoteText = PRECURSOR_NOTE;
                SetAnnotationValue(editNoteDlg, ANNOTATION_NAME, PRECURSOR_PROBLEM);
                SetAnnotationValue(editNoteDlg, FLAG_ANNOTATION_NAME, true);
            });
            OkDialog(editNoteDlg, editNoteDlg.OkDialog);

            var nodeGroup = (TransitionGroupDocNode) SkylineWindow.Document.FindNode(precursorPath);
            var annotations = nodeGroup.Results[replicateIndex].Single(chromInfo => chromInfo.OptimizationStep == 0).Annotations;
            Assert.AreEqual(PRECURSOR_NOTE, annotations.Note);
            Assert.AreEqual(PRECURSOR_PROBLEM, annotations.GetAnnotation(ANNOTATION_NAME));

            WaitForPaneShowingSelection();
            RunUI(() =>
            {
                var pane = GetPane();
                Assert.AreEqual(markerCount + 1, GetMarkers(pane).Count);
                Assert.AreEqual(1, pane.GetResultAnnotations(replicateIndex).Count);
                var tipLines = GetTipLines(pane, replicateIndex);
                AssertEx.Contains(tipLines, TipLine(GraphsResources.AreaReplicateGraphPane_Tooltip_Note, PRECURSOR_NOTE));
                AssertEx.Contains(tipLines, TipLine(ANNOTATION_NAME, PRECURSOR_PROBLEM));
                AssertEx.Contains(tipLines, TipLine(FLAG_ANNOTATION_NAME, AuditLogStrings.True));
                Assert.IsTrue(IsTipShownAt(pane, GetPointAboveBars(pane, replicateIndex)));
            });
        }

        /// <summary>
        /// A transition bar stands for the result of that transition, as well as of its precursor.
        /// </summary>
        private IdentityPath VerifyEditTransitionNote(IdentityPath precursorPath, int replicateIndex)
        {
            var markerCount = GetAnnotatedReplicates(precursorPath).Count;
            NodeResultLocation location = null;
            RunUI(() =>
            {
                var locations = GetPane().FindResultLocations(GetPointInTallestBar(GetPane(), replicateIndex));
                Assert.AreEqual(2, locations.Count);
                Assert.AreEqual(precursorPath, locations[0].NodePath);
                location = locations[1];
            });
            Assert.AreEqual(precursorPath, location.NodePath.Parent);
            Assert.AreEqual(replicateIndex, location.ReplicateIndex);
            var nodeTran = (TransitionDocNode) SkylineWindow.Document.FindNode(location.NodePath);

            var editNoteDlg = ShowEditNoteDlg(pane => GetPointInTallestBar(pane, replicateIndex),
                MenusResources.PeakAreasContextMenu_BuildAreaGraphMenu_Edit_Transition_Note);
            RunUI(() => editNoteDlg.NoteText = TRANSITION_NOTE);
            OkDialog(editNoteDlg, editNoteDlg.OkDialog);

            Assert.AreEqual(TRANSITION_NOTE, GetTransitionNote(location.NodePath, replicateIndex));
            WaitForPaneShowingSelection();
            RunUI(() =>
            {
                var pane = GetPane();
                Assert.AreEqual(markerCount + 1, GetMarkers(pane).Count);
                var tipLines = GetTipLines(pane, replicateIndex);
                var caption = TextUtil.SpaceSeparate(ChromGraphItem.GetTitle(nodeTran),
                    GraphsResources.AreaReplicateGraphPane_Tooltip_Note);
                AssertEx.Contains(tipLines, TipLine(caption, TRANSITION_NOTE));
            });
            return location.NodePath;
        }

        private void VerifyUndoTransitionNote(IdentityPath precursorPath, IdentityPath transitionPath, int replicateIndex)
        {
            var markerCount = GetAnnotatedReplicates(precursorPath).Count;
            RunUI(SkylineWindow.Undo);
            Assert.IsNull(GetTransitionNote(transitionPath, replicateIndex));
            WaitForPaneShowingSelection();
            RunUI(() => Assert.AreEqual(markerCount - 1, GetMarkers(GetPane()).Count));
        }

        /// <summary>
        /// A column of several replicates still shows their annotations, but offers none to edit.
        /// </summary>
        private void VerifyGroupedColumnIsReadOnly(IdentityPath precursorPath)
        {
            const string groupAnnotation = "Pair";
            var replicateNames = SkylineWindow.Document.MeasuredResults.Chromatograms.Select(c => c.Name).ToList();
            var groups = replicateNames.ToDictionary(name => name,
                name => (replicateNames.IndexOf(name) / 2).ToString(CultureInfo.InvariantCulture));
            var annotatedGroups = GetAnnotatedReplicates(precursorPath).Select(i => i / 2).Distinct().ToList();
            AddReplicateAnnotation(groupAnnotation, groups);
            RunUI(() => SkylineWindow.GroupByReplicateAnnotation(groupAnnotation));
            WaitForPaneShowingSelection();
            RunUI(() =>
            {
                var pane = GetPane();
                Assert.AreEqual(0, pane.FindResultLocations(GetPointAboveBars(pane, annotatedGroups[0])).Count);
                Assert.AreNotEqual(0, pane.GetResultAnnotations(annotatedGroups[0]).Count);
                Assert.AreEqual(annotatedGroups.Count, GetMarkers(pane).Count);
                SummaryReplicateGraphPane.GroupByReplicateAnnotation = null;
                SkylineWindow.UpdatePeakAreaGraph();
            });
        }

        private void AddResultAnnotationDefs()
        {
            var targets = AnnotationDef.AnnotationTargetSet.OfValues(AnnotationDef.AnnotationTarget.precursor_result,
                AnnotationDef.AnnotationTarget.transition_result);
            var annotationDefs = new[]
            {
                new AnnotationDef(ANNOTATION_NAME, targets, AnnotationDef.AnnotationType.text, new string[0]),
                new AnnotationDef(FLAG_ANNOTATION_NAME, targets, AnnotationDef.AnnotationType.true_false, new string[0])
            };
            RunUI(() => SkylineWindow.ModifyDocument(@"Add result annotations", doc =>
                doc.ChangeSettings(doc.Settings.ChangeDataSettings(doc.Settings.DataSettings.ChangeAnnotationDefs(
                    ImmutableList.ValueOf(doc.Settings.DataSettings.AnnotationDefs.Concat(annotationDefs)))))));
        }

        private void AddReplicateAnnotation(string name, IDictionary<string, string> valuesByReplicate)
        {
            var annotationDef = new AnnotationDef(name,
                AnnotationDef.AnnotationTargetSet.Singleton(AnnotationDef.AnnotationTarget.replicate),
                AnnotationDef.AnnotationType.text, new string[0]);
            RunUI(() => SkylineWindow.ModifyDocument(@"Add replicate annotation", doc =>
            {
                var dataSettings = doc.Settings.DataSettings.ChangeAnnotationDefs(
                    ImmutableList.ValueOf(doc.Settings.DataSettings.AnnotationDefs.Append(annotationDef)));
                doc = doc.ChangeSettings(doc.Settings.ChangeDataSettings(dataSettings));
                var measuredResults = doc.MeasuredResults;
                var chromatograms = measuredResults.Chromatograms
                    .Select(c => c.ChangeAnnotations(c.Annotations.ChangeAnnotation(name, valuesByReplicate[c.Name])))
                    .ToArray();
                return doc.ChangeMeasuredResults(measuredResults.ChangeChromatograms(chromatograms));
            }));
        }

        /// <summary>
        /// Removes the result annotations of the precursor and its transitions, so the edits start from no markers.
        /// </summary>
        private void ClearResultAnnotations(IdentityPath precursorPath)
        {
            RunUI(() => SkylineWindow.ModifyDocument(@"Clear result annotations", doc =>
            {
                var nodeGroup = (TransitionGroupDocNode) doc.FindNode(precursorPath);
                var newTransitions = nodeGroup.Transitions.Select(nodeTran => (DocNode) nodeTran.ChangeResults(
                    ChangeChromInfos(nodeTran.Results, chromInfo => chromInfo.ChangeAnnotations(Annotations.EMPTY))));
                nodeGroup = (TransitionGroupDocNode) nodeGroup.ChangeChildren(newTransitions.ToList());
                nodeGroup = nodeGroup.ChangeResults(
                    ChangeChromInfos(nodeGroup.Results, chromInfo => chromInfo.ChangeAnnotations(Annotations.EMPTY)));
                return (SrmDocument) doc.ReplaceChild(precursorPath.Parent, nodeGroup);
            }));
            Assert.AreEqual(0, GetAnnotatedReplicates(precursorPath).Count);
            WaitForPaneShowingSelection();
            RunUI(() => Assert.AreEqual(0, GetMarkers(GetPane()).Count));
        }

        private static Results<T> ChangeChromInfos<T>(Results<T> results, Func<T, T> change) where T : ChromInfo
        {
            return new Results<T>(results
                .Select(list => list.IsEmpty ? list : new ChromInfoList<T>(list.Select(change).ToList()))
                .ToList());
        }

        /// <summary>
        /// Lists the replicates where the precursor or any of its transitions has a non-empty result annotation,
        /// read from the document rather than from the graph.
        /// </summary>
        private static ISet<int> GetAnnotatedReplicates(IdentityPath precursorPath)
        {
            var replicateCount = SkylineWindow.Document.MeasuredResults.Chromatograms.Count;
            return new HashSet<int>(Enumerable.Range(0, replicateCount)
                .Where(i => GetResultAnnotations(precursorPath, i).Any()));
        }

        private static IEnumerable<Annotations> GetResultAnnotations(IdentityPath precursorPath, int replicateIndex)
        {
            var nodeGroup = (TransitionGroupDocNode) SkylineWindow.Document.FindNode(precursorPath);
            return nodeGroup.GetSafeChromInfo(replicateIndex).Select(chromInfo => chromInfo.Annotations)
                .Concat(nodeGroup.Transitions.SelectMany(nodeTran =>
                    nodeTran.GetSafeChromInfo(replicateIndex).Select(chromInfo => chromInfo.Annotations)))
                .Where(annotations => !annotations.IsEmpty);
        }

        private static string GetTransitionNote(IdentityPath transitionPath, int replicateIndex)
        {
            var nodeTran = (TransitionDocNode) SkylineWindow.Document.FindNode(transitionPath);
            return nodeTran.Results[replicateIndex].Single(chromInfo => chromInfo.OptimizationStep == 0).Annotations.Note;
        }

        private static AreaReplicateGraphPane GetPane()
        {
            return (AreaReplicateGraphPane) SkylineWindow.GraphPeakArea.GraphControl.MasterPane[0];
        }

        private static IList<PolyObj> GetMarkers(AreaReplicateGraphPane pane)
        {
            return pane.GraphObjList.OfType<PolyObj>().ToList();
        }

        /// <summary>
        /// Chooses an item from the menu that a right-click at a point in the graph shows.
        /// </summary>
        private EditNoteDlg ShowEditNoteDlg(Func<AreaReplicateGraphPane, PointF> getPoint, string menuItemText)
        {
            return ShowDialog<EditNoteDlg>(() =>
            {
                using var menuStrip = new ContextMenuStrip();
                using var contextMenu = new PeakAreasContextMenu(SkylineWindow, SkylineWindow.GraphPeakArea);
                contextMenu.BuildAreaGraphMenu(menuStrip, Point.Round(getPoint(GetPane())));
                menuStrip.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == menuItemText).PerformClick();
            });
        }

        /// <summary>
        /// Moves the mouse to a point in the graph, and returns whether that filled in the tooltip.
        /// </summary>
        private static bool IsTipShownAt(AreaReplicateGraphPane pane, PointF point)
        {
            pane.ToolTip.ClearData();
            var location = Point.Round(point);
            pane.HandleMouseMoveEvent(SkylineWindow.GraphPeakArea.GraphControl,
                new MouseEventArgs(MouseButtons.None, 0, location.X, location.Y, 0));
            bool isShown = pane.ToolTip.TipTable?.Count > 0;
            pane.HandleMouseOutEvent(null, EventArgs.Empty);
            return isShown;
        }

        private static PointF GetPointAboveBars(AreaReplicateGraphPane pane, int replicateGroupIndex)
        {
            var columnCenter = pane.GeneralTransform(replicateGroupIndex + 1, 0, CoordType.AxisXYScale);
            return new PointF(columnCenter.X, pane.Chart.Rect.Top + 1);
        }

        /// <summary>
        /// Returns the middle of the tallest transition bar of a stacked replicate column, because others
        /// may be less than a pixel high.
        /// </summary>
        private static PointF GetPointInTallestBar(AreaReplicateGraphPane pane, int replicateGroupIndex)
        {
            Assert.AreEqual(BarType.Stack, pane.BarSettings.Type);
            var areas = pane.CurveList.OfType<BarItem>().Select(bar => bar.Points[replicateGroupIndex].Y).ToList();
            var tallest = areas.IndexOf(areas.Max());
            return pane.GeneralTransform(replicateGroupIndex + 1, areas.Take(tallest).Sum() + areas[tallest] / 2,
                CoordType.AxisXYScale);
        }

        private static int FindTallestReplicate()
        {
            int replicateIndex = -1;
            RunUI(() =>
            {
                var bars = GetPane().CurveList.OfType<BarItem>().ToList();
                replicateIndex = Enumerable.Range(0, bars[0].Points.Count)
                    .OrderByDescending(i => bars.Sum(bar => bar.Points[i].Y)).First();
            });
            return replicateIndex;
        }

        private static string GetTipLines(AreaReplicateGraphPane pane, int replicateGroupIndex)
        {
            pane.PopulateTooltip(replicateGroupIndex, pane.CurveList.OfType<BarItem>().First());
            return TextUtil.LineSeparate(pane.ToolTip.TipLines);
        }

        private static string TipLine(string caption, string value)
        {
            return TextUtil.AppendColon(caption) + TextUtil.SEPARATOR_TSV_STR + value;
        }

        private static void SetAnnotationValue(EditNoteDlg editNoteDlg, string annotationName, object value)
        {
            var row = Enumerable.Range(0, editNoteDlg.DataGridView.Rows.Count)
                .Select(i => editNoteDlg.DataGridView.Rows[i])
                .First(r => Equals(annotationName, r.Cells[0].Value));
            row.Cells[1].Value = value;
        }

        /// <summary>
        /// Waits for the peak area pane to draw the selected precursor in the current document.
        /// </summary>
        private void WaitForPaneShowingSelection()
        {
            WaitForGraphs();
            WaitForConditionUI(() =>
            {
                var panes = SkylineWindow.GraphPeakArea?.GraphControl.MasterPane.PaneList;
                if (panes == null || panes.Count == 0 || !(panes[0] is AreaReplicateGraphPane pane))
                    return false;
                var selected = SkylineWindow.SequenceTree.GetNodeOfType<TransitionGroupTreeNode>()?.DocNode;
                return selected != null && ReferenceEquals(pane.ParentGroupNode, selected) &&
                       !SkylineWindow.IsGraphUpdatePending;
            }, () => @"Peak area pane did not catch up to the selected precursor.");
        }
    }
}
