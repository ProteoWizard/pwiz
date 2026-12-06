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

using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Pwiz.SeeMS.Views;

/// <summary>
/// Labeled option editors for an <see cref="INotifyPropertyChanged"/> model: each writes the model
/// as it is edited and reads it back when the model changes, so a value the model corrects (an
/// even window size made odd) shows corrected.
/// </summary>
internal sealed class Editors
{
    private readonly INotifyPropertyChanged _model;
    private readonly Grid _grid = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 4) };
    private readonly List<Action> _refreshers = new();
    private bool _refreshing;

    public Editors(INotifyPropertyChanged model)
    {
        _model = model;
        _model.PropertyChanged += Model_PropertyChanged;
    }

    public Control Panel => _grid;

    /// <summary>Stops following the model; call when the editors are discarded.</summary>
    public void Detach() => _model.PropertyChanged -= Model_PropertyChanged;

    private void Model_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _refreshing = true;
        try
        {
            foreach (var refresh in _refreshers)
                refresh();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void AddRow(string label, Control editor)
    {
        int row = _grid.RowDefinitions.Count;
        _grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        if (label.Length > 0)
        {
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 8, 2) };
            Grid.SetRow(text, row);
            _grid.Children.Add(text);
        }
        editor.Margin = new Thickness(0, 2);
        Grid.SetRow(editor, row);
        Grid.SetColumn(editor, label.Length > 0 ? 1 : 0);
        if (label.Length == 0)
            Grid.SetColumnSpan(editor, 2);
        _grid.Children.Add(editor);
    }

    public NumericUpDown Number(string label, Func<double> get, Action<double> set, double min, double max, double increment = 1, int decimals = 0, Func<bool>? isEnabled = null)
    {
        var editor = new NumericUpDown
        {
            Minimum = (decimal)min,
            Maximum = (decimal)max,
            Increment = (decimal)increment,
            FormatString = "F" + decimals.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Value = (decimal)get(),
            MinWidth = 110,
        };
        editor.ValueChanged += (_, e) =>
        {
            if (!_refreshing && e.NewValue is { } value)
                set((double)value);
        };
        void Refresh()
        {
            if (editor.Value != (decimal)get())
                editor.Value = (decimal)get();
            if (isEnabled != null)
                editor.IsEnabled = isEnabled();
        }
        _refreshers.Add(Refresh);
        if (isEnabled != null)
            editor.IsEnabled = isEnabled();
        AddRow(label, editor);
        return editor;
    }

    public ComboBox Choice(string label, IReadOnlyList<string> choices, Func<int> get, Action<int> set, Func<bool>? isEnabled = null)
    {
        var editor = new ComboBox { ItemsSource = choices, SelectedIndex = get(), MinWidth = 110, HorizontalAlignment = HorizontalAlignment.Stretch };
        editor.SelectionChanged += (_, _) =>
        {
            if (!_refreshing && editor.SelectedIndex >= 0)
                set(editor.SelectedIndex);
        };
        _refreshers.Add(() =>
        {
            if (editor.SelectedIndex != get())
                editor.SelectedIndex = get();
            if (isEnabled != null)
                editor.IsEnabled = isEnabled();
        });
        if (isEnabled != null)
            editor.IsEnabled = isEnabled();
        AddRow(label, editor);
        return editor;
    }

    public CheckBox Check(string text, Func<bool> get, Action<bool> set, Func<bool>? isEnabled = null)
    {
        var editor = new CheckBox { Content = text, IsChecked = get() };
        editor.IsCheckedChanged += (_, _) =>
        {
            if (!_refreshing)
                set(editor.IsChecked == true);
        };
        _refreshers.Add(() =>
        {
            if (editor.IsChecked != get())
                editor.IsChecked = get();
            if (isEnabled != null)
                editor.IsEnabled = isEnabled();
        });
        if (isEnabled != null)
            editor.IsEnabled = isEnabled();
        AddRow(string.Empty, editor);
        return editor;
    }

    public TextBox Text(string label, Func<string> get, Action<string> set, string watermark = "")
    {
        var editor = new TextBox { Text = get(), PlaceholderText = watermark, MinWidth = 110 };
        editor.TextChanged += (_, _) =>
        {
            if (!_refreshing)
                set(editor.Text ?? string.Empty);
        };
        _refreshers.Add(() =>
        {
            // Not while typing: the model trims, and trimming under the caret eats spaces.
            if (!editor.IsFocused && editor.Text != get())
                editor.Text = get();
        });
        AddRow(label, editor);
        return editor;
    }
}
