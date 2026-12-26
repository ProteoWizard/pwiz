/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2020 University of Washington - Seattle, WA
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
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using pwiz.Common.Collections;
using pwiz.Common.DataAnalysis.Clustering;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Clustering;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Clustering;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util.Extensions;
using ZedGraph;

namespace pwiz.Skyline.Controls.Clustering
{
    public partial class PcaPlot : DataboundGraph
    {
        private PcaPlotData _data;
        private bool _inUpdateControls;
        private readonly PcaCalculator _calculator;
        private PcaChoice _pcaChoice = PcaChoice.EMPTY;
        public PcaPlot()
        {
            InitializeComponent();
            _calculator = new PcaCalculator(this);
            Localizer = SkylineDataSchema.GetLocalizedSchemaLocalizer();
        }

        public ClusterInput ClusterInput
        {
            get
            {
                return _calculator.Input;
            }
            set
            {
                _calculator.Input = value;
            }
        }

        public Clusterer Clusterer
        {
            get
            {
                return _calculator.Results?.Item1;
            }
        }

        public ReportColorScheme ColorScheme
        {
            get
            {
                return _calculator.Results.Item2;
            }
        }

        public override ZedGraphControl GraphControl => zedGraphControl1;

        public DataSchemaLocalizer Localizer { get; }

        public void UpdateControls()
        {
            bool wasInUpdateControls = _inUpdateControls;
            try
            {
                _inUpdateControls = true;
                _data = Clusterer == null ? null : new PcaPlotData(Clusterer, ColorScheme, Localizer);
                comboDataset.Items.Clear();
                var dataSets = _data?.DataSets ?? ImmutableList.Empty<PcaPlotData.DataSet>();
                foreach (var dataSet in dataSets)
                {
                    comboDataset.Items.Add(dataSet.Caption);
                }

                if (dataSets.Any())
                {
                    if (PcaChoiceValue.DataSetIndex < dataSets.Count)
                    {
                        comboDataset.SelectedIndex = PcaChoiceValue.DataSetIndex;
                    }
                    else
                    {
                        comboDataset.SelectedIndex = 0;
                    }
                }
                UpdateGraph();
            }
            finally
            {
                _inUpdateControls = wasInUpdateControls;
            }

        }

        public void UpdateGraph()
        {
            if (_data == null || _pcaChoice.DataSetIndex < 0 || _pcaChoice.DataSetIndex >= _data.DataSets.Count)
            {
                return;
            }
            UpdateTitle(Resources.PcaPlot_RefreshData_PCA_Plot);
            var dataSet = _data.DataSets[_pcaChoice.DataSetIndex];
            List<SymbolType> symbolTypes = new List<SymbolType>()
            {
                SymbolType.Square,
                SymbolType.Diamond,
                SymbolType.Triangle,
                SymbolType.Circle,
                SymbolType.XCross,
                SymbolType.Plus,
                SymbolType.Star,
                SymbolType.TriangleDown,
                SymbolType.HDash,
                SymbolType.VDash
            };

            zedGraphControl1.GraphPane.CurveList.Clear();
            int numberOfDimensions = _data.GetDimensionCount(dataSet);
            _pcaChoice = _pcaChoice.ConstrainComponents(numberOfDimensions);
            var pointLists = _data.GetPoints(dataSet, _pcaChoice.XComponent, _pcaChoice.YComponent);
            string graphTitle;
            if (dataSet.SeriesGroup == null)
            {
                graphTitle = ClusteringResources.PcaPlot_UpdateGraph_PCA_on_rows;
            }
            else
            {
                graphTitle = TextUtil.SpaceSeparate(dataSet.ValueCaptions);
                var rowHeaderCaptions = _data.GetRowHeaderCaptions(Localizer).ToList();
                if (rowHeaderCaptions.Any())
                {
                    graphTitle += ClusteringResources.PcaPlot_UpdateGraph__Across_ + TextUtil.SpaceSeparate(rowHeaderCaptions);
                }
            }
            numericUpDownYAxis.Maximum = numericUpDownXAxis.Maximum = numberOfDimensions;
            numericUpDownXAxis.Value = _pcaChoice.XComponent + 1;
            numericUpDownYAxis.Value = _pcaChoice.YComponent + 1;

            const int symbolHeaderLevel = 0;
            const int colorHeaderLevel = 1;
            var symbolObjects = new List<object>();
            foreach (var key in pointLists.Keys)
            {
                if (key.Count > symbolHeaderLevel)
                {
                    symbolObjects.Add(key[symbolHeaderLevel]);
                }
            }
            symbolObjects.Sort(CollectionUtil.ColumnValueComparer);

            foreach (var entry in pointLists)
            {
                var label = TextUtil.SpaceSeparate(entry.Key.Select(headerLevel => (headerLevel.Value ?? string.Empty).ToString()));
                SymbolType symbolType = SymbolType.Circle;
                if (entry.Key.Count > symbolHeaderLevel)
                {
                    symbolType = symbolTypes[symbolObjects.IndexOf(entry.Key[symbolHeaderLevel]) % symbolTypes.Count];
                }
                Color color = Color.Black;
                if (entry.Key.Count > colorHeaderLevel)
                {
                    color = entry.Key[colorHeaderLevel].Color;
                }

                var pointPairList = new PointPairList();
                foreach (var point in entry.Value)
                {
                    pointPairList.Add(new PointPair(point.X, point.Y) { Tag = point.PointInfo });
                }
                var lineItem = new LineItem(label, pointPairList, color, symbolType)
                {
                    Tag = entry.Key
                };
                lineItem.Symbol.Fill = new Fill(color);
                lineItem.Line.IsVisible = false;
                zedGraphControl1.GraphPane.CurveList.Add(lineItem);
            }

            zedGraphControl1.GraphPane.Title.Text = graphTitle;
            zedGraphControl1.GraphPane.XAxis.Title.Text = string.Format(ClusteringResources.PcaPlot_UpdateGraph_Principal_Component__0_, _pcaChoice.XComponent + 1);
            zedGraphControl1.GraphPane.YAxis.Title.Text = string.Format(ClusteringResources.PcaPlot_UpdateGraph_Principal_Component__0_, _pcaChoice.YComponent + 1);
            zedGraphControl1.GraphPane.Legend.IsVisible = zedGraphControl1.GraphPane.CurveList.Count < 16;
            zedGraphControl1.GraphPane.AxisChange();
            zedGraphControl1.Invalidate();
        }

        public PcaChoice PcaChoiceValue
        {
            get
            {
                return _pcaChoice;
            }
            set
            {
                _pcaChoice = value;
                UpdateControls();
            }
        }

        private void numericUpDownX_ValueChanged(object sender, EventArgs e)
        {
            if (_inUpdateControls)
            {
                return;
            }

            PcaChoiceValue = PcaChoiceValue.ChangeXComponent((int) numericUpDownXAxis.Value - 1);
        }
        private void numericUpDownY_ValueChanged(object sender, EventArgs e)
        {
            if (_inUpdateControls)
            {
                return;
            }

            PcaChoiceValue = PcaChoiceValue.ChangeYComponent((int) numericUpDownYAxis.Value - 1);
        }

        private void comboDataset_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_inUpdateControls)
            {
                return;
            }

            PcaChoiceValue = PcaChoiceValue.ChangeDataSetIndex(comboDataset.SelectedIndex);
        }

        private bool zedGraphControl1_MouseDownEvent(ZedGraphControl sender, MouseEventArgs e)
        {
            var pointInfo = PointInfoFromMousePoint(e.Location);
            if (pointInfo?.IdentityPath == null && pointInfo?.ReplicateName == null)
            {
                return false;
            }
            SkylineWindow?.SelectPathAndReplicate(pointInfo.IdentityPath, pointInfo.ReplicateName);
            return true;
        }

        private PcaPlotData.PointInfo PointInfoFromMousePoint(Point point)
        {
            if (!zedGraphControl1.GraphPane.FindNearestPoint(point, out CurveItem nearestCurve, out int iNearest))
            {
                return null;
            }

            if (iNearest < 0 || iNearest >= nearestCurve.Points.Count)
            {
                return null;
            }

            var pointInfo = nearestCurve.Points[iNearest].Tag as PcaPlotData.PointInfo;
            return pointInfo;
        }

        private bool zedGraphControl1_MouseMoveEvent(ZedGraphControl sender, MouseEventArgs e)
        {
            var pointInfo = PointInfoFromMousePoint(e.Location);
            if (pointInfo?.IdentityPath == null && pointInfo?.ReplicateName == null)
            {
                return false;
            }

            sender.Cursor = Cursors.Hand;
            return true;
        }

        public override void RefreshData()
        {
            ClusterInput = DataboundGridControl?.CreateClusterInput() ?? ClusterInput;
            UpdateTitle(Resources.PcaPlot_RefreshData_PCA_Plot);
        }

        public override bool IsComplete
        {
            get
            {
                return base.IsComplete && _calculator.IsComplete;
            }
        }

        private class PcaCalculator : BoundGraphDataCalculator<ClusterInput, Tuple<Clusterer, ReportColorScheme>>
        {
            public PcaCalculator(PcaPlot pcaPlot) : base(CancellationToken.None, pcaPlot.zedGraphControl1)
            {
                PcaPlot = pcaPlot;
            }

            public PcaPlot PcaPlot
            {
                get;
            }

            protected override Tuple<Clusterer, ReportColorScheme> CalculateDataBoundResults(ClusterInput input, CancellationToken cancellationToken)
            {
                var resultsTuple = input.GetClusterResultsTuple(GetProgressHandler(cancellationToken));
                if (resultsTuple == null)
                {
                    return null;
                }

                var finalColorScheme = ReportColorScheme.FromClusteredResults(cancellationToken, resultsTuple.Item2);
                return Tuple.Create(resultsTuple.Item1, finalColorScheme);
            }

            protected override void ResultsAvailable()
            {
                PcaPlot.UpdateControls();
            }
        }

        public override PersistentString RestoreFromViewFile(SkylineWindow skylineWindow, PersistentString persistentString)
        {
            persistentString = base.RestoreFromViewFile(skylineWindow, persistentString);
            if (persistentString.Parts.Count >= 1)
            {
                PcaChoiceValue = PcaChoice.ParsePersistentString(persistentString.Parts[0]) ?? PcaChoice.EMPTY;
                persistentString = persistentString.Skip(1);
            }

            return persistentString;
        }

        protected override string GetPersistentString()
        {
            return PersistentString.Parse(base.GetPersistentString())
                .Append(PcaChoiceValue.ToPersistentStringPart())
                .ToString();
        }
    }
}
