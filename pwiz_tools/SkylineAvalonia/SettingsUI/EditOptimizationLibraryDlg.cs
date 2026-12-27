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
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Optimization;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Edit Optimization Library, as Skyline's EditOptimizationLibraryDlg: the name, the library file, created or opened, and its
/// optimized collision energies or compensation voltages, typed or pasted, found in the document's results, or added from
/// another library. OK saves the file and closes with the library; Cancel closes with null.
/// </summary>
internal sealed class EditOptimizationLibraryDlg : Window
{
    private const string CREATE_OR_OPEN = "Click the Create button to create a new library or the Open button to open an existing library file.";
    private const int COLUMN_PRECURSOR = 0, COLUMN_PRODUCT_ION = 1, COLUMN_VALUE = 2;

    private static readonly (OptimizationType Type, string Name, string One, string Several)[] TYPES =
    {
        (OptimizationType.collision_energy, "Collision Energy", "{0} optimized collision energy", "{0} optimized collision energies"),
        (OptimizationType.compensation_voltage_fine, "Compensation Voltage", "{0} optimized compensation voltage", "{0} optimized compensation voltages"),
    };

    private readonly SrmDocument _document;
    private readonly IReadOnlyList<OptimizationLibrary> _existing;
    private readonly string? _editingName;
    private readonly OptimizationParser _parser;
    private readonly TextBox _name = new() { Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _database = new() { Width = 340 };
    private readonly ComboBox _type = new() { MinWidth = 180, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly EditableGrid _grid = new(new[]
    {
        new EditableGridColumn("Modified Sequence", "2*"), new EditableGridColumn("Product Ion"), new EditableGridColumn("Value"),
    }) { Name = "gridViewLibrary", Width = 500, Height = 260 };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center };
    // The library's optimizations, those of the type showing as they were when the grid was last filled
    private List<DbOptimization> _optimizations = new();
    private DbOptimization[] _original = Array.Empty<DbOptimization>();
    private int _typeIndex;

    public EditOptimizationLibraryDlg(SrmDocument document, OptimizationLibrary? library, IReadOnlyList<OptimizationLibrary> existing)
    {
        _document = document;
        _existing = existing;
        _parser = new OptimizationParser(TargetResolver.MakeTargetResolver(document,
            existing.Where(other => other.IsUsable).SelectMany(other => other.GetOptimizations()).Select(optimization => optimization.Target)));
        Title = "Edit Optimization Library";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _type.ItemsSource = TYPES.Select(type => type.Name).ToList();
        _type.SelectedIndex = 0;
        _type.SelectionChanged += (_, _) => TypeChanged();
        _grid.CellsChanged += (_, _) => UpdateCount();

        var create = new Button { Content = "Create..." };
        create.Click += (_, _) => _ = ChooseDatabase(true);
        var open = new Button { Content = "Open..." };
        open.Click += (_, _) => _ = ChooseDatabase(false);
        var addResults = new MenuItem { Header = "From Results..." };
        addResults.Click += (_, _) => _ = AddResults();
        var addFile = new MenuItem { Header = "From File..." };
        addFile.Click += (_, _) => _ = AddOptimizationLibrary();
        var add = new Button { Content = "Add...", Flyout = new MenuFlyout { Items = { addResults, addFile } } };

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Name:" });
        fields.Children.Add(_name);
        fields.Children.Add(new TextBlock { Text = "Optimization library:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(Row(_database, create, open));
        fields.Children.Add(new TextBlock { Text = "Optimization type:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(_type);
        fields.Children.Add(new TextBlock { Text = "Optimizations:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(_grid);
        fields.Children.Add(Row(add, _count));

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => _ = OkDialog();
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

        if (library != null)
        {
            _name.Text = _editingName = library.Name;
            // Once the window shows, for a message to have an owner
            Opened += (_, _) => OpenDatabase(library.DatabasePath);
        }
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

    private OptimizationType ShownType => TYPES[_typeIndex].Type;

    // A compensation voltage is of the whole precursor
    private bool HasProductIon => ShownType == OptimizationType.collision_energy;

    private void UpdateCount()
    {
        int count = _grid.Rows.Count;
        _count.Text = string.Format(CultureInfo.CurrentCulture, count == 1 ? TYPES[_typeIndex].One : TYPES[_typeIndex].Several, count);
    }

    private void SetOptimizations(IEnumerable<DbOptimization> optimizations)
    {
        _optimizations = optimizations.ToList();
        _grid.SetColumnVisible(COLUMN_PRODUCT_ION, HasProductIon);
        _grid.SetRows(_optimizations.Where(optimization => optimization.Key.OptType == ShownType).Select(optimization => (IReadOnlyList<string>)new[]
        {
            _parser.FormatPrecursor(optimization),
            HasProductIon ? OptimizationParser.FormatProductIon(optimization) : string.Empty,
            optimization.Value.ToString(CultureInfo.CurrentCulture),
        }));
        UpdateCount();
    }

    /// <summary>
    /// Reads the grid into the library's optimizations, or returns false with what is wrong with a row, which becomes the
    /// current one. One the library already has keeps its place in the file.
    /// </summary>
    private bool TryReadGrid(out string message)
    {
        var shown = new Dictionary<OptimizationKey, DbOptimization>();
        foreach (var optimization in _optimizations.Where(optimization => optimization.Key.OptType == ShownType))
            shown.TryAdd(optimization.Key, optimization);
        var read = new Dictionary<OptimizationKey, DbOptimization>();
        var rows = _grid.Rows;
        for (int i = 0; i < rows.Count; i++)
        {
            message = ReadRow(rows[i], out var optimization, out int column) ?? string.Empty;
            if (optimization != null && !read.TryAdd(optimization.Key, optimization))
                message = string.Format(CultureInfo.CurrentCulture, "The optimization {0} appears in the library table more than once.", optimization.Key);
            if (message.Length > 0)
            {
                _grid.SetCurrentCell(column, i);
                return false;
            }
            if (shown.TryGetValue(optimization!.Key, out var existing))
                optimization.Id = existing.Id;
        }
        _optimizations = _optimizations.Where(optimization => optimization.Key.OptType != ShownType).Concat(read.Values).ToList();
        message = string.Empty;
        return true;
    }

    private string? ReadRow(IReadOnlyList<string> row, out DbOptimization? optimization, out int column)
    {
        optimization = null;
        column = COLUMN_PRECURSOR;
        if (string.IsNullOrWhiteSpace(row[COLUMN_PRECURSOR]))
            return "Sequence cannot be empty.";
        if (!_parser.IsValidPrecursor(row[COLUMN_PRECURSOR].Trim()))
            return string.Format(CultureInfo.CurrentCulture, "The value {0} is not a valid modified peptide sequence.", row[COLUMN_PRECURSOR]);
        string? productIon = null;
        var productAdduct = Adduct.EMPTY;
        if (HasProductIon)
        {
            column = COLUMN_PRODUCT_ION;
            if (string.IsNullOrWhiteSpace(row[COLUMN_PRODUCT_ION]))
                return "Product ion cannot be empty.";
            if (!OptimizationParser.IsValidProductIon(row[COLUMN_PRODUCT_ION]))
                return string.Format(CultureInfo.CurrentCulture, "Product ion {0} is invalid.", row[COLUMN_PRODUCT_ION]);
            productIon = OptimizationParser.ParseProductIon(row[COLUMN_PRODUCT_ION], out productAdduct);
        }
        column = COLUMN_VALUE;
        if (!double.TryParse(row[COLUMN_VALUE], NumberStyles.Float, CultureInfo.CurrentCulture, out double value))
            return "Optimized values must be valid decimal numbers.";
        if (HasProductIon && value <= 0)
            return "Optimized values must be greater than zero.";
        column = COLUMN_PRECURSOR;
        var target = _parser.ParsePrecursor(row[COLUMN_PRECURSOR].Trim(), out var adduct);
        optimization = new DbOptimization(ShownType, target, adduct, productIon, productAdduct, value);
        return null;
    }

    // The rows showing must be readable before the other type can take their place
    private void TypeChanged()
    {
        if (_type.SelectedIndex == _typeIndex || _type.SelectedIndex < 0)
            return;
        if (!TryReadGrid(out var message))
        {
            _type.SelectedIndex = _typeIndex;
            ShowError(message);
            return;
        }
        _typeIndex = _type.SelectedIndex;
        SetOptimizations(_optimizations);
    }

    // Rows that cannot be read are a change
    private bool DatabaseChanged => !TryReadGrid(out _) || !_optimizations.ToHashSet().SetEquals(_original);

    private async Task ChooseDatabase(bool create)
    {
        if (DatabaseChanged && !await MultiButtonMsgDlg.ShowYesNo(this, create
                ? "Are you sure you want to create a new optimization library file? Any changes to the current library will be lost."
                : "Are you sure you want to open a new optimization library file? Any changes to the current library will be lost."))
        {
            return;
        }
        var options = new FileDialogOptions
        {
            Title = create ? "Create Optimization Library" : "Open Optimization Library",
            DefaultExt = OptimizationDb.EXT,
            Filter = TextUtil.FileDialogFiltersAll(OptimizationDb.FILTER_OPTDB),
        };
        var path = create ? await FileDialogs.ShowSaveFileDialog(this, options) : await FileDialogs.ShowOpenFileDialog(this, options);
        if (path == null)
            return;
        if (create)
            CreateDatabase(path);
        else
            OpenDatabase(path);
    }

    private void CreateDatabase(string path)
    {
        try
        {
            FileEx.SafeDelete(path);
            OptimizationDb.CreateOptimizationDb(path);
        }
        catch (Exception x)
        {
            ShowError(TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture, "The file {0} could not be created.", path), x.Message));
            return;
        }
        _database.Text = path;
        _original = Array.Empty<DbOptimization>();
        SetOptimizations(_original);
    }

    private void OpenDatabase(string path)
    {
        if (!File.Exists(path))
        {
            ShowError(string.Format(CultureInfo.CurrentCulture,
                "The file {0} does not exist. Click the Create button to create a new library or the Open button to find the missing file.", path));
            return;
        }
        try
        {
            var optimizations = OptimizationDb.GetOptimizationDb(path, null, _document).GetOptimizations().ToArray();
            _original = optimizations.Select(optimization => new DbOptimization(optimization)).ToArray();
            SetOptimizations(optimizations);
            _database.Text = path;
        }
        catch (OptimizationsOpeningException x)
        {
            ShowError(x.Message);
        }
    }

    private async Task AddResults()
    {
        if (!_document.Settings.HasResults)
            ShowError("The active document must contain results in order to add optimized values.");
        else
            await AddToLibrary(OptimizationParser.GetOptimizationsFromResults(_document, ShownType));
    }

    private async Task AddOptimizationLibrary()
    {
        var libraries = Settings.Default.OptimizationLibraryList.Where(library => !library.IsNone &&
            !(Equals(library.Name, _name.Text) && Equals(library.DatabasePath, _database.Text))).ToList();
        var path = await new AddOptimizationLibraryDlg(libraries) { FileDialogs = FileDialogs }.ShowDialog<string?>(this);
        if (path == null)
            return;
        var type = ShownType;
        List<DbOptimization>? optimizations = null;
        try
        {
            var broker = new ProgressWaitBroker(monitor => optimizations = OptimizationDb.GetOptimizationDb(path, monitor, _document)?.GetOptimizations()
                .Where(optimization => optimization.Key.OptType == type).ToList());
            bool completed = await LongWaitDlg.PerformWork(this, "Adding optimization library",
                string.Format(CultureInfo.CurrentCulture, "Adding optimization values from {0}", path), broker.PerformWork);
            if (broker.Status.IsError)
                ShowError(broker.Status.ErrorException.Message);
            if (!completed || broker.Status.IsError)
                return;
        }
        catch (Exception x)
        {
            ShowError(TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture,
                "An error occurred attempting to load the optimization library file {0}.", path), x.Message));
            return;
        }
        if (optimizations != null)
            await AddToLibrary(optimizations);
    }

    /// <summary>Adds the optimizations the library lacks, and does what the user says with those it has another value for.</summary>
    private async Task AddToLibrary(ICollection<DbOptimization> optimizations)
    {
        if (!TryReadGrid(out var message))
        {
            ShowError(message);
            return;
        }
        var byKey = _optimizations.ToDictionary(optimization => optimization.Key);
        var added = optimizations.Where(optimization => !byKey.ContainsKey(optimization.Key)).ToList();
        var changed = optimizations.Where(optimization => byKey.TryGetValue(optimization.Key, out var existing) && !Equals(optimization, existing))
            .OrderBy(optimization => optimization.Key).ToList();
        var action = await new AddOptimizationsDlg(added.Count, changed.Select(optimization => optimization.Key.ToString()).ToList())
            .ShowDialog<AddOptimizationsDlg.ExistingAction?>(this);
        if (action == null)
            return;
        foreach (var optimization in changed)
        {
            var existing = byKey[optimization.Key];
            if (action == AddOptimizationsDlg.ExistingAction.replace)
                existing.Value = optimization.Value;
            else if (action == AddOptimizationsDlg.ExistingAction.average)
                existing.Value = (existing.Value + optimization.Value) / 2;
        }
        SetOptimizations(_optimizations.Concat(added.Select(optimization => new DbOptimization(optimization.Key, optimization.Value))));
    }

    private async Task OkDialog()
    {
        string name = (_name.Text ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            ShowError("Please enter a name for the optimization library.", _name);
            return;
        }
        if (_existing.Any(library => Equals(library.Name, name) && !Equals(library.Name, _editingName)) &&
            !await MultiButtonMsgDlg.ShowYesNo(this, string.Format(CultureInfo.CurrentCulture,
                "A library with the name {0} already exists. Do you want to overwrite it?", name)))
        {
            _name.Focus();
            return;
        }
        string path = _database.Text ?? string.Empty;
        if (path.Length == 0)
        {
            ShowError(TextUtil.LineSeparate("Please choose a library file for the optimization library.", CREATE_OR_OPEN), _database);
            return;
        }
        if (!Path.IsPathFullyQualified(path))
        {
            ShowError(TextUtil.LineSeparate("Please use a full path to a library file for the optimization library.", CREATE_OR_OPEN), _database);
            return;
        }
        if (!string.Equals(Path.GetExtension(path), OptimizationDb.EXT))
            path += OptimizationDb.EXT;
        if (!TryReadGrid(out var message))
        {
            ShowError(message, _grid);
            return;
        }
        try
        {
            var db = File.Exists(path) ? OptimizationDb.GetOptimizationDb(path, null, _document) : OptimizationDb.CreateOptimizationDb(path);
            db = db.UpdateOptimizations(_optimizations, _original);
            Close(new OptimizationLibrary(name, path).ChangeDatabase(db));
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
