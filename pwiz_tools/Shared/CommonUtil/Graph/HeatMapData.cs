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
using System.Linq;

namespace pwiz.Common.Graph
{
    /// <summary>
    /// Optimize display of heat map data using a recursive quad-tree subdivision of the
    /// data. This allows us to identify the highest intensity sample that falls within
    /// any cell of the quad-tree. Cells are recursively refined to display at any resolution/
    /// fidelity the user wants.
    /// </summary>
    public class HeatMapData
    {
        private readonly Cell _cell;
        private List<KeyValuePair<float, double>> _plotY2D;
        public string ZAxisName { get; private set; }

        /// <summary>
        /// 1D projection: for each Y bin, the summed intensity across all X values.
        /// Computed lazily on first access from the underlying quad-tree points.
        /// </summary>
        public List<KeyValuePair<float, double>> PlotY2D
        {
            get { return _plotY2D ?? (_plotY2D = ComputePlotY2D(_cell.GetAllPoints())); }
        }

        public class TaggedPoint3D
        {
            public Point3D Point { get; private set; }
            public object Tag { get; private set; }

            public TaggedPoint3D(Point3D point, object tag)
            {
                Point = point;
                Tag = tag;
            }

            public override string ToString() // For ease of debugging
            {
                return string.Format(@"{0} tag={1}", Point, Tag);
            }
        }

        /// <summary>
        /// Construct the quad-tree from a given list of 3D data points.
        /// </summary>
        public HeatMapData(List<Point3D> points, string zAxisName = null)
        {
            var tagged = points.Select(p => new TaggedPoint3D(p, null)).ToList();
            _cell = new Cell(tagged);
            ZAxisName = zAxisName;
        }

        public HeatMapData(List<TaggedPoint3D> points, string zAxisName = null)
        {
            _cell = new Cell(points);
            ZAxisName = zAxisName;
        }

        private static List<KeyValuePair<float, double>> ComputePlotY2D(IEnumerable<TaggedPoint3D> points)
        {
            var y2D = new Dictionary<float, double>();
            foreach (var point in points)
            {
                if (point.Point != null && point.Point.Z > 0)
                {
                    y2D.TryGetValue(point.Point.Y, out var sum);
                    y2D[point.Point.Y] = sum + point.Point.Z;
                }
            }
            return y2D.OrderBy(p => p.Key).ToList();
        }

        /// <summary>
        /// Return the point with the maximum intensity in the whole list.
        /// </summary>
        public TaggedPoint3D MaxPoint
        {
            get { return _cell.MaxPoint; }
        }

        /// <summary>
        /// Return a list of points that falls within the given x and y range for a cell size
        /// that has been recursively refined to be smaller than the given cell dimensions.
        /// </summary>
        public List<TaggedPoint3D> GetPoints(double xMin, double xMax, double yMin, double yMax, double cellWidth, double cellHeight)
        {
            var points = new List<TaggedPoint3D>(5000);
            _cell.GetPoints((float) xMin, (float) xMax, (float) yMin, (float) yMax, (float) cellWidth, (float) cellHeight, points);
            return points;
        }

        /// <summary>
        /// The points to draw in the given range, at most one per cell of the given size, divided among the colors
        /// of a heat map from the least intense to the most. A color's dots grow with it from
        /// <paramref name="minDotRadius"/> to <paramref name="maxDotRadius"/>, and the colors that explain the scale
        /// have labels for a legend. Points of a color below <paramref name="cutoff"/> are left out.
        /// </summary>
        public IList<HeatMapSeries> GetSeries(double xMin, double xMax, double yMin, double yMax, double cellWidth, double cellHeight,
            int minDotRadius, int maxDotRadius, bool logScale, int cutoff)
        {
            // MaxPoint is null when no point has Z > 0 (HeatMapData.Cell only tracks Z > 0 points).
            // Bail out before dereferencing it below; the empty CurveList lets callers fall back to base scaling.
            if (MaxPoint == null)
                return Array.Empty<HeatMapSeries>();

            // Use log scale for heat intensity.
            // In discrete mode (few distinct Z values and variable dot sizes),
            // compress the scale so sizes stay in the smaller portion of the available range,
            // then remap colors back to the full range. When minDotRadius == maxDotRadius, sizes are
            // uniform and the discrete path is skipped (full color scale is used directly).
            int legendStep = HEAT_MAP_COLORS.Length / 4;
            bool isDiscrete = minDotRadius != maxDotRadius && MaxPoint.Point.Z <= legendStep;
            double maxZValue = logScale ? Math.Log(MaxPoint.Point.Z) : MaxPoint.Point.Z;

            // Guard against a degenerate maxZValue producing a non-finite or non-positive scale.
            // A log color scale assumes maxZ >= 1 (Math.Log >= 0): Math.Log(1) = 0 divides by zero,
            // and Math.Log of a Z in (0,1) is negative -- both must fall back to a valid positive
            // scale. Clamping maxZValue here (not just scale below) keeps fullScale/scale positive.
            if (maxZValue <= 0 || double.IsNaN(maxZValue) || double.IsInfinity(maxZValue))
            {
                maxZValue = 1.0;
            }

            double fullScale = (HEAT_MAP_COLORS.Length - 1.0) / maxZValue;
            double scale = isDiscrete
                ? Math.Min(legendStep, fullScale)
                : fullScale;

            // Ensure scale is finite and positive to avoid division by zero in legend calculations
            if (double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0)
            {
                scale = 1.0;
            }

            // Create series for each intensity color (legend labels assigned after data is loaded).
            var series = new HeatMapSeries[HEAT_MAP_COLORS.Length];
            for (int i = 0; i < series.Length; i++) {
                var color = HEAT_MAP_COLORS[i];
                series[i] = new HeatMapSeries(color,
                    (int)(minDotRadius + i / (double)(series.Length - 1) * (maxDotRadius - minDotRadius)));
            }

            // Get points within bounds of graph/filter, with density appropriate for the current display resolution.
            var points = GetPoints(xMin, xMax, yMin, yMax, cellWidth, cellHeight);

            var usedIntensities = new HashSet<int>();
            foreach (var heatPoint in points) {
                // HeatMapData cells only retain Z > 0 points, but guard defensively so a log
                // scale never hits Math.Log(0) = -Infinity
                if (heatPoint.Point.Z <= 0)
                    continue;
                // A log scale produces a better visual display.
                double intensityValue = (logScale ? Math.Log(heatPoint.Point.Z) : heatPoint.Point.Z) * scale;
                int intensity = Math.Max(0, Math.Min((int)intensityValue, series.Length - 1));

                if (intensity >= cutoff)
                {
                    series[intensity].Points.Add(heatPoint);
                    if (usedIntensities.Add(intensity) && isDiscrete)
                    {
                        // Remap color to full range so the legend shows blue->red even with few values.
                        double colorIndexValue = intensity / scale * fullScale;
                        int colorIndex = Math.Max(0, Math.Min((int)colorIndexValue, series.Length - 1));
                        series[intensity].Argb = HEAT_MAP_COLORS[colorIndex];
                    }
                }
            }

            // Assign legend labels. When the data has few distinct Z values (<= one legend step's worth),
            // label only the intensity buckets that actually contain data, using their exact Z value.
            // Otherwise use representative labels at fixed intervals across the full range.
            if (isDiscrete)
            {
                // Collect used intensity indices in ascending order, then pick at most
                // MAX_DISCRETE_LEGEND entries: always the min and max, plus up to two
                // evenly-spaced values in between.
                const int MAX_DISCRETE_LEGEND = 4;
                var sortedIntensities = new List<int>(usedIntensities);
                sortedIntensities.Sort();
                var selectedIntensities = new HashSet<int>();
                if (sortedIntensities.Count > 0)
                {
                    selectedIntensities.Add(sortedIntensities[0]);
                    selectedIntensities.Add(sortedIntensities[sortedIntensities.Count - 1]);
                    int between = MAX_DISCRETE_LEGEND - 2;
                    for (int k = 1; k <= between; k++)
                    {
                        int idx = (int)Math.Round(k * (sortedIntensities.Count - 1.0) / (between + 1));
                        selectedIntensities.Add(sortedIntensities[idx]);
                    }
                }
                var labeledZValues = new HashSet<string>();
                for (int i = series.Length - 1; i >= 0; i--)
                {
                    if (!selectedIntensities.Contains(i))
                        continue;
                    double z = logScale ? Math.Exp(i / scale) : i / scale;
                    var label = z.ToString(@"F0");
                    if (labeledZValues.Add(label))
                    {
                        series[i].Label = label;
                    }
                }
            }
            else
            {
                string lastLegendLabel = null;
                for (int i = legendStep - 1; i < series.Length; i += legendStep)
                {
                    double intensity = logScale ? Math.Exp(i / scale) : i / scale;
                    var label = intensity.ToString(@"F0");
                    if (label != lastLegendLabel)
                    {
                        series[i].Label = label;
                        lastLegendLabel = label;
                    }
                }
            }

            return series;
        }

        /// <summary>
        /// Return all raw points without filtering. Used for "Copy Data" to clipboard.
        /// </summary>
        public IEnumerable<TaggedPoint3D> GetAllPoints()
        {
            return _cell.GetAllPoints();
        }

        /// <summary>
        /// Fixed array of heat map colors.
        /// </summary>
        private static int Rgb(int red, int green, int blue)
        {
            return unchecked((int)0xFF000000) | red << 16 | green << 8 | blue;
        }

        // As 32-bit ARGB values, since this assembly has no graphics types
        private static readonly int[] HEAT_MAP_COLORS =
        {
            Rgb(0, 0, 255),
            Rgb(0, 1, 255),
            Rgb(0, 2, 255),
            Rgb(0, 4, 255),
            Rgb(0, 5, 255),
            Rgb(0, 7, 255),
            Rgb(0, 9, 255),
            Rgb(0, 11, 255),
            Rgb(0, 13, 255),
            Rgb(0, 15, 255),
            Rgb(0, 18, 253),
            Rgb(0, 21, 251),
            Rgb(0, 24, 250),
            Rgb(0, 27, 248),
            Rgb(0, 30, 245),
            Rgb(0, 34, 243),
            Rgb(0, 37, 240),
            Rgb(0, 41, 237),
            Rgb(0, 45, 234),
            Rgb(0, 49, 230),
            Rgb(0, 53, 226),
            Rgb(0, 57, 222),
            Rgb(0, 62, 218),
            Rgb(0, 67, 214),
            Rgb(0, 71, 209),
            Rgb(0, 76, 204),
            Rgb(0, 82, 199),
            Rgb(0, 87, 193),
            Rgb(0, 93, 188),
            Rgb(0, 98, 182),
            Rgb(0, 104, 175),
            Rgb(0, 110, 169),
            Rgb(0, 116, 162),
            Rgb(7, 123, 155),
            Rgb(21, 129, 148),
            Rgb(34, 136, 141),
            Rgb(47, 142, 133),
            Rgb(60, 149, 125),
            Rgb(71, 157, 117),
            Rgb(83, 164, 109),
            Rgb(93, 171, 100),
            Rgb(104, 179, 91),
            Rgb(113, 187, 92),
            Rgb(123, 195, 73),
            Rgb(132, 203, 63),
            Rgb(140, 211, 53),
            Rgb(148, 220, 43),
            Rgb(156, 228, 33),
            Rgb(163, 237, 22),
            Rgb(170, 246, 11),
            Rgb(176, 255, 0),
            Rgb(183, 248, 0),
            Rgb(188, 241, 0),
            Rgb(194, 234, 0),
            Rgb(199, 227, 0),
            Rgb(204, 220, 0),
            Rgb(209, 214, 0),
            Rgb(213, 207, 0),
            Rgb(217, 200, 0),
            Rgb(221, 194, 0),
            Rgb(224, 188, 0),
            Rgb(227, 181, 0),
            Rgb(230, 175, 0),
            Rgb(233, 169, 0),
            Rgb(236, 163, 0),
            Rgb(238, 157, 0),
            Rgb(240, 151, 0),
            Rgb(243, 145, 0),
            Rgb(244, 140, 0),
            Rgb(246, 134, 0),
            Rgb(248, 129, 0),
            Rgb(249, 123, 0),
            Rgb(250, 118, 0),
            Rgb(251, 112, 0),
            Rgb(252, 107, 0),
            Rgb(253, 102, 0),
            Rgb(254, 97, 0),
            Rgb(255, 92, 0),
            Rgb(255, 87, 0),
            Rgb(255, 82, 0),
            Rgb(255, 78, 0),
            Rgb(255, 73, 0),
            Rgb(255, 68, 0),
            Rgb(255, 64, 0),
            Rgb(255, 59, 0),
            Rgb(255, 55, 0),
            Rgb(255, 51, 0),
            Rgb(255, 47, 0),
            Rgb(255, 43, 0),
            Rgb(255, 39, 0),
            Rgb(255, 35, 0),
            Rgb(255, 31, 0),
            Rgb(255, 27, 0),
            Rgb(255, 23, 0),
            Rgb(255, 20, 0),
            Rgb(255, 16, 0),
            Rgb(255, 13, 0),
            Rgb(255, 10, 0),
            Rgb(255, 8, 0),
            Rgb(255, 3, 0)
        };

        /// <summary>
        /// A cell within the quad-tree data structure.
        /// </summary>
        private class Cell
        {
            private readonly List<TaggedPoint3D> _points;
            private readonly float _xMin;
            private readonly float _xMax;
            private readonly float _yMin;
            private readonly float _yMax;
            private readonly TaggedPoint3D _maxPoint;
            private Cell[] _cells;

            public Cell(List<Point3D> points) :
                this(points.Select(p => new TaggedPoint3D(p, null)).ToList())
            {
                
            }

            public Cell(List<TaggedPoint3D> points)
            {
                _points = points;
                _xMin = float.MaxValue;
                _xMax = float.MinValue;
                _yMin = float.MaxValue;
                _yMax = float.MinValue;
                foreach (var point in _points)
                {
                    if (point.Point.Z <= 0)
                        continue;
                    if (_maxPoint == null || _maxPoint.Point.Z < point.Point.Z)
                        _maxPoint = point;

                    _xMin = Math.Min(_xMin, point.Point.X);
                    _xMax = Math.Max(_xMax, point.Point.X);
                    _yMin = Math.Min(_yMin, point.Point.Y);
                    _yMax = Math.Max(_yMax, point.Point.Y);
                }
            }

            /// <summary>
            /// Return the point within the cell with maximum intensity.
            /// </summary>
            public TaggedPoint3D MaxPoint
            {
                get { return _maxPoint; }
            }

            /// <summary>
            /// Return all raw points in this cell.
            /// </summary>
            public IEnumerable<TaggedPoint3D> GetAllPoints()
            {
                return _points;
            }

            /// <summary>
            /// Add to a list of points any that fall within the given x and y range for a cell size
            /// that has been recursively refined to be smaller than the given cell dimensions.
            /// </summary>
            public void GetPoints(float xMin, float xMax, float yMin, float yMax, float cellWidth, float cellHeight,
                ICollection<TaggedPoint3D> returnedPoints)
            {
                // Add no points if the range does not intersect this cell's boundaries.
                if (xMin > _xMax ||
                    xMax < _xMin ||
                    yMin > _yMax ||
                    yMax < _yMin)
                    return;

                // If this cell is the same size or smaller than the required dimensions,
                // add the maximum intensity point to the list.
                if (cellWidth > _xMax - _xMin && cellHeight > _yMax - _yMin)
                {
                    returnedPoints.Add(_maxPoint);
                    return;
                }

                if (_cells == null)
                    _cells = CreateCells();

                // If subdivision made no progress (all points share the same
                // coordinates), treat this cell as a leaf.
                if (_cells[0] == null && _cells[1] == null &&
                    _cells[2] == null && _cells[3] == null)
                {
                    returnedPoints.Add(_maxPoint);
                    return;
                }

                // Add the maximum intensity points from each of the 4 cells inside this cell (and recurse to
                // the right cell size).
                for (int i = 0; i < 4; i++)
                {
                    if (_cells[i] != null)
                        _cells[i].GetPoints(xMin, xMax, yMin, yMax, cellWidth, cellHeight, returnedPoints);
                }
            }

            /// <summary>
            /// Create up to 4 cells within this cell.
            /// </summary>
            private Cell[] CreateCells()
            {
                float xMid = (_xMin + _xMax)/2;
                float yMid = (_yMin + _yMax)/2;
                var pointLists = new List<TaggedPoint3D>[4];
                for (int i = 0; i < 4; i++)
                    pointLists[i] = new List<TaggedPoint3D>(_points.Count / 4);

                // Divide points among four quadrants.
                foreach (var point in _points)
                {
                    int index = (point.Point.X > xMid) ? 1 : 0;
                    if (point.Point.Y > yMid)
                        index += 2;
                    pointLists[index].Add(point);
                }

                // Create cell for each non-empty quadrant.
                var cells = new Cell[4];
                for (int i = 0; i < 4; i++)
                {
                    if (pointLists[i].Count > 0)
                    {
                        var newCell = new Cell(pointLists[i]);
                        // Skip cells with no positive-Z points (bounds would be
                        // float.MinValue/MaxValue), and skip cells whose bounds
                        // match the parent exactly (no spatial progress was made,
                        // which would cause infinite recursion).
                        if (newCell.MaxPoint != null &&
                            !(newCell._xMin == _xMin && newCell._xMax == _xMax &&
                              newCell._yMin == _yMin && newCell._yMax == _yMax))
                            cells[i] = newCell;
                    }
                }

                return cells;
            }
        }
    }

    /// <summary>
    /// The points of a heat map drawn in one color.
    /// </summary>
    public class HeatMapSeries
    {
        public HeatMapSeries(int argb, int dotRadius)
        {
            Argb = argb;
            DotRadius = dotRadius;
            Points = new List<HeatMapData.TaggedPoint3D>();
        }

        public int Argb { get; set; }
        public int DotRadius { get; }
        /// <summary>The intensity the color stands for in a legend, or null to leave it out.</summary>
        public string Label { get; set; }
        public List<HeatMapData.TaggedPoint3D> Points { get; }
    }

    public class Point3D
    {
        public float X { get; private set; }
        public float Y { get; private set; }
        public float Z { get; private set; }

        public Point3D(double x, double y, double z)
        {
            X = (float)x;
            Y = (float)y;
            Z = (float)z;
        }
        public override string ToString() // For ease of debugging
        {
            return string.Format(@"{0},{1},{2}", X, Y, Z);
        }
    }
}
