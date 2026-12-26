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
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.SettingsUI;
using pwiz.SkylineAvalonia.Tools;
using SkylineResources = pwiz.Skyline.Properties.Resources;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// Choose iRT Standard Peptides, as Skyline's ChooseIrtStandardPeptidesDlg: the standards of an imported assay library
/// whose peptides do not say which they are. Closes with the <see cref="ChosenIrtStandards"/>, or null when cancelled.
/// </summary>
internal sealed class ChooseIrtStandardPeptidesDlg : Window
{
    private const int TEXT_WIDTH = 270;

    private readonly SrmDocument.DOCUMENT_TYPE _modeUI;
    private readonly ChosenIrtStandards _standards;
    private readonly RadioButton _radioExisting = NewSource("Existing iRT standard:");
    private readonly ComboBox _existing = new() { Name = "comboExisting", Width = TEXT_WIDTH };
    private readonly RadioButton _radioProtein = NewSource("Protein name:");
    private readonly ComboBox _protein = new() { Name = "comboProteins", Width = TEXT_WIDTH };
    private readonly RadioButton _radioList = NewSource("Separate transition list:");
    private readonly TextBox _transitionList = new() { Name = "txtTransitionList", Width = TEXT_WIDTH };

    public ChooseIrtStandardPeptidesDlg(SrmDocument document, SrmDocument.DOCUMENT_TYPE modeUI,
        ICollection<DbIrtPeptide> dbIrtPeptides, IEnumerable<PeptideGroupDocNode> peptideGroups)
    {
        _modeUI = modeUI;
        _standards = new ChosenIrtStandards(document, dbIrtPeptides);
        Title = "Choose iRT Standard Peptides";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _existing.ItemsSource = IrtStandard.ALL.Where(standard => !standard.IsEmpty && !standard.IsAuto).ToList();
        _existing.SelectedIndex = 0;
        ImportAssayLibraryHelper.SeparateProteinGroups(peptideGroups, out var standardProteins, out var otherProteins);
        _protein.ItemsSource = standardProteins.Concat(otherProteins).Select(protein => new ProteinItem(protein)).ToList();

        var browse = new Button { Content = "Browse..." };
        browse.Click += (_, _) => BrowseTransitionList();
        var list = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        list.Children.Add(_transitionList);
        list.Children.Add(browse);

        var fields = new StackPanel { Spacing = 4 };
        AddSource(fields, _radioExisting, _existing);
        AddSource(fields, _radioProtein, _protein);
        AddSource(fields, _radioList, list);
        // As Skyline: the protein with the most likely standards, or a list where no protein has any
        if (standardProteins.Length > 0)
        {
            _protein.SelectedIndex = 0;
            _radioProtein.IsChecked = true;
        }
        else
        {
            _radioProtein.IsEnabled = false;
            ToolTip.SetTip(_radioProtein, "Unavailable (no matching iRT standards found)");
            _radioList.IsChecked = true;
        }

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += async (_, _) => await OkDialogAsync();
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

    /// <summary>Asks for the file, for the Browse button.</summary>
    public FileDialogs FileDialogs { get; set; } = new();

    private static RadioButton NewSource(string text)
    {
        return new RadioButton { Content = text, GroupName = "standards", Margin = new Thickness(0, 8, 0, 0) };
    }

    // A source of the standards, whose field is enabled while it is the one chosen
    private static void AddSource(StackPanel panel, RadioButton source, Control field)
    {
        field.HorizontalAlignment = HorizontalAlignment.Left;
        field.Margin = new Thickness(20, 0, 0, 0);
        field.IsEnabled = false;
        source.IsCheckedChanged += (_, _) => field.IsEnabled = source.IsChecked == true;
        panel.Children.Add(source);
        panel.Children.Add(field);
    }

    private async void BrowseTransitionList()
    {
        string? path = await FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions
        {
            Title = SkylineResources.CreateIrtCalculatorDlg_ImportTextFile_Import_Transition_List__iRT_standards_,
            DefaultExt = TextUtil.EXT_CSV,
            Filter = TextUtil.FileDialogFiltersAll(TextUtil.FileDialogFilter(
                SkylineResources.SkylineWindow_importMassListMenuItem_Click_Transition_List, TextUtil.EXT_CSV, TextUtil.EXT_TSV)),
        });
        if (path != null)
            _transitionList.Text = path;
    }

    private async Task OkDialogAsync()
    {
        bool chosen;
        if (_radioExisting.IsChecked == true)
            chosen = await ChooseExistingAsync();
        else if (_radioProtein.IsChecked == true)
            chosen = await ChooseProteinAsync();
        else
            chosen = await ChooseTransitionListAsync();
        if (chosen)
            Close(_standards);
    }

    private async Task<bool> ChooseExistingAsync()
    {
        var standard = (IrtStandard)_existing.SelectedItem!;
        if (ReferenceEquals(standard, IrtStandard.CIRT_SHORT) && _standards.MatchCirtPeptides() is { } match)
        {
            int count = match.Targets.Length;
            int? standardCount = await new AddIrtStandardsDlg(count, string.Format(CultureInfo.CurrentCulture,
                SkylineResources.LibraryBuildNotificationHandler_AddIrts__0__distinct_CiRT_peptides_were_found__How_many_would_you_like_to_use_as_iRT_standards_,
                count)).ShowDialog<int?>(this);
            if (standardCount == null)
                return false;
            _standards.ChooseCirtPeptides(match, standardCount.Value);
            return true;
        }
        _standards.ChooseStandard(standard);
        return true;
    }

    private async Task<bool> ChooseProteinAsync()
    {
        if (_protein.SelectedItem is not ProteinItem protein)
        {
            await ShowErrorAsync("Please select a protein containing the list of standard peptides for the iRT calculator.", _protein);
            return false;
        }
        _standards.ChooseProtein(protein.Protein);
        return true;
    }

    private async Task<bool> ChooseTransitionListAsync()
    {
        string path = _transitionList.Text ?? string.Empty;
        if (!File.Exists(path))
        {
            await ShowErrorAsync(SkylineResources.CreateIrtCalculatorDlg_OkDialog_Transition_list_field_must_contain_a_path_to_a_valid_file_, _transitionList);
            return false;
        }
        try
        {
            var document = _standards.Document;
            var inputs = new MassListInputs(path);
            var insertPath = new IdentityPath(document.MoleculeGroups.First().Id); // The top of the document
            var docNew = document.ImportMassList(inputs, insertPath, out _, out var irtPeptides, out var librarySpectra, out var errors);
            if (errors.Any())
            {
                // The user says what the columns mean
                var importer = document.PreImportMassList(inputs, null, true, SrmDocument.DOCUMENT_TYPE.none, true, _modeUI);
                var import = await new ImportTransitionListColumnSelectDlg(importer, document, insertPath).ShowDialog<TransitionListImport?>(this);
                if (import == null)
                    return false;
                docNew = import.Document;
                irtPeptides = import.IrtPeptides;
                librarySpectra = import.LibrarySpectra;
            }
            _standards.ChooseTransitionList(docNew, irtPeptides, librarySpectra);
            return true;
        }
        catch (Exception e)
        {
            await ShowErrorAsync(string.Format(CultureInfo.CurrentCulture,
                SkylineResources.CreateIrtCalculatorDlg_OkDialog_Error_reading_iRT_standards_transition_list___0_, e.Message), _transitionList);
            return false;
        }
    }

    private async Task ShowErrorAsync(string message, Control control)
    {
        await MessageDialog.ShowAsync(this, message, MainWindow.AppName);
        control.Focus();
    }

    private sealed record ProteinItem(PeptideGroupDocNode Protein)
    {
        public override string ToString() => Protein.Name;
    }
}
