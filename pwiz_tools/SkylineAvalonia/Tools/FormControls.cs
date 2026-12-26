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
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Reports.Editor;
using SkylineTool;

namespace pwiz.SkylineAvalonia.Tools;

/// <summary>
/// The controls of a window or panel of Avalonia Skyline, found as a user finds them: a button or check box
/// by its text, a text box, combo box or list by the label in front of it, and one with neither by its type.
/// What they do is what a user's click or typing does. UI thread only.
/// </summary>
internal sealed class FormControls
{
    private const string TYPE_BUTTON = @"Button";
    private const string TYPE_CHECK_BOX = @"CheckBox";
    private const string TYPE_RADIO_BUTTON = @"RadioButton";
    private const string TYPE_TEXT_BOX = @"TextBox";
    private const string TYPE_COMBO_BOX = @"ComboBox";
    private const string TYPE_LIST_BOX = @"ListBox";
    private const string TYPE_CHECKED_LIST_BOX = @"CheckedListBox";
    private const string TYPE_GRID = @"Grid";
    private const string TYPE_NUMERIC = @"NumericUpDown";
    private const string TYPE_TAB = @"Tab";
    // A label longer than this is a sentence of the form, not the name of a field
    private const int MAX_LABEL_LENGTH = 60;
    private static readonly System.Text.RegularExpressions.Regex PATH_REGEX = new(@"^(\w+)\[(\d+)\]$");

    private readonly string _formId;
    private readonly List<Entry> _entries;

    private sealed record Entry(Control Control, string Type, string? Label, int Index);

    public FormControls(string formId, Control form)
    {
        _formId = formId;
        _entries = Collect(form);
    }

    /// <summary>Every control there is to act on, as GetControls describes it.</summary>
    public ControlInfo[] Describe()
    {
        var formPath = new UiElementPath(null, _formId, null, @"Form");
        return _entries.Select(entry => new ControlInfo
        {
            Path = entry.Label != null
                ? new UiElementPath(formPath, entry.Label, null, entry.Type)
                : new UiElementPath(formPath, null, entry.Index, entry.Type),
            Name = string.IsNullOrEmpty(entry.Control.Name) ? null : entry.Control.Name,
            Enabled = entry.Control.IsEffectivelyEnabled,
            Value = GetValue(entry.Control),
        }).ToArray();
    }

    /// <summary>
    /// The control a user would mean by <paramref name="id"/>: its text or label, ignoring an access key,
    /// a trailing colon or ellipsis, and case, else its name, else its path or its type (see <see cref="TryFind"/>).
    /// Null for the form's only control that <paramref name="accepts"/>.
    /// </summary>
    public Control Find(string? id, Func<Control, bool> accepts, string what)
    {
        var candidates = _entries.Where(entry => accepts(entry.Control)).ToList();
        if (string.IsNullOrEmpty(id))
        {
            if (candidates.Count == 1)
                return candidates[0].Control;
            throw new ArgumentException(string.Format(CultureInfo.InvariantCulture,
                @"The form {0} has {1} {2}s. Name the one to use: {3}", _formId, candidates.Count, what, List(candidates)));
        }
        return TryFind(id, accepts) ?? throw new ArgumentException(string.Format(CultureInfo.InvariantCulture,
            @"No {0} {1} on the form {2}. Its {0}s are: {3}", what, id, _formId, List(candidates)));
    }

    /// <summary>
    /// The control <paramref name="id"/> names, as <see cref="Find"/> finds it, or null when none matches. An
    /// enabled control wins over a disabled one with the same label. An id with no label of its own may be a
    /// path as GetControls lists it, as "TextBox[1]": the control's place among the form's controls of that
    /// type, in reading order, counted from 0. Else it is a type, which names the form's one control of that
    /// type, or its one enabled one, or the one of that type no label names.
    /// </summary>
    public Control? TryFind(string id, Func<Control, bool> accepts)
    {
        var candidates = _entries.Where(entry => accepts(entry.Control)).ToList();
        string wanted = Normalize(id);
        var match = SingleOrEnabled(candidates.Where(entry => entry.Label != null && Normalize(entry.Label) == wanted).ToList(), true)
                    ?? candidates.FirstOrDefault(entry => string.Equals(entry.Control.Name, id, StringComparison.OrdinalIgnoreCase))
                    ?? AtPath(id, accepts);
        if (match != null)
            return match.Control;
        var ofType = candidates.Where(entry => string.Equals(entry.Type, id, StringComparison.OrdinalIgnoreCase)).ToList();
        return (SingleOrEnabled(ofType, false) ?? SingleOrEnabled(ofType.Where(entry => entry.Label == null).ToList(), false))?.Control;
    }

    // "Type[n]": the n-th control of that type, as GetControls numbers them
    private Entry? AtPath(string id, Func<Control, bool> accepts)
    {
        var path = PATH_REGEX.Match(id);
        if (!path.Success)
            return null;
        int index = int.Parse(path.Groups[2].Value, CultureInfo.InvariantCulture);
        var entry = _entries.FirstOrDefault(e => string.Equals(e.Type, path.Groups[1].Value, StringComparison.OrdinalIgnoreCase) && e.Index == index);
        return entry != null && accepts(entry.Control) ? entry : null;
    }

    // The one entry, or the one enabled among several; with firstIfAmbiguous, the first when that does not decide
    private static Entry? SingleOrEnabled(IReadOnlyList<Entry> entries, bool firstIfAmbiguous)
    {
        if (entries.Count <= 1)
            return entries.FirstOrDefault();
        var enabled = entries.Where(entry => entry.Control.IsEffectivelyEnabled).ToList();
        if (enabled.Count == 1)
            return enabled[0];
        return firstIfAmbiguous ? enabled.FirstOrDefault() ?? entries[0] : null;
    }

    /// <summary>The labels of the controls <paramref name="accepts"/>, for an error to list.</summary>
    public string ListOf(Func<Control, bool> accepts) => List(_entries.Where(entry => accepts(entry.Control)));

    /// <summary>The form's default button, the one Enter presses, or null.</summary>
    public Button? DefaultButton => _entries.Select(entry => entry.Control).OfType<Button>().FirstOrDefault(button => button.IsDefault);

    /// <summary>The form's cancel button, the one Escape presses, or null.</summary>
    public Button? CancelButton => _entries.Select(entry => entry.Control).OfType<Button>().FirstOrDefault(button => button.IsCancel);

    public static bool IsClickable(Control control) => control is Button or SplitButton or TabItem;

    /// <summary>A button whose click drops down a menu.</summary>
    public static bool HasMenu(Control control) => control is Button { Flyout: MenuFlyout } or SplitButton { Flyout: MenuFlyout };

    public static bool IsValued(Control control) =>
        control is TextBox or ComboBox or ListBox or NumericUpDown or ToggleButton or ITextValueControl;

    public static bool IsList(Control control) => control is ComboBox or ListBox or ITextValueControl;

    /// <summary>A list or tree whose items have check boxes.</summary>
    public static bool IsCheckList(Control control) => control is CheckedListBox or FieldTree { ShowCheckBoxes: true };

    /// <summary>
    /// Checks or unchecks one item, as a click on its box does: an item of a checked list by its text, a node of
    /// a field tree by its path of captions. The other items keep their checks.
    /// </summary>
    public static void CheckItem(Control control, string item, bool isChecked)
    {
        if (!control.IsEffectivelyEnabled)
            throw new InvalidOperationException(@"The control " + TextOf(control) + @" is disabled.");
        switch (control)
        {
            case CheckedListBox checkedListBox:
                var text = checkedListBox.Texts.FirstOrDefault(t => string.Equals(t, item, StringComparison.CurrentCultureIgnoreCase))
                           ?? throw new ArgumentException(@"No item " + item + @" in the list. The items are: " + string.Join(@", ", checkedListBox.Texts));
                var checkedTexts = checkedListBox.CheckedTexts.ToHashSet();
                if (isChecked)
                    checkedTexts.Add(text);
                else
                    checkedTexts.Remove(text);
                checkedListBox.SetCheckedTexts(checkedTexts);
                // A user scrolls to an item to click its box
                checkedListBox.ScrollToText(text);
                break;
            case FieldTree fieldTree:
                fieldTree.CheckNode(item, isChecked);
                break;
            default:
                throw new InvalidOperationException(@"The control " + TextOf(control) + @" has no items to check.");
        }
    }

    /// <summary>Clicks a button or toggles a check box, as the user's click does.</summary>
    public static void Click(Control control)
    {
        if (!control.IsEffectivelyEnabled)
            throw new InvalidOperationException(@"The control " + TextOf(control) + @" is disabled.");
        // The button part of a split button, not its drop-down
        if (control is SplitButton splitButton)
        {
            splitButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(SplitButton.ClickEvent));
            return;
        }
        var peer = ControlAutomationPeer.CreatePeerForElement(control);
        if (peer.GetProvider<IInvokeProvider>() is { } invoke)
            invoke.Invoke();
        else if (peer.GetProvider<IToggleProvider>() is { } toggle)
            toggle.Toggle();
        else if (control is RadioButton radio)
            radio.IsChecked = true;
        else if (control is TabItem tab)
            tab.IsSelected = true;
        else
            throw new InvalidOperationException(@"The control " + TextOf(control) + @" cannot be clicked.");
    }

    /// <summary>
    /// Presses one key on the control, named with its modifiers as "Enter", "Down" or "Ctrl+V": the key goes
    /// down and comes up on the control, as it does on the control that has the focus.
    /// </summary>
    public static void PressKey(Control control, string keyStroke)
    {
        if (!control.IsEffectivelyEnabled)
            throw new InvalidOperationException(@"The control " + TextOf(control) + @" is disabled.");
        var gesture = KeyGesture.Parse(keyStroke);
        control.Focus();
        foreach (var routedEvent in new[] { InputElement.KeyDownEvent, InputElement.KeyUpEvent })
        {
            control.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = routedEvent,
                Key = gesture.Key,
                KeyModifiers = gesture.KeyModifiers,
                Source = control,
            });
        }
    }

    /// <summary>Types text on the control, as the keyboard does on the control that has the focus.</summary>
    public static void TypeText(Control control, string text)
    {
        if (!control.IsEffectivelyEnabled)
            throw new InvalidOperationException(@"The control " + TextOf(control) + @" is disabled.");
        control.Focus();
        control.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = text, Source = control });
    }

    /// <summary>
    /// The control's value as text: its text, the selected item, the checked items of a checked list one
    /// per line, or "True" or "False".
    /// </summary>
    public static string? GetValue(Control control)
    {
        switch (control)
        {
            case ITextValueControl valueControl:
                return valueControl.ValueText;
            case TextBox textBox:
                // What a password box hides from the user stays hidden
                return textBox.PasswordChar != default ? null : textBox.Text;
            case ComboBox comboBox:
                return comboBox.SelectedItem == null ? null : ItemText(comboBox.SelectedItem);
            case CheckedListBox checkedListBox:
                return string.Join(Environment.NewLine, checkedListBox.CheckedTexts);
            case ListBox listBox:
                return string.Join(Environment.NewLine, (listBox.SelectedItems?.Cast<object>() ?? Enumerable.Empty<object>()).Select(ItemText));
            case NumericUpDown numeric:
                return numeric.Value?.ToString(CultureInfo.CurrentCulture);
            case ToggleButton toggle:
                return toggle.IsChecked?.ToString();
            default:
                return null;
        }
    }

    /// <summary>
    /// Sets the control's value as typing or choosing does: the text of a text box, the item of a combo box
    /// or list (one per line for a list that selects several), the items to check of a checked list, one per
    /// line, the rest unchecked, "true" or "false" for a check box.
    /// </summary>
    public static void SetValue(Control control, string value)
    {
        if (!control.IsEffectivelyEnabled)
            throw new InvalidOperationException(@"The control " + TextOf(control) + @" is disabled.");
        switch (control)
        {
            case ITextValueControl valueControl:
                valueControl.SetValueText(value);
                break;
            case TextBox textBox:
                if (textBox.IsReadOnly)
                    throw new InvalidOperationException(@"The text box is read-only.");
                textBox.Text = value;
                break;
            case ComboBox comboBox:
                int index = IndexOfItem(comboBox.Items, value);
                if (index < 0)
                    throw new ArgumentException(@"No item " + value + @" to choose. The items are: " + string.Join(@", ", Options(comboBox)));
                comboBox.SelectedIndex = index;
                break;
            case CheckedListBox checkedListBox:
                var toCheck = value.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => checkedListBox.Texts.FirstOrDefault(text => string.Equals(text, line, StringComparison.CurrentCultureIgnoreCase))
                                    ?? throw new ArgumentException(@"No item " + line + @" in the list. The items are: " + string.Join(@", ", checkedListBox.Texts)))
                    .ToHashSet();
                checkedListBox.SetCheckedTexts(toCheck);
                break;
            case ListBox listBox:
                var selected = listBox.SelectedItems ?? throw new InvalidOperationException(@"The list cannot select items.");
                var lines = value.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                var items = lines.Select(line => IndexOfItem(listBox.Items, line) is var i and >= 0
                    ? listBox.Items[i]
                    : throw new ArgumentException(@"No item " + line + @" in the list. The items are: " + string.Join(@", ", Options(listBox)))).ToList();
                selected.Clear();
                foreach (var item in items)
                    selected.Add(item);
                // The first of them shows, as when a user selects from the top down
                if (items.Count > 0)
                    listBox.ScrollIntoView(items[0]!);
                break;
            case NumericUpDown numeric:
                numeric.Value = decimal.Parse(value, CultureInfo.CurrentCulture);
                break;
            case ToggleButton toggle:
                bool isChecked = bool.Parse(value);
                if (toggle.IsChecked != isChecked)
                    Click(toggle);
                break;
            default:
                throw new InvalidOperationException(@"The control " + TextOf(control) + @" has no value to set.");
        }
    }

    /// <summary>Every item a combo box or list offers, as its text.</summary>
    public static string[] Options(Control control)
    {
        if (control is ITextValueControl valueControl)
            return valueControl.OptionTexts.ToArray();
        var items = control switch
        {
            ComboBox comboBox => comboBox.Items,
            ListBox listBox => listBox.Items,
            _ => throw new InvalidOperationException(@"The control is not a list."),
        };
        return items.Cast<object?>().Select(ItemText).ToArray();
    }

    /// <summary>The text of a window for a caller to read: what its text blocks say, its buttons left out.</summary>
    public static string WindowText(Control form)
    {
        var texts = form.GetLogicalDescendants().OfType<TextBlock>().Distinct()
            .Where(text => text.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(text.Text) &&
                           !text.GetLogicalAncestors().OfType<Button>().Any() &&
                           !text.GetLogicalAncestors().Any(ancestor => IsOpaque(ancestor) || IsUnselectedTab(ancestor)))
            .Select(text => text.Text!.Trim());
        return string.Join(Environment.NewLine, texts);
    }

    private static int IndexOfItem(ItemCollection items, string text)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (string.Equals(ItemText(items[i]), text, StringComparison.CurrentCultureIgnoreCase))
                return i;
        }
        return -1;
    }

    private static string ItemText(object? item)
    {
        return item switch
        {
            null => string.Empty,
            string text => text,
            ContentControl contentControl => TextOfContent(contentControl.Content) ?? string.Empty,
            _ => item.ToString() ?? string.Empty,
        };
    }

    /// <summary>
    /// The controls in the order a user reads them. A field's label is the short text in front of it; a
    /// button's is its own text. Menus and the inside of controls are left out.
    /// </summary>
    private static List<Entry> Collect(Control form)
    {
        var entries = new List<Entry>();
        var typeCounts = new Dictionary<string, int>();
        string? pendingLabel = null;
        // The shown page of a tab control is reached both through the tab control and through its tab
        foreach (var control in form.GetLogicalDescendants().OfType<Control>().Distinct())
        {
            if (!control.IsEffectivelyVisible || control.GetLogicalAncestors().Any(ancestor => IsOpaque(ancestor) || IsUnselectedTab(ancestor)))
                continue;
            if (control is TextBlock textBlock && !control.GetLogicalAncestors().Any(IsAcceptedControl))
            {
                var text = textBlock.Text?.Trim();
                if (!string.IsNullOrEmpty(text))
                    pendingLabel = text.Length <= MAX_LABEL_LENGTH ? text : null;
                continue;
            }
            if (!IsAcceptedControl(control) && control is not TabItem)
                continue;
            string type = TypeOf(control);
            typeCounts.TryGetValue(type, out int index);
            typeCounts[type] = index + 1;
            // A button is named by its own text; a field, and a grid, by the label in front of it
            bool ownText = control is ContentControl and not (EditableGrid or TextGrid or ITextValueControl);
            string? label = ownText ? TextOf(control) : pendingLabel ?? Watermark(control);
            if (!ownText)
                pendingLabel = null;
            entries.Add(new Entry(control, type, string.IsNullOrEmpty(label) ? null : label, index));
        }
        return entries;
    }

    // A tab's page is in the logical tree while another tab is shown, but the user cannot see it
    private static bool IsUnselectedTab(ILogical logical) => logical is TabItem { IsSelected: false };

    private static bool IsAcceptedControl(ILogical logical) =>
        logical is not TableView && (logical is Button or SplitButton or TextBox or ComboBox or ListBox or NumericUpDown or EditableGrid or TextGrid or ITextValueControl);

    // Controls whose content is not the form's own: menus, the items of lists and trees, and the cells of grids
    private static bool IsOpaque(ILogical logical) =>
        logical is MenuBase or MenuItem or TreeView or ComboBox or ListBox or NumericUpDown or EditableGrid or TextGrid or ITextValueControl or TableView;

    private static string TypeOf(Control control)
    {
        return control switch
        {
            CheckBox => TYPE_CHECK_BOX,
            RadioButton => TYPE_RADIO_BUTTON,
            Button or SplitButton => TYPE_BUTTON,
            ITextValueControl valueControl => valueControl.ControlType,
            TextBox => TYPE_TEXT_BOX,
            ComboBox => TYPE_COMBO_BOX,
            CheckedListBox => TYPE_CHECKED_LIST_BOX,
            ListBox => TYPE_LIST_BOX,
            EditableGrid or TextGrid => TYPE_GRID,
            NumericUpDown => TYPE_NUMERIC,
            TabItem => TYPE_TAB,
            _ => control.GetType().Name,
        };
    }

    private static string? Watermark(Control control) => (control as TextBox)?.PlaceholderText;

    private static string TextOf(Control control)
    {
        // The name given a control for assistive technology, as a button whose text is a single letter has
        if (AutomationProperties.GetName(control) is { Length: > 0 } name)
            return name;
        var text = control switch
        {
            TabItem tab => TextOfContent(tab.Header),
            ContentControl contentControl => TextOfContent(contentControl.Content),
            _ => null,
        };
        // A button showing only a symbol, like the arrow of a drop-down menu, is named by its tooltip
        if ((text == null || !text.Any(char.IsLetterOrDigit)) && ToolTip.GetTip(control) is string tip)
            return tip;
        return text ?? control.Name ?? control.GetType().Name;
    }

    private static string? TextOfContent(object? content)
    {
        return content switch
        {
            string text => text,
            TextBlock textBlock => textBlock.Text,
            Control control => control.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).FirstOrDefault(t => !string.IsNullOrEmpty(t)),
            _ => content?.ToString(),
        };
    }

    // What a user reads: no access key underscore, and no trailing colon or ellipsis
    private static string Normalize(string text)
    {
        var normalized = text.Replace(@"__", "\0").Replace(@"_", string.Empty).Replace("\0", @"_").Trim();
        foreach (var suffix in new[] { @"...", "…", @":" })
        {
            if (normalized.EndsWith(suffix, StringComparison.Ordinal))
                normalized = normalized.Substring(0, normalized.Length - suffix.Length).TrimEnd();
        }
        return normalized.ToLower(CultureInfo.CurrentCulture);
    }

    private static string List(IEnumerable<Entry> entries)
    {
        var names = entries.Select(entry => entry.Label ?? entry.Type + @"[" + entry.Index + @"]").ToList();
        return names.Count == 0 ? @"(none)" : string.Join(@", ", names);
    }
}
