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
using Avalonia.Threading;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.SettingsUI;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Refine > Permute Isotope Modifications, as Skyline's PermuteIsotopeModificationsDlg: which of the user's
/// isotope modifications to permute, or a new one, and whether simply or completely. OK closes the dialog with
/// the choice, which <see cref="Menus.RefineMenu"/> applies; Cancel gives null.
/// </summary>
internal sealed class PermuteIsotopeModificationsDlg : Window
{
    private const string ADD_ITEM = "<Add...>";

    private readonly ComboBox _isotopeModification = new() { MinWidth = 260 };
    private readonly RadioButton _simple = new() { Content = "Simple", GroupName = "Permutation", IsChecked = true };
    private readonly RadioButton _complete = new() { Content = "Complete", GroupName = "Permutation" };
    private string? _lastChoice;

    public PermuteIsotopeModificationsDlg()
    {
        Title = "Permute Isotope Modifications";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        LoadList(null);
        _isotopeModification.SelectionChanged += (_, _) => ModificationChosen();

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Isotope modification to permute:" });
        fields.Children.Add(_isotopeModification);
        var permutation = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 6, 0, 0) };
        permutation.Children.Add(_simple);
        permutation.Children.Add(_complete);
        fields.Children.Add(permutation);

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
        panel.Children.Add(fields);
        Content = panel;
    }

    // As SettingsListComboDriver.LoadList: the user's isotope modifications, then <Add...>
    private void LoadList(string? selected)
    {
        var items = new List<string> { string.Empty };
        items.AddRange(Settings.Default.HeavyModList.Select(mod => mod.Name));
        items.Add(ADD_ITEM);
        _isotopeModification.ItemsSource = items;
        _isotopeModification.SelectedItem = selected != null && items.Contains(selected) ? selected : string.Empty;
        _lastChoice = _isotopeModification.SelectedItem as string;
    }

    // <Add...> goes back to the choice before it and defines a new isotope modification, which it then chooses
    private void ModificationChosen()
    {
        if (_isotopeModification.SelectedItem is not string chosen)
            return;
        if (chosen != ADD_ITEM)
        {
            _lastChoice = chosen;
            return;
        }
        _isotopeModification.SelectedItem = _lastChoice;
        Dispatcher.UIThread.Post(AddIsotopeModification);
    }

    private void AddIsotopeModification()
    {
        var list = Settings.Default.HeavyModList;
        new EditStaticModDlg(null, list.ToList(), true).ShowDialog<StaticMod?>(this).ContinueWith(task =>
        {
            if (task.Result is not { } modNew)
                return;
            Settings.Default.HeavyModList = (HeavyModList)list.ChangeItemsWith(items => items.Add(modNew));
            LoadList(modNew.Name);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>As PermuteIsotopeModificationsDlg.OkDialog: an isotope modification must be chosen.</summary>
    public void OkDialog()
    {
        if (_isotopeModification.SelectedItem is not string name ||
            !Settings.Default.HeavyModList.TryGetValue(name, out var isotopeModification))
        {
            _isotopeModification.Focus();
            _ = MessageDialog.ShowAsync(this, "Isotope modification to permute cannot be empty.", MainWindow.AppName);
            return;
        }
        Close(new Choice(isotopeModification, _simple.IsChecked == true));
    }

    /// <summary>The isotope modification to permute, and whether simply rather than completely.</summary>
    public sealed record Choice(StaticMod IsotopeModification, bool SimplePermutation);
}
