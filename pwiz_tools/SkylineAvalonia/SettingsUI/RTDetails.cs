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
using Avalonia.Input;
using pwiz.Skyline.Model.DocSettings;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Retention Time Details, as Skyline's RTDetails: each peptide a retention time regression was calculated from, with its
/// score, and its predicted and measured times.
/// </summary>
internal sealed class RTDetails : Window
{
    public RTDetails(RetentionTimeStatistics statistics)
    {
        Title = "Retention Time Details";
        Width = 520;
        Height = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var grid = new EditableGrid(new[]
        {
            new EditableGridColumn("Peptide", IsReadOnly: true),
            new EditableGridColumn("Hydrophobicity", "110", IsReadOnly: true),
            new EditableGridColumn("Predicted", "90", IsReadOnly: true),
            new EditableGridColumn("Retention Time", "110", IsReadOnly: true),
        }, false) { Name = "gridStatistics", Margin = new Thickness(8) };
        grid.SetRows(Enumerable.Range(0, statistics.Peptides.Count).Select(i => (IReadOnlyList<string>)new[]
        {
            statistics.Peptides[i].ToString(),
            statistics.ListHydroScores[i].ToString("F02", CultureInfo.CurrentCulture),
            statistics.ListPredictions[i].ToString("F02", CultureInfo.CurrentCulture),
            statistics.ListRetentionTimes[i].ToString("F02", CultureInfo.CurrentCulture),
        }));
        Content = grid;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close();
        };
    }
}
