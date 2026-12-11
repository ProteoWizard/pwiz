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
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Proteome;
using pwiz.SkylineAvalonia.Alerts;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// As Skyline's AssociateProteinsDlg when the Import Peptide Search wizard shows it for the FASTA file it imported:
/// the document's peptides organized into the proteins of that file, with the protein parsimony options, the
/// counts of what is mapped and what the document will hold, and OK once they are computed. The association is
/// computed again, on another thread, whenever an option changes. Closes with the document that results, or
/// null when cancelled. Choosing the FASTA file or a background proteome, as Refine > Associate Proteins does,
/// and decoys and iRT standards are not here yet.
/// </summary>
internal sealed class AssociateProteinsDlg : Window
{
    private readonly SrmDocument _document;
    private readonly string _fastaPath;
    private readonly CheckBox _groupProteins = new() { Content = "Create protein _groups" };
    private readonly CheckBox _geneLevel = new() { Content = "Group at g_ene level" };
    private readonly CheckBox _minimalProteinList = new() { Content = "Find _minimal protein list that explains all peptides" };
    private readonly CheckBox _removeSubsetProteins = new() { Content = "_Remove subset proteins" };
    private readonly ComboBox _sharedPeptides = new() { MinWidth = 220 };
    private readonly TextBox _minPeptides = new() { Width = 60 };
    private readonly Grid _results = new() { ColumnDefinitions = new ColumnDefinitions("Auto,80,80,80"), Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _statusBarResult = new();
    private readonly Button _ok = new() { Content = "OK", IsDefault = true, MinWidth = 80, IsEnabled = false };
    private CancellationTokenSource? _cancellation;
    private SrmDocument? _documentFinal;

    public AssociateProteinsDlg(SrmDocument document, string fastaPath)
    {
        _document = document;
        _fastaPath = fastaPath;
        Title = "Associate Proteins";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var associationSettings = document.Settings.PeptideSettings.ProteinAssociationSettings;
        _groupProteins.IsChecked = associationSettings?.GroupProteins ?? false;
        _geneLevel.IsChecked = associationSettings?.GeneLevelParsimony ?? false;
        _minimalProteinList.IsChecked = associationSettings?.FindMinimalProteinList ?? false;
        _removeSubsetProteins.IsChecked = associationSettings?.RemoveSubsetProteins ?? false;
        _sharedPeptides.ItemsSource = Enum.GetValues<ProteinAssociation.SharedPeptides>()
            .Select(sharedPeptides => EnumNames.ResourceManager.GetString(@"SharedPeptides_" + sharedPeptides) ?? sharedPeptides.ToString())
            .ToList();
        _sharedPeptides.SelectedIndex = (int)(associationSettings?.SharedPeptides ?? ProteinAssociation.SharedPeptides.DuplicatedBetweenProteins);
        _minPeptides.Text = Math.Max(1, associationSettings?.MinPeptidesPerProtein ?? 1).ToString(CultureInfo.CurrentCulture);

        foreach (var checkBox in new[] { _groupProteins, _geneLevel, _minimalProteinList, _removeSubsetProteins })
            checkBox.IsCheckedChanged += (_, _) => UpdateResults();
        _sharedPeptides.SelectionChanged += (_, _) => UpdateResults();
        _minPeptides.LostFocus += (_, _) => UpdateResults();

        _ok.Click += (_, _) => Close(_documentFinal);
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);

        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        panel.Children.Add(new TextBlock
        {
            Text = "Organize all document peptides into associated proteins or protein groups.",
            TextWrapping = TextWrapping.Wrap,
        });
        var options = new StackPanel { Spacing = 4 };
        options.Children.Add(new TextBlock { Text = "Protein parsimony options", FontWeight = FontWeight.SemiBold });
        options.Children.Add(_groupProteins);
        options.Children.Add(_geneLevel);
        options.Children.Add(_minimalProteinList);
        options.Children.Add(_removeSubsetProteins);
        options.Children.Add(Labeled("Shared peptides are:", _sharedPeptides));
        options.Children.Add(Labeled("Min peptides per protein:", _minPeptides));
        panel.Children.Add(options);
        panel.Children.Add(new TextBlock { Text = "Protein association results:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_results);
        panel.Children.Add(_statusBarResult);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(_ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;

        Closed += (_, _) => _cancellation?.Cancel();
        Opened += (_, _) => UpdateResults();
    }

    private static Control Labeled(string label, Control control)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(control);
        return row;
    }

    // As AssociateProteinsDlg.GetParameters with the wizard's FASTA file
    private AssociateProteinsResults.Parameters? GetParameters()
    {
        if (!int.TryParse(_minPeptides.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int minPeptides) || minPeptides < 1)
        {
            _ = MessageDlg.Show(this, "Min peptides per protein must be an integer greater than or equal to 1.");
            return null;
        }
        var sharedPeptides = (ProteinAssociation.SharedPeptides)Math.Max(0, _sharedPeptides.SelectedIndex);
        var parsimonySettings = new ProteinAssociation.ParsimonySettings(_groupProteins.IsChecked == true,
            _geneLevel.IsChecked == true, _minimalProteinList.IsChecked == true, _removeSubsetProteins.IsChecked == true,
            sharedPeptides, minPeptides);
        return new AssociateProteinsResults.Parameters(_document)
            .ChangeFastaFilePath(_fastaPath)
            .ChangeSharedPeptides(sharedPeptides)
            .ChangeParsimonySettings(parsimonySettings);
    }

    /// <summary>
    /// As AssociateProteinsDlg.UpdateParsimonyResults: the association for the options, computed on another
    /// thread; OK waits for it.
    /// </summary>
    private void UpdateResults()
    {
        var parameters = GetParameters();
        if (parameters == null)
            return;
        _cancellation?.Cancel();
        var cancellation = _cancellation = new CancellationTokenSource();
        _ok.IsEnabled = false;
        _documentFinal = null;
        _statusBarResult.Text = string.Empty;
        Task.Run(() => AssociateProteinsResults.Produce(parameters, cancellation.Token, null), cancellation.Token)
            .ContinueWith(task =>
            {
                if (cancellation.IsCancellationRequested)
                    return;
                if (task.Exception != null)
                {
                    _ = MessageDlg.Show(this, task.Exception.GetBaseException().Message);
                    return;
                }
                DisplayResults(task.Result);
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // As AssociateProteinsDlg.DisplayResults and UpdateTargetCounts
    private void DisplayResults(AssociateProteinsResults results)
    {
        if (results.IsErrorResult)
        {
            _ = MessageDlg.Show(this, results.ErrorMessage);
            return;
        }
        _documentFinal = results.DocumentFinal;
        var finalResults = results.ProteinAssociation?.FinalResults;
        _results.Children.Clear();
        _results.RowDefinitions.Clear();
        if (_documentFinal == null || finalResults == null)
            return;
        AddResultsRow(0, string.Empty, "Mapped", "Unmapped", "Targets");
        AddResultsRow(1, "Proteins", Count(finalResults.ProteinsMapped), Count(finalResults.ProteinsUnmapped),
            Count(finalResults.FinalProteinCount));
        AddResultsRow(2, "Peptides", Count(finalResults.PeptidesMapped), Count(finalResults.PeptidesUnmapped),
            Count(finalResults.FinalPeptideCount));
        AddResultsRow(3, "Shared Peptides", Count(finalResults.TotalSharedPeptideCount), string.Empty,
            Count(finalResults.FinalSharedPeptideCount));
        _statusBarResult.Text = string.Format(CultureInfo.CurrentCulture, "{0} proteins, {1} peptides, {2} precursors, {3} transitions",
            Count(_documentFinal.PeptideGroupCount), Count(_documentFinal.PeptideCount),
            Count(_documentFinal.PeptideTransitionGroupCount), Count(_documentFinal.PeptideTransitionCount));
        _ok.IsEnabled = true;
    }

    private static string Count(int count) =>
        count.ToString(count >= 10_000 ? @"N0" : @"D", CultureInfo.CurrentCulture);

    private void AddResultsRow(int row, params string[] texts)
    {
        _results.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int column = 0; column < texts.Length; column++)
        {
            var cell = new TextBlock
            {
                Text = texts[column],
                Margin = new Thickness(0, 1, 8, 1),
                HorizontalAlignment = column == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            };
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, column);
            _results.Children.Add(cell);
        }
    }
}
