/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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
using pwiz.Common.Collections;
using pwiz.Common.DataAnalysis.Clustering;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Clustering;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.Databinding.Clustering
{
    /// <summary>
    /// The points of a principal component analysis of clustered report rows: either on the rows themselves, or on
    /// the columns of one pivoted group of value columns, each row of the report being a dimension.
    /// </summary>
    public class PcaPlotData
    {
        private static readonly Color MISSING_COLOR = Color.Black;

        public PcaPlotData(Clusterer clusterer, ReportColorScheme colorScheme, DataSchemaLocalizer localizer)
        {
            Clusterer = clusterer;
            ColorScheme = colorScheme;
            DataSets = ImmutableList.ValueOf(GetDataSets(localizer));
        }

        public Clusterer Clusterer { get; }
        public ReportColorScheme ColorScheme { get; }

        /// <summary>
        /// What the analysis can be on: the rows, when the report has row headers, and then each pivoted group of
        /// value columns that has more than one column.
        /// </summary>
        public ImmutableList<DataSet> DataSets { get; }

        private IEnumerable<DataSet> GetDataSets(DataSchemaLocalizer localizer)
        {
            var properties = Clusterer.Properties;
            if (Clusterer.RowHeaderLevels.Any())
            {
                yield return new DataSet(TextUtil.SpaceSeparate(Clusterer.RowHeaderLevels.Select(pd => pd.ColumnCaption.GetCaption(localizer))),
                    null, ImmutableList.Empty<string>());
            }

            foreach (var seriesGroup in properties.PivotedProperties.SeriesGroups)
            {
                if (seriesGroup.PivotKeys.Count <= 1)
                    continue;

                var valueCaptions = seriesGroup.SeriesList.Where(series => properties.GetColumnRole(series) is ClusterRole.Transform)
                    .Select(series => series.SeriesCaption.GetCaption(localizer)).ToList();
                var columnHeaders = properties.GetColumnHeaders(seriesGroup).ToList();
                string caption;
                if (columnHeaders.Any())
                    caption = TextUtil.SpaceSeparate(columnHeaders.Select(c => c.SeriesCaption.GetCaption(localizer)));
                else if (valueCaptions.Any())
                    caption = TextUtil.SpaceSeparate(valueCaptions);
                else
                    continue;
                yield return new DataSet(caption, seriesGroup, valueCaptions);
            }
        }

        /// <summary>
        /// The number of principal components a data set can have: for the rows, one for each value of a row; for
        /// a group of columns, one for each value of every row.
        /// </summary>
        public int GetDimensionCount(DataSet dataSet)
        {
            var properties = Clusterer.Properties;
            if (dataSet.SeriesGroup == null)
            {
                return properties.RowValues.Count() + properties.PivotedProperties.SeriesGroups
                    .SelectMany(group => group.SeriesList.Where(series => properties.GetColumnRole(series) is ClusterRole.Transform))
                    .Sum(series => series.PropertyIndexes.Count);
            }
            return Clusterer.RowItems.Count * dataSet.SeriesGroup.SeriesList.Count(series => properties.GetColumnRole(series) is ClusterRole.Transform);
        }

        /// <summary>The captions of the row headers, which name what a group of columns is analyzed across.</summary>
        public IEnumerable<string> GetRowHeaderCaptions(DataSchemaLocalizer localizer)
        {
            return Clusterer.Properties.RowHeaders.Select(pd => pd.ColumnCaption.GetCaption(localizer));
        }

        /// <summary>
        /// The points of a data set on two principal components, numbered from zero, grouped by their header
        /// values: the first header level picks a point's symbol, and the second its color.
        /// </summary>
        public Dictionary<ImmutableList<HeaderLevel>, List<Point>> GetPoints(DataSet dataSet, int xComponent, int yComponent)
        {
            return dataSet.SeriesGroup == null
                ? GetRowPoints(xComponent, yComponent)
                : GetColumnPoints(dataSet.SeriesGroup, xComponent, yComponent);
        }

        private Dictionary<ImmutableList<HeaderLevel>, List<Point>> GetRowPoints(int xComponent, int yComponent)
        {
            var points = new Dictionary<ImmutableList<HeaderLevel>, List<Point>>();
            var results = Clusterer.PerformPcaOnRows(Math.Max(xComponent, yComponent) + 1);
            var cellLocator = CellLocator.ForRow(Clusterer.Properties.RowHeaders);
            for (int iRow = 0; iRow < results.ItemLabels.Count; iRow++)
            {
                var rowItem = results.ItemLabels[iRow];
                var key = ImmutableList.ValueOf(Clusterer.Properties.RowHeaders.Select(pdHeader =>
                    new HeaderLevel(pdHeader.ColumnCaption, pdHeader.GetValue(rowItem),
                        ColorScheme.GetColor(pdHeader, rowItem) ?? MISSING_COLOR)));
                var pointInfo = new PointInfo(key).ChangeIdentityPath(cellLocator.GetSkylineDocNode(rowItem)?.IdentityPath)
                    .ChangeReplicateName(cellLocator.GetReplicate(rowItem)?.Name);
                AddPoint(points, key, new Point(results.ItemComponents[iRow][xComponent], results.ItemComponents[iRow][yComponent], pointInfo));
            }
            return points;
        }

        private Dictionary<ImmutableList<HeaderLevel>, List<Point>> GetColumnPoints(PivotedProperties.SeriesGroup seriesGroup,
            int xComponent, int yComponent)
        {
            var points = new Dictionary<ImmutableList<HeaderLevel>, List<Point>>();
            var results = Clusterer.PerformPcaOnColumnGroup(seriesGroup, Math.Max(xComponent, yComponent) + 1);
            var headerLevels = Clusterer.Properties.GetColumnHeaders(seriesGroup).ToList();
            for (int iColumn = 0; iColumn < results.ItemComponents.Count; iColumn++)
            {
                var headers = new List<HeaderLevel>();
                foreach (var series in headerLevels)
                {
                    var pd = series.PropertyDescriptors[iColumn];
                    var objectValue = Clusterer.RowItems.Select(pd.GetValue).FirstOrDefault(value => null != value);
                    headers.Add(new HeaderLevel(series.SeriesCaption, objectValue, ColorScheme.GetColor(series, objectValue) ?? MISSING_COLOR));
                }
                var key = ImmutableList.ValueOf(headers);
                var cellLocator = CellLocator.ForColumn(headerLevels.Select(series => series.PropertyDescriptors[iColumn]).ToList(),
                    ImmutableList.Empty<DataPropertyDescriptor>());
                var rowItem = Clusterer.RowItems[0];
                var pointInfo = new PointInfo(key).ChangeIdentityPath(cellLocator.GetSkylineDocNode(rowItem)?.IdentityPath)
                    .ChangeReplicateName(cellLocator.GetReplicate(rowItem)?.Name);
                AddPoint(points, key, new Point(results.ItemComponents[iColumn][xComponent], results.ItemComponents[iColumn][yComponent], pointInfo));
            }
            return points;
        }

        private static void AddPoint(Dictionary<ImmutableList<HeaderLevel>, List<Point>> points, ImmutableList<HeaderLevel> key, Point point)
        {
            if (!points.TryGetValue(key, out var list))
            {
                list = new List<Point>();
                points.Add(key, list);
            }
            list.Add(point);
        }

        /// <summary>
        /// What a principal component analysis can be on: the rows, with no series group, or a group of pivoted columns.
        /// </summary>
        public class DataSet
        {
            public DataSet(string caption, PivotedProperties.SeriesGroup seriesGroup, IEnumerable<string> valueCaptions)
            {
                Caption = caption;
                SeriesGroup = seriesGroup;
                ValueCaptions = ImmutableList.ValueOf(valueCaptions);
            }

            public string Caption { get; }

            /// <summary>The group of columns analyzed, or null for the rows.</summary>
            public PivotedProperties.SeriesGroup SeriesGroup { get; }

            /// <summary>The captions of the value columns of a group of columns, which name what is analyzed.</summary>
            public ImmutableList<string> ValueCaptions { get; }
        }

        public class Point
        {
            public Point(double x, double y, PointInfo pointInfo)
            {
                X = x;
                Y = y;
                PointInfo = pointInfo;
            }

            public double X { get; }
            public double Y { get; }
            public PointInfo PointInfo { get; }
        }

        public class HeaderLevel
        {
            public HeaderLevel(IColumnCaption seriesCaption, object headerValue, Color color)
            {
                Caption = seriesCaption;
                Value = headerValue;
                Color = color;
            }

            public IColumnCaption Caption { get; }
            public object Value { get; }
            public Color Color { get; }

            protected bool Equals(HeaderLevel other)
            {
                return Equals(Value, other.Value);
            }

            public override bool Equals(object obj)
            {
                if (ReferenceEquals(null, obj)) return false;
                if (ReferenceEquals(this, obj)) return true;
                if (obj.GetType() != GetType()) return false;
                return Equals((HeaderLevel) obj);
            }

            public override int GetHashCode()
            {
                return Value != null ? Value.GetHashCode() : 0;
            }
        }

        /// <summary>The header values of a point, and the target and replicate clicking it selects, when it has them.</summary>
        public class PointInfo : Immutable
        {
            public PointInfo(IEnumerable<HeaderLevel> headerLevels)
            {
                HeaderLevels = ImmutableList.ValueOf(headerLevels);
            }

            public ImmutableList<HeaderLevel> HeaderLevels { get; private set; }
            public IdentityPath IdentityPath { get; private set; }

            public PointInfo ChangeIdentityPath(IdentityPath identityPath)
            {
                return ChangeProp(ImClone(this), im => im.IdentityPath = identityPath);
            }
            public string ReplicateName { get; private set; }

            public PointInfo ChangeReplicateName(string replicateName)
            {
                return ChangeProp(ImClone(this), im => im.ReplicateName = replicateName);
            }
        }
    }

    /// <summary>
    /// The principal components a PCA plot shows on its axes, numbered from zero, and the data set it analyzes,
    /// which a ".sky.view" keeps for the plot.
    /// </summary>
    public class PcaChoice : Immutable
    {
        public static readonly PcaChoice EMPTY = new PcaChoice(0, 1, -1);

        public PcaChoice(int xComponent, int yComponent, int dataSetIndex)
        {
            XComponent = xComponent;
            YComponent = yComponent;
            DataSetIndex = dataSetIndex;
        }
        public int XComponent { get; private set; }

        public PcaChoice ChangeXComponent(int xComponent)
        {
            return ChangeProp(ImClone(this), im => im.XComponent = xComponent);
        }
        public int YComponent { get; private set; }

        public PcaChoice ChangeYComponent(int yComponent)
        {
            return ChangeProp(ImClone(this), im => im.YComponent = yComponent);
        }
        public int DataSetIndex { get; private set; }

        public PcaChoice ConstrainComponents(int numberOfDimensions)
        {
            if (XComponent < numberOfDimensions && YComponent < numberOfDimensions)
            {
                return this;
            }

            return ChangeProp(ImClone(this), im =>
            {
                im.XComponent = Math.Min(im.XComponent, numberOfDimensions - 1);
                im.YComponent = Math.Min(im.YComponent, numberOfDimensions - 1);
            });
        }

        public PcaChoice ChangeDataSetIndex(int dataSetIndex)
        {
            return ChangeProp(ImClone(this), im => im.DataSetIndex = dataSetIndex);
        }

        public string ToPersistentStringPart()
        {
            return string.Join(@",", XComponent.ToString(CultureInfo.InvariantCulture),
                YComponent.ToString(CultureInfo.InvariantCulture),
                DataSetIndex.ToString(CultureInfo.InvariantCulture));
        }

        public static PcaChoice ParsePersistentString(string str)
        {
            var parts = str.Split(',');
            if (parts.Length != 3)
            {
                return null;
            }

            var intParts = new List<int>();
            foreach (var part in parts)
            {
                if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int intPart))
                {
                    return null;
                }
                intParts.Add(intPart);
            }
            return new PcaChoice(intParts[0], intParts[1], intParts[2]);
        }

        protected bool Equals(PcaChoice other)
        {
            return XComponent == other.XComponent && YComponent == other.YComponent && DataSetIndex == other.DataSetIndex;
        }

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            if (obj.GetType() != GetType()) return false;
            return Equals((PcaChoice) obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                var hashCode = XComponent;
                hashCode = (hashCode * 397) ^ YComponent;
                hashCode = (hashCode * 397) ^ DataSetIndex;
                return hashCode;
            }
        }
    }
}
