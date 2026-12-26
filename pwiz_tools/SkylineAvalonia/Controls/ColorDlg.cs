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

using System.Drawing;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using pwiz.Skyline.Model;
using Color = System.Drawing.Color;

namespace pwiz.SkylineAvalonia.Controls;

/// <summary>
/// Chooses a color, from the basic colors or as red, green and blue or a hexadecimal value, as the Color
/// dialog Windows has. OK closes the dialog with the color.
/// </summary>
internal sealed class ColorDlg : Window
{
    private static readonly string[] BASIC_COLORS =
    {
        "#FF8080", "#FFFF80", "#80FF80", "#00FF80", "#80FFFF", "#0080FF", "#FF80C0", "#FF80FF",
        "#FF0000", "#FFFF00", "#80FF00", "#00FF40", "#00FFFF", "#0080C0", "#8080C0", "#FF00FF",
        "#804040", "#FF8040", "#00FF00", "#008080", "#004080", "#8080FF", "#800040", "#FF0080",
        "#800000", "#FF8000", "#008000", "#008040", "#0000FF", "#0000A0", "#800080", "#8000FF",
        "#400000", "#804000", "#004000", "#004040", "#000080", "#000040", "#400040", "#400080",
        "#000000", "#808000", "#808040", "#808080", "#408080", "#C0C0C0", "#404040", "#FFFFFF",
    };

    private readonly TextBox _rgb = new() { Width = 130 };
    private readonly TextBox _hex = new() { Width = 130 };
    private readonly Border _preview = new() { Width = 60, BorderBrush = Brushes.Gray, BorderThickness = new Avalonia.Thickness(1) };
    private readonly Button _ok = new() { Content = "OK", IsDefault = true, MinWidth = 80 };
    private Color? _color;
    private bool _updating;

    public ColorDlg(Color color)
    {
        Title = "Color";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var basicColors = new UniformGrid { Columns = 8 };
        foreach (var basicColor in BASIC_COLORS)
        {
            var button = new Button
            {
                Width = 26, Height = 22, Margin = new Avalonia.Thickness(2),
                Background = Brush.Parse(basicColor), BorderBrush = Brushes.Gray, BorderThickness = new Avalonia.Thickness(1),
            };
            ToolTip.SetTip(button, basicColor);
            button.Click += (_, _) => ShowColor(RgbHexColor.ParseHtmlColor(basicColor)!.Value);
            basicColors.Children.Add(button);
        }

        _rgb.TextChanged += (_, _) => ColorTyped(RgbHexColor.ParseRgb(_rgb.Text), _hex, RgbHexColor.GetHex);
        _hex.TextChanged += (_, _) => ColorTyped(string.IsNullOrEmpty(_hex.Text) ? null : RgbHexColor.ParseHtmlColor(_hex.Text), _rgb, RgbHexColor.GetRgb);

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "RGB:" });
        fields.Children.Add(_rgb);
        fields.Children.Add(new TextBlock { Text = "Hex:" });
        fields.Children.Add(_hex);
        var custom = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        custom.Children.Add(fields);
        custom.Children.Add(_preview);

        _ok.Click += (_, _) =>
        {
            if (_color != null)
                Close(_color);
        };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Avalonia.Thickness(12), Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = "Basic colors:" });
        panel.Children.Add(basicColors);
        panel.Children.Add(custom);
        panel.Children.Add(buttons);
        Content = panel;
        ShowColor(color);
    }

    private void ShowColor(Color color)
    {
        _rgb.Text = RgbHexColor.GetRgb(color);
        ColorTyped(color, _hex, RgbHexColor.GetHex);
    }

    // The other field follows the one typed into, which stays as typed. A value that is no color cannot be chosen.
    private void ColorTyped(Color? color, TextBox other, Func<Color, string> format)
    {
        if (_updating)
            return;
        _color = color;
        _ok.IsEnabled = color.HasValue;
        if (color is not { } value)
            return;
        _updating = true;
        try
        {
            other.Text = format(value);
        }
        finally
        {
            _updating = false;
        }
        _preview.Background = new SolidColorBrush(Avalonia.Media.Color.FromRgb(value.R, value.G, value.B));
    }
}
