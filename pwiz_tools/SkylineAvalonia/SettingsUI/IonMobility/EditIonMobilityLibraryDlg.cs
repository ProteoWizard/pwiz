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
using pwiz.Common.Chemistry;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.IonMobility;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.SettingsUI.IonMobility;

/// <summary>
/// Edit Ion Mobility Library, as Skyline's EditIonMobilityLibraryDlg: the name, the library file, created or opened,
/// and its precursor ions with their collisional cross sections and ion mobilities, typed or pasted, measured from
/// the document's results, or imported from a spectral library. OK saves the file and closes with the library;
/// Cancel closes with null.
/// </summary>
internal sealed class EditIonMobilityLibraryDlg : Window
{
    private const string CREATE_OR_OPEN = "Click the Create button to create a new library or the Open button to open an existing library file.";

    private readonly SrmDocument _document;
    private readonly string? _documentFilePath;
    private readonly IReadOnlyCollection<IonMobilityLibrary> _existingLibs;
    private readonly IonMobilityWindowWidthCalculator _windowWidthCalculator;
    private readonly TargetResolver _targetResolver;
    private readonly string? _editingName;
    private readonly TextBox _name = new() { MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _database = new() { Width = 460 };
    private readonly EditableGrid _grid;
    private readonly CheckBox _offsetHighEnergy = new() { Content = "Offset ion mobility values for high energy spectra" };
    private readonly Button _import = new() { Content = "Import..." };
    private readonly Button _useResults = new() { Content = "Use Results" };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center };
    // The ions the grid was last filled with, whose values have digits the grid does not show
    private IReadOnlyList<ValidatingIonMobilityPrecursor> _shownPrecursors = Array.Empty<ValidatingIonMobilityPrecursor>();
    private IReadOnlyList<ValidatingIonMobilityPrecursor>? _originalPrecursors;
    // False until a library file is created or opened, before which there is nothing to put ions in
    private bool _hasDatabase;

    public EditIonMobilityLibraryDlg(SrmDocument document, string? documentFilePath, SrmDocument.DOCUMENT_TYPE modeUI,
        IonMobilityLibrary? library, IEnumerable<IonMobilityLibrary> existingLibs, IonMobilityWindowWidthCalculator windowWidthCalculator)
    {
        _document = document;
        _documentFilePath = documentFilePath;
        _existingLibs = existingLibs.ToList();
        _windowWidthCalculator = windowWidthCalculator;
        _targetResolver = TargetResolver.MakeTargetResolver(document);
        Title = "Edit Ion Mobility Library";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        bool molecules = document.HasSmallMolecules || modeUI != SrmDocument.DOCUMENT_TYPE.proteomic;
        var units = Enum.GetValues(typeof(eIonMobilityUnits)).Cast<eIonMobilityUnits>()
            .Select(IonMobilityFilter.IonMobilityUnitsL10NString).Where(name => name != null).Distinct().ToList();
        _grid = new EditableGrid(new[]
        {
            new EditableGridColumn(molecules ? "Molecule" : "Modified Sequence", "2*"),
            new EditableGridColumn(molecules ? "Adduct" : "Charge", "70"),
            new EditableGridColumn("Collisional Cross Section (sqA)"),
            new EditableGridColumn("Ion Mobility"),
            new EditableGridColumn("Ion Mobility Units", "140", units),
            new EditableGridColumn("High Energy Ion Mobility Offset"),
        }) { Name = "gridViewIonMobilities", Width = 860, Height = 300 };
        _grid.CellsChanged += (_, _) => UpdateCount();
        _name.TextChanged += (_, _) => UpdateControls();
        _offsetHighEnergy.IsCheckedChanged += (_, _) => UpdateControls();

        var create = new Button { Content = "Create..." };
        create.Click += (_, _) => ChooseNewDatabase();
        var open = new Button { Content = "Open..." };
        open.Click += (_, _) => ChooseDatabase();
        _import.Click += (_, _) => ImportFromSpectralLibrary();
        _useResults.Click += (_, _) => GetIonMobilitiesFromResults();

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Name:" });
        fields.Children.Add(_name);
        fields.Children.Add(new TextBlock { Text = "Ion mobility library file:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(Row(_database, create, open));
        fields.Children.Add(new TextBlock { Text = "Measured peptides:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(_grid);
        fields.Children.Add(Row(_import, _useResults, _offsetHighEnergy, _count));

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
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

        if (library is { IsNone: false })
        {
            _name.Text = _editingName = library.Name;
            OpenDatabase(library.FilePath);
        }
        UpdateControls();
        UpdateCount();
    }

    /// <summary>Asks for the library file, for Create and Open.</summary>
    public FileDialogs FileDialogs { get; set; } = new();

    private static Control Row(params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.AddRange(controls);
        return row;
    }

    private string LibraryName => (_name.Text ?? string.Empty).Trim();

    private void UpdateControls()
    {
        _database.IsEnabled = LibraryName.Length > 0;
        _offsetHighEnergy.IsEnabled = _useResults.IsEnabled = _import.IsEnabled = _grid.IsEnabled = _hasDatabase;
        _grid.SetColumnVisible(IonMobilityPrecursorLists.COLUMN_HIGH_ENERGY_OFFSET, _offsetHighEnergy.IsChecked == true);
    }

    private void UpdateCount()
    {
        int count = _grid.Rows.Count;
        _count.Text = string.Format(CultureInfo.CurrentCulture, count <= 1 ? "{0} Precursor Ion" : "{0} Precursor Ions", count);
    }

    /// <summary>As CollisionalCrossSectionGridViewDriver.SetTablePrecursors: says so when an ion has several ion mobilities.</summary>
    private void ShowPrecursors(IEnumerable<ValidatingIonMobilityPrecursor> precursors)
    {
        string? message = IonMobilityPrecursorLists.ValidateUniquePrecursors(precursors, out var minimalSet);
        _shownPrecursors = minimalSet;
        _grid.SetRows(minimalSet.Select(FormatRow));
        if (message != null)
            ShowError(message);
    }

    private static IReadOnlyList<string> FormatRow(ValidatingIonMobilityPrecursor precursor)
    {
        var key = precursor.Precursor;
        return new[]
        {
            key.Target.ToString(),
            key.Target.IsProteomic ? key.Charge.ToString(CultureInfo.CurrentCulture) : key.Adduct.AdductFormula,
            FormatValue(precursor.CollisionalCrossSectionNullable),
            FormatValue(precursor.IonMobilityNullable),
            IonMobilityFilter.IonMobilityUnitsL10NString(precursor.IonMobilityUnits),
            FormatValue(precursor.HighEnergyIonMobilityOffsetNullable),
        };
    }

    // As the N5 format of the grid's columns in Skyline
    private static string FormatValue(double? value) => value?.ToString(@"N5", CultureInfo.CurrentCulture) ?? string.Empty;

    /// <summary>
    /// The ions in the grid, or null with what is wrong with one. A row which still shows an ion as it was filled in
    /// is that ion, with the digits the grid does not show.
    /// </summary>
    private IList<ValidatingIonMobilityPrecursor>? ReadPrecursors(out string? message)
    {
        var shown = _shownPrecursors.ToLookup(precursor => TextUtil.ToEscapedTSV(FormatRow(precursor)));
        var precursors = new List<ValidatingIonMobilityPrecursor>();
        var rows = _grid.Rows;
        for (int i = 0; i < rows.Count; i++)
        {
            var match = shown[TextUtil.ToEscapedTSV(rows[i])].FirstOrDefault();
            if (match != null)
            {
                precursors.Add(match);
                continue;
            }
            message = IonMobilityPrecursorLists.ValidateRow(rows[i].Cast<object>().ToArray(), i + 1, _targetResolver, out int badColumn);
            if (message != null)
            {
                _grid.SetCurrentCell(badColumn, i);
                return null;
            }
            precursors.Add(IonMobilityPrecursorLists.ParseRow(rows[i].ToArray(), _targetResolver));
        }
        message = null;
        return precursors;
    }

    // As EditIonMobilityLibraryDlg.DatabaseChanged, where rows that cannot be read are a change
    private bool DatabaseChanged
    {
        get
        {
            var precursors = ReadPrecursors(out _);
            if (precursors == null)
                return true;
            if (_originalPrecursors == null)
                return precursors.Count > 0;
            if (_originalPrecursors.Count != precursors.Count)
                return true;
            var ionMobilities = IonMobilityLibrary.FlatListToMultiConformerDictionary(precursors);
            return _originalPrecursors.Any(original => !ionMobilities.TryGetValue(original.Precursor, out var values) ||
                                                       !values.Contains(original.GetIonMobilityAndCCS()));
        }
    }

    // Does something which replaces the ions, after asking when the user has changed them
    private async Task<bool> ConfirmReplace(string question) =>
        !DatabaseChanged || await MultiButtonMsgDlg.ShowYesNo(this, question);

    private async void ChooseNewDatabase()
    {
        if (!await ConfirmReplace("Are you sure you want to create a new ion mobility library file?  Any changes to the current library will be lost."))
            return;
        var path = await FileDialogs.ShowSaveFileDialog(this, new FileDialogOptions
        {
            Title = "Create Ion Mobility Library",
            DefaultExt = IonMobilityDb.EXT,
            Filter = TextUtil.FileDialogFiltersAll(IonMobilityLibrarySpec.FILTER_IONMOBILITYLIBRARY),
        });
        if (path != null)
            CreateDatabase(path);
    }

    /// <summary>As EditIonMobilityLibraryDlg.CreateDatabaseFile: an empty library file, named for the file when it has no name.</summary>
    private void CreateDatabase(string path)
    {
        if (LibraryName.Length == 0)
            _name.Text = Path.GetFileNameWithoutExtension(path);
        try
        {
            FileEx.SafeDelete(path);
            IonMobilityDb.CreateIonMobilityDb(path, LibraryName, false);
        }
        catch (Exception x)
        {
            ShowError(TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture,
                "The ion mobility library file {0} could not be created.", path), x.Message));
            return;
        }
        _database.Text = path;
        _hasDatabase = true;
        UpdateControls();
    }

    private async void ChooseDatabase()
    {
        if (!await ConfirmReplace("Are you sure you want to open a new ion mobility library file?  Any changes to the current library will be lost."))
            return;
        var path = await FileDialogs.ShowOpenFileDialog(this, new FileDialogOptions
        {
            Title = "Open Ion Mobility Library",
            DefaultExt = IonMobilityDb.EXT,
            Filter = TextUtil.FileDialogFiltersAll(IonMobilityLibrarySpec.FILTER_IONMOBILITYLIBRARY),
        });
        if (path != null)
            OpenDatabase(path);
    }

    private void OpenDatabase(string path)
    {
        if (!File.Exists(path))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture,
                "The file {0} does not exist. Click the Create button to create a new ion mobility library or click the Open button to find the missing file.", path));
            return;
        }
        if (LibraryName.Length == 0)
            _name.Text = Path.GetFileNameWithoutExtension(path);
        List<ValidatingIonMobilityPrecursor> precursors;
        try
        {
            precursors = IonMobilityDb.GetIonMobilityDb(path, null).GetIonMobilities()
                .Select(value => new ValidatingIonMobilityPrecursor(value)).ToList();
        }
        catch (Exception x)
        {
            ShowError(x.Message);
            return;
        }
        _originalPrecursors = precursors;
        _database.Text = path;
        _hasDatabase = true;
        if (precursors.Any(precursor => precursor.HighEnergyIonMobilityOffset != 0))
            _offsetHighEnergy.IsChecked = true;
        ShowPrecursors(precursors);
        UpdateControls();
    }

    /// <summary>
    /// Use Results, as EditIonMobilityLibraryDlg.GetIonMobilitiesFromResults: the ion mobility at the peak of each
    /// precursor in the document's results, in place of the values the library has for those precursors.
    /// </summary>
    private async void GetIonMobilitiesFromResults()
    {
        var existing = ReadPrecursors(out var message);
        if (existing == null)
        {
            ShowError(message!);
            return;
        }
        bool useHighEnergyOffset = _offsetHighEnergy.IsChecked == true;
        Dictionary<LibKey, IonMobilityAndCCS>? found = null;
        try
        {
            var broker = new ProgressWaitBroker(monitor => found = IonMobilityLibrary.CreateFromResults(_document, _documentFilePath,
                _windowWidthCalculator, useHighEnergyOffset, monitor));
            bool completed = await LongWaitDlg.PerformWork(this, "Finding ion mobility values for peaks", string.Empty, broker.PerformWork);
            if (broker.Status.IsError)
            {
                ShowError(broker.Status.ErrorException.Message);
                return;
            }
            if (!completed || found == null)
                return;
        }
        catch (Exception x)
        {
            ShowError(x.Message);
            return;
        }
        found = IonMobilityPrecursorLists.MergeWithExisting(existing, found);
        _offsetHighEnergy.IsChecked = found.Values.Any(value => value.HighEnergyIonMobilityValueOffset != 0);
        ShowPrecursors(found.Select(pair => new ValidatingIonMobilityPrecursor(pair.Key, pair.Value)));
    }

    /// <summary>
    /// Import, as CollisionalCrossSectionGridViewDriver.ImportFromSpectralLibrary: the ion mobilities a spectral library
    /// has, in place of the values the library being edited has for the same ions.
    /// </summary>
    private async void ImportFromSpectralLibrary()
    {
        var librarySpec = await new ImportIonMobilityFromSpectralLibraryDlg(Settings.Default.SpectralLibraryList.ToList()) { FileDialogs = FileDialogs }.ShowDialog<LibrarySpec?>(this);
        if (librarySpec == null)
            return;
        var existing = ReadPrecursors(out var message);
        if (existing == null)
        {
            ShowError(message!);
            return;
        }
        List<ValidatingIonMobilityPrecursor>? found = null;
        Library? library = null;
        try
        {
            bool completed = await LongWaitDlg.PerformWork(this, "Adding Spectral Library",
                string.Format(CultureInfo.CurrentCulture, "Adding ion mobility data from {0}", librarySpec.FilePath),
                new ProgressWaitBroker(monitor =>
                {
                    library = librarySpec.LoadLibrary(new DefaultFileLoadMonitor(monitor));
                    if (library?.FileCount is > 0 and { } fileCount)
                    {
                        found = IonMobilityPrecursorLists.CollectIonMobilitiesAndCollisionalCrossSections(monitor,
                            IonMobilityPrecursorLists.GetIonMobilityProviders(library), fileCount)?.ToList();
                    }
                }).PerformWork);
            if (!completed)
                return;
        }
        catch (Exception x)
        {
            ShowError(TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture,
                "An error occurred attempting to load the library file {0}.", librarySpec.FilePath), x.Message));
            return;
        }
        finally
        {
            foreach (var pooledStream in library?.ReadStreams ?? Enumerable.Empty<IPooledStream>())
                pooledStream.CloseStream();
        }
        if (found == null || found.Count == 0)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, "The library {0} does not contain ion mobility information.", librarySpec.FilePath));
            return;
        }
        if (existing.Count > 0)
        {
            var values = new Dictionary<LibKey, IonMobilityAndCCS>();
            foreach (var precursor in found)
                values.TryAdd(precursor.Precursor, precursor.GetIonMobilityAndCCS());
            found = IonMobilityPrecursorLists.MergeWithExisting(existing, values)
                .Select(pair => new ValidatingIonMobilityPrecursor(pair.Key, pair.Value)).ToList();
        }
        ShowPrecursors(found);
    }

    /// <summary>As EditIonMobilityLibraryDlg.OkDialog.</summary>
    private async void OkDialog()
    {
        string name = LibraryName;
        if (name.Length == 0)
        {
            ShowError("Please enter a name for the ion mobility library.", _name);
            return;
        }
        if (_existingLibs.Any(library => Equals(library.Name, name) && !Equals(library.Name, _editingName)) &&
            !await MultiButtonMsgDlg.ShowYesNo(this, string.Format(CultureInfo.CurrentCulture,
                "An ion mobility library with the name {0} already exists. Do you want to overwrite it?", name)))
        {
            _name.Focus();
            return;
        }
        string pathText = _database.Text ?? string.Empty;
        if (pathText.Length == 0)
        {
            ShowError(TextUtil.LineSeparate("Please choose a file for the ion mobility library", CREATE_OR_OPEN), _database);
            return;
        }
        if (!Path.IsPathFullyQualified(pathText))
        {
            ShowError(TextUtil.LineSeparate("Please use a full path to a file for the ion mobility library.", CREATE_OR_OPEN), _database);
            return;
        }
        string path = Path.GetFullPath(pathText);
        if (!string.Equals(Path.GetExtension(path), IonMobilityDb.EXT))
            path += IonMobilityDb.EXT;
        var precursors = ReadPrecursors(out var message);
        if (precursors == null)
        {
            ShowError(message!, _grid);
            return;
        }
        try
        {
            Close(IonMobilityLibrary.CreateFromList(name, path, precursors));
        }
        catch (Exception x)
        {
            ShowError(x.Message, _database);
        }
    }

    private void ShowError(string message, Control? control = null)
    {
        control?.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}
