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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.Common.DataBinding;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Reports.Editor;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Defines an annotation, as Skyline's DefineAnnotationDlg (Define Annotation): its name, its type, which
/// may be a lookup into a list, the values of a value list, and what it applies to; or, on the Calculated tab,
/// the column its values are calculated from.
/// Closing with OK gives the annotation; Cancel gives null.
/// </summary>
internal sealed class DefineAnnotationDlg : Window
{
    // The targets in the order Skyline lists them
    private static readonly AnnotationDef.AnnotationTarget[] TARGETS =
    {
        AnnotationDef.AnnotationTarget.protein,
        AnnotationDef.AnnotationTarget.peptide,
        AnnotationDef.AnnotationTarget.precursor,
        AnnotationDef.AnnotationTarget.transition,
        AnnotationDef.AnnotationTarget.replicate,
        AnnotationDef.AnnotationTarget.precursor_result,
        AnnotationDef.AnnotationTarget.transition_result,
    };

    private readonly IReadOnlyList<AnnotationDef> _existing;
    private readonly SrmDocument.DOCUMENT_TYPE _modeUI;
    private readonly List<ListPropertyType> _types;
    private AnnotationDef? _annotationDef;

    private readonly TextBox _name = new() { MinWidth = 260 };
    private readonly ComboBox _type = new() { MinWidth = 180 };
    private readonly TextBox _values = new() { AcceptsReturn = true, Height = 100, TextWrapping = Avalonia.Media.TextWrapping.NoWrap };
    private readonly CheckedListBox _appliesTo = new() { Height = 150 };

    private readonly TabControl _tabs = new() { Name = "tabControl1" };
    private readonly TabItem _calculatedTab = new() { Header = "Calculated" };
    private readonly ComboBox _calculatedAppliesTo = new() { Name = "comboAppliesTo", MinWidth = 180 };
    private readonly FieldTree _columns = new(false) { Name = "availableFieldsTree1", Height = 220 };
    private readonly ComboBox _aggregateOperation = new() { Name = "comboAggregateOperation", MinWidth = 180, IsEnabled = false };
    private readonly SkylineDataSchema _dataSchema = BrowsingDataSchema.GetBrowsingDataSchema();

    /// <param name="existing">The annotations already defined, whose names a new one must not repeat.</param>
    /// <param name="modeUI">The kind of document, which names what an annotation applies to in its terms.</param>
    public DefineAnnotationDlg(IEnumerable<AnnotationDef> existing, SrmDocument.DOCUMENT_TYPE modeUI)
    {
        _existing = existing.ToList();
        _modeUI = modeUI;
        Title = "Define Annotation";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _types = ListPropertyType.ListPropertyTypes().ToList();
        _type.ItemsSource = _types;
        _type.SelectionChanged += (_, _) => _values.IsEnabled = AnnotationType == AnnotationDef.AnnotationType.value_list;
        _appliesTo.SetItems(TARGETS.Select(TargetText), Array.Empty<string>());
        _calculatedAppliesTo.ItemsSource = TARGETS.Select(TargetText).ToList();
        _calculatedAppliesTo.SelectionChanged += (_, _) => ShowColumns();
        _columns.SelectedNodeChanged += (_, _) => ShowAggregateOperations();

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(10), Spacing = 4 };
        panel.Children.Add(new TextBlock { Text = "Name:" });
        panel.Children.Add(_name);
        var editable = new StackPanel { Spacing = 4 };
        editable.Children.Add(new TextBlock { Text = "Type:", Margin = new Thickness(0, 6, 0, 0) });
        editable.Children.Add(_type);
        editable.Children.Add(new TextBlock { Text = "Values:", Margin = new Thickness(0, 6, 0, 0) });
        editable.Children.Add(_values);
        editable.Children.Add(new TextBlock { Text = "Applies to:", Margin = new Thickness(0, 6, 0, 0) });
        editable.Children.Add(_appliesTo);
        var calculated = new StackPanel { Spacing = 4 };
        calculated.Children.Add(new TextBlock { Text = "Applies to:", Margin = new Thickness(0, 6, 0, 0) });
        calculated.Children.Add(_calculatedAppliesTo);
        calculated.Children.Add(new TextBlock { Text = "Value:", Margin = new Thickness(0, 6, 0, 0) });
        calculated.Children.Add(_columns);
        calculated.Children.Add(new TextBlock { Text = "Aggregate operation:", Margin = new Thickness(0, 6, 0, 0) });
        calculated.Children.Add(_aggregateOperation);
        _calculatedTab.Content = calculated;
        _tabs.Items.Add(new TabItem { Header = "Editable", Content = editable });
        _tabs.Items.Add(_calculatedTab);
        panel.Children.Add(_tabs);
        panel.Children.Add(buttons);
        Content = panel;

        SetAnnotationDef(null);
    }

    private string TargetText(AnnotationDef.AnnotationTarget target) =>
        Helpers.PeptideToMoleculeTextMapper.Translate(AnnotationDef.AnnotationTargetPluralName(target), _modeUI);

    /// <summary>Shows an annotation to edit, or, for null, an empty one to define.</summary>
    public void SetAnnotationDef(AnnotationDef? annotationDef)
    {
        _annotationDef = annotationDef;
        _name.Text = annotationDef?.Name ?? string.Empty;
        ListPropertyType = annotationDef?.ListPropertyType ?? ListPropertyType.TEXT;
        AnnotationTargets = annotationDef?.AnnotationTargets ?? AnnotationDef.AnnotationTargetSet.EMPTY;
        Items = annotationDef?.Items ?? (IList<string>)Array.Empty<string>();
        if (annotationDef?.Expression is not { } expression)
        {
            _tabs.SelectedIndex = 0;
            return;
        }
        _tabs.SelectedItem = _calculatedTab;
        _calculatedAppliesTo.SelectedIndex = annotationDef.AnnotationTargets.Count == 1
            ? Array.IndexOf(TARGETS, annotationDef.AnnotationTargets.First()) : -1;
        _columns.SelectColumn(expression.Column);
        if (expression.AggregateOperation != null)
            _aggregateOperation.SelectedItem = expression.AggregateOperation;
    }

    private bool IsCalculated => ReferenceEquals(_tabs.SelectedItem, _calculatedTab);

    private ColumnDescriptor? SelectedColumn => _columns.SelectedNode?.ValueColumn;

    /// <summary>Shows the columns of what the annotation applies to.</summary>
    private void ShowColumns()
    {
        int index = _calculatedAppliesTo.SelectedIndex;
        _columns.RootColumn = index < 0 ? null : ColumnDescriptor.RootColumn(_dataSchema,
            AnnotationCalculator.RowTypeFromAnnotationTarget(TARGETS[index]), UiModes.FromDocumentType(_modeUI));
        ShowAggregateOperations();
    }

    /// <summary>A column with many values for a row needs an operation to make one of them.</summary>
    private void ShowAggregateOperations()
    {
        var column = SelectedColumn;
        var operations = column?.CollectionAncestor() == null ? new List<AggregateOperation>()
            : AggregateOperation.ALL.Where(op => op.IsValidForType(_dataSchema, column.PropertyType)).ToList();
        var selected = _aggregateOperation.SelectedItem as AggregateOperation;
        _aggregateOperation.ItemsSource = operations;
        _aggregateOperation.SelectedIndex = selected == null ? Math.Min(0, operations.Count - 1)
            : Math.Max(operations.IndexOf(selected), Math.Min(0, operations.Count - 1));
        _aggregateOperation.IsEnabled = operations.Count > 0;
    }

    public AnnotationDef.AnnotationType AnnotationType => ListPropertyType.AnnotationType;

    /// <summary>The type, as a type of a list's property is chosen: a lookup names its list.</summary>
    public ListPropertyType ListPropertyType
    {
        get => _type.SelectedItem as ListPropertyType ?? ListPropertyType.TEXT;
        set
        {
            // A lookup into a list no longer among the user's lists is still the annotation's type
            if (!_types.Contains(value))
            {
                _types.Add(value);
                _type.ItemsSource = null;
                _type.ItemsSource = _types;
            }
            _type.SelectedItem = _types.First(type => type.Equals(value));
        }
    }

    public AnnotationDef.AnnotationTargetSet AnnotationTargets
    {
        get
        {
            var checkedTexts = new HashSet<string>(_appliesTo.CheckedTexts);
            return AnnotationDef.AnnotationTargetSet.OfValues(TARGETS.Where(target => checkedTexts.Contains(TargetText(target))));
        }
        set => _appliesTo.SetCheckedTexts(TARGETS.Where(value.Contains).Select(TargetText).ToHashSet());
    }

    /// <summary>The values of a value list, one per line of the Values box.</summary>
    public IList<string> Items
    {
        get
        {
            var text = _values.Text;
            if (string.IsNullOrEmpty(text))
                return Array.Empty<string>();
            return text.Replace("\r\n", "\n").Split('\n');
        }
        set => _values.Text = string.Join(Environment.NewLine, value);
    }

    /// <summary>The annotation as defined.</summary>
    public AnnotationDef GetAnnotationDef()
    {
        var name = _name.Text?.Trim() ?? string.Empty;
        if (!IsCalculated || SelectedColumn is not { } column || _calculatedAppliesTo.SelectedIndex < 0)
            return new AnnotationDef(name, AnnotationTargets, ListPropertyType, Items);
        var operation = _aggregateOperation.SelectedItem as AggregateOperation;
        var expression = new AnnotationExpression(column.PropertyPath);
        if (operation != null)
            expression = expression.ChangeAggregateOperation(operation);
        var target = AnnotationDef.AnnotationTargetSet.Singleton(TARGETS[_calculatedAppliesTo.SelectedIndex]);
        return new AnnotationDef(name, target, ListPropertyType.FromColumn(column, operation), null).ChangeExpression(expression);
    }

    /// <summary>As DefineAnnotationDlg.OkDialog, with its messages.</summary>
    private void OkDialog()
    {
        var name = _name.Text?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            ShowError("Name cannot be empty.", _name);
            return;
        }
        if ((_annotationDef == null || name != _annotationDef.Name) && _existing.Any(def => def.Name == name))
        {
            ShowError(string.Format("There is already an annotation defined named '{0}'.", name), _name);
            return;
        }
        if (IsCalculated)
        {
            if (_calculatedAppliesTo.SelectedIndex < 0)
                ShowError("Choose a type for this annotation to apply to.", _calculatedAppliesTo);
            else if (SelectedColumn == null)
                ShowError("Choose a value for this annotation.", _columns);
            else
                Close(GetAnnotationDef());
            return;
        }
        if (_appliesTo.CheckedTexts.Count == 0)
        {
            ShowError("Choose at least one type for this annotation to apply to.", _appliesTo);
            return;
        }
        if (new ListPropertyType(AnnotationDef.AnnotationType.value_list, null).Equals(ListPropertyType) && Items.Count == 0)
        {
            ShowError("Values cannot be empty.", _values);
            return;
        }
        Close(GetAnnotationDef());
    }

    private void ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}
