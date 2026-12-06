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

/// <summary>The annotations of the current spectrum, the options of the selected one and its fragment table.</summary>
internal sealed class AnnotationPanel : UserControl
{
    private static readonly string[] s_toleranceUnits = { "m/z", "ppm" };
    private static readonly string[] s_massTypes = { "Monoisotopic", "Average" };

    private readonly TextBlock _target;
    private readonly ListBox _list;
    private readonly Button _add;
    private readonly Button _remove;
    private readonly ContentControl _options;
    private readonly ContentControl _results;
    private SpectrumRow? _row;
    private ObservableCollection<PeptideFragmentationAnnotation>? _annotations;
    private Editors? _editors;
    private readonly HashSet<PeptideFragmentationAnnotation> _watched = new();

    public AnnotationPanel()
    {
        _target = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 4) };
        _list = new ListBox { MinHeight = 60, MaxHeight = 140 };
        _list.SelectionChanged += (_, _) => ShowOptions();
        _add = new Button { Content = "Add Peptide Fragmentation" };
        _add.Click += (_, _) =>
        {
            if (_annotations == null)
                return;
            var previous = _annotations.LastOrDefault();
            _annotations.Add(new PeptideFragmentationAnnotation { Sequence = previous?.Sequence ?? "PEPTIDE" });
            _list.SelectedIndex = _annotations.Count - 1;
        };
        _remove = new Button { Content = "Remove" };
        _remove.Click += (_, _) =>
        {
            if (_annotations != null && _list.SelectedIndex >= 0)
                _annotations.RemoveAt(_list.SelectedIndex);
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 4) };
        buttons.Children.Add(_add);
        buttons.Children.Add(_remove);
        _options = new ContentControl();
        _results = new ContentControl();

        var panel = new StackPanel { Margin = new Thickness(6), Spacing = 2 };
        panel.Children.Add(_target);
        panel.Children.Add(_list);
        panel.Children.Add(buttons);
        panel.Children.Add(_options);
        panel.Children.Add(_results);
        Content = new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        ShowAnnotations();
    }

    /// <summary>An annotation of <see cref="Row"/> was added, removed or changed, so its graph needs drawing again.</summary>
    public event EventHandler<SpectrumRow>? AnnotationsChanged;

    public SpectrumRow? Row => _row;

    public void SetRow(SpectrumRow? row)
    {
        if (_row == row)
            return;
        _row = row;
        ShowAnnotations();
    }

    private void ShowAnnotations()
    {
        if (_annotations != null)
            _annotations.CollectionChanged -= Annotations_CollectionChanged;
        _annotations = _row?.Annotations;
        if (_annotations != null)
            _annotations.CollectionChanged += Annotations_CollectionChanged;
        _target.Text = _row == null ? "Show a spectrum to annotate it." : "Spectrum " + _row.Id;
        _add.IsEnabled = _row != null;
        RebuildList();
    }

    private void Annotations_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebuildList();
        if (_row != null)
            AnnotationsChanged?.Invoke(this, _row);
    }

    private void RebuildList()
    {
        foreach (var annotation in _watched)
            annotation.PropertyChanged -= Annotation_PropertyChanged;
        _watched.Clear();

        int selected = _list.SelectedIndex;
        _list.Items.Clear();
        foreach (var annotation in _annotations ?? Enumerable.Empty<PeptideFragmentationAnnotation>())
        {
            var box = new CheckBox { Content = annotation.Name, IsChecked = annotation.Enabled, Tag = annotation };
            box.IsCheckedChanged += (_, _) => annotation.Enabled = box.IsChecked == true;
            _list.Items.Add(box);
            annotation.PropertyChanged += Annotation_PropertyChanged;
            _watched.Add(annotation);
        }
        _list.SelectedIndex = Math.Min(selected < 0 ? _list.ItemCount - 1 : selected, _list.ItemCount - 1);
        ShowOptions();
    }

    private void Annotation_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is PeptideFragmentationAnnotation annotation)
        {
            foreach (var box in _list.Items.OfType<CheckBox>().Where(b => b.Tag == annotation))
            {
                box.Content = annotation.Name;
                box.IsChecked = annotation.Enabled;
            }
        }
        if (e.PropertyName != nameof(PeptideFragmentationAnnotation.Name) && _row != null)
            AnnotationsChanged?.Invoke(this, _row);
    }

    private PeptideFragmentationAnnotation? Selected =>
        _annotations != null && _list.SelectedIndex >= 0 && _list.SelectedIndex < _annotations.Count ? _annotations[_list.SelectedIndex] : null;

    private void ShowOptions()
    {
        _editors?.Detach();
        _editors = null;
        _remove.IsEnabled = Selected != null;
        var a = Selected;
        if (a == null)
        {
            _options.Content = null;
            _results.Content = null;
            return;
        }
        var editors = new Editors(a);
        editors.Text("Sequence", () => a.Sequence, v => a.Sequence = v, "PEP[+79.97]TIDE");
        editors.Number("Minimum charge", () => a.MinCharge, v => a.MinCharge = (int)v, 1, 20);
        editors.Number("Maximum charge", () => a.MaxCharge, v => a.MaxCharge = (int)v, 1, 20);
        editors.Text("Tolerance", () => a.ToleranceText, v => a.ToleranceText = v, "from mass analyzer");
        editors.Choice("Tolerance units", s_toleranceUnits, () => a.ToleranceUnitIndex, v => a.ToleranceUnitIndex = v);
        editors.Choice("Precursor mass", s_massTypes, () => a.PrecursorMassTypeIndex, v => a.PrecursorMassTypeIndex = v);
        editors.Choice("Fragment mass", s_massTypes, () => a.FragmentMassTypeIndex, v => a.FragmentMassTypeIndex = v);
        editors.Check("Series for the dissociation method", () => a.AutoSeries, v => a.AutoSeries = v);
        editors.Check("a", () => a.SeriesA, v => a.SeriesA = v);
        editors.Check("b", () => a.SeriesB, v => a.SeriesB = v);
        editors.Check("c", () => a.SeriesC, v => a.SeriesC = v);
        editors.Check("x", () => a.SeriesX, v => a.SeriesX = v);
        editors.Check("y", () => a.SeriesY, v => a.SeriesY = v);
        editors.Check("z", () => a.SeriesZ, v => a.SeriesZ = v);
        editors.Check("z•", () => a.SeriesZRadical, v => a.SeriesZRadical = v);
        editors.Check("Immonium", () => a.SeriesImmonium, v => a.SeriesImmonium = v);
        editors.Check("Show fragmentation ladders", () => a.ShowLadders, v => a.ShowLadders = v);
        editors.Check("Show fragmentation summary", () => a.ShowSummary, v => a.ShowSummary = v);
        editors.Check("Show missed fragments", () => a.ShowMisses, v => a.ShowMisses = v);
        editors.Check("Show labels", () => a.ShowLabels, v => a.ShowLabels = v);
        editors.Check("Show fragment table", () => a.ShowTable, v => a.ShowTable = v);
        _editors = editors;
        _options.Content = editors.Panel;
        RefreshResults();
    }

    /// <summary>Shows the masses and fragment table the selected annotation computed when last drawn.</summary>
    public void RefreshResults()
    {
        var a = Selected;
        if (a == null)
        {
            _results.Content = null;
            return;
        }
        var panel = new StackPanel { Spacing = 2, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var line in a.PeptideInfo)
            panel.Children.Add(new TextBlock { Text = line });

        var table = a.FragmentTable;
        if (table.Headers.Count > 0)
        {
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            for (int c = 0; c < table.Headers.Count; ++c)
                grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            for (int r = 0; r <= table.Rows.Count; ++r)
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int c = 0; c < table.Headers.Count; ++c)
                AddCell(grid, 0, c, table.Headers[c], true, Brushes.Black);
            for (int r = 0; r < table.Rows.Count; ++r)
            {
                var row = table.Rows[r];
                for (int c = 0; c < row.Count; ++c)
                    AddCell(grid, r + 1, c, row[c].Text, row[c].Matched, row[c].Matched ? Brushes.Black : Brushes.DimGray);
            }
            panel.Children.Add(grid);
        }
        _results.Content = panel;
    }

    private static void AddCell(Grid grid, int row, int column, string text, bool bold, IBrush brush)
    {
        var cell = new TextBlock
        {
            Text = text,
            FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
            Foreground = brush,
            Margin = new Thickness(4, 1),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        Grid.SetRow(cell, row);
        Grid.SetColumn(cell, column);
        grid.Children.Add(cell);
    }
}
