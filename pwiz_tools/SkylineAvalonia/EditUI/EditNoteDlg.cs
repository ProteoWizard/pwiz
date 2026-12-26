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
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Alerts;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Edit > Edit Note, as Skyline's EditNoteDlg: the note, its color and the annotation values of the selected
/// targets, showing what they all have in common. The annotations are those the document defines for every kind
/// of target selected, other than calculated ones, each with a check box, a list of choices or a text box as its
/// type has. OK closes the dialog with true, and <see cref="ChangeAnnotations"/> then gives each target its new
/// annotations; Clear All closes it with true and clears them all; Cancel gives false.
/// </summary>
internal sealed class EditNoteDlg : Window
{
    private readonly TextBox _note = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 110 };
    private readonly List<ToggleButton> _colorButtons = new();
    private readonly List<(AnnotationDef Def, Control Control)> _annotationControls = new();
    private readonly Annotations _originalAnnotations;
    private readonly string _originalText;
    private bool _clearAll;

    public EditNoteDlg(SrmDocument document, IList<IdentityPath> selPaths, string title)
    {
        Title = title;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var annotations = MergeAnnotations(document, selPaths, out var annotationTarget);
        _originalAnnotations = annotations;
        _note.Text = _originalText = annotations.Note ?? string.Empty;
        ColorIndex = annotations.ColorIndex;

        var colors = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        for (int i = 0; i < Annotations.COLORS.Count; i++)
        {
            var color = Annotations.COLORS[i];
            int colorIndex = i;
            var button = new ToggleButton
            {
                Width = 24,
                Height = 24,
                Padding = new Thickness(4),
                IsChecked = i == ColorIndex,
                Content = new Border { Background = new SolidColorBrush(Color.FromArgb(color.A, color.R, color.G, color.B)) },
            };
            button.Click += (_, _) => ChooseColor(colorIndex);
            _colorButtons.Add(button);
            colors.Children.Add(button);
        }

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(colors);
        fields.Children.Add(new TextBlock { Text = "Note:" });
        fields.Children.Add(_note);

        var annotationGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 4, 0, 0) };
        foreach (var annotationDef in document.Settings.DataSettings.AnnotationDefs)
        {
            // Definition must apply to all targets, and not be calculated
            if (!annotationTarget.Intersect(annotationDef.AnnotationTargets).Equals(annotationTarget) || annotationDef.Expression != null)
                continue;
            AddAnnotation(annotationGrid, annotationDef, annotations);
        }
        if (_annotationControls.Count > 0)
        {
            fields.Children.Add(new TextBlock { Text = "Annotations:", Margin = new Thickness(0, 6, 0, 0) });
            fields.Children.Add(annotationGrid);
        }

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(false);
        var clearAll = new Button { Content = "Clear All", MinWidth = 80 };
        clearAll.Click += (_, _) =>
        {
            _clearAll = true;
            Close(true);
        };
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(12, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        buttons.Children.Add(clearAll);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
        Opened += (_, _) => _note.Focus();
    }

    /// <summary>The color of the note, an index into <see cref="Annotations.COLORS"/>, or -1 for none chosen.</summary>
    public int ColorIndex { get; private set; }

    public string NoteText
    {
        get => _note.Text ?? string.Empty;
        set => _note.Text = value;
    }

    private void ChooseColor(int colorIndex)
    {
        for (int i = 0; i < _colorButtons.Count; i++)
            _colorButtons[i].IsChecked = i == colorIndex;
        ColorIndex = colorIndex;
    }

    // As EditNoteDlg.AddAnnotationToGridView: a check box, a list of choices or a text box, as the type has
    private void AddAnnotation(Grid grid, AnnotationDef annotationDef, Annotations annotations)
    {
        var value = annotations.GetAnnotation(annotationDef);
        Control control;
        switch (annotationDef.Type)
        {
            case AnnotationDef.AnnotationType.true_false:
                // A check box is named by its own text
                control = new CheckBox { Content = annotationDef.Name, IsChecked = true.Equals(value) };
                break;
            case AnnotationDef.AnnotationType.value_list:
                var items = new List<string> { string.Empty };
                items.AddRange(annotationDef.Items);
                string text = value?.ToString() ?? string.Empty;
                control = new ComboBox { ItemsSource = items, SelectedItem = items.Contains(text) ? text : string.Empty, MinWidth = 160 };
                break;
            default:
                control = new TextBox
                {
                    Text = value is double number ? number.ToString(CultureInfo.CurrentCulture) : value?.ToString() ?? string.Empty,
                };
                break;
        }
        int row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        control.Margin = new Thickness(0, 2);
        control.HorizontalAlignment = control is TextBox ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        Grid.SetRow(control, row);
        if (control is CheckBox)
            Grid.SetColumnSpan(control, 2);
        else
        {
            var label = new TextBlock { Text = annotationDef.Name + ":", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 8, 2) };
            Grid.SetRow(label, row);
            grid.Children.Add(label);
            Grid.SetColumn(control, 1);
        }
        grid.Children.Add(control);
        _annotationControls.Add((annotationDef, control));
    }

    // As the DataError of EditNoteDlg's grid: a number annotation must hold a number
    private void OkDialog()
    {
        foreach (var (annotationDef, control) in _annotationControls)
        {
            if (annotationDef.Type == AnnotationDef.AnnotationType.number && control is TextBox { Text: { Length: > 0 } text } textBox &&
                !double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out _))
            {
                textBox.Focus();
                _ = MessageDlg.Show(this, annotationDef.ValidationErrorMessage);
                return;
            }
        }
        Close(true);
    }

    /// <summary>
    /// As EditNoteDlg.MergeAnnotations: the note, color and annotations every one of the targets has, and the
    /// kinds of target selected. A note or annotation they do not all share is empty, and the color is that of
    /// the last note when none has one.
    /// </summary>
    public static Annotations MergeAnnotations(SrmDocument document, IEnumerable<IdentityPath> selPaths,
        out AnnotationDef.AnnotationTargetSet annotationTarget)
    {
        annotationTarget = AnnotationDef.AnnotationTargetSet.EMPTY;
        bool matchingText = true;
        bool matchingColors = true;
        bool isFirstSelNode = true;
        bool allEmpty = true;
        string? text = null;
        int colorIndex = -1;
        var matchingAnnotations = new Dictionary<string, string>();
        foreach (var selPath in selPaths)
        {
            var nodeDoc = document.FindNode(selPath);
            if (nodeDoc == null)
                continue;
            var nodeAnnotations = nodeDoc.Annotations;
            var nodeAnnotationValues = nodeAnnotations.ListAnnotations().ToDictionary(pair => pair.Key, pair => pair.Value);
            if (isFirstSelNode)
            {
                foreach (var annotation in nodeAnnotationValues)
                    matchingAnnotations.Add(annotation.Key, annotation.Value);
                text = nodeAnnotations.Note;
                colorIndex = nodeAnnotations.ColorIndex;
                isFirstSelNode = false;
            }
            foreach (string key in matchingAnnotations.Keys.ToArray())
            {
                if (!nodeAnnotationValues.TryGetValue(key, out var value) || !Equals(matchingAnnotations[key], value))
                    matchingAnnotations.Remove(key);
            }
            matchingText = matchingText && nodeAnnotations.Note != null && Equals(text, nodeAnnotations.Note);
            matchingColors = matchingColors && !nodeAnnotations.IsEmpty && nodeAnnotations.ColorIndex != -1 &&
                             Equals(colorIndex, nodeAnnotations.ColorIndex);
            allEmpty = allEmpty && nodeAnnotations.IsEmpty;
            annotationTarget = annotationTarget.Union(nodeDoc.AnnotationTarget);
        }
        if (!matchingText)
            text = string.Empty;
        if (allEmpty)
            colorIndex = Settings.Default.AnnotationColor;
        else if (!matchingColors)
            colorIndex = -1;
        return new Annotations(text, matchingAnnotations, colorIndex);
    }

    /// <summary>
    /// As SkylineWindow.EditNote once the dialog closes with OK: each target given the note, color and annotations
    /// the user changed, or none at all after Clear All. The color chosen becomes the default for new notes.
    /// </summary>
    public SrmDocument ChangeAnnotations(SrmDocument document, IEnumerable<IdentityPath> selPaths)
    {
        var newAnnotations = GetChangedAnnotations();
        string? newText = Equals(_originalText, NoteText) ? null : NoteText;
        foreach (var nodePath in selPaths)
        {
            var nodeInDoc = document.FindNode(nodePath);
            if (nodeInDoc == null)
                continue;
            var annotations = _clearAll
                ? Annotations.EMPTY
                : nodeInDoc.Annotations.MergeNewAnnotations(newText, ColorIndex, newAnnotations);
            if (Equals(annotations, nodeInDoc.Annotations))
                continue;
            document = (SrmDocument)document.ReplaceChild(nodePath.Parent, nodeInDoc.ChangeAnnotations(annotations));
        }
        return document;
    }

    // As EditNoteDlg.GetChangedAnnotations: null when the user changed no annotation
    private IList<KeyValuePair<string, string>>? GetChangedAnnotations()
    {
        var annotations = new List<KeyValuePair<string, string>>();
        foreach (var (annotationDef, control) in _annotationControls)
        {
            string name = annotationDef.Name;
            string value = control switch
            {
                CheckBox checkBox => checkBox.IsChecked == true ? name : string.Empty,
                ComboBox comboBox => comboBox.SelectedItem as string ?? string.Empty,
                TextBox textBox => textBox.Text ?? string.Empty,
                _ => string.Empty,
            };
            if (value == string.Empty && string.IsNullOrEmpty(_originalAnnotations.GetAnnotation(name)))
                continue;
            annotations.Add(new KeyValuePair<string, string>(name, value));
        }
        if (ArrayUtil.EqualsDeep(_originalAnnotations.ListAnnotations(), annotations.ToArray()))
            return null;
        return annotations;
    }
}
