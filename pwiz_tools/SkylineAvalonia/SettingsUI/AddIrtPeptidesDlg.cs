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

using pwiz.Skyline.Model.DocSettings;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Graphs;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>What to do with peptides already in the calculator, as Skyline's AddIrtPeptidesAction.</summary>
internal enum AddIrtPeptidesAction { skip, replace, average }

/// <summary>
/// Add iRT Peptides, as Skyline's AddIrtPeptidesDlg for an iRT database or a spectral library: how many new peptides will be added, each
/// run's regression against the standards and whether it converted, which clicking its result graphs, and, for the peptides already in the
/// database, which will be replaced or kept and what to do with the rest. Closes with the action chosen, or null
/// when cancelled.
/// </summary>
internal sealed class AddIrtPeptidesDlg : Window
{
    private const int RESULT_COLUMN = 4;

    private readonly RadioButton _skip = new() { Content = "Leave existing values", GroupName = "action" };
    private readonly RadioButton _replace = new() { Content = "Replace existing values", GroupName = "action", IsChecked = true };
    private readonly RadioButton _average = new() { Content = "Average new and existing values", GroupName = "action" };

    /// <summary>For the peptides of a spectral library that had no iRT values.</summary>
    public AddIrtPeptidesDlg(ProcessedIrtAverages processed)
        : this(processed, Array.Empty<Target>(), Array.Empty<Target>(), Array.Empty<Target>(), "spectral library")
    {
    }

    public AddIrtPeptidesDlg(ProcessedIrtAverages processed, IReadOnlyCollection<Target> existingPeptides,
        IReadOnlyCollection<Target> overwritePeptides, IReadOnlyCollection<Target> keepPeptides, string location = "iRT database")
    {
        Title = "Add iRT Peptides";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        int peptidesCount = processed.DbIrtPeptides.Count() - existingPeptides.Count - overwritePeptides.Count - keepPeptides.Count;
        int runsConverted = processed.ProviderData.Count(data => data.RegressionSuccess);
        int runsFailed = processed.ProviderData.Count - runsConverted;

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock
        {
            Text = peptidesCount switch
            {
                0 => string.Format(CultureInfo.CurrentCulture, "No new peptides will be added to the {0}.", location),
                1 => string.Format(CultureInfo.CurrentCulture, "1 new peptide will be added to the {0}.", location),
                _ => string.Format(CultureInfo.CurrentCulture, "{0} new peptides will be added to the {1}.", peptidesCount, location),
            },
        });
        if (runsConverted > 0)
        {
            fields.Children.Add(new TextBlock
            {
                Text = runsConverted == 1 ? "1 run was successfully converted."
                    : string.Format(CultureInfo.CurrentCulture, "{0} runs were successfully converted.", runsConverted),
            });
        }
        if (runsFailed > 0)
        {
            fields.Children.Add(new TextBlock
            {
                Text = runsFailed == 1 ? "1 run was not converted due to insufficient correlation."
                    : string.Format(CultureInfo.CurrentCulture, "{0} runs were not converted due to insufficient correlation.", runsFailed),
            });
        }
        if (processed.ProviderData.Count > 0)
        {
            var runs = new TextGrid { Name = "dataGridView", Height = 150, Width = 520 };
            runs.CellTapped += (column, row) =>
            {
                if (column == RESULT_COLUMN)
                    ShowRegression(processed.ProviderData[row]);
            };
            runs.SetRows(new[] { "File", "Points", "Equation", "R", "Result" }, processed.ProviderData.Select(RunRow));
            fields.Children.Add(runs);
        }
        AddList(fields, overwritePeptides, "{0} peptide iRT values calculated from MS/MS scans will be replaced with values calculated from chromatogram peaks:");
        AddList(fields, keepPeptides, "{0} peptide iRT values calculated from chromatogram peaks will be kept rather than replaced with values calculated from MS/MS scans:");
        if (existingPeptides.Count > 0)
        {
            AddList(fields, existingPeptides, "{0} peptides already have values in the library:");
            fields.Children.Add(new TextBlock { Text = "Choose how you would like to handle these peptides:" });
            fields.Children.Add(_skip);
            fields.Children.Add(_replace);
            fields.Children.Add(_average);
        }

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => Close(Action);
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
    }

    private AddIrtPeptidesAction Action =>
        _average.IsChecked == true ? AddIrtPeptidesAction.average
        : _replace.IsChecked == true ? AddIrtPeptidesAction.replace
        : AddIrtPeptidesAction.skip;

    // A run's row, as AddIrtPeptidesDlg adds it: its file, the points of its regression, its refined regression and r
    private static IReadOnlyList<string> RunRow(RetentionTimeProviderData data)
    {
        int points = data.Peptides.Count(peptide => !peptide.Missing && !peptide.Outlier);
        var regression = data.RegressionRefined ?? data.Regression;
        return new[]
        {
            FileName(data),
            points.ToString(CultureInfo.CurrentCulture),
            data.RegressionRefined?.DisplayEquation ?? string.Empty,
            IrtRegression.R(regression).ToString(@"F03", CultureInfo.CurrentCulture),
            data.RegressionSuccess ? pwiz.Skyline.Properties.Resources.AddIrtPeptidesDlg_AddIrtPeptidesDlg_Success : "Failed",
        };
    }

    private static string FileName(RetentionTimeProviderData data)
    {
        try
        {
            return Path.GetFileName(data.RetentionTimeProvider.Name);
        }
        catch (Exception)
        {
            return data.RetentionTimeProvider.Name;
        }
    }

    /// <summary>As AddIrtPeptidesDlg.ShowRegression: a run's measured times against the iRTs, with the refined regression.</summary>
    private void ShowRegression(RetentionTimeProviderData data)
    {
        var peptides = data.Peptides.Where(peptide => !peptide.Missing).ToList();
        new GraphRegression(new[]
        {
            new GraphRegression.Data(FileName(data), "Measured", "iRT",
                peptides.Select(peptide => peptide.RetentionTime.GetValueOrDefault()).ToArray(), peptides.Select(peptide => peptide.Irt).ToArray(),
                data.RegressionRefined as RegressionLine, data.Regression as RegressionLine),
        }).ShowDialog(this);
    }

    private static void AddList(StackPanel fields, IReadOnlyCollection<Target> peptides, string format)
    {
        if (peptides.Count == 0)
            return;
        fields.Children.Add(new TextBlock { Text = string.Format(CultureInfo.CurrentCulture, format, peptides.Count), Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(new ListBox { ItemsSource = peptides.Select(peptide => peptide.ToString()).ToList(), Height = 100 });
    }
}
