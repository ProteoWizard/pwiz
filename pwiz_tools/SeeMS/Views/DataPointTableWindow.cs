/*
 * Original author: Matt Chambers <matt.chambers .@. vanderbilt.edu>
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2009 Vanderbilt University - Nashville, TN 37232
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
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Pwiz.SeeMS.Views;

/// <summary>The points of a spectrum or chromatogram as a table, after processing.</summary>
internal sealed class DataPointTableWindow : Window
{
    private sealed record DataPoint(int Index, double X, double Y);

    public DataPointTableWindow(PlotData data, AppSettings settings)
    {
        Title = "Data Points - " + data.Title;
        Width = 420;
        Height = 600;
        string format = "F" + settings.DecimalPlaces.ToString(CultureInfo.InvariantCulture);
        var points = Enumerable.Range(0, data.Points.Count).Select(i => new DataPoint(i, data.Points.X[i], data.Points.Y[i])).ToList();
        var list = new DataListView<DataPoint>(new[]
        {
            new ListColumn<DataPoint>("Index", "Index", p => p.Index.ToString(CultureInfo.CurrentCulture), p => p.Index, 70) { IsRightAligned = true },
            new ListColumn<DataPoint>("X", data.XAxisTitle, p => p.X.ToString(format, CultureInfo.CurrentCulture), p => p.X, 130) { IsRightAligned = true },
            new ListColumn<DataPoint>("Y", data.YAxisTitle, p => p.Y.ToString(format, CultureInfo.CurrentCulture), p => p.Y, 150) { IsRightAligned = true },
        });
        list.AddRows(points);

        var copy = new Button { Content = "Copy All", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(6) };
        copy.Click += async (_, _) =>
        {
            var text = new StringBuilder();
            text.Append(data.XAxisTitle).Append('\t').Append(data.YAxisTitle).AppendLine();
            foreach (var point in list.ShownRows)
                text.Append(point.X.ToString("R", CultureInfo.CurrentCulture)).Append('\t').Append(point.Y.ToString("R", CultureInfo.CurrentCulture)).AppendLine();
            if (Clipboard != null)
                await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(Clipboard, text.ToString());
        };
        var panel = new DockPanel();
        DockPanel.SetDock(copy, PanelDock.Bottom);
        panel.Children.Add(copy);
        panel.Children.Add(list);
        Content = panel;
    }
}
