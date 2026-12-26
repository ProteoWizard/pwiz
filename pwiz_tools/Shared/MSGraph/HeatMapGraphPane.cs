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
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using pwiz.Common.Graph;
using ZedGraph;

namespace pwiz.MSGraph
{
    /// <summary>
    /// A graph pane optimized for showing large heat maps using dynamically filtered data.
    /// </summary>
    public class HeatMapGraphPane : MSGraphPane
    {
        public bool ShowHeatMap { get; set; }
        public int MinDotRadius { get; set; }
        public int MaxDotRadius { get; set; }

        protected HeatMapData _heatMapData;
        private float _yMin;
        private float _yMax;

        public override void SetScale(Graphics g)
        {
            if (!ShowHeatMap || _heatMapData == null)
            {
                base.SetScale(g);
                return;
            }
            GraphHeatMap(this,_heatMapData,MaxDotRadius,MinDotRadius,_yMin,_yMax,true,0);
            // GraphHeatMap may early-return without populating CurveList if cell dimensions
            // are degenerate (e.g. axis Min == Max because the data range collapsed). In
            // that case, fall back to base.SetScale so the axes still get drawn instead
            // of leaving an entirely blank graph.
            if (CurveList.Count == 0)
                base.SetScale(g);
        }

        public static void GraphHeatMap(GraphPane graphPane, HeatMapData heatMapData, int maxDotRadius, int minDotRadius, float yMin, float yMax, bool logScale, int cutoff)
        {
            graphPane.CurveList.Clear();
            graphPane.XAxis.Scale.SetupScaleData(graphPane, graphPane.XAxis);
            graphPane.YAxis.Scale.SetupScaleData(graphPane, graphPane.YAxis);
            double cellWidth = Math.Abs(graphPane.XAxis.Scale.ReverseTransform(minDotRadius) - graphPane.XAxis.Scale.ReverseTransform(0));
            double cellHeight = Math.Abs(graphPane.YAxis.Scale.ReverseTransform(minDotRadius) - graphPane.YAxis.Scale.ReverseTransform(0));
            if (cellWidth <= 0 || double.IsNaN(cellWidth) || cellHeight <= 0 || double.IsNaN(cellHeight))
                return;

            var series = heatMapData.GetSeries(
                graphPane.XAxis.Scale.Min,
                graphPane.XAxis.Scale.Max,
                Math.Min(graphPane.YAxis.Scale.Min, yMin),
                Math.Max(graphPane.YAxis.Scale.Max, yMax),
                cellWidth, cellHeight, minDotRadius, maxDotRadius, logScale, cutoff);
            foreach (var oneColor in series)
            {
                var curve = new LineItem(oneColor.Label ?? string.Empty)
                {
                    Line = new Line { IsVisible = false },
                    Symbol = new Symbol
                    {
                        Border = new Border { IsVisible = false },
                        Size = oneColor.DotRadius,
                        Fill = new Fill(Color.FromArgb(oneColor.Argb)),
                        Type = SymbolType.Circle,
                        IsAntiAlias = true
                    },
                    Tag = oneColor.Points.Select(point => point.Tag).ToList()
                };
                foreach (var point in oneColor.Points)
                    curve.AddPoint(point.Point.X, point.Point.Y);
                if (oneColor.Label != null)
                    curve.LegendGroupName = heatMapData.ZAxisName;
                graphPane.CurveList.Insert(0, curve);
            }
        }

        public void SetPoints(HeatMapData heatMapData, double yMin, double yMax)
        {
            _heatMapData = heatMapData;
            _yMin = (float) yMin;
            _yMax = (float) Math.Min(yMax, float.MaxValue);
        }
    }
}
