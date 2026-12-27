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
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Standard Peptides, as Skyline's ChangeIrtPeptidesDlg: which of an iRT calculator's peptides are its standards, one
/// on each line, which can be those of a protein of the document or be picked from the document's results. Closes with
/// true, or false when cancelled.
/// </summary>
internal sealed class ChangeIrtPeptidesDlg : Window
{
    private const int MAX_STANDARD_PEPTIDES_WITHOUT_ASKING = 20;

    private readonly SrmDocument _document;
    private readonly TargetResolver _targetResolver;
    private readonly TargetMap<DbIrtPeptide> _peptidesByTarget;
    private readonly IrtPeptidePicker _picker = new();
    private readonly ComboBox _proteins = new() { Width = 300 };
    private readonly TextBox _peptides = new() { AcceptsReturn = true, Width = 300, Height = 240 };

    public ChangeIrtPeptidesDlg(SrmDocument document, IList<DbIrtPeptide> irtPeptides)
    {
        _document = document;
        _targetResolver = new TargetResolver(irtPeptides.Select(peptide => peptide.Target));
        _peptidesByTarget = new TargetMap<DbIrtPeptide>(irtPeptides.Select(peptide => new KeyValuePair<Target, DbIrtPeptide>(peptide.ModifiedTarget, peptide)));
        Peptides = irtPeptides.Where(peptide => peptide.Standard).ToList();
        Title = "Standard Peptides";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var proteins = new List<IrtStandardProtein> { new(null) };
        proteins.AddRange(document.MoleculeGroups.Select(protein => new IrtStandardProtein(protein))
            .Where(protein => protein.PeptideStrings(_targetResolver).Any()));
        _proteins.ItemsSource = proteins;
        _proteins.IsEnabled = proteins.Count > 1;
        ShowLines(Peptides.Select(peptide => _targetResolver.FormatTarget(peptide.ModifiedTarget)));
        // The protein with exactly these peptides
        var standards = Peptides.Select(peptide => peptide.ModifiedTarget).ToList();
        int index = proteins.FindIndex(1, item => item.Protein.PeptideCount == standards.Count &&
                                                  standards.All(new TargetMap<bool>(item.Protein.Peptides.Select(peptide =>
                                                      new KeyValuePair<Target, bool>(peptide.ModifiedTarget, true))).ContainsKey));
        _proteins.SelectedIndex = Math.Max(0, index);
        _proteins.SelectionChanged += (_, _) => ShowLines(SelectedProtein.PeptideStrings(_targetResolver));

        var useResults = new Button { Content = "Use Results", HorizontalAlignment = HorizontalAlignment.Left };
        useResults.Click += async (_, _) => await UseResults();
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += async (_, _) => await OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(false);

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Standard protein:" });
        fields.Children.Add(_proteins);
        fields.Children.Add(new TextBlock { Text = "Standard peptides:", Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(_peptides);
        fields.Children.Add(useResults);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12) };
        panel.Children.Add(fields);
        panel.Children.Add(buttons);
        Content = panel;
    }

    /// <summary>The standard peptides chosen.</summary>
    public IReadOnlyList<DbIrtPeptide> Peptides { get; private set; }

    /// <summary>The chosen protein without the peptides removed from it, or null to leave the document as it is.</summary>
    public PeptideGroupDocNode? ReplacementProtein { get; private set; }

    private IrtStandardProtein SelectedProtein => (IrtStandardProtein)_proteins.SelectedItem!;

    private IReadOnlyList<string> Lines => (_peptides.Text ?? string.Empty).Split('\n')
        .Select(line => line.Trim()).Where(line => line.Length > 0).ToList();

    private void ShowLines(IEnumerable<string> lines) => _peptides.Text = TextUtil.LineSeparate(lines);

    private async Task OkDialog()
    {
        var standards = new List<DbIrtPeptide>();
        var invalidLines = new List<string>();
        foreach (string line in Lines)
        {
            var target = _targetResolver.TryResolveTarget(line, out string error);
            if (target != null && string.IsNullOrEmpty(error) && _peptidesByTarget.TryGetValue(target, out var peptide))
                standards.Add(peptide);
            else
                invalidLines.Add(line);
        }
        if (invalidLines.Count > 0)
        {
            await MessageDlg.Show(this, invalidLines.Count == 1
                ? string.Format(CultureInfo.CurrentCulture, "The sequence '{0}' is not currently in the database.", invalidLines[0])
                : TextUtil.LineSeparate("The following sequences are not currently in the database:", string.Empty,
                    TextUtil.LineSeparate(invalidLines), string.Empty, "Standard peptides must exist in the database."));
            return;
        }
        ReplacementProtein = null;
        if (SelectedProtein.IsNotNull)
        {
            var removed = SelectedProtein.RemovedPeptides(_targetResolver, Lines).ToList();
            if (removed.Count > 0)
            {
                switch (await MultiButtonMsgDlg.ShowYesNoCancel(this, TextUtil.LineSeparate("The following peptides were removed:",
                            TextUtil.LineSeparate(removed.Select(peptide => peptide.ModifiedSequenceDisplay)),
                            "Would you like to remove them from the document?")))
                {
                    case MessageResult.Yes:
                        ReplacementProtein = SelectedProtein.RemovePeptides(_targetResolver, Lines);
                        break;
                    case MessageResult.No:
                        break;
                    default:
                        return;
                }
            }
        }
        Peptides = standards;
        Close(true);
    }

    /// <summary>As ChangeIrtPeptidesDlg.UseResults: picks evenly spaced peptides with measured times from the document.</summary>
    private async Task UseResults()
    {
        if (!_document.Settings.HasResults)
        {
            await MessageDlg.Show(this, "The document must contain results to calibrate a standard.");
            return;
        }
        int count = _document.Molecules.Where(nodePep => nodePep.SchedulingTime.HasValue).Select(nodePep => nodePep.ModifiedTarget).Distinct().Count();
        if (count < CalibrateIrtDlg.MIN_STANDARD_PEPTIDES)
        {
            await MessageDlg.Show(this, string.Format(CultureInfo.CurrentCulture,
                "The document contains results for {0} peptides, which is less than the minimum requirement of {1} to calibrate a standard.",
                count, CalibrateIrtDlg.MIN_STANDARD_PEPTIDES));
            return;
        }
        if (count < CalibrateIrtDlg.MIN_SUGGESTED_STANDARD_PEPTIDES)
        {
            if (!await MultiButtonMsgDlg.ShowYesNo(this, string.Format(CultureInfo.CurrentCulture,
                    "The document contains results for {0} peptides, but using fewer than {1} standard peptides is not recommended. Are you sure you want to continue?",
                    count, CalibrateIrtDlg.MIN_SUGGESTED_STANDARD_PEPTIDES)))
            {
                return;
            }
        }
        else if (count > MAX_STANDARD_PEPTIDES_WITHOUT_ASKING)
        {
            var chosen = await new AddIrtStandardsDlg(count, string.Format(CultureInfo.CurrentCulture,
                "The current document contains {0} peptides with measured retention times. It is suggested that you use a small number of peptides that can be easily measured in a single injection for an iRT standard.",
                count)).ShowDialog<int?>(this);
            if (chosen == null)
                return;
            count = chosen.Value;
        }
        if (!_picker.HasScoredPeptides && !await LongWaitDlg.PerformWork(this, "Calculating scores", string.Empty,
                broker => new ProgressWaitBroker(monitor => _picker.ScorePeptides(_document, monitor)).PerformWork(broker)))
        {
            return;
        }
        IrtPeptidePicker.CirtRegressionResult? cirtResult = _picker.GetCirtRegressionResult(count);
        if (cirtResult.Valid)
        {
            switch (await MultiButtonMsgDlg.ShowYesNoCancel(this, string.Format(CultureInfo.CurrentCulture,
                        "This document contains {0} CiRT peptides. Would you like to use {1} of them as your iRT standards?",
                        _picker.CirtPeptideCount, count)))
            {
                case MessageResult.Yes:
                    break;
                case MessageResult.No:
                    cirtResult = null;
                    break;
                default:
                    return;
            }
        }
        _proteins.SelectedIndex = 0;
        ShowLines(_picker.Pick(count, null, cirtResult).Select(peptide => peptide.Target.ToString()));
    }
}
