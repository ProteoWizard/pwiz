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
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Refine > Add Decoys, as Skyline's GenerateDecoysDlg: how many decoy peptides, made by which method, and
/// whether their precursor masses are kept. Closes with the <see cref="RefinementSettings"/> that add them, or
/// null when cancelled.
/// </summary>
internal sealed class GenerateDecoysDlg : Window
{
    private readonly SrmDocument _document;
    private readonly TextBox _numberOfDecoys = new() { Width = 80, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ComboBox _method = new() { MinWidth = 200 };
    private readonly CheckBox _preservePrecursorMass = new() { Content = "Preserve precursor mass" };

    public GenerateDecoysDlg(SrmDocument document)
    {
        _document = document;
        Title = "Add Decoy Peptides";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _numberOfDecoys.Text = RefinementSettings.SuggestDecoyCount(document).ToString(CultureInfo.CurrentCulture);
        _method.ItemsSource = DecoyGeneration.Methods.ToList();
        _method.SelectedIndex = 0;
        _method.SelectionChanged += (_, _) =>
            _preservePrecursorMass.IsEnabled = !Equals(_method.SelectedItem as string, DecoyGeneration.ADD_RANDOM);

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Number of decoy peptides:" });
        fields.Children.Add(_numberOfDecoys);
        fields.Children.Add(new TextBlock { Text = "Decoy generation method:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(_method);
        fields.Children.Add(_preservePrecursorMass);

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

    private string DecoysMethod => _method.SelectedItem as string ?? DecoyGeneration.Methods.First();

    /// <summary>As GenerateDecoysDlg.OkDialog: a count no more than the precursors to model decoys on, unless shuffling.</summary>
    private void OkDialog()
    {
        string? error = null;
        if (!int.TryParse(_numberOfDecoys.Text?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out int numDecoys))
            error = "Number of decoy peptides must contain an integer value.";
        else if (numDecoys < 0)
            error = "Number of decoy peptides must be greater than or equal to 0.";
        else
        {
            int numComparableGroups = RefinementSettings.SuggestDecoyCount(_document);
            if (numComparableGroups == 0)
                error = "No peptide precursor models for decoys were found.";
            else if (!Equals(DecoysMethod, DecoyGeneration.SHUFFLE_SEQUENCE) && numComparableGroups < numDecoys)
            {
                error = string.Format(CultureInfo.CurrentCulture,
                    "The number of peptides {0} must be less than the number of peptide precursor models for decoys {1}, or use the '{2}' decoy generation method.",
                    numDecoys, numComparableGroups, DecoyGeneration.SHUFFLE_SEQUENCE);
            }
        }
        if (error != null)
        {
            _numberOfDecoys.Focus();
            _ = MessageDialog.ShowAsync(this, error, MainWindow.AppName);
            return;
        }
        Close(new RefinementSettings
        {
            NumberOfDecoys = numDecoys,
            DecoysMethod = DecoysMethod,
            NeverShiftDecoyPrecursorMass = _preservePrecursorMass.IsChecked == true,
        });
    }
}
