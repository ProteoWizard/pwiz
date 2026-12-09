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
using Avalonia.Media;
using pwiz.Skyline.Model.Find;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Edit > Find, as Skyline's FindNodeDlg: a window that stays open beside the main window, whose Find Next
/// selects, in the Targets tree, the next node whose text has the text to find in it, or the next place one
/// of the checked advanced finders matches. The options are kept in the user's settings, which Edit > Find
/// Next reads.
/// </summary>
internal sealed class FindNodeDlg : Window
{
    private const string SHOW_ADVANCED = "Show Advanced >>";
    private const string HIDE_ADVANCED = "<< Hide Advanced";

    private readonly MainWindow _mainWindow;
    private readonly IFinder[] _finders;
    private readonly TextBox _findWhat = new() { MinWidth = 260 };
    private readonly RadioButton _up = new() { Content = "Up", GroupName = "FindDirection" };
    private readonly RadioButton _down = new() { Content = "Down", GroupName = "FindDirection", IsChecked = true };
    private readonly CheckBox _matchCase = new() { Content = "Match case" };
    private readonly Button _findNext = new() { Content = "Find Next", IsDefault = true, MinWidth = 100, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _findAll = new() { Content = "Find All", MinWidth = 100, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _showHideAdvanced = new() { Content = SHOW_ADVANCED };
    // Tall enough for all of Skyline's finders, as its form shows them
    private readonly CheckedListBox _customFinders = new() { Height = 205 };
    private readonly StackPanel _advanced = new() { Spacing = 4, Margin = new Thickness(0, 8, 0, 0) };

    public FindNodeDlg(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
        _finders = Finders.ListAllFinders().ToArray();
        Title = "Find";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _customFinders.SetItems(_finders.Select(finder => finder.DisplayName), Array.Empty<string>());
        _customFinders.ItemCheckChanged += (_, _) => EnableDisableButtons();
        _findWhat.TextChanged += (_, _) => EnableDisableButtons();
        _findNext.Click += (_, _) => FindNext();
        _findAll.Click += (_, _) => FindAll();
        _showHideAdvanced.Click += (_, _) => AdvancedVisible = !AdvancedVisible;
        var close = new Button { Content = "Close", IsCancel = true, MinWidth = 100, HorizontalAlignment = HorizontalAlignment.Stretch };
        close.Click += (_, _) => Close();

        var direction = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(8, 2, 8, 6) };
        direction.Children.Add(_up);
        direction.Children.Add(_down);
        var directionGroup = new StackPanel();
        directionGroup.Children.Add(new TextBlock { Text = "Direction", Margin = new Thickness(6, 4, 6, 0) });
        directionGroup.Children.Add(direction);
        var directionBox = new Border
        {
            Child = directionGroup,
            BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            HorizontalAlignment = HorizontalAlignment.Left,
        };

        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        options.Children.Add(_matchCase);
        options.Children.Add(directionBox);

        var left = new StackPanel { Spacing = 6 };
        left.Children.Add(new TextBlock { Text = "Find what:" });
        left.Children.Add(_findWhat);
        left.Children.Add(options);
        left.Children.Add(_showHideAdvanced);

        var buttons = new StackPanel { Spacing = 4, Margin = new Thickness(10, 0, 0, 0) };
        buttons.Children.Add(_findNext);
        buttons.Children.Add(_findAll);
        buttons.Children.Add(close);

        _advanced.Children.Add(new TextBlock { Text = "Also search for:" });
        _advanced.Children.Add(_customFinders);

        var panel = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(_advanced, PanelDock.Bottom);
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(_advanced);
        panel.Children.Add(buttons);
        panel.Children.Add(left);
        Content = panel;

        AdvancedVisible = false;
        EnableDisableButtons();
        Opened += (_, _) => _findWhat.Focus();
    }

    public FindOptions FindOptions
    {
        get
        {
            var checkedNames = _customFinders.CheckedTexts.ToHashSet();
            return new FindOptions()
                .ChangeText(_findWhat.Text)
                .ChangeCaseSensitive(_matchCase.IsChecked == true)
                .ChangeForward(!SearchUp)
                .ChangeCustomFinders(_finders.Where(finder => checkedNames.Contains(finder.DisplayName)));
        }
        set
        {
            _findWhat.Text = value.Text;
            _matchCase.IsChecked = value.CaseSensitive;
            SearchUp = !value.Forward;
            _customFinders.SetCheckedTexts(value.CustomFinders.Select(finder => finder.DisplayName).ToList());
            if (value.CustomFinders.Count > 0)
                AdvancedVisible = true;
            EnableDisableButtons();
        }
    }

    private bool SearchUp
    {
        get => _up.IsChecked == true;
        set
        {
            _up.IsChecked = value;
            _down.IsChecked = !value;
        }
    }

    private bool AdvancedVisible
    {
        get => _advanced.IsVisible;
        set
        {
            _advanced.IsVisible = value;
            _showHideAdvanced.Content = value ? HIDE_ADVANCED : SHOW_ADVANCED;
        }
    }

    private void EnableDisableButtons()
    {
        _findNext.IsEnabled = _findAll.IsEnabled = !FindOptions.IsEmpty;
    }

    private void FindNext()
    {
        FindOptions.WriteToSettings(Settings.Default, false);
        _mainWindow.FindNext(SearchUp);
    }

    private void FindAll()
    {
        FindOptions.WriteToSettings(Settings.Default, false);
        _mainWindow.FindAll(this);
    }
}
