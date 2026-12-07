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
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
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
    private const string TYPE_NUMERIC = @"NumericUpDown";
    private const string TYPE_TAB = @"Tab";
    // A label longer than this is a sentence of the form, not the name of a field
    private const int MAX_LABEL_LENGTH = 60;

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
    /// a trailing colon or ellipsis, and case, else its name, else its type when the form has one control of
    /// that type. Null for the form's only control that <paramref name="accepts"/>.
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
        string wanted = Normalize(id);
        var match = candidates.FirstOrDefault(entry => entry.Label != null && Normalize(entry.Label) == wanted)
                    ?? candidates.FirstOrDefault(entry => string.Equals(entry.Control.Name, id, StringComparison.OrdinalIgnoreCase))
                    ?? candidates.Where(entry => string.Equals(entry.Type, id, StringComparison.OrdinalIgnoreCase))
                                 .Take(2).ToList() switch { { Count: 1 } single => single[0], _ => null };
        if (match == null)
        {
            throw new ArgumentException(string.Format(CultureInfo.InvariantCulture,
                @"No {0} {1} on the form {2}. Its {0}s are: {3}", what, id, _formId, List(candidates)));
        }
        return match.Control;
    }

    /// <summary>The form's default button, the one Enter presses, or null.</summary>
    public Button? DefaultButton => _entries.Select(entry => entry.Control).OfType<Button>().FirstOrDefault(button => button.IsDefault);

    /// <summary>The form's cancel button, the one Escape presses, or null.</summary>
    public Button? CancelButton => _entries.Select(entry => entry.Control).OfType<Button>().FirstOrDefault(button => button.IsCancel);

    public static bool IsClickable(Control control) => control is Button or TabItem;

    /// <summary>A button whose click drops down a menu.</summary>
    public static bool HasMenu(Control control) => control is Button { Flyout: MenuFlyout };

    public static bool IsValued(Control control) =>
        control is TextBox or ComboBox or ListBox or NumericUpDown or ToggleButton;

    public static bool IsList(Control control) => control is ComboBox or ListBox;

    /// <summary>Clicks a button or toggles a check box, as the user's click does.</summary>
    public static void Click(Control control)
    {
        if (!control.IsEffectivelyEnabled)
            throw new InvalidOperationException(@"The control " + TextOf(control) + @" is disabled.");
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

    /// <summary>The control's value as text: its text, the selected item, or "True" or "False".</summary>
    public static string? GetValue(Control control)
    {
        switch (control)
        {
            case TextBox textBox:
                return textBox.Text;
            case ComboBox comboBox:
                return comboBox.SelectedItem == null ? null : ItemText(comboBox.SelectedItem);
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
    /// or list (one per line for a list that selects several), "true" or "false" for a check box.
    /// </summary>
    public static void SetValue(Control control, string value)
    {
        if (!control.IsEffectivelyEnabled)
            throw new InvalidOperationException(@"The control " + TextOf(control) + @" is disabled.");
        switch (control)
        {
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
            case ListBox listBox:
                var selected = listBox.SelectedItems ?? throw new InvalidOperationException(@"The list cannot select items.");
                var lines = value.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                var items = lines.Select(line => IndexOfItem(listBox.Items, line) is var i and >= 0
                    ? listBox.Items[i]
                    : throw new ArgumentException(@"No item " + line + @" in the list. The items are: " + string.Join(@", ", Options(listBox)))).ToList();
                selected.Clear();
                foreach (var item in items)
                    selected.Add(item);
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
            string? label = control is ContentControl ? TextOf(control) : pendingLabel ?? Watermark(control);
            if (control is not ContentControl)
                pendingLabel = null;
            entries.Add(new Entry(control, type, string.IsNullOrEmpty(label) ? null : label, index));
        }
        return entries;
    }

    // A tab's page is in the logical tree while another tab is shown, but the user cannot see it
    private static bool IsUnselectedTab(ILogical logical) => logical is TabItem { IsSelected: false };

    private static bool IsAcceptedControl(ILogical logical) =>
        logical is Button or TextBox or ComboBox or ListBox or NumericUpDown;

    // Controls whose content is not the form's own: menus, and the items of lists and trees
    private static bool IsOpaque(ILogical logical) =>
        logical is MenuBase or MenuItem or TreeView or ComboBox or ListBox or NumericUpDown;

    private static string TypeOf(Control control)
    {
        return control switch
        {
            CheckBox => TYPE_CHECK_BOX,
            RadioButton => TYPE_RADIO_BUTTON,
            Button => TYPE_BUTTON,
            TextBox => TYPE_TEXT_BOX,
            ComboBox => TYPE_COMBO_BOX,
            ListBox => TYPE_LIST_BOX,
            NumericUpDown => TYPE_NUMERIC,
            TabItem => TYPE_TAB,
            _ => control.GetType().Name,
        };
    }

    private static string? Watermark(Control control) => (control as TextBox)?.PlaceholderText;

    private static string TextOf(Control control)
    {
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
