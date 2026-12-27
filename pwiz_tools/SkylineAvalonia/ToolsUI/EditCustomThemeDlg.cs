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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Themes;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.SettingsUI;
using Color = System.Drawing.Color;

namespace pwiz.SkylineAvalonia.ToolsUI;

/// <summary>
/// Edit Color Scheme, as Skyline's EditCustomThemeDlg: the name of a scheme and its colors for transitions and for
/// precursors, in the order they are used. The graphs show the colors while they are being edited. Closes with the
/// scheme, or null when cancelled.
/// </summary>
internal sealed class EditCustomThemeDlg : EditItemDlg
{
    // What a scheme without any color of a kind has
    private static readonly Color DEFAULT_COLOR = Color.Gray;

    private readonly ColorScheme? _scheme;
    private readonly IReadOnlyList<ColorScheme> _existing;
    private readonly Action _refreshGraphs;
    private readonly List<Color> _transitionColors;
    private readonly List<Color> _precursorColors;
    private readonly TextBox _name = new() { Name = "textBoxName", Width = 220 };
    private readonly ComboBox _category = new() { Name = "comboBoxCategory", Width = 220, ItemsSource = new[] { "Transitions", "Precursors" }, SelectedIndex = 0 };
    private readonly ListBox _colors = new() { Name = "listColors", Width = 220, Height = 220 };
    private readonly TextBlock _colorCount = new() { Name = "labelColorCount" };

    public EditCustomThemeDlg(ColorScheme? scheme, IReadOnlyList<ColorScheme> existing, Action refreshGraphs) : base("Edit Color Scheme")
    {
        _scheme = scheme;
        _existing = existing;
        _refreshGraphs = refreshGraphs;
        _transitionColors = (scheme?.TransitionColors ?? Enumerable.Repeat(DEFAULT_COLOR, 1)).ToList();
        _precursorColors = (scheme?.PrecursorColors ?? Enumerable.Repeat(DEFAULT_COLOR, 1)).ToList();
        _name.Text = scheme?.Name ?? string.Empty;
        _colors.ItemTemplate = new FuncDataTemplate<string>((hex, _) => CreateColorRow(hex));
        _category.SelectionChanged += (_, _) => ShowColors(0);
        _colors.DoubleTapped += async (_, _) => await ChangeColor();

        AddField("Name:", _name);
        AddField("Theme category:", _category);
        AddField("Colors:", _colors);
        AddControl(_colorCount);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        AddButton("Add...", AddColor);
        AddButton("Change...", ChangeColor);
        AddButton("Remove", RemoveColor);
        AddControl(buttons);
        ShowColors(0);
        Closed += (_, _) =>
        {
            ColorScheme.ColorSchemeDemo = null;
            _refreshGraphs();
        };

        void AddButton(string text, Func<Task> click)
        {
            var button = new Button { Content = text };
            button.Click += async (_, _) => await click();
            buttons.Children.Add(button);
        }
    }

    private List<Color> CurrentColors => _category.SelectedIndex == 1 ? _precursorColors : _transitionColors;

    private static Control CreateColorRow(string? hex)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (hex != null)
        {
            row.Children.Add(new Border { Width = 40, Height = 14, Background = Brush.Parse(hex), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) });
            row.Children.Add(new TextBlock { Text = hex, VerticalAlignment = VerticalAlignment.Center });
        }
        return row;
    }

    private void ShowColors(int selectedIndex)
    {
        var colors = CurrentColors;
        _colors.ItemsSource = colors.Select(color => string.Format(@"#{0:X2}{1:X2}{2:X2}", color.R, color.G, color.B)).ToList();
        _colors.SelectedIndex = Math.Min(selectedIndex, colors.Count - 1);
        _colorCount.Text = string.Format("{0} colors", colors.Count);
    }

    private async Task AddColor()
    {
        if (await new ColorDlg(CurrentColors.LastOrDefault(DEFAULT_COLOR)).ShowDialog<Color?>(this) is not { } color)
            return;
        CurrentColors.Add(color);
        ColorsChanged(CurrentColors.Count - 1);
    }

    private async Task ChangeColor()
    {
        int index = _colors.SelectedIndex;
        if (index < 0 || await new ColorDlg(CurrentColors[index]).ShowDialog<Color?>(this) is not { } color)
            return;
        CurrentColors[index] = color;
        ColorsChanged(index);
    }

    private Task RemoveColor()
    {
        int index = _colors.SelectedIndex;
        if (index >= 0)
        {
            CurrentColors.RemoveAt(index);
            ColorsChanged(index);
        }
        return Task.CompletedTask;
    }

    private void ColorsChanged(int selectedIndex)
    {
        ShowColors(selectedIndex);
        ColorScheme.ColorSchemeDemo = CreateScheme(_scheme?.Name ?? @"blank");
        _refreshGraphs();
    }

    private ColorScheme CreateScheme(string name)
    {
        return new ColorScheme(name)
            .ChangeTransitionColors(_transitionColors.DefaultIfEmpty(DEFAULT_COLOR))
            .ChangePrecursorColors(_precursorColors.DefaultIfEmpty(DEFAULT_COLOR));
    }

    protected override void OkDialog()
    {
        if (!ValidateName(_name, out string name))
            return;
        if (name != _scheme?.Name && _existing.Any(scheme => scheme.Name == name))
        {
            ShowError(string.Format("The color scheme '{0}' already exists.", name), _name);
            return;
        }
        Close(CreateScheme(name));
    }
}
