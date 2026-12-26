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
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Util.Extensions;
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
        var list = AcceptedPeptideList.Read(_document, PeptidesText, _matchModified.IsChecked == true);
        var errorMessage = list.GetErrorMessage();
        if (errorMessage != null)
        {
            ShowError(errorMessage);
            return;
        }
        var accepted = list.Accepted.ToList();
        var question = list.GetNotFoundQuestion();
        if (question == null)
        {
            Accept(accepted);
            return;
        }
        MessageDialog.ShowAsync(this, question, MainWindow.AppName, MessageButtons.OkCancel).ContinueWith(task =>
        {
            if (task.Result == MessageResult.Ok)
                Accept(accepted);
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
