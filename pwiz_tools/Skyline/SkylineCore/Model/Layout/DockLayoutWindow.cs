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
using System.Linq;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.Layout
{
    /// <summary>The kinds of window a ".sky.view" file can name.</summary>
    public enum DockLayoutWindowType
    {
        Unknown,
        Targets,
        Files,
        Spectrum,
        Chromatogram,
        FullScan,
        RetentionTimes,
        PeakAreas,
        MassErrors,
        Detections,
        ResultsGrid,
        CandidatePeaks,
        DocumentGrid,
        Calibration,
        AuditLog,
        List,
        Immediate,
        FindResults,
        FoldChangeGrid,
        FoldChangeBarGraph,
        FoldChangeVolcanoPlot,
        HeatMap,
        Pca
    }

    /// <summary>
    /// Which window a window layout's persist string names: its kind, the replicate, list or group comparison
    /// it shows, and for a summary graph its graph type. The persist strings are the names of the classes of
    /// Skyline's windows, followed by '|' and what each window keeps, so they stay the same in every version.
    /// </summary>
    public class DockLayoutWindow
    {
        private const string CONTROLS = @"pwiz.Skyline.Controls."; // Persisted name, not a reference to UI code
        private const string GRAPHS = CONTROLS + @"Graphs.";
        private const string DATABINDING = CONTROLS + @"Databinding.";
        private const string GROUP_COMPARISON = CONTROLS + @"GroupComparison.";
        private const string CLUSTERING = CONTROLS + @"Clustering.";

        public const string SEQUENCE_TREE_FORM = CONTROLS + @"SequenceTreeForm";
        public const string FILES_TREE_FORM = CONTROLS + @"FilesTree.FilesTreeForm";
        public const string GRAPH_SPECTRUM = GRAPHS + @"GraphSpectrum";
        public const string GRAPH_CHROMATOGRAM = GRAPHS + @"GraphChromatogram";
        public const string GRAPH_FULL_SCAN = GRAPHS + @"GraphFullScan";
        public const string GRAPH_SUMMARY = GRAPHS + @"GraphSummary";
        public const string RESULTS_GRID_FORM = CONTROLS + @"ResultsGridForm";
        public const string LIVE_RESULTS_GRID = DATABINDING + @"LiveResultsGrid";
        public const string CANDIDATE_PEAK_FORM = DATABINDING + @"CandidatePeakForm";
        public const string DOCUMENT_GRID_FORM = DATABINDING + @"DocumentGridForm";
        public const string CALIBRATION_FORM = GRAPHS + @"Calibration.CalibrationForm";
        public const string AUDIT_LOG_FORM = CONTROLS + @"AuditLog.AuditLogForm";
        public const string LIST_GRID_FORM = CONTROLS + @"Lists.ListGridForm";
        public const string IMMEDIATE_WINDOW = CONTROLS + @"ImmediateWindow";
        public const string FIND_RESULTS_FORM = CONTROLS + @"FindResultsForm";
        public const string FOLD_CHANGE_GRID = GROUP_COMPARISON + @"FoldChangeGrid";
        public const string FOLD_CHANGE_BAR_GRAPH = GROUP_COMPARISON + @"FoldChangeBarGraph";
        public const string FOLD_CHANGE_VOLCANO_PLOT = GROUP_COMPARISON + @"FoldChangeVolcanoPlot";
        public const string HEAT_MAP_GRAPH = CLUSTERING + @"HeatMapGraph";
        public const string PCA_PLOT = CLUSTERING + @"PcaPlot";

        // The names of the summary graph controllers, the second part of a summary graph's persist string
        public const string RT_GRAPH_CONTROLLER = @"RTGraphController";
        public const string AREA_GRAPH_CONTROLLER = @"AreaGraphController";
        public const string MASS_ERROR_GRAPH_CONTROLLER = @"MassErrorGraphController";
        public const string DETECTIONS_GRAPH_CONTROLLER = @"DetectionsGraphController";

        // Persist strings of retention time and peak area graphs from before the summary graphs
        private const string LEGACY_GRAPH_RETENTION_TIME = @"Skyline.Controls.GraphRetentionTime";
        private const string LEGACY_GRAPH_PEAK_AREA = @"Skyline.Controls.GraphPeakArea";

        /// <summary>
        /// The token at the end of the targets tree's persist string that says the layout was saved by a version of
        /// Skyline with the Files tree, so the Files tree is not added behind the targets tree.
        /// </summary>
        public const string FILES_TREE_SHOWN_ONCE_TOKEN = @"FilesTreeShownOnce";

        private DockLayoutWindow(DockLayoutWindowType type, string persistString, string name, GraphTypeSummary? graphType)
        {
            Type = type;
            PersistString = persistString;
            Name = name;
            GraphType = graphType;
        }

        public DockLayoutWindowType Type { get; }

        /// <summary>The persist string, with what the window keeps beyond what this names.</summary>
        public string PersistString { get; }

        /// <summary>The replicate of a chromatogram graph, the list of a list grid, or the group comparison of a fold change window.</summary>
        public string Name { get; }

        /// <summary>
        /// The graph type of a retention time, peak area, mass error or detections graph, or null for one saved without one,
        /// which shows the graph type last chosen.
        /// </summary>
        public GraphTypeSummary? GraphType { get; }

        public bool IsSummaryGraph => Type == DockLayoutWindowType.RetentionTimes || Type == DockLayoutWindowType.PeakAreas ||
                                      Type == DockLayoutWindowType.MassErrors || Type == DockLayoutWindowType.Detections;

        /// <summary>
        /// The parts after the class name of the persist string, with the escaping <see cref="PersistentString"/>
        /// removed. For the targets and Files trees, the tree state; for a summary graph, the controller, the
        /// graph type and any label layout.
        /// </summary>
        public PersistentString Details => PersistentString.Parse(PersistString).Skip(1);

        /// <summary>
        /// The targets tree, without the expansion and selection of its nodes: Skyline shows it with no node expanded.
        /// </summary>
        public static DockLayoutWindow Targets()
        {
            return Targets(null);
        }

        /// <summary>
        /// The targets tree with the expansion, selection and top node of <paramref name="treeState"/>, in the text
        /// <see cref="TreeStateFormat"/> describes, or none when it is null.
        /// </summary>
        public static DockLayoutWindow Targets(string treeState)
        {
            string persistString = SEQUENCE_TREE_FORM + PersistentString.SEPARATOR;
            if (treeState != null)
                persistString += treeState + PersistentString.SEPARATOR;
            return new DockLayoutWindow(DockLayoutWindowType.Targets, persistString + FILES_TREE_SHOWN_ONCE_TOKEN, null, null);
        }

        /// <summary>
        /// For the targets tree, the expansion, selection and top node of its nodes, in the text
        /// <see cref="TreeStateFormat"/> describes; otherwise, or when the persist string has none, null.
        /// </summary>
        public string TreeState
        {
            get
            {
                if (Type != DockLayoutWindowType.Targets)
                    return null;
                var parts = PersistString.Split(PersistentString.SEPARATOR);
                if (parts.Length < 4)
                    return null;
                return string.Join(PersistentString.SEPARATOR.ToString(), parts.Skip(1).Take(3));
            }
        }

        public static DockLayoutWindow Chromatogram(string replicateName)
        {
            return new DockLayoutWindow(DockLayoutWindowType.Chromatogram,
                PersistentString.FromParts(GRAPH_CHROMATOGRAM).Append(replicateName).ToString(), replicateName, null);
        }

        public static DockLayoutWindow List(string listName)
        {
            return new DockLayoutWindow(DockLayoutWindowType.List,
                PersistentString.FromParts(LIST_GRID_FORM).Append(listName).ToString(), listName, null);
        }

        /// <summary>A heat map or PCA plot of the rows of the grid <paramref name="ownerGrid"/>.</summary>
        public static DockLayoutWindow DataboundGraph(DockLayoutWindowType type, DataGridId ownerGrid)
        {
            string className = type switch
            {
                DockLayoutWindowType.HeatMap => HEAT_MAP_GRAPH,
                DockLayoutWindowType.Pca => PCA_PLOT,
                _ => throw new ArgumentException(type.ToString())
            };
            return new DockLayoutWindow(type,
                PersistentString.FromParts(className).Concat(ownerGrid.ToPersistedString()).ToString(), null, null);
        }

        /// <summary>For a heat map or PCA plot, the grid whose rows it shows, or null when its persist string has none.</summary>
        public DataGridId OwnerGrid
        {
            get
            {
                if (Type != DockLayoutWindowType.HeatMap && Type != DockLayoutWindowType.Pca)
                    return null;
                return DataGridId.FromPersistentString(Details, out _);
            }
        }

        /// <summary>A fold change grid, bar graph or volcano plot of a group comparison.</summary>
        public static DockLayoutWindow FoldChange(DockLayoutWindowType type, string groupComparisonName)
        {
            string className = type switch
            {
                DockLayoutWindowType.FoldChangeGrid => FOLD_CHANGE_GRID,
                DockLayoutWindowType.FoldChangeBarGraph => FOLD_CHANGE_BAR_GRAPH,
                DockLayoutWindowType.FoldChangeVolcanoPlot => FOLD_CHANGE_VOLCANO_PLOT,
                _ => throw new ArgumentException(type.ToString())
            };
            return new DockLayoutWindow(type, className + PersistentString.SEPARATOR + Uri.EscapeDataString(groupComparisonName),
                groupComparisonName, null);
        }

        /// <summary>
        /// A retention time, peak area, mass error or detections graph of a graph type, with the label layout
        /// <see cref="SummaryLabelLayout"/> reads back, when there is one.
        /// </summary>
        public static DockLayoutWindow SummaryGraph(DockLayoutWindowType type, GraphTypeSummary graphType, string labelLayout = null)
        {
            string controller = type switch
            {
                DockLayoutWindowType.RetentionTimes => RT_GRAPH_CONTROLLER,
                DockLayoutWindowType.PeakAreas => AREA_GRAPH_CONTROLLER,
                DockLayoutWindowType.MassErrors => MASS_ERROR_GRAPH_CONTROLLER,
                DockLayoutWindowType.Detections => DETECTIONS_GRAPH_CONTROLLER,
                _ => throw new ArgumentException(type.ToString())
            };
            string persistString = string.Join(PersistentString.SEPARATOR.ToString(), GRAPH_SUMMARY, controller, graphType);
            if (labelLayout != null)
                persistString += PersistentString.SEPARATOR + TextUtil.EscapePipe(labelLayout);
            return new DockLayoutWindow(type, persistString, null, graphType);
        }

        /// <summary>A window that keeps nothing but its kind.</summary>
        public static DockLayoutWindow Simple(DockLayoutWindowType type)
        {
            string className = type switch
            {
                DockLayoutWindowType.Files => FILES_TREE_FORM,
                DockLayoutWindowType.Spectrum => GRAPH_SPECTRUM,
                DockLayoutWindowType.FullScan => GRAPH_FULL_SCAN,
                DockLayoutWindowType.ResultsGrid => LIVE_RESULTS_GRID,
                DockLayoutWindowType.CandidatePeaks => CANDIDATE_PEAK_FORM,
                DockLayoutWindowType.DocumentGrid => DOCUMENT_GRID_FORM,
                DockLayoutWindowType.Calibration => CALIBRATION_FORM,
                DockLayoutWindowType.AuditLog => AUDIT_LOG_FORM,
                DockLayoutWindowType.Immediate => IMMEDIATE_WINDOW,
                DockLayoutWindowType.FindResults => FIND_RESULTS_FORM,
                _ => throw new ArgumentException(type.ToString())
            };
            return new DockLayoutWindow(type, className, null, null);
        }

        /// <summary>The window a persist string names; one of a kind this does not know is <see cref="DockLayoutWindowType.Unknown"/>.</summary>
        public static DockLayoutWindow Parse(string persistString)
        {
            persistString ??= string.Empty;
            var parts = persistString.Split(PersistentString.SEPARATOR);
            string className = parts[0];
            DockLayoutWindow Of(DockLayoutWindowType type, string name = null, GraphTypeSummary? graphType = null)
            {
                return new DockLayoutWindow(type, persistString, name, graphType);
            }
            string SecondPart()
            {
                return PersistentString.Parse(persistString).Parts.Skip(1).FirstOrDefault();
            }

            switch (className)
            {
                case SEQUENCE_TREE_FORM:
                    return Of(DockLayoutWindowType.Targets);
                case FILES_TREE_FORM:
                    return Of(DockLayoutWindowType.Files);
                case GRAPH_SPECTRUM:
                    return Of(DockLayoutWindowType.Spectrum);
                case GRAPH_FULL_SCAN:
                    return Of(DockLayoutWindowType.FullScan);
                case GRAPH_CHROMATOGRAM:
                    return Of(DockLayoutWindowType.Chromatogram, SecondPart());
                case RESULTS_GRID_FORM:
                case LIVE_RESULTS_GRID:
                    return Of(DockLayoutWindowType.ResultsGrid);
                case CANDIDATE_PEAK_FORM:
                    return Of(DockLayoutWindowType.CandidatePeaks);
                case DOCUMENT_GRID_FORM:
                    return Of(DockLayoutWindowType.DocumentGrid);
                case CALIBRATION_FORM:
                    return Of(DockLayoutWindowType.Calibration);
                case AUDIT_LOG_FORM:
                    return Of(DockLayoutWindowType.AuditLog);
                case LIST_GRID_FORM:
                    return Of(DockLayoutWindowType.List, SecondPart());
                case IMMEDIATE_WINDOW:
                    return Of(DockLayoutWindowType.Immediate);
                case FIND_RESULTS_FORM:
                    return Of(DockLayoutWindowType.FindResults);
                case FOLD_CHANGE_GRID:
                    return Of(DockLayoutWindowType.FoldChangeGrid, SecondPart());
                case FOLD_CHANGE_BAR_GRAPH:
                    return Of(DockLayoutWindowType.FoldChangeBarGraph, SecondPart());
                case FOLD_CHANGE_VOLCANO_PLOT:
                    return Of(DockLayoutWindowType.FoldChangeVolcanoPlot, SecondPart());
                case HEAT_MAP_GRAPH:
                    return Of(DockLayoutWindowType.HeatMap);
                case PCA_PLOT:
                    return Of(DockLayoutWindowType.Pca);
                case GRAPH_SUMMARY:
                {
                    var type = parts.Length > 1 ? GetSummaryGraphType(parts[1]) : DockLayoutWindowType.Unknown;
                    if (type == DockLayoutWindowType.Unknown)
                        return Of(type);
                    GraphTypeSummary? graphType = null;
                    if (parts.Length > 2)
                        graphType = Helpers.ParseEnum(parts[2], GraphTypeSummary.invalid);
                    return Of(type, null, graphType);
                }
            }
            if (persistString.EndsWith(LEGACY_GRAPH_RETENTION_TIME))
                return Of(DockLayoutWindowType.RetentionTimes);
            if (persistString.EndsWith(LEGACY_GRAPH_PEAK_AREA))
                return Of(DockLayoutWindowType.PeakAreas);
            return Of(DockLayoutWindowType.Unknown);
        }

        private static DockLayoutWindowType GetSummaryGraphType(string controller)
        {
            switch (controller)
            {
                case RT_GRAPH_CONTROLLER:
                    return DockLayoutWindowType.RetentionTimes;
                case AREA_GRAPH_CONTROLLER:
                    return DockLayoutWindowType.PeakAreas;
                case MASS_ERROR_GRAPH_CONTROLLER:
                    return DockLayoutWindowType.MassErrors;
                case DETECTIONS_GRAPH_CONTROLLER:
                    return DockLayoutWindowType.Detections;
                default:
                    return DockLayoutWindowType.Unknown;
            }
        }

        /// <summary>
        /// The label layout a summary graph keeps after its graph type, as the relative abundance graph's label positions, or null.
        /// </summary>
        public string SummaryLabelLayout
        {
            get
            {
                if (!IsSummaryGraph)
                    return null;
                var parts = PersistString.Split(PersistentString.SEPARATOR);
                return parts.Length > 3 ? TextUtil.UnescapePipe(parts[3]) : null;
            }
        }

        /// <summary>
        /// Whether the targets tree's persist string comes from a version of Skyline before the Files tree, which then
        /// shows the Files tree behind the targets tree.
        /// </summary>
        public bool PredatesFilesTree => Type == DockLayoutWindowType.Targets &&
                                         !PersistString.EndsWith(PersistentString.SEPARATOR + FILES_TREE_SHOWN_ONCE_TOKEN);

        public override string ToString()
        {
            return PersistString;
        }
    }
}
