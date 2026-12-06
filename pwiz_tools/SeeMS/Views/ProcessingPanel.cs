/*
 * Original author: Matt Chambers <matt.chambers .@. vanderbilt.edu>
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2009 Vanderbilt University - Nashville, TN 37232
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

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Pwiz.SeeMS.Views;

/// <summary>
/// The processing steps of the current spectrum, of its run, or of every spectrum: a list to
/// add to, reorder and switch steps on and off, and the options of the selected step.
/// </summary>
internal sealed class ProcessingPanel : UserControl
{
    private static readonly string[] s_scopeLabels = { "This spectrum", "This run", "All spectra" };
    private static readonly string[] s_modeLabels = { "Before each spectrum's own steps", "After each spectrum's own steps", "Instead of each spectrum's own steps" };
    private static readonly string[] s_algorithmLabels = { "Local maximum", "Continuous wavelet transform" };

    private readonly ProcessingManager _manager;
    private readonly ComboBox _scope;
    private readonly ComboBox _mode;
    private readonly TextBlock _target;
    private readonly ListBox _list;
    private readonly ContentControl _options;
    private readonly Button _add;
    private readonly Button _remove;
    private readonly Button _up;
    private readonly Button _down;
    private SpectrumRow? _row;
    private ObservableCollection<Processor>? _steps;
    private Editors? _editors;

    public ProcessingPanel(ProcessingManager manager)
    {
        _manager = manager;
        _target = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 4) };
        _scope = new ComboBox { ItemsSource = s_scopeLabels, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        _scope.SelectionChanged += (_, _) => ShowSteps();
        _mode = new ComboBox { ItemsSource = s_modeLabels, SelectedIndex = (int)manager.GlobalMode, HorizontalAlignment = HorizontalAlignment.Stretch, IsVisible = false };
        _mode.SelectionChanged += (_, _) =>
        {
            if (_mode.SelectedIndex >= 0)
                _manager.GlobalMode = (OverrideMode)_mode.SelectedIndex;
        };

        _list = new ListBox { MinHeight = 120, MaxHeight = 220 };
        _list.SelectionChanged += (_, _) => ShowOptions();

        var addMenu = new MenuFlyout();
        foreach (var (label, create) in Processor.Kinds)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => AddStep(create());
            addMenu.Items.Add(item);
        }
        _add = new Button { Content = "Add", Flyout = addMenu };
        _remove = new Button { Content = "Remove" };
        _remove.Click += (_, _) =>
        {
            if (_steps != null && _list.SelectedIndex >= 0)
                _steps.RemoveAt(_list.SelectedIndex);
        };
        _up = new Button { Content = "Up" };
        _up.Click += (_, _) => Move(-1);
        _down = new Button { Content = "Down" };
        _down.Click += (_, _) => Move(1);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 4) };
        buttons.Children.Add(_add);
        buttons.Children.Add(_remove);
        buttons.Children.Add(_up);
        buttons.Children.Add(_down);

        _options = new ContentControl();

        var panel = new StackPanel { Margin = new Thickness(6), Spacing = 2 };
        panel.Children.Add(_target);
        panel.Children.Add(new TextBlock { Text = "Steps applied to:" });
        panel.Children.Add(_scope);
        panel.Children.Add(_mode);
        panel.Children.Add(_list);
        panel.Children.Add(buttons);
        panel.Children.Add(_options);
        Content = new ScrollViewer { Content = panel };
        ShowSteps();
    }

    /// <summary>Shows the steps that apply to <paramref name="row"/>, the spectrum in the current graph.</summary>
    public void SetRow(SpectrumRow? row)
    {
        if (_row == row)
            return;
        _row = row;
        ShowSteps();
    }

    private ProcessingScope Scope => (ProcessingScope)Math.Max(0, _scope.SelectedIndex);

    private void ShowSteps()
    {
        if (_steps != null)
            _steps.CollectionChanged -= Steps_CollectionChanged;

        _mode.IsVisible = Scope == ProcessingScope.Global;
        if (Scope == ProcessingScope.Global)
            _steps = _manager.Global;
        else
            _steps = _row == null ? null : _manager.ListFor(Scope, _row);

        _target.Text = _row == null
            ? "Show a spectrum to process it."
            : Scope switch
            {
                ProcessingScope.Spectrum => "Spectrum " + _row.Id,
                ProcessingScope.Run => "Run " + _row.Source.Name,
                _ => "Every spectrum of every run",
            };

        if (_steps != null)
            _steps.CollectionChanged += Steps_CollectionChanged;
        RebuildList();
    }

    private void Steps_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildList();

    private void RebuildList()
    {
        int selected = _list.SelectedIndex;
        foreach (var box in _list.Items.OfType<CheckBox>())
            (box.Tag as IDisposable)?.Dispose();
        _list.Items.Clear();
        foreach (var step in _steps ?? Enumerable.Empty<Processor>())
            _list.Items.Add(CreateItem(step));
        _list.SelectedIndex = Math.Min(selected < 0 ? _list.ItemCount - 1 : selected, _list.ItemCount - 1);
        bool hasSteps = _steps != null;
        _add.IsEnabled = hasSteps;
        _remove.IsEnabled = hasSteps && _list.SelectedIndex >= 0;
        _up.IsEnabled = _down.IsEnabled = hasSteps && _list.ItemCount > 1;
        ShowOptions();
    }

    private static CheckBox CreateItem(Processor step)
    {
        var box = new CheckBox { Content = step.Name, IsChecked = step.Enabled };
        box.IsCheckedChanged += (_, _) => step.Enabled = box.IsChecked == true;
        PropertyChangedEventHandler handler = (_, _) =>
        {
            box.Content = step.Name;
            box.IsChecked = step.Enabled;
        };
        step.PropertyChanged += handler;
        box.Tag = new Unsubscriber(() => step.PropertyChanged -= handler);
        return box;
    }

    private void AddStep(Processor step)
    {
        if (_steps == null)
            return;
        _steps.Add(step);
        _list.SelectedIndex = _steps.Count - 1;
    }

    private void Move(int delta)
    {
        if (_steps == null)
            return;
        int index = _list.SelectedIndex;
        int target = index + delta;
        if (index < 0 || target < 0 || target >= _steps.Count)
            return;
        _steps.Move(index, target);
        _list.SelectedIndex = target;
    }

    private void ShowOptions()
    {
        _editors?.Detach();
        _editors = null;
        _remove.IsEnabled = _steps != null && _list.SelectedIndex >= 0;
        if (_steps == null || _list.SelectedIndex < 0 || _list.SelectedIndex >= _steps.Count)
        {
            _options.Content = null;
            return;
        }
        var step = _steps[_list.SelectedIndex];
        var editors = new Editors(step);
        switch (step)
        {
            case SmoothingProcessor smoothing:
                editors.Number("Polynomial order", () => smoothing.PolynomialOrder, v => smoothing.PolynomialOrder = (int)v, 2, 20);
                editors.Number("Window size", () => smoothing.WindowSize, v => smoothing.WindowSize = (int)v, 5, 99, 2);
                break;
            case PeakPickingProcessor picking:
                editors.Check("Prefer vendor peak picking", () => picking.PreferVendorPeakPicking, v => picking.PreferVendorPeakPicking = v);
                editors.Choice("Algorithm", s_algorithmLabels, () => picking.AlgorithmIndex, v => picking.AlgorithmIndex = v);
                editors.Number("Window size", () => picking.WindowSize, v => picking.WindowSize = (int)v, 3, 99, 2, isEnabled: () => picking.IsLocalMaximum);
                editors.Number("Minimum S/N", () => picking.MinSnr, v => picking.MinSnr = v, 0, 1000, 0.1, 2, () => picking.IsCwt);
                editors.Number("Minimum peak spacing", () => picking.MinPeakSpace, v => picking.MinPeakSpace = v, 0, 100, 0.01, 3, () => picking.IsCwt);
                break;
            case ThresholdingProcessor thresholding:
                editors.Choice("Type", ThresholdingProcessor.TypeLabels, () => thresholding.TypeIndex, v => thresholding.TypeIndex = v);
                editors.Choice("Keep", ThresholdingProcessor.OrientationLabels, () => thresholding.OrientationIndex, v => thresholding.OrientationIndex = v);
                editors.Number("Threshold", () => thresholding.Threshold, v => thresholding.Threshold = v, 0, 1e12, 1, 4);
                break;
            case ChargeStateProcessor charge:
                editors.Check("Override existing charge", () => charge.OverrideExistingCharge, v => charge.OverrideExistingCharge = v);
                editors.Number("Minimum charge", () => charge.MinCharge, v => charge.MinCharge = (int)v, 1, 20);
                editors.Number("Maximum charge", () => charge.MaxCharge, v => charge.MaxCharge = (int)v, 1, 20);
                editors.Number("Intensity fraction below precursor", () => charge.IntensityFraction, v => charge.IntensityFraction = v, 0, 1, 0.05, 2);
                break;
            case LockmassProcessor lockmass:
                editors.Number("Lockmass m/z", () => lockmass.Mz, v => lockmass.Mz = v, 0, 100000, 0.1, 4);
                editors.Number("Tolerance (Da)", () => lockmass.Tolerance, v => lockmass.Tolerance = v, 0, 10, 0.01, 3);
                break;
        }
        _editors = editors;
        _options.Content = editors.Panel;
    }

    private sealed class Unsubscriber : IDisposable
    {
        private Action? _action;
        public Unsubscriber(Action action) => _action = action;

        public void Dispose()
        {
            _action?.Invoke();
            _action = null;
        }
    }
}
