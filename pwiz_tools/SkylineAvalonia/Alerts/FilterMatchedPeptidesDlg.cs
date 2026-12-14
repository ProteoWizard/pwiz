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
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Properties;

namespace pwiz.SkylineAvalonia.Alerts;

/// <summary>
/// As Skyline's FilterMatchedPeptidesDlg (Filter Peptides): asks how to add peptides that match several
/// proteins, match none, or fail the document's filter settings, showing only the questions that apply.
/// OK keeps the answers in the user's settings, which the adding reads, and gives true; Cancel gives false.
/// </summary>
internal sealed class FilterMatchedPeptidesDlg : Window
{
    private readonly RadioButton _noDuplicates = new() { Content = "Do not add", GroupName = "Duplicates" };
    private readonly RadioButton _firstOccurence = new() { Content = "Add to only the first matching protein", GroupName = "Duplicates" };
    private readonly RadioButton _addToAll = new() { Content = "Add to all matching proteins", GroupName = "Duplicates" };
    private readonly RadioButton _filterUnmatched = new() { Content = "Do not add", GroupName = "Unmatched" };
    private readonly RadioButton _addUnmatched = new() { Content = "Add to a peptide list", GroupName = "Unmatched" };
    private readonly RadioButton _doNotAddFiltered = new() { Content = "Do not add", GroupName = "Filtered" };
    private readonly RadioButton _keepFiltered = new() { Content = "Include all peptides", GroupName = "Filtered" };

    public FilterMatchedPeptidesDlg(int numWithDuplicates, int numUnmatched, int numFiltered, bool single, bool hasSmallMolecules)
    {
        Title = hasSmallMolecules ? "Filter Molecules" : "Filter Peptides";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        if (hasSmallMolecules)
            _keepFiltered.Content = "Include all molecules";

        var filter = ViewLibraryPepMatching.FilterMultipleProteinMatches;
        _addToAll.IsChecked = filter == BackgroundProteome.DuplicateProteinsFilter.AddToAll;
        _firstOccurence.IsChecked = filter == BackgroundProteome.DuplicateProteinsFilter.FirstOccurence;
        _noDuplicates.IsChecked = filter == BackgroundProteome.DuplicateProteinsFilter.NoDuplicates;
        _addUnmatched.IsChecked = Settings.Default.LibraryPeptidesAddUnmatched;
        _filterUnmatched.IsChecked = !Settings.Default.LibraryPeptidesAddUnmatched;
        _keepFiltered.IsChecked = Settings.Default.LibraryPeptidesKeepFiltered;
        _doNotAddFiltered.IsChecked = !Settings.Default.LibraryPeptidesKeepFiltered;

        var fields = new StackPanel { Margin = new Thickness(12), Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Please specify how to handle the following:", Margin = new Thickness(0, 0, 0, 6) });
        if (numWithDuplicates != 0)
        {
            AddQuestion(fields, single ? "This peptide matches multiple proteins." : numWithDuplicates == 1
                    ? "1 peptide matching multiple proteins."
                    : string.Format(CultureInfo.CurrentCulture, "{0} peptides matching multiple proteins.", numWithDuplicates),
                _noDuplicates, _firstOccurence, _addToAll);
        }
        if (numUnmatched != 0)
        {
            AddQuestion(fields, single ? "This peptide does not have a matching protein." : numUnmatched == 1
                    ? "1 peptide without a matching protein."
                    : string.Format(CultureInfo.CurrentCulture, "{0} peptides without matching proteins.", numUnmatched),
                _filterUnmatched, _addUnmatched);
        }
        if (numFiltered != 0)
        {
            string kind = hasSmallMolecules ? "molecule" : "peptide";
            AddQuestion(fields, single
                    ? string.Format(CultureInfo.CurrentCulture, "This {0} does not match the current filter settings.", kind)
                    : numFiltered == 1
                        ? string.Format(CultureInfo.CurrentCulture, "1 {0} not matching the current filter settings.", kind)
                        : string.Format(CultureInfo.CurrentCulture, "{0} {1}s not matching the current filter settings.", numFiltered, kind),
                _doNotAddFiltered, _keepFiltered);
        }

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
    }

    private static void AddQuestion(StackPanel fields, string question, params RadioButton[] answers)
    {
        fields.Children.Add(new TextBlock { Text = question, Margin = new Thickness(0, 6, 0, 0) });
        foreach (var answer in answers)
        {
            answer.Margin = new Thickness(16, 0, 0, 0);
            fields.Children.Add(answer);
        }
    }

    private void OkDialog()
    {
        var duplicateProteinsFilter = BackgroundProteome.DuplicateProteinsFilter.AddToAll;
        if (_noDuplicates.IsChecked == true)
            duplicateProteinsFilter = BackgroundProteome.DuplicateProteinsFilter.NoDuplicates;
        else if (_firstOccurence.IsChecked == true)
            duplicateProteinsFilter = BackgroundProteome.DuplicateProteinsFilter.FirstOccurence;
        Settings.Default.LibraryPeptidesAddDuplicatesEnum = duplicateProteinsFilter.ToString();
        Settings.Default.LibraryPeptidesAddUnmatched = _addUnmatched.IsChecked == true;
        Settings.Default.LibraryPeptidesKeepFiltered = _keepFiltered.IsChecked == true;
        Close(true);
    }
}
