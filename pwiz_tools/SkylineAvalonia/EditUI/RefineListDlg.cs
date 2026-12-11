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
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Util.Extensions;
using SkylineResources = pwiz.Skyline.Properties.Resources;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Refine > Accept Peptides, as Skyline's RefineListDlg: a list of peptide sequences, one per line and each
/// with an optional charge indicator, to keep in the document. OK closes the dialog with the
/// <see cref="RefinementSettings"/> that remove every other peptide, after asking whether to continue when
/// some of the sequences are not in the document; Cancel gives null.
/// </summary>
internal sealed class RefineListDlg : Window
{
    private readonly SrmDocument _document;
    private readonly TextBox _peptides = new() { AcceptsReturn = true, Height = 220, TextWrapping = Avalonia.Media.TextWrapping.NoWrap };
    private readonly CheckBox _removeEmptyProteins = new() { Content = "Remove empty proteins" };
    private readonly CheckBox _matchModified = new() { Content = "Match modified sequence" };

    public RefineListDlg(SrmDocument document)
    {
        _document = document;
        Title = "Accept Peptides";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Peptides to keep:" });
        fields.Children.Add(_peptides);
        fields.Children.Add(_removeEmptyProteins);
        fields.Children.Add(_matchModified);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(12, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
        Opened += (_, _) => _peptides.Focus();
    }

    public string PeptidesText
    {
        get => _peptides.Text ?? string.Empty;
        set => _peptides.Text = value;
    }

    /// <summary>The audit log text of the peptides accepted, once OK has closed the dialog.</summary>
    public IReadOnlyList<string> AcceptedPeptideTexts { get; private set; } = Array.Empty<string>();

    /// <summary>
    /// As RefineListDlg.OkDialog: every line must be a peptide sequence, at least one of them in the document,
    /// and the user is asked whether to continue when some are not.
    /// </summary>
    public void OkDialog()
    {
        var invalidLines = new List<string>();
        var notFoundLines = new List<string>();
        var acceptedPeptides = new List<LibraryKey>();
        bool matchModified = _matchModified.IsChecked == true;
        var peptideSequences = new TargetMap<PeptideDocNode>(_document.Peptides.Select(nodePep =>
            new KeyValuePair<Target, PeptideDocNode>(matchModified ? nodePep.ModifiedTarget : nodePep.Target, nodePep)));

        foreach (var lineText in PeptidesText.Split('\n'))
        {
            var line = lineText.Trim();
            if (string.IsNullOrEmpty(line))
                continue;
            var charge = Transition.GetChargeFromIndicator(line,
                TransitionGroup.MIN_PRECURSOR_CHARGE, TransitionGroup.MAX_PRECURSOR_CHARGE, out int foundAt);
            if (!charge.IsEmpty)
                line = line.Substring(0, foundAt);
            Target target;
            try
            {
                if (!FastaSequence.IsExSequence(line))
                {
                    invalidLines.Add(line);
                    continue;
                }
                line = SequenceMassCalc.NormalizeModifiedSequence(line);
                target = new Target(line);
            }
            catch (Exception)
            {
                invalidLines.Add(line);
                continue;
            }

            if (!peptideSequences.ContainsKey(target))
                notFoundLines.Add(line);
            else
                acceptedPeptides.Add(new LibKey(target, charge).LibraryKey);
        }

        if (invalidLines.Count > 0)
        {
            if (invalidLines.Count == 1)
                ShowError(string.Format(CultureInfo.CurrentCulture, SkylineResources.RefineListDlg_OkDialog_The_sequence__0__is_not_a_valid_peptide, invalidLines[0]));
            else
                ShowError(TextUtil.LineSeparate(SkylineResources.RefineListDlg_OkDialog_The_following_sequences_are_not_valid_peptides, string.Empty, TextUtil.LineSeparate(invalidLines)));
            return;
        }
        if (acceptedPeptides.Count == 0)
        {
            ShowError(SkylineResources.RefineListDlg_OkDialog_None_of_the_specified_peptides_are_in_the_document);
            return;
        }
        if (notFoundLines.Count == 0)
        {
            Accept(acceptedPeptides);
            return;
        }
        string message;
        if (notFoundLines.Count == 1)
        {
            message = string.Format(CultureInfo.CurrentCulture, SkylineResources.RefineListDlg_OkDialog_The_peptide__0__is_not_in_the_document_Do_you_want_to_continue, notFoundLines[0]);
        }
        else if (notFoundLines.Count < 15)
        {
            message = TextUtil.LineSeparate(SkylineResources.RefineListDlg_OkDialog_The_following_peptides_are_not_in_the_document, string.Empty,
                TextUtil.LineSeparate(notFoundLines), string.Empty,
                SkylineResources.RefineListDlg_OkDialog_Do_you_want_to_continue);
        }
        else
        {
            message = string.Format(CultureInfo.CurrentCulture, SkylineResources.RefineListDlg_OkDialog_Of_the_specified__0__peptides__1__are_not_in_the_document_Do_you_want_to_continue,
                notFoundLines.Count + acceptedPeptides.Count, notFoundLines.Count);
        }
        MessageDialog.ShowAsync(this, message, MainWindow.AppName, MessageButtons.OkCancel).ContinueWith(task =>
        {
            if (task.Result == MessageResult.Ok)
                Accept(acceptedPeptides);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void Accept(IReadOnlyList<LibraryKey> acceptedPeptides)
    {
        AcceptedPeptideTexts = acceptedPeptides.Select(key => key.Target.AuditLogText).ToList();
        var refinementSettings = new RefinementSettings
        {
            AcceptedPeptides = acceptedPeptides.ToArray(),
            AcceptModified = _matchModified.IsChecked == true,
        };
        if (_removeEmptyProteins.IsChecked == true)
            refinementSettings.MinPeptidesPerProtein = 1;
        Close(refinementSettings);
    }

    private void ShowError(string message)
    {
        _peptides.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }
}
