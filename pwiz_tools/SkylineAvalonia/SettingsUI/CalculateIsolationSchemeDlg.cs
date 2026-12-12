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
using pwiz.Skyline.Model.DocSettings;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// An isolation window as the isolation scheme editor's grid shows it: its start and end, and its margin and
/// collision energy range when it has them.
/// </summary>
internal sealed record CalculatedIsolationWindow(double Start, double End, double? StartMargin, double? CERange);

/// <summary>
/// The windows a <see cref="CalculateIsolationSchemeDlg"/> calculated, whether their start and end are those of
/// the measurement (rather than the extraction), the deconvolution chosen, and the windows per scan of a
/// multiplexed scheme.
/// </summary>
internal sealed record CalculatedIsolationScheme(IReadOnlyList<CalculatedIsolationWindow> Windows, bool IsIsolation,
    string Deconvolution, int? WindowsPerScan);

/// <summary>
/// Calculate Isolation Scheme, as Skyline's CalculateIsolationSchemeDlg: windows of a width between a start and an
/// end m/z, each with an optional margin and collision energy range, measured or extracted, overlapping by half for
/// an overlap deconvolution, a multiple of the windows per scan for a multiplexed one, and placed where m/z values
/// are fewest when window placement is optimized. The window count shows as the fields change. Closes with a
/// <see cref="CalculatedIsolationScheme"/>, or null when cancelled.
/// </summary>
internal sealed class CalculateIsolationSchemeDlg : Window
{
    private const double OPTIMIZED_WINDOW_WIDTH_MULTIPLE = 1.00045475;
    private const double OPTIMIZED_WINDOW_OFFSET = 0.25;
    private const int MAX_GENERATED_WINDOWS = 1000;

    private readonly TextBox _start = new() { Width = 90 };
    private readonly TextBox _end = new() { Width = 90 };
    private readonly TextBox _width = new() { Width = 90 };
    private readonly TextBox _margin = new() { Width = 90 };
    private readonly TextBox _ceRange = new() { Width = 90 };
    private readonly ComboBox _windowType = new() { MinWidth = 140 };
    private readonly ComboBox _deconvolution = new() { MinWidth = 200 };
    private readonly TextBlock _windowsPerScanLabel = new() { Text = "Windows per scan:" };
    private readonly TextBox _windowsPerScan = new() { Width = 90 };
    private readonly CheckBox _optimizeWindowPlacement = new() { Content = "Optimize window placement" };
    private readonly TextBlock _windowCount = new() { MinWidth = 60 };

    public CalculateIsolationSchemeDlg()
    {
        Title = "Calculate Isolation Scheme";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _windowType.ItemsSource = new[] { EditIsolationSchemeDlg.WindowType.MEASUREMENT, EditIsolationSchemeDlg.WindowType.EXTRACTION };
        _windowType.SelectedItem = EditIsolationSchemeDlg.WindowType.MEASUREMENT;
        _deconvolution.ItemsSource = EditIsolationSchemeDlg.DeconvolutionMethod.ALL;
        _deconvolution.SelectedItem = EditIsolationSchemeDlg.DeconvolutionMethod.NONE;
        UpdateWindowsPerScanEnabled();

        _start.TextChanged += (_, _) => UpdateWindowCount();
        _end.TextChanged += (_, _) => UpdateWindowCount();
        _width.TextChanged += (_, _) => UpdateWindowCount();
        _windowsPerScan.TextChanged += (_, _) => UpdateWindowCount();
        _margin.TextChanged += (_, _) =>
        {
            if (IsIsolation)
                UpdateWindowCount();
        };
        _optimizeWindowPlacement.IsCheckedChanged += (_, _) => UpdateWindowCount();
        _windowType.SelectionChanged += (_, _) => UpdateWindowCount();
        _deconvolution.SelectionChanged += (_, _) =>
        {
            UpdateWindowsPerScanEnabled();
            UpdateWindowCount();
        };

        var fields = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto"),
        };
        AddCell(fields, Field("Start m/z:", _start), 0, 0);
        AddCell(fields, Field("End m/z:", _end), 0, 1);
        AddCell(fields, Field("Window width:", _width), 1, 0);
        AddCell(fields, Field("Margin width:", _margin), 1, 1);
        AddCell(fields, Field("CE range:", _ceRange), 2, 0);
        AddCell(fields, Field("Window type:", _windowType), 2, 1);
        AddCell(fields, Field("Deconvolution:", _deconvolution), 3, 0);
        var windowsPerScan = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 16, 6) };
        windowsPerScan.Children.Add(_windowsPerScanLabel);
        windowsPerScan.Children.Add(_windowsPerScan);
        _windowsPerScan.HorizontalAlignment = HorizontalAlignment.Left;
        AddCell(fields, windowsPerScan, 3, 1);
        var count = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        count.Children.Add(new TextBlock { Text = "Window Count:" });
        count.Children.Add(_windowCount);

        var content = new StackPanel { Spacing = 6 };
        content.Children.Add(fields);
        content.Children.Add(_optimizeWindowPlacement);
        content.Children.Add(count);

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
        panel.Children.Add(content);
        Content = panel;
    }

    private static void AddCell(Grid grid, Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }

    private static Control Field(string label, Control control)
    {
        var field = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 16, 6) };
        field.Children.Add(new TextBlock { Text = label });
        control.HorizontalAlignment = HorizontalAlignment.Left;
        field.Children.Add(control);
        return field;
    }

    private string Deconvolution => _deconvolution.SelectedItem as string ?? EditIsolationSchemeDlg.DeconvolutionMethod.NONE;

    private bool Multiplexed => EditIsolationSchemeDlg.DeconvolutionMethod.IsMultiplexed(Deconvolution);

    private double Overlap => EditIsolationSchemeDlg.DeconvolutionMethod.IsOverlap(Deconvolution) ? 50 : 0;

    private bool IsIsolation => Equals(_windowType.SelectedItem, EditIsolationSchemeDlg.WindowType.MEASUREMENT);

    private bool OptimizeWindowPlacement => _optimizeWindowPlacement.IsChecked == true;

    private void UpdateWindowsPerScanEnabled()
    {
        _windowsPerScanLabel.IsEnabled = _windowsPerScan.IsEnabled = Multiplexed;
    }

    private static bool TryParse(TextBox textBox, out double value)
    {
        return double.TryParse(textBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }

    /// <summary>The windows the fields describe, as CalculateIsolationSchemeDlg.CreateIsolationWindows: none when they do not describe any.</summary>
    private List<CalculatedIsolationWindow> CreateIsolationWindows()
    {
        var isolationWindows = new List<CalculatedIsolationWindow>();
        int windowsPerScan = 0;
        double overlap = Overlap;
        TryParse(_margin, out double margin);

        // No isolation windows if we don't have enough information or it is nonsense.
        if (!TryParse(_start, out double start) ||
            !TryParse(_end, out double end) ||
            !TryParse(_width, out double windowWidth) ||
            (Multiplexed && !int.TryParse(_windowsPerScan.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out windowsPerScan)))
        {
            return isolationWindows;
        }

        bool isIsolation = IsIsolation;
        if (isIsolation)
        {
            start += margin;
            end -= margin;
            windowWidth -= 2 * margin;
        }

        if (start >= end || windowWidth <= 0 || overlap >= 100 || (Multiplexed && windowsPerScan == 0))
            return isolationWindows;

        // Calculate how many windows will be needed.
        double windowStep = windowWidth * (100 - overlap) / 100;
        int windowCount = (int)Math.Ceiling((end - start) / windowStep);
        if (Multiplexed && windowCount % windowsPerScan != 0)
            windowCount = (windowCount / windowsPerScan + 1) * windowsPerScan;

        // Optimized placement aligns windows with the low spots in m/z space, adjusting both the window width
        // and the starting offset of the windows.
        if (OptimizeWindowPlacement)
        {
            windowStep = Math.Ceiling(windowWidth * (100 - overlap) / 100) * OPTIMIZED_WINDOW_WIDTH_MULTIPLE;
            windowWidth = Math.Ceiling(windowWidth) * OPTIMIZED_WINDOW_WIDTH_MULTIPLE;
            start = Math.Ceiling(start / OPTIMIZED_WINDOW_WIDTH_MULTIPLE) * OPTIMIZED_WINDOW_WIDTH_MULTIPLE + OPTIMIZED_WINDOW_OFFSET;
        }

        while (start + (windowCount - 1) * windowStep + windowWidth > TransitionFullScan.MAX_RES_MZ || windowCount > MAX_GENERATED_WINDOWS)
            windowCount -= Multiplexed ? windowsPerScan : 1;

        double? ceRange = null;
        if (!string.IsNullOrWhiteSpace(_ceRange.Text) && TryParse(_ceRange, out double ceRangeValue))
            ceRange = ceRangeValue;

        // Generate window list.
        bool generateMargin = !Equals(margin, 0.0);
        if (overlap > 0)
        {
            if (windowCount % 2 == 0)
                windowCount++;
            windowCount++;
            start -= windowWidth - windowStep;
        }
        for (int i = 0; i < windowCount; i++, start += windowStep)
        {
            // Apply instrument limits to method start and end.
            var methodStart = Math.Max(start - margin, TransitionFullScan.MIN_RES_MZ);
            var methodEnd = Math.Min(start + windowWidth + margin, TransitionFullScan.MAX_RES_MZ);

            // Skip this isolation window if it is empty due to instrument limits.
            if (methodStart + margin >= methodEnd - margin)
                continue;

            var window = new CalculatedIsolationWindow(
                methodStart + (isIsolation ? 0 : margin),
                methodEnd - (isIsolation ? 0 : margin),
                generateMargin ? margin : null,
                ceRange);
            if (overlap > 0)
            {
                var index = Math.Max(Math.Min(i % 2 == 1 ? i / 2 : i, isolationWindows.Count), 0);
                isolationWindows.Insert(index, window);
                // With optimized placement the windows do not overlap evenly, so the step flip-flops between
                // the smaller and larger overlapping region
                windowStep = windowWidth - windowStep;
            }
            else
            {
                isolationWindows.Add(window);
            }
        }
        return isolationWindows;
    }

    private void UpdateWindowCount()
    {
        var windowCount = CreateIsolationWindows().Count;
        if (windowCount == 0)
            _windowCount.Text = string.Empty;
        else if (windowCount > MAX_GENERATED_WINDOWS)
            _windowCount.Text = string.Format(CultureInfo.CurrentCulture, @">{0}", MAX_GENERATED_WINDOWS);
        else
            _windowCount.Text = windowCount.ToString(CultureInfo.CurrentCulture);
    }

    private static bool IsZeroOrEmpty(TextBox textBox)
    {
        return string.IsNullOrWhiteSpace(textBox.Text) || (TryParse(textBox, out double value) && Equals(value, 0.0));
    }

    /// <summary>As CalculateIsolationSchemeDlg.OkDialog.</summary>
    private void OkDialog()
    {
        // Validate start and end.
        if (!EditIsolationSchemeDlg.ValidateDecimal(this, _start, "Start m/z", TransitionFullScan.MIN_RES_MZ, TransitionFullScan.MAX_RES_MZ, out double start) ||
            !EditIsolationSchemeDlg.ValidateDecimal(this, _end, "End m/z", TransitionFullScan.MIN_RES_MZ, TransitionFullScan.MAX_RES_MZ, out double end))
        {
            return;
        }
        if (start >= end)
        {
            ShowError("Start value must be less than End value.");
            return;
        }

        // Validate window width.
        if (!EditIsolationSchemeDlg.ValidateDecimal(this, _width, "Window width", 0.1,
                TransitionFullScan.MAX_RES_MZ - TransitionFullScan.MIN_RES_MZ, out double windowWidth))
        {
            return;
        }
        if (windowWidth > end - start)
        {
            ShowError("Window width must be less than or equal to the isolation range.");
            return;
        }
        if (windowWidth % 1 != 0 && OptimizeWindowPlacement)
        {
            ShowError("Window width must be an integer value when optimize window placement is selected.");
            return;
        }
        if (windowWidth % 2 != 0 && OptimizeWindowPlacement &&
            Deconvolution != EditIsolationSchemeDlg.DeconvolutionMethod.NONE &&
            Deconvolution != EditIsolationSchemeDlg.DeconvolutionMethod.MSX)
        {
            ShowError("Odd numbered window widths are not supported for overlapped demultiplexing with optimized window placement selected.");
            return;
        }

        // Validate margins.
        double? margin = null;
        if (!IsZeroOrEmpty(_margin))
        {
            if (!EditIsolationSchemeDlg.ValidateDecimal(this, _margin, "Margin width", TransitionInstrument.MIN_MZ_MATCH_TOLERANCE,
                    TransitionFullScan.MAX_RES_MZ - TransitionFullScan.MIN_RES_MZ, out double marginValue))
            {
                return;
            }
            margin = marginValue;
        }

        // Validate CE range.
        double? ceRange = null;
        if (!IsZeroOrEmpty(_ceRange))
        {
            if (!EditIsolationSchemeDlg.ValidateDecimal(this, _ceRange, "CE range", 0.0, double.MaxValue, out double ceRangeValue))
                return;
            ceRange = ceRangeValue;
        }

        // Validate multiplexing.
        int? windowsPerScan = null;
        var windows = CreateIsolationWindows();
        if (Multiplexed)
        {
            if (!EditIsolationSchemeDlg.ValidateInteger(this, _windowsPerScan, "Windows per scan", 2, 20, out int windowsPerScanValue))
                return;
            // Make sure multiplexed window count is a multiple of windows per scan.
            if (windows.Count % windowsPerScanValue != 0)
            {
                ShowError("The number of generated windows could not be adjusted to be a multiple of the windows per scan. Try changing the windows per scan or the End value.");
                return;
            }
            windowsPerScan = windowsPerScanValue;
        }

        try
        {
            _ = new IsolationWindow(start, end, null, margin, margin, ceRange);
        }
        catch (InvalidDataException x)
        {
            ShowError(x.Message);
            return;
        }

        Close(new CalculatedIsolationScheme(windows, IsIsolation, Deconvolution, windowsPerScan));
    }

    private void ShowError(string message)
    {
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}
