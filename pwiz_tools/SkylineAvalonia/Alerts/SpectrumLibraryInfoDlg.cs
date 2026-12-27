/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Menus;

namespace pwiz.SkylineAvalonia.Alerts;

/// <summary>
/// Library Details, as Skyline's SpectrumLibraryInfoDlg: the library's format, version and counts, links to where it came
/// from, and a row for each score of each file its spectra were taken from.
/// </summary>
internal sealed class SpectrumLibraryInfoDlg : Window
{
    private const double MAX_GRID_HEIGHT = 300;

    public SpectrumLibraryInfoDlg(LibraryDetails details)
    {
        Title = "Library Details";
        Width = 640;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 8 };
        panel.Children.Add(new SelectableTextBlock { Name = "labelLibInfo", Text = GetDetailsText(details) });
        if (details.LibLinks.Any())
        {
            var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            links.Children.Add(new TextBlock { Text = details.LibLinks.Count() == 1 ? "Library source:" : "Library sources:", VerticalAlignment = VerticalAlignment.Center });
            foreach (var link in details.LibLinks)
            {
                var button = new Button { Content = link.Name };
                button.Click += (_, _) => HelpMenu.OpenLink(this, link.Link);
                links.Children.Add(button);
            }
            panel.Children.Add(links);
        }
        if (details.DataFiles.Any())
        {
            var grid = new EditableGrid(new[]
            {
                new EditableGridColumn("File Name", IsReadOnly: true),
                new EditableGridColumn("Score Type", "120", IsReadOnly: true),
                new EditableGridColumn("Score Threshold", "110", IsReadOnly: true),
                new EditableGridColumn("Matching Spectra", "110", IsReadOnly: true),
                new EditableGridColumn("Best Spectra", "90", IsReadOnly: true),
            }, false) { Name = "libraryGridView", MaxHeight = MAX_GRID_HEIGHT };
            grid.SetRows(details.DataFiles.SelectMany(GetRows));
            panel.Children.Add(grid);
        }
        var ok = new Button { Content = "OK", IsDefault = true, IsCancel = true, MinWidth = 80, HorizontalAlignment = HorizontalAlignment.Right };
        ok.Click += (_, _) => Close();
        panel.Children.Add(ok);
        Content = panel;
    }

    private static IEnumerable<IReadOnlyList<string>> GetRows(SpectrumSourceFileDetails file)
    {
        IReadOnlyList<string> MakeRow(string? scoreType, double? threshold) => new[]
        {
            Path.GetFileName(file.FilePath), scoreType ?? TextUtil.EXCEL_NA,
            threshold?.ToString(CultureInfo.CurrentCulture) ?? TextUtil.EXCEL_NA,
            file.MatchedSpectrum.ToString(CultureInfo.CurrentCulture), file.BestSpectrum.ToString(CultureInfo.CurrentCulture)
        };
        return file.ScoreThresholds.Any()
            ? file.ScoreThresholds.Select(threshold => MakeRow(threshold.Key.ToString(), threshold.Value))
            : new[] { MakeRow(null, null) };
    }

    private static string GetDetailsText(LibraryDetails details)
    {
        var lines = new List<string> { details.Format + " library" };
        void Add(string label, string? value)
        {
            if (!string.IsNullOrEmpty(value))
                lines.Add(label + ": " + value);
        }
        string? Count(int count) => count > 0 ? count.ToString("#,0", CultureInfo.CurrentCulture) : null;
        Add("ID", details.Id);
        Add("Revision", details.Revision);
        Add("Version", details.Version);
        Add("Unique peptides", Count(details.UniquePeptideCount));
        Add("Unique precursors", details.SpectrumCount.ToString("#,0", CultureInfo.CurrentCulture));
        Add("Matched spectra", Count(details.TotalPsmCount));
        Add("Data files", Count(details.DataFiles.Count()));
        return TextUtil.LineSeparate(lines);
    }
}
