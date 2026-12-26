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
using Pwiz.Gui.Dialogs;
using pwiz.CommonMsData;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.FileUI;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Edit Isolation Scheme, as Skyline's EditIsolationSchemeDlg: the name, and either the isolation targets of the
/// results data, with the isolation width the results give, the results with a margin, or a fixed width, and a
/// deconvolution, or prespecified isolation windows in a grid of Start, End, and, as Specify Margin and Specify CE
/// Range are checked, Margin and CE Range columns, with the window type (measurement or extraction) of a margin, a
/// deconvolution and the windows per scan of a multiplexed scheme. Calculate... fills the grid with the windows of
/// a <see cref="CalculateIsolationSchemeDlg"/>, and Graph... shows the grid's windows in a
/// <see cref="DiaIsolationWindowsGraphForm"/>. Skyline's Import... (the windows read from data files) is left out, as
/// is the special handling Skyline's grid gives a paste (sorting the windows, an empty End taking the next Start); a
/// paste here fills cells as any <see cref="EditableGrid"/> does.
/// Closes with the isolation scheme, or null when cancelled.
/// </summary>
internal sealed class EditIsolationSchemeDlg : Window
{
    /// <summary>Whether the start and end of a window with a margin are those of the measurement or the extraction.</summary>
    public static class WindowType
    {
        public const string MEASUREMENT = "Measurement";
        public const string EXTRACTION = "Extraction";
    }

    /// <summary>The deconvolution choices, each an <see cref="IsolationScheme.SpecialHandlingType"/>.</summary>
    public static class DeconvolutionMethod
    {
        public const string NONE = "None";
        public const string MSX = "Msx";
        public const string OVERLAP = "Overlap";
        public const string MSX_OVERLAP = "Overlap and MSX";
        public const string FAST_OVERLAP = "Fast Overlap (Experimental)";

        public static readonly IReadOnlyList<string> ALL = new[] { NONE, MSX, OVERLAP, MSX_OVERLAP, FAST_OVERLAP };

        public static bool IsMultiplexed(object? method) => Equals(method, MSX) || Equals(method, MSX_OVERLAP);

        public static bool IsOverlap(object? method) => Equals(method, OVERLAP) || Equals(method, MSX_OVERLAP) || Equals(method, FAST_OVERLAP);

        public static string FromSpecialHandling(string specialHandling)
        {
            switch (specialHandling)
            {
                case IsolationScheme.SpecialHandlingType.OVERLAP:
                    return OVERLAP;
                case IsolationScheme.SpecialHandlingType.MULTIPLEXED:
                    return MSX;
                case IsolationScheme.SpecialHandlingType.OVERLAP_MULTIPLEXED:
                    return MSX_OVERLAP;
                case IsolationScheme.SpecialHandlingType.FAST_OVERLAP:
                    return FAST_OVERLAP;
                default:
                    return NONE;
            }
        }

        public static string ToSpecialHandling(object? method)
        {
            if (Equals(method, OVERLAP))
                return IsolationScheme.SpecialHandlingType.OVERLAP;
            if (Equals(method, MSX))
                return IsolationScheme.SpecialHandlingType.MULTIPLEXED;
            if (Equals(method, MSX_OVERLAP))
                return IsolationScheme.SpecialHandlingType.OVERLAP_MULTIPLEXED;
            if (Equals(method, FAST_OVERLAP))
                return IsolationScheme.SpecialHandlingType.FAST_OVERLAP;
            return IsolationScheme.SpecialHandlingType.NONE;
        }
    }

    /// <summary>The isolation widths of a scheme that uses the results data.</summary>
    public static class IsolationWidthType
    {
        public const string RESULTS = "Results";
        public const string RESULTS_WITH_MARGIN = "Results with margin";
        public const string FIXED = "Fixed";
    }

    // The values of a row of the grid, whichever of its columns show
    private const int COLUMN_START = 0;
    private const int COLUMN_END = 1;
    private const int COLUMN_MARGIN = 2;
    private const int COLUMN_CE_RANGE = 3;
    private static readonly string[] HEADERS = { "Start", "End", "Margin", "CE Range" };

    private readonly IsolationScheme? _isolationScheme;
    private readonly IReadOnlyList<IsolationScheme> _existing;
    private readonly TextBox _name = new() { MinWidth = 240 };
    private readonly RadioButton _useResults = new() { Content = "Use results data isolation targets", GroupName = "IsolationSchemeSource" };
    private readonly RadioButton _prespecified = new() { Content = "Prespecified isolation windows", GroupName = "IsolationSchemeSource" };
    private readonly TextBlock _isolationWidthLabel = new() { Text = "Isolation width:" };
    private readonly ComboBox _isolationWidth = new() { MinWidth = 160 };
    private readonly TextBox _precursorFilter = new() { Width = 70, Name = "textPrecursorFilterMz" };
    private readonly TextBlock _precursorFilterUnits = new() { Text = "m/z", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _deconvolutionLabel = new() { Text = "Deconvolution:" };
    private readonly ComboBox _deconvolution = new() { MinWidth = 200 };
    private readonly CheckBox _specifyMargin = new() { Content = "Specify Margin" };
    private readonly ComboBox _windowType = new() { MinWidth = 140, Name = "comboIsolation", IsVisible = false };
    private readonly CheckBox _specifyCERange = new() { Content = "Specify CE Range" };
    private readonly ContentControl _gridHost = new();
    private EditableGrid _grid;
    // Which of the optional columns the grid shows, and the values of a column it hides, by row
    private bool _gridHasMargin;
    private bool _gridHasCERange;
    private List<string> _hiddenMargins = new();
    private List<string> _hiddenCERanges = new();
    private readonly Button _calculate = new() { Content = "Calculate..." };
    private readonly Button _import = new() { Content = "Import..." };
    private readonly Button _graph = new() { Content = "Graph..." };
    private readonly TextBlock _deconvolutionPreLabel = new() { Text = "Deconvolution:" };
    private readonly ComboBox _deconvolutionPre = new() { MinWidth = 200 };
    private readonly TextBlock _windowsPerScanLabel = new() { Text = "Windows per scan:" };
    private readonly TextBox _windowsPerScan = new() { Width = 70 };
    private object? _lastWindowType = WindowType.MEASUREMENT;

    public EditIsolationSchemeDlg(IsolationScheme? isolationScheme, IEnumerable<IsolationScheme> existing)
    {
        _isolationScheme = isolationScheme;
        _existing = existing.ToList();
        Title = "Edit Isolation Scheme";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _grid = CreateGrid();
        _gridHost.Content = _grid;
        _isolationWidth.ItemsSource = new[] { IsolationWidthType.RESULTS, IsolationWidthType.RESULTS_WITH_MARGIN, IsolationWidthType.FIXED };
        _deconvolution.ItemsSource = DeconvolutionMethod.ALL;
        _deconvolution.SelectedItem = DeconvolutionMethod.NONE;
        _deconvolutionPre.ItemsSource = DeconvolutionMethod.ALL;
        _windowType.ItemsSource = new[] { WindowType.MEASUREMENT, WindowType.EXTRACTION };
        _windowType.SelectedItem = WindowType.MEASUREMENT;
        UpdateIsolationWidths();

        _useResults.IsCheckedChanged += (_, _) => EnableControls();
        _isolationWidth.SelectionChanged += (_, _) => UpdateIsolationWidths();
        _deconvolutionPre.SelectionChanged += (_, _) => UpdateWindowsPerScanEnabled();
        _specifyMargin.IsCheckedChanged += (_, _) =>
        {
            _windowType.IsVisible = _specifyMargin.IsChecked == true;
            UpdateGridColumns();
        };
        _specifyCERange.IsCheckedChanged += (_, _) => UpdateGridColumns();
        _windowType.SelectionChanged += (_, _) => OnWindowTypeChanged();
        _calculate.Click += (_, _) => Calculate();
        _import.Click += async (_, _) => await ImportRanges();
        _graph.Click += (_, _) => OpenGraph();

        LoadIsolationScheme();

        var results = new StackPanel { Spacing = 4, Margin = new Thickness(20, 0, 0, 6) };
        results.Children.Add(_isolationWidthLabel);
        var width = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        width.Children.Add(_isolationWidth);
        width.Children.Add(_precursorFilter);
        width.Children.Add(_precursorFilterUnits);
        results.Children.Add(width);
        results.Children.Add(_deconvolutionLabel);
        _deconvolution.HorizontalAlignment = HorizontalAlignment.Left;
        results.Children.Add(_deconvolution);

        var prespecified = new StackPanel { Spacing = 4, Margin = new Thickness(20, 0, 0, 0) };
        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        options.Children.Add(_specifyMargin);
        options.Children.Add(_specifyCERange);
        prespecified.Children.Add(options);
        _windowType.HorizontalAlignment = HorizontalAlignment.Left;
        prespecified.Children.Add(_windowType);
        prespecified.Children.Add(_gridHost);
        var gridButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        gridButtons.Children.Add(_calculate);
        gridButtons.Children.Add(_import);
        gridButtons.Children.Add(_graph);
        prespecified.Children.Add(gridButtons);
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        var deconvPre = new StackPanel { Spacing = 2 };
        deconvPre.Children.Add(_deconvolutionPreLabel);
        deconvPre.Children.Add(_deconvolutionPre);
        bottom.Children.Add(deconvPre);
        var windowsPerScan = new StackPanel { Spacing = 2 };
        windowsPerScan.Children.Add(_windowsPerScanLabel);
        _windowsPerScan.HorizontalAlignment = HorizontalAlignment.Left;
        windowsPerScan.Children.Add(_windowsPerScan);
        bottom.Children.Add(windowsPerScan);
        prespecified.Children.Add(bottom);

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Name:" });
        _name.HorizontalAlignment = HorizontalAlignment.Left;
        fields.Children.Add(_name);
        _useResults.Margin = new Thickness(0, 6, 0, 0);
        fields.Children.Add(_useResults);
        fields.Children.Add(results);
        fields.Children.Add(_prespecified);
        fields.Children.Add(prespecified);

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
    }

    /// <summary>The fields for the scheme edited, as the IsolationScheme setter of EditIsolationSchemeDlg sets them.</summary>
    private void LoadIsolationScheme()
    {
        var scheme = _isolationScheme;
        _name.Text = scheme?.Name ?? string.Empty;
        if (scheme == null)
        {
            _useResults.IsChecked = true;
            EnableControls();
            _isolationWidth.SelectedItem = IsolationWidthType.RESULTS;
            return;
        }
        if (scheme.FromResults)
        {
            _useResults.IsChecked = true;
            EnableControls();
            if (!scheme.PrecursorFilter.HasValue)
            {
                _isolationWidth.SelectedItem = IsolationWidthType.RESULTS;
            }
            else
            {
                _isolationWidth.SelectedItem = scheme.UseMargin ? IsolationWidthType.RESULTS_WITH_MARGIN : IsolationWidthType.FIXED;
                _precursorFilter.Text = scheme.PrecursorFilter.Value.ToString(CultureInfo.CurrentCulture);
            }
            _deconvolution.SelectedItem = DeconvolutionMethod.FromSpecialHandling(scheme.SpecialHandling);
        }
        else
        {
            _prespecified.IsChecked = true;
            EnableControls();
            var rows = new List<string[]>();
            bool showCERange = false;
            bool showMargin = false;
            foreach (var isolationWindow in scheme.PrespecifiedIsolationWindows)
            {
                // The grid starts with measurement windows, which include their margins
                double start = isolationWindow.Start - (isolationWindow.StartMargin ?? 0);
                double end = isolationWindow.End + (isolationWindow.EndMargin ?? isolationWindow.StartMargin ?? 0);
                rows.Add(new[]
                {
                    FormatNumber(start), FormatNumber(end), FormatNumber(isolationWindow.StartMargin), FormatNumber(isolationWindow.CERange),
                });
                showCERange |= isolationWindow.CERange.HasValue;
                showMargin |= isolationWindow.StartMargin.HasValue;
            }
            _specifyMargin.IsChecked = showMargin;
            _specifyCERange.IsChecked = showCERange;
            SetGridRows(rows);
            _windowsPerScan.Text = scheme.WindowsPerScan?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
            _deconvolutionPre.SelectedItem = DeconvolutionMethod.FromSpecialHandling(scheme.SpecialHandling);
        }
    }

    private static string FormatNumber(double? value)
    {
        return value?.ToString(@"0.####", CultureInfo.CurrentCulture) ?? string.Empty;
    }

    private bool FromResults => _useResults.IsChecked == true;

    private bool SpecifyMargin => _specifyMargin.IsChecked == true;

    private bool SpecifyCERange => _specifyCERange.IsChecked == true;

    private bool Overlap => DeconvolutionMethod.IsOverlap(_deconvolutionPre.SelectedItem);

    private string SpecialHandling => DeconvolutionMethod.ToSpecialHandling(FromResults ? _deconvolution.SelectedItem : _deconvolutionPre.SelectedItem);

    /// <summary>
    /// As EditIsolationSchemeDlg.EnableControls: the fields of the choice made are enabled, the others not, and the
    /// deconvolution moves from the combo box of the choice left to that of the choice made.
    /// </summary>
    private void EnableControls()
    {
        bool fromResults = FromResults;
        object? deconvItem = null;
        _precursorFilter.IsEnabled = fromResults;
        if (_isolationWidth.IsEnabled != fromResults)
        {
            _isolationWidth.IsEnabled = fromResults;
            _isolationWidth.SelectedItem = fromResults ? IsolationWidthType.RESULTS : null;
        }
        _isolationWidthLabel.IsEnabled = fromResults;
        _precursorFilterUnits.IsEnabled = fromResults;
        _deconvolutionLabel.IsEnabled = fromResults;
        if (_deconvolution.IsEnabled != fromResults)
        {
            _deconvolution.IsEnabled = fromResults;
            deconvItem = _deconvolution.SelectedItem;
            _deconvolution.SelectedItem = _deconvolutionPre.SelectedItem;
        }

        _calculate.IsEnabled = !fromResults;
        _import.IsEnabled = !fromResults;
        _graph.IsEnabled = !fromResults;
        _gridHost.IsEnabled = !fromResults;
        _specifyMargin.IsEnabled = !fromResults;
        _specifyCERange.IsEnabled = !fromResults;
        _windowType.IsEnabled = !fromResults;
        _deconvolutionPreLabel.IsEnabled = !fromResults;
        if (_deconvolutionPre.IsEnabled == fromResults)
        {
            _deconvolutionPre.IsEnabled = !fromResults;
            _deconvolutionPre.SelectedItem = deconvItem;
        }
        UpdateWindowsPerScanEnabled();
    }

    /// <summary>As EditIsolationSchemeDlg.comboDeconv_SelectedIndexChanged: windows per scan are for a multiplexed scheme.</summary>
    private void UpdateWindowsPerScanEnabled()
    {
        _windowsPerScanLabel.IsEnabled = _windowsPerScan.IsEnabled =
            !FromResults && DeconvolutionMethod.IsMultiplexed(_deconvolutionPre.SelectedItem);
    }

    /// <summary>As EditIsolationSchemeDlg.UpdateIsolationWidths: a width other than the results' shows its default width.</summary>
    private void UpdateIsolationWidths()
    {
        var selected = _isolationWidth.SelectedItem;
        if (selected == null || Equals(selected, IsolationWidthType.RESULTS))
        {
            _precursorFilter.Text = string.Empty;
            _precursorFilter.IsVisible = false;
            _precursorFilterUnits.IsVisible = false;
        }
        else
        {
            double filterWidth = Equals(selected, IsolationWidthType.RESULTS_WITH_MARGIN)
                ? TransitionFullScan.DEFAULT_PRECURSOR_MULTI_FILTER_MARGIN
                : TransitionFullScan.DEFAULT_PRECURSOR_MULTI_FILTER;
            _precursorFilter.Text = filterWidth.ToString(CultureInfo.CurrentCulture);
            _precursorFilter.IsVisible = true;
            _precursorFilterUnits.IsVisible = true;
        }
    }

    private EditableGrid CreateGrid()
    {
        var columns = new List<EditableGridColumn> { new(HEADERS[COLUMN_START]), new(HEADERS[COLUMN_END]) };
        if (_gridHasMargin)
            columns.Add(new EditableGridColumn(HEADERS[COLUMN_MARGIN]));
        if (_gridHasCERange)
            columns.Add(new EditableGridColumn(HEADERS[COLUMN_CE_RANGE]));
        return new EditableGrid(columns) { Height = 200, Width = 360 };
    }

    /// <summary>The rows of the grid, each with its start, end, margin and CE range, a hidden column's values kept from when it showed.</summary>
    private List<string[]> GetGridRows()
    {
        var rows = new List<string[]>();
        var gridRows = _grid.Rows;
        for (int i = 0; i < gridRows.Count; i++)
        {
            var gridRow = gridRows[i];
            int column = 2;
            rows.Add(new[]
            {
                gridRow[0].Trim(),
                gridRow[1].Trim(),
                _gridHasMargin ? gridRow[column++].Trim() : i < _hiddenMargins.Count ? _hiddenMargins[i] : string.Empty,
                _gridHasCERange ? gridRow[column].Trim() : i < _hiddenCERanges.Count ? _hiddenCERanges[i] : string.Empty,
            });
        }
        return rows;
    }

    /// <summary>Shows rows of start, end, margin and CE range in the grid, keeping the values of the columns it hides.</summary>
    private void SetGridRows(IReadOnlyList<string[]> rows)
    {
        _hiddenMargins = _gridHasMargin ? new List<string>() : rows.Select(row => row[COLUMN_MARGIN]).ToList();
        _hiddenCERanges = _gridHasCERange ? new List<string>() : rows.Select(row => row[COLUMN_CE_RANGE]).ToList();
        _grid.SetRows(rows.Select(row =>
        {
            var cells = new List<string> { row[COLUMN_START], row[COLUMN_END] };
            if (_gridHasMargin)
                cells.Add(row[COLUMN_MARGIN]);
            if (_gridHasCERange)
                cells.Add(row[COLUMN_CE_RANGE]);
            return (IReadOnlyList<string>)cells;
        }));
    }

    /// <summary>As the Specify Margin and Specify CE Range check boxes show and hide Skyline's grid columns: a new grid with the columns checked, and the same values.</summary>
    private void UpdateGridColumns()
    {
        if (_gridHasMargin == SpecifyMargin && _gridHasCERange == SpecifyCERange)
            return;
        var rows = GetGridRows();
        _gridHasMargin = SpecifyMargin;
        _gridHasCERange = SpecifyCERange;
        _grid = CreateGrid();
        _gridHost.Content = _grid;
        SetGridRows(rows);
    }

    /// <summary>
    /// As EditIsolationSchemeDlg.comboIsolation_SelectedIndexChanged: measurement windows include their margins,
    /// extraction windows do not, so the start and end of each window move by its margin.
    /// </summary>
    private void OnWindowTypeChanged()
    {
        if (Equals(_windowType.SelectedItem, _lastWindowType))
            return;
        _lastWindowType = _windowType.SelectedItem;
        bool isIsolation = Equals(_windowType.SelectedItem, WindowType.MEASUREMENT);
        var rows = GetGridRows();
        foreach (var row in rows)
        {
            double margin = TryParseNumber(row[COLUMN_MARGIN], out double value) ? value : 0;
            if (TryParseNumber(row[COLUMN_START], out double start))
                row[COLUMN_START] = FormatNumber(isIsolation ? start - margin : start + margin);
            if (TryParseNumber(row[COLUMN_END], out double end))
                row[COLUMN_END] = FormatNumber(isIsolation ? end + margin : end - margin);
        }
        SetGridRows(rows);
    }

    private static bool TryParseNumber(string text, out double value)
    {
        return double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }

    /// <summary>As EditIsolationSchemeDlg.Calculate: the grid gets the windows of a <see cref="CalculateIsolationSchemeDlg"/>, with its settings.</summary>
    private void Calculate()
    {
        new CalculateIsolationSchemeDlg().ShowDialog<CalculatedIsolationScheme?>(this).ContinueWith(task =>
        {
            if (task.Result is not { } calculated)
                return;
            SetGridRows(Array.Empty<string[]>());
            var windows = calculated.Windows;
            if (windows.Count == 0)
                return;
            _specifyMargin.IsChecked = windows[0].StartMargin.HasValue && !Equals(windows[0].StartMargin!.Value, 0.0);
            _specifyCERange.IsChecked = windows[0].CERange.HasValue;
            _windowType.SelectedItem = calculated.IsIsolation ? WindowType.MEASUREMENT : WindowType.EXTRACTION;
            SetGridRows(windows.Select(window => new[]
            {
                FormatNumber(window.Start), FormatNumber(window.End), FormatNumber(window.StartMargin), FormatNumber(window.CERange),
            }).ToList());
            _deconvolutionPre.SelectedItem = calculated.Deconvolution;
            _windowsPerScan.Text = calculated.WindowsPerScan?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>As EditIsolationSchemeDlg.ImportRanges: the windows become those the chosen data files were acquired with.</summary>
    private async Task ImportRanges()
    {
        var dataSources = await new OpenDataSourceDialog(Settings.Default.ActiveDirectory).ShowDialog<MsDataFileUri[]?>(this);
        if (dataSources == null || dataSources.Length == 0)
            return;
        IsolationScheme? isolationScheme = null;
        var broker = new ProgressWaitBroker(monitor => isolationScheme = new IsolationSchemeReader(dataSources).Import(@"temp", monitor));
        try
        {
            await LongWaitDlg.PerformWork(this, MainWindow.AppName, "Reading isolation scheme...", broker.PerformWork);
            if (broker.Status.IsError)
                throw broker.Status.ErrorException;
        }
        catch (Exception x)
        {
            ShowError(this, string.Join(Environment.NewLine, "Failed reading isolation scheme.", x.Message), _import);
            return;
        }
        if (isolationScheme == null)
            return;
        var windows = isolationScheme.PrespecifiedIsolationWindows;
        _specifyMargin.IsChecked = windows.Count(window => window.StartMargin.HasValue) > 1;
        _deconvolutionPre.SelectedItem = isolationScheme.SpecialHandling == IsolationScheme.SpecialHandlingType.OVERLAP_MULTIPLEXED
            ? DeconvolutionMethod.OVERLAP
            : DeconvolutionMethod.NONE;
        SetGridRows(windows.Select(window => new[]
        {
            FormatNumber(window.Start), FormatNumber(window.End), FormatNumber(window.StartMargin), string.Empty,
        }).ToList());
    }

    /// <summary>
    /// As EditIsolationSchemeDlg.OpenGraph: the grid's windows in a <see cref="DiaIsolationWindowsGraphForm"/>, unless
    /// the scheme is multiplexed, which cannot be graphed, or the grid's windows are not valid, which is said instead.
    /// </summary>
    private void OpenGraph()
    {
        if (DeconvolutionMethod.IsMultiplexed(_deconvolutionPre.SelectedItem))
        {
            ShowError(this, "Multiplex graphing is not supported.", null);
            return;
        }
        var windows = GetIsolationWindows();
        if (windows == null)
            return;
        new DiaIsolationWindowsGraphForm(windows, SpecifyMargin, _deconvolutionPre.SelectedItem).ShowDialog(this);
    }

    /// <summary>As EditIsolationSchemeDlg.OkDialog.</summary>
    private void OkDialog()
    {
        string name = (_name.Text ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            ShowError(this, "Name cannot be empty.", _name);
            return;
        }
        if (_existing.Any(scheme => !ReferenceEquals(_isolationScheme, scheme) && Equals(name, scheme.Name)))
        {
            ShowError(this, string.Format(CultureInfo.CurrentCulture, "The isolation scheme named '{0}' already exists.", name), _name);
            return;
        }

        if (FromResults)
        {
            double? precursorFilter = null;
            bool filterMargin = Equals(_isolationWidth.SelectedItem, IsolationWidthType.RESULTS_WITH_MARGIN);
            if (!Equals(_isolationWidth.SelectedItem, IsolationWidthType.RESULTS))
            {
                double minFilt = filterMargin ? 0 : TransitionFullScan.MIN_PRECURSOR_MULTI_FILTER;
                double maxFilt = filterMargin
                    ? TransitionFullScan.MAX_PRECURSOR_MULTI_FILTER_MARGIN
                    : TransitionFullScan.MAX_PRECURSOR_MULTI_FILTER;
                if (!ValidateDecimal(this, _precursorFilter, "Isolation width", minFilt, maxFilt, out double precFilt))
                    return;
                precursorFilter = precFilt;
            }
            IsolationScheme isolationScheme;
            try
            {
                isolationScheme = new IsolationScheme(name, SpecialHandling, precursorFilter, null, filterMargin);
            }
            catch (InvalidDataException exception)
            {
                ShowError(this, exception.Message, null);
                return;
            }
            Close(isolationScheme);
            return;
        }

        // Validate prespecified windows.
        var windowList = GetIsolationWindows();
        if (windowList == null)
            return;

        // Must be at least one window.
        if (windowList.Count == 0)
        {
            _grid.SetCurrentCell(COLUMN_START, 0);
            ShowError(this, "Specify Start and End values for at least one isolation window.", _grid);
            return;
        }

        int? windowsPerScan = null;
        if (Equals(SpecialHandling, IsolationScheme.SpecialHandlingType.MULTIPLEXED))
        {
            if (!ValidateInteger(this, _windowsPerScan, "Windows per scan", IsolationScheme.MIN_MULTIPLEXED_ISOLATION_WINDOWS,
                    IsolationScheme.MAX_MULTIPLEXED_ISOLATION_WINDOWS, out int x))
            {
                return;
            }
            windowsPerScan = x;
        }

        // Check for overlap and gaps, asking about the first of each found
        var questions = new List<string>();
        var sortedWindowList = windowList.OrderBy(o => o.Start).ToList();
        bool gapsFound = false;
        bool overlapsFound = false;
        bool overlap = Overlap;
        int increment = overlap ? 2 : 1;
        int subtraction = overlap ? 3 : 1;
        const double tolerance = 0.001;
        for (int i = 0; i < sortedWindowList.Count - subtraction; i += increment)
        {
            for (int j = 0; j < increment; j++)
            {
                var current = sortedWindowList[i + j];
                var next = sortedWindowList[i + j + increment];
                if (!gapsFound && next.Start - current.End > tolerance)
                {
                    questions.Add("There are gaps in a single cycle of your extraction windows. Are you sure you want to continue?");
                    gapsFound = true;
                }
                else if (!overlapsFound && current.End - next.Start > tolerance)
                {
                    questions.Add("There are overlaps in a single cycle of your extraction windows. Are you sure you want to continue?");
                    overlapsFound = true;
                }
            }
        }

        string specialHandling = SpecialHandling;
        AskThen(questions, 0, () =>
        {
            IsolationScheme isolationScheme;
            try
            {
                isolationScheme = new IsolationScheme(name, windowList, specialHandling, windowsPerScan);
            }
            catch (InvalidDataException exception)
            {
                ShowError(this, exception.Message, null);
                return;
            }
            Close(isolationScheme);
        });
    }

    /// <summary>Asks each question from <paramref name="index"/> on, and does <paramref name="action"/> once each is answered Yes.</summary>
    private void AskThen(IReadOnlyList<string> questions, int index, Action action)
    {
        if (index >= questions.Count)
        {
            action();
            return;
        }
        MultiButtonMsgDlg.ShowYesNo(this, questions[index]).ContinueWith(task =>
        {
            if (task.Result)
                AskThen(questions, index + 1, action);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As EditIsolationSchemeDlg.GetIsolationWindows: a window for each row of the grid, or null after saying what
    /// a row lacks or what is wrong with it.
    /// </summary>
    private List<IsolationWindow>? GetIsolationWindows()
    {
        var rows = GetGridRows();
        // Rows the user emptied are left out, as a DataGridView has none
        var rowIndexes = Enumerable.Range(0, rows.Count).Where(i => !IsEmptyRow(rows[i])).ToList();

        // Overlap requires an even number of windows
        if (Overlap && rowIndexes.Count % 2 == 1)
        {
            ShowError(this, "Overlap requires an even number of windows.", null);
            return null;
        }

        bool isMeasurement = Equals(_windowType.SelectedItem, WindowType.MEASUREMENT);
        var windowList = new List<IsolationWindow>();
        foreach (int row in rowIndexes)
        {
            var values = new double?[HEADERS.Length];
            for (int column = 0; column < HEADERS.Length; column++)
            {
                if (!IsColumnShown(column) || rows[row][column].Length == 0)
                    continue;
                if (!TryParseNumber(rows[row][column], out double value))
                {
                    SelectCell(column, row);
                    ShowError(this, string.Format(CultureInfo.CurrentCulture, "{0} must be a valid number.", HEADERS[column]), _grid);
                    return null;
                }
                values[column] = value;
            }

            // Report any problems in this row.
            int errorCell = FindErrorCell(values);
            if (errorCell >= COLUMN_START)
            {
                SelectCell(errorCell, row);
                ShowError(this, string.Format(CultureInfo.CurrentCulture, "Specify {0} for isolation window.", HEADERS[errorCell]), _grid);
                return null;
            }

            try
            {
                windowList.Add(IsolationWindow.CreateWithMargin(values[COLUMN_START]!.Value, values[COLUMN_END]!.Value,
                    isMeasurement, null,
                    SpecifyMargin ? values[COLUMN_MARGIN] : null,
                    SpecifyCERange ? values[COLUMN_CE_RANGE] : null));
            }
            catch (InvalidDataException exception)
            {
                SelectCell(COLUMN_START, row);
                ShowError(this, exception.Message, _grid);
                return null;
            }
        }
        return windowList;
    }

    private bool IsEmptyRow(string[] row)
    {
        return Enumerable.Range(0, HEADERS.Length).All(column => !IsColumnShown(column) || row[column].Length == 0);
    }

    private bool IsColumnShown(int column)
    {
        return column switch
        {
            COLUMN_MARGIN => _gridHasMargin,
            COLUMN_CE_RANGE => _gridHasCERange,
            _ => true,
        };
    }

    private int FindErrorCell(double?[] values)
    {
        if (!values[COLUMN_START].HasValue)
            return COLUMN_START;
        if (!values[COLUMN_END].HasValue)
            return COLUMN_END;
        if (SpecifyMargin && !values[COLUMN_MARGIN].HasValue)
            return COLUMN_MARGIN;
        if (SpecifyCERange && !values[COLUMN_CE_RANGE].HasValue)
            return COLUMN_CE_RANGE;
        return -1;
    }

    /// <summary>Makes the cell of a row's value the current one, a value given by its place among start, end, margin and CE range.</summary>
    private void SelectCell(int column, int row)
    {
        int gridColumn = column;
        if (column == COLUMN_CE_RANGE && !_gridHasMargin)
            gridColumn--;
        _grid.SetCurrentCell(gridColumn, row);
    }

    /// <summary>As MessageBoxHelper.ValidateDecimalTextBox with a minimum and a maximum, the field named by its label.</summary>
    public static bool ValidateDecimal(Window owner, TextBox textBox, string name, double min, double max, out double value)
    {
        if (!double.TryParse(textBox.Text?.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
            double.IsNaN(value) || double.IsInfinity(value))
        {
            ShowError(owner, string.Format(CultureInfo.CurrentCulture, "{0} must contain a decimal value.", name), textBox);
            return false;
        }
        return CheckRange(owner, textBox, name, min, max, value);
    }

    /// <summary>As MessageBoxHelper.ValidateNumberTextBox with a minimum and a maximum, the field named by its label.</summary>
    public static bool ValidateInteger(Window owner, TextBox textBox, string name, int min, int max, out int value)
    {
        if (!int.TryParse(textBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out value))
        {
            ShowError(owner, string.Format(CultureInfo.CurrentCulture, "{0} must contain an integer.", name), textBox);
            return false;
        }
        return CheckRange(owner, textBox, name, min, max, value);
    }

    private static bool CheckRange(Window owner, TextBox textBox, string name, double min, double max, double value)
    {
        if (value < min)
        {
            ShowError(owner, string.Format(CultureInfo.CurrentCulture, "{0} must be greater than or equal to {1}.", name, min), textBox);
            return false;
        }
        if (value > max)
        {
            ShowError(owner, string.Format(CultureInfo.CurrentCulture, "{0} must be less than or equal to {1}.", name, max), textBox);
            return false;
        }
        return true;
    }

    private static void ShowError(Window owner, string message, Control? control)
    {
        control?.Focus();
        _ = MessageDialog.ShowAsync(owner, message, MainWindow.AppName);
    }
}
