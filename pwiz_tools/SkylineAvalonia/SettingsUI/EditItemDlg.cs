/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// A dialog that edits one item of a list in the user's settings: fields one above the other, with OK and Cancel beside them.
/// The fields are checked as Skyline's MessageBoxHelper does, saying what is wrong with one and going back to it.
/// </summary>
internal abstract class EditItemDlg : Window
{
    private readonly StackPanel _fields = new() { Spacing = 3 };

    protected EditItemDlg(string title)
    {
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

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
        panel.Children.Add(_fields);
        Content = panel;
    }

    /// <summary>Closes with the item as edited, unless something is wrong with it.</summary>
    protected abstract void OkDialog();

    protected TextBlock AddField(string label, Control control)
    {
        var textBlock = new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 0) };
        _fields.Children.Add(textBlock);
        AddControl(control);
        return textBlock;
    }

    protected void AddControl(Control control)
    {
        control.HorizontalAlignment = HorizontalAlignment.Left;
        _fields.Children.Add(control);
    }

    protected bool ValidateName(TextBox textBox, out string name)
    {
        name = (textBox.Text ?? string.Empty).Trim();
        return name.Length > 0 || ShowError("Name cannot be empty.", textBox);
    }

    protected bool ValidateDecimal(TextBox textBox, string name, double? min, double? max, out double value)
    {
        if (!double.TryParse(textBox.Text?.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value))
            return ShowError(name + " must contain a decimal value.", textBox);
        return ValidateRange(textBox, name, min, max, value);
    }

    protected bool ValidateNumber(TextBox textBox, string name, int min, int max, out int value)
    {
        if (!int.TryParse(textBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out value))
            return ShowError(name + " must contain an integer.", textBox);
        return ValidateRange(textBox, name, min, max, value);
    }

    private bool ValidateRange(TextBox textBox, string name, double? min, double? max, double value)
    {
        if (value < min)
            return ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must be greater than or equal to {1}.", name, min), textBox);
        if (value > max)
            return ShowError(string.Format(CultureInfo.CurrentCulture, "{0} must be less than or equal to {1}.", name, max), textBox);
        return true;
    }

    /// <summary>Gives the amino acids of a field, in capitals and without repeats.</summary>
    protected bool ValidateAminoAcids(TextBox textBox, string name, bool allowEmpty, out string aminoAcids)
    {
        aminoAcids = (textBox.Text ?? string.Empty).Trim().ToUpperInvariant();
        if (aminoAcids.Length == 0 && !allowEmpty)
            return ShowError(name + " must contain at least one amino acid.", textBox);
        var distinct = new StringBuilder();
        foreach (char c in aminoAcids.Distinct())
        {
            if (!AminoAcid.IsAA(c))
                return ShowError(string.Format(CultureInfo.CurrentCulture, "The character '{0}' is not a valid amino acid.", c), textBox);
            distinct.Append(c);
        }
        aminoAcids = distinct.ToString();
        return true;
    }

    /// <summary>Says what is wrong with a control's value, and goes back to it. Always false.</summary>
    protected bool ShowError(string message, Control control)
    {
        control.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
        return false;
    }
}
