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

using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using pwiz.Skyline.Model;

namespace pwiz.SkylineAvalonia.Controls;

/// <summary>
/// A text whose modified amino acids are told from the rest, as Skyline draws a peptide: bold where they have an
/// isotope modification, bold and underlined where they have a structural one, in the color of the label type.
/// </summary>
internal class PeptideTextBlock : TextBlock
{
    public static readonly Avalonia.StyledProperty<IReadOnlyList<PeptideTextRun>?> TextRunsProperty =
        Avalonia.AvaloniaProperty.Register<PeptideTextBlock, IReadOnlyList<PeptideTextRun>?>(nameof(TextRuns));

    protected override Type StyleKeyOverride => typeof(TextBlock);

    public IReadOnlyList<PeptideTextRun>? TextRuns
    {
        get => GetValue(TextRunsProperty);
        set => SetValue(TextRunsProperty, value);
    }

    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextRunsProperty)
            ShowTextRuns();
    }

    private void ShowTextRuns()
    {
        Inlines!.Clear();
        foreach (var textRun in TextRuns ?? Array.Empty<PeptideTextRun>())
        {
            var run = new Run(textRun.Text);
            if (textRun.Style != PeptideTextStyle.plain)
                run.FontWeight = FontWeight.Bold;
            if (textRun.Style == PeptideTextStyle.light)
                run.TextDecorations = Avalonia.Media.TextDecorations.Underline;
            // Black text takes the color of the theme, which may be a dark one
            var color = textRun.Color;
            if (color.ToArgb() != System.Drawing.Color.Black.ToArgb())
                run.Foreground = new SolidColorBrush(Color.FromArgb(color.A, color.R, color.G, color.B));
            Inlines.Add(run);
        }
    }
}
