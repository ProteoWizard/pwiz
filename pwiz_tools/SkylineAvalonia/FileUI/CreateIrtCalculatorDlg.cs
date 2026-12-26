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
using Avalonia.Media;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Tools;
using SkylineResources = pwiz.Skyline.Properties.Resources;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// What <see cref="CreateIrtCalculatorDlg"/> closes with: the document using the new iRT calculator, with the
/// targets of the standards' transition list if it has one, the iRT values and library intensities of that list,
/// and the standards when they are the peptides of an imported protein instead.
/// </summary>
internal sealed record CreatedIrtCalculator(SrmDocument Document, List<DbIrtPeptide> IrtPeptides,
                                            List<SpectrumMzInfo> LibrarySpectra, HashSet<Target>? ProteinStandards);

/// <summary>
/// Create iRT Calculator, as Skyline's CreateIrtCalculatorDlg: the calculator for the iRT values of an imported
/// transition list, with the peptides of one of its proteins as the standards, or those of a separate transition
/// list, or a calculator's existing database. Closes with a <see cref="CreatedIrtCalculator"/>, or null when cancelled.
/// </summary>
internal sealed class CreateIrtCalculatorDlg : Window
{
    private const int TEXT_WIDTH = 270;

    private readonly SrmDocument _document;
    private readonly SrmDocument.DOCUMENT_TYPE _modeUI;
    private readonly TextBox _name = new() { Width = TEXT_WIDTH, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly RadioButton _radioProtein = NewSource("Create new iRT calculator from protein in imported transition list:");
    private readonly ComboBox _protein = new() { Width = TEXT_WIDTH };
    private readonly TextBox _proteinDatabase = new() { Width = TEXT_WIDTH };
    private readonly RadioButton _radioList = NewSource("Create new iRT calculator from separate transition list:");
    private readonly TextBox _transitionList = new() { Width = TEXT_WIDTH };
    private readonly TextBox _listDatabase = new() { Width = TEXT_WIDTH };
    private readonly RadioButton _radioExisting = NewSource("Open existing iRT calculator");
    private readonly TextBox _existingDatabase = new() { Width = TEXT_WIDTH };

    public CreateIrtCalculatorDlg(SrmDocument document, SrmDocument.DOCUMENT_TYPE modeUI, IEnumerable<PeptideGroupDocNode> peptideGroups)
    {
        _document = document;
        _modeUI = modeUI;
        Title = "Create iRT Calculator";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        ImportAssayLibraryHelper.SeparateProteinGroups(peptideGroups, out var standardProteins, out var otherProteins);
        _protein.ItemsSource = standardProteins.Concat(otherProteins).ToList();
        _protein.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(PeptideGroupDocNode.Name));
        if (standardProteins.Length > 0)
            _protein.SelectedIndex = 0;

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock
        {
            Text = "Document does not have an iRT calculator.  An iRT calculator is necessary to add iRT library values.  Create an iRT calculator?",
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 380,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 6),
        });
        fields.Children.Add(new TextBlock { Text = "Name:" });
        fields.Children.Add(_name);
        fields.Children.Add(_radioProtein);
        fields.Children.Add(NewFields(_radioProtein,
            new TextBlock { Text = "Protein name:" }, _protein,
            new TextBlock { Text = "iRT database:" }, WithBrowse(_proteinDatabase, () => CreateDatabase(_proteinDatabase))));
        fields.Children.Add(_radioList);
        fields.Children.Add(NewFields(_radioList,
            new TextBlock { Text = "Transition list:" }, WithBrowse(_transitionList, BrowseTransitionList),
            new TextBlock { Text = "iRT database:" }, WithBrowse(_listDatabase, () => CreateDatabase(_listDatabase))));
        fields.Children.Add(_radioExisting);
        fields.Children.Add(NewFields(_radioExisting,
            new TextBlock { Text = "iRT database:" }, WithBrowse(_existingDatabase, BrowseDatabase)));
        _radioProtein.IsChecked = true;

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

    /// <summary>Asks for the files, for the Browse buttons.</summary>
    public FileDialogs FileDialogs { get; set; } = new();

    private static RadioButton NewSource(string text)
    {
        return new RadioButton { Content = text, GroupName = "source", Margin = new Thickness(0, 8, 0, 0) };
    }

    // The fields of one source of the calculator, which are enabled while it is the one chosen
    private static StackPanel NewFields(RadioButton source, params Control[] controls)
    {
        var fields = new StackPanel { Spacing = 4, Margin = new Thickness(20, 0, 0, 0), IsEnabled = false };
        foreach (var control in controls)
        {
            control.HorizontalAlignment = HorizontalAlignment.Left;
            fields.Children.Add(control);
        }
        source.IsCheckedChanged += (_, _) => fields.IsEnabled = source.IsChecked == true;
        return fields;
    }

    private static StackPanel WithBrowse(TextBox textBox, Action browse)
    {
        var button = new Button { Content = "Browse..." };
        button.Click += (_, _) => browse();
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(textBox);
        panel.Children.Add(button);
        return panel;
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

    private async void BrowseDatabase()
    {
        string? path = await FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions
        {
            Title = SkylineResources.EditIrtCalcDlg_btnBrowseDb_Click_Open_iRT_Database,
            DefaultExt = IrtDb.EXT,
            Filter = TextUtil.FileDialogFiltersAll(IrtDb.FILTER_IRTDB),
        });
        if (path != null)
            _existingDatabase.Text = path;
    }

    private async void CreateDatabase(TextBox textBox)
    {
        string? path = await FileDialogs.ShowSaveFileDialog(this, new FileDialogOptions
        {
            Title = SkylineResources.EditIrtCalcDlg_btnCreateDb_Click_Create_iRT_Database,
            DefaultExt = IrtDb.EXT,
            Filter = TextUtil.FileDialogFiltersAll(IrtDb.FILTER_IRTDB),
            OverwritePrompt = true,
        });
        if (path == null)
            return;
        if (string.IsNullOrEmpty(_name.Text))
            _name.Text = Path.GetFileNameWithoutExtension(path);
        textBox.Text = path;
    }

    /// <summary>As CreateIrtCalculatorDlg.OkDialog.</summary>
    private async Task OkDialogAsync()
    {
        string name = _name.Text ?? string.Empty;
        if (name.Length == 0)
        {
            await ShowErrorAsync(SkylineResources.CreateIrtCalculatorDlg_OkDialog_Calculator_name_cannot_be_empty, _name);
            return;
        }
        if (Settings.Default.RTScoreCalculatorList.Any(calc => calc.Name == name) &&
            !await MultiButtonMsgDlg.ShowYesNo(this, SkylineResources.CreateIrtCalculatorDlg_OkDialog_A_calculator_with_that_name_already_exists___Do_you_want_to_replace_it_))
        {
            return;
        }
        CreatedIrtCalculator? created;
        if (_radioExisting.IsChecked == true)
            created = await OpenExistingAsync(name);
        else if (_radioList.IsChecked == true)
            created = await CreateFromListAsync(name);
        else
            created = await CreateFromProteinAsync(name);
        if (created != null)
            Close(created);
    }

    private async Task<CreatedIrtCalculator?> OpenExistingAsync(string name)
    {
        string path = _existingDatabase.Text ?? string.Empty;
        if (!File.Exists(path))
        {
            await ShowErrorAsync(SkylineResources.CreateIrtCalculatorDlg_OkDialog_iRT_database_field_must_contain_a_path_to_a_valid_file_, _existingDatabase);
            return null;
        }
        try
        {
            IrtDb.GetIrtDb(path);
        }
        catch (Exception e)
        {
            await ShowErrorAsync(string.Format(CultureInfo.CurrentCulture,
                SkylineResources.CreateIrtCalculatorDlg_OkDialog_Failed_to_open_the_database_file___0_, e.Message), _existingDatabase);
            return null;
        }
        return new CreatedIrtCalculator(ChangeCalculator(name, path), new List<DbIrtPeptide>(), new List<SpectrumMzInfo>(), null);
    }

    private async Task<CreatedIrtCalculator?> CreateFromProteinAsync(string name)
    {
        string path = _proteinDatabase.Text ?? string.Empty;
        if (path.Length == 0)
        {
            await ShowErrorAsync(SkylineResources.CreateIrtCalculatorDlg_OkDialog_iRT_database_field_must_not_be_empty_, _proteinDatabase);
            return null;
        }
        if (_protein.SelectedItem is not PeptideGroupDocNode protein)
        {
            await ShowErrorAsync("Please select a protein containing the list of standard peptides for the iRT calculator.", _protein);
            return null;
        }
        if (!await CreateIrtDatabaseAsync(path))
            return null;
        return new CreatedIrtCalculator(ChangeCalculator(name, path), new List<DbIrtPeptide>(), new List<SpectrumMzInfo>(),
            protein.Molecules.Select(molecule => molecule.ModifiedTarget).ToHashSet());
    }

    private async Task<CreatedIrtCalculator?> CreateFromListAsync(string name)
    {
        string path = _listDatabase.Text ?? string.Empty;
        if (path.Length == 0)
        {
            await ShowErrorAsync(SkylineResources.CreateIrtCalculatorDlg_OkDialog_iRT_database_field_must_not_be_empty_, _listDatabase);
            return null;
        }
        string listPath = _transitionList.Text ?? string.Empty;
        if (!File.Exists(listPath))
        {
            await ShowErrorAsync(SkylineResources.CreateIrtCalculatorDlg_OkDialog_Transition_list_field_must_contain_a_path_to_a_valid_file_, _transitionList);
            return null;
        }
        if (!await CreateIrtDatabaseAsync(path))
            return null;
        try
        {
            var document = ChangeCalculator(name, path);
            var inputs = new MassListInputs(listPath);
            var docNew = document.ImportMassList(inputs, null, out _, out var irtPeptides, out var librarySpectra, out var errors);
            if (errors.Any())
            {
                // The user says what the columns mean
                var importer = document.PreImportMassList(inputs, null, true, SrmDocument.DOCUMENT_TYPE.none, true, _modeUI);
                var import = await new ImportTransitionListColumnSelectDlg(importer, document, null).ShowDialog<TransitionListImport?>(this);
                if (import == null)
                    return null;
                docNew = import.Document;
                irtPeptides = import.IrtPeptides;
                librarySpectra = import.LibrarySpectra;
            }
            return new CreatedIrtCalculator(docNew,
                irtPeptides.Select(rt => new DbIrtPeptide(rt.PeptideSequence, rt.RetentionTime, true, TimeSource.scan)).ToList(),
                librarySpectra, null);
        }
        catch (Exception e)
        {
            await ShowErrorAsync(string.Format(CultureInfo.CurrentCulture,
                SkylineResources.CreateIrtCalculatorDlg_OkDialog_Error_reading_iRT_standards_transition_list___0_, e.Message), _transitionList);
            return null;
        }
    }

    private async Task<bool> CreateIrtDatabaseAsync(string path)
    {
        try
        {
            ImportAssayLibraryHelper.CreateIrtDatabase(path);
            return true;
        }
        catch (Exception e)
        {
            await MessageDialog.ShowAsync(this, e.Message, MainWindow.AppName);
            return false;
        }
    }

    private SrmDocument ChangeCalculator(string name, string databasePath)
    {
        return ImportAssayLibraryHelper.ChangeIrtCalculator(_document, new RCalcIrt(name, databasePath));
    }

    private async Task ShowErrorAsync(string message, Control control)
    {
        await MessageDialog.ShowAsync(this, message, MainWindow.AppName);
        control.Focus();
    }
}
