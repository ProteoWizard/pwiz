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
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Defines an annotation, as Skyline's DefineAnnotationDlg (Define Annotation): its name, its type, which
/// may be a lookup into a list, the values of a value list, and what it applies to. Only the Editable tab
/// of Skyline's dialog is here: an annotation calculated from a column keeps its column when edited.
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
        panel.Children.Add(new TextBlock { Text = "Type:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_type);
        panel.Children.Add(new TextBlock { Text = "Values:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_values);
        panel.Children.Add(new TextBlock { Text = "Applies to:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_appliesTo);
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

    /// <summary>The annotation as defined, keeping the column of one calculated from a column.</summary>
    public AnnotationDef GetAnnotationDef()
    {
        var annotationDef = new AnnotationDef(_name.Text?.Trim() ?? string.Empty, AnnotationTargets, ListPropertyType, Items);
        if (_annotationDef?.Expression != null)
            annotationDef = annotationDef.ChangeExpression(_annotationDef.Expression);
        return annotationDef;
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
