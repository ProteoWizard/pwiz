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

using pwiz.Skyline.Model.AuditLog;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using pwiz.Common.DataBinding;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Proteome;
using pwiz.SkylineAvalonia.Alerts;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// How peptides become proteins, as Skyline's ProteinAssociationOptions: protein groups, the minimal protein list,
/// and which protein gets a peptide more than one has.
/// </summary>
internal sealed class ProteinAssociationOptionsControl : StackPanel
{
    private readonly CheckBox _groupProteins = new() { Content = "Create protein _groups" };
    private readonly CheckBox _geneLevel = new() { Content = "Group at g_ene level" };
    private readonly CheckBox _minimalProteinList = new() { Content = "Find _minimal protein list that explains all peptides" };
    private readonly CheckBox _removeSubsetProteins = new() { Content = "_Remove subset proteins" };
    private readonly ComboBox _sharedPeptides = new() { MinWidth = 220 };
    private readonly TextBox _minPeptides = new() { Width = 60 };

    public ProteinAssociationOptionsControl(ProteinAssociation.ParsimonySettings? settings, bool showMinPeptides)
    {
        Spacing = 4;
        _groupProteins.IsChecked = settings?.GroupProteins ?? false;
        _geneLevel.IsChecked = settings?.GeneLevelParsimony ?? false;
        _minimalProteinList.IsChecked = settings?.FindMinimalProteinList ?? false;
        _removeSubsetProteins.IsChecked = settings?.RemoveSubsetProteins ?? false;
        _sharedPeptides.ItemsSource = Enum.GetValues<ProteinAssociation.SharedPeptides>()
            .Select(sharedPeptides => EnumNames.ResourceManager.GetString(@"SharedPeptides_" + sharedPeptides) ?? sharedPeptides.ToString())
            .ToList();
        _sharedPeptides.SelectedIndex = (int)(settings?.SharedPeptides ?? ProteinAssociation.SharedPeptides.DuplicatedBetweenProteins);
        _minPeptides.Text = Math.Max(1, settings?.MinPeptidesPerProtein ?? 1).ToString(CultureInfo.CurrentCulture);

        var checkBoxes = new[] { _groupProteins, _geneLevel, _minimalProteinList, _removeSubsetProteins };
        foreach (var checkBox in checkBoxes)
            checkBox.IsCheckedChanged += (_, _) => OptionsChanged?.Invoke(this, EventArgs.Empty);
        _sharedPeptides.SelectionChanged += (_, _) => OptionsChanged?.Invoke(this, EventArgs.Empty);
        _minPeptides.LostFocus += (_, _) => OptionsChanged?.Invoke(this, EventArgs.Empty);

        Children.Add(new TextBlock { Text = "Protein parsimony options", FontWeight = FontWeight.SemiBold });
        Children.AddRange(checkBoxes);
        Children.Add(Labeled("Shared peptides are:", _sharedPeptides));
        if (showMinPeptides)
            Children.Add(Labeled("Min peptides per protein:", _minPeptides));
    }

    public event EventHandler? OptionsChanged;

    /// <summary>The options chosen, or null, having told the user why, when one is not valid.</summary>
    public ProteinAssociation.ParsimonySettings? GetSettings(Window owner)
    {
        if (!int.TryParse(_minPeptides.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int minPeptides) || minPeptides < 1)
        {
            _ = MessageDlg.Show(owner, "Min peptides per protein must be an integer greater than or equal to 1.");
            return null;
        }
        return new ProteinAssociation.ParsimonySettings(_groupProteins.IsChecked == true, _geneLevel.IsChecked == true,
            _minimalProteinList.IsChecked == true, _removeSubsetProteins.IsChecked == true,
            (ProteinAssociation.SharedPeptides)Math.Max(0, _sharedPeptides.SelectedIndex), minPeptides);
    }

    private static Control Labeled(string label, Control control)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(control);
        return row;
    }
}
