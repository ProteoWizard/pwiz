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

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Pwiz.Graph;
using pwiz.Skyline.Model.DocSettings;
using ScottPlot;
using Statistics = pwiz.Skyline.Model.Util.Statistics;
using AvaloniaColors = Avalonia.Media.Colors;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// Regression, as Skyline's GraphRegression: a graph for each set of values, the points with the regression line
/// through them and, dashed, the line the settings have now, each line's equation in the corner. Close closes it.
/// </summary>
internal sealed class GraphRegression : Window
{
    private const float POINT_SIZE = 7;
    private const double GRAPH_HEIGHT = 300;

    /// <summary>One graph's values: its title and axis titles, the points, and the two lines, either of which may be null.</summary>
    public sealed record Data(string Title, string LabelX, string LabelY, double[] XValues, double[] YValues,
        RegressionLine? RegressionLine, RegressionLine? RegressionLineCurrent);

    public GraphRegression(IReadOnlyList<Data> datas)
    {
        Title = "Regression";
        Width = 640;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var graphs = new StackPanel { Spacing = 8 };
        foreach (var data in datas)
            graphs.Children.Add(CreateGraph(data));

        var close = new Button { Content = "Close", IsCancel = true, MinWidth = 80, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        close.Click += (_, _) => Close();
        var panel = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(close, PanelDock.Bottom);
        panel.Children.Add(close);
        panel.Children.Add(graphs);
        Content = panel;
    }

    private static Control CreateGraph(Data data)
    {
        var view = new PlotView { Height = GRAPH_HEIGHT };
        var plot = view.Plot;
        var points = plot.Add.ScatterPoints(data.XValues, data.YValues, Colors.DarkBlue);
        points.MarkerShape = MarkerShape.FilledDiamond;
        points.MarkerSize = POINT_SIZE;
        points.LegendText = "Values";

        var labels = new List<string>();
        if (data.XValues.Length > 0)
        {
            double xMin = data.XValues.Min(), xMax = data.XValues.Max();
            if (data.RegressionLine is { } line)
            {
                AddLine(plot, line, xMin, xMax, "Regression", LinePattern.Solid, Colors.DarkBlue);
                var statistics = new Statistics(data.YValues);
                labels.Add(Equation(line));
                labels.Add(string.Format(CultureInfo.CurrentCulture, @"r = {0:F03}", statistics.R(new Statistics(data.XValues))));
            }
            if (data.RegressionLineCurrent is { } current)
            {
                AddLine(plot, current, xMin, xMax, "Current", LinePattern.Dashed, Colors.Black);
                labels.Add(Equation(current));
            }
        }
        if (labels.Count > 0)
        {
            plot.Add.Plottable(new AnnotationPlot(new GraphAnnotation[]
            {
                new GraphText(string.Join("\n", labels), 0.01, 0.01, CoordinateFrame.Fraction, AvaloniaColors.DarkBlue,
                    AnchorX: TextAnchorX.Left, AnchorY: TextAnchorY.Top),
            }));
        }
        plot.Title(data.Title);
        plot.XLabel(data.LabelX);
        plot.YLabel(data.LabelY);
        plot.ShowLegend(Alignment.LowerRight);
        view.ShowPlot();
        return view;
    }

    private static string Equation(RegressionLine line)
    {
        return string.Format(CultureInfo.CurrentCulture, @"y = {0:F04} x {1} {2:F04}", line.Slope,
            line.Intercept >= 0 ? '+' : '-', Math.Abs(line.Intercept));
    }

    private static void AddLine(Plot plot, RegressionLine line, double xMin, double xMax, string label, LinePattern pattern, ScottPlot.Color color)
    {
        var scatter = plot.Add.ScatterLine(new[] { xMin, xMax }, new[] { line.GetY(xMin), line.GetY(xMax) }, color);
        scatter.LinePattern = pattern;
        scatter.LegendText = label;
    }
}
