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
using pwiz.Skyline.Util.Extensions;
using SkylineResources = pwiz.Skyline.Properties.Resources;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Refine > Accept Proteins, as Skyline's RefineProteinListDlg: a list of protein names, accessions or preferred
/// names, one per line, to keep in the document. OK closes the dialog with the <see cref="RefinementSettings"/>
/// that remove every other protein, after asking whether to continue when some of them are not in the document;
/// Cancel gives null.
/// </summary>
internal sealed class RefineProteinListDlg : Window
{
    private readonly SrmDocument _document;
    private readonly TextBox _proteins = new() { AcceptsReturn = true, Height = 220, TextWrapping = Avalonia.Media.TextWrapping.NoWrap };
    private readonly RadioButton _names = new() { Content = "Names", GroupName = "ProteinSpec", IsChecked = true };
    private readonly RadioButton _accessions = new() { Content = "Accessions", GroupName = "ProteinSpec" };
    private readonly RadioButton _preferredNames = new() { Content = "Preferred names", GroupName = "ProteinSpec" };

    public RefineProteinListDlg(SrmDocument document)
    {
        _document = document;
        Title = "Accept Proteins";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Proteins to keep:" });
        fields.Children.Add(_proteins);
        var specs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        specs.Children.Add(_names);
        specs.Children.Add(_accessions);
        specs.Children.Add(_preferredNames);
        fields.Children.Add(specs);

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
        Opened += (_, _) => _proteins.Focus();
    }

    public string ProteinsText
    {
        get => _proteins.Text ?? string.Empty;
        set => _proteins.Text = value;
    }

    /// <summary>The proteins accepted, once OK has closed the dialog.</summary>
    public IReadOnlyCollection<string> AcceptedProteins { get; private set; } = Array.Empty<string>();

    private RefinementSettings.ProteinSpecType ProteinSpecType =>
        _accessions.IsChecked == true ? RefinementSettings.ProteinSpecType.accession
        : _preferredNames.IsChecked == true ? RefinementSettings.ProteinSpecType.preferred
        : RefinementSettings.ProteinSpecType.name;

    /// <summary>
    /// As RefineProteinListDlg.OkDialog: at least one of the proteins must be in the document, and the user is
    /// asked whether to continue when some are not.
    /// </summary>
    public void OkDialog()
    {
        var specType = ProteinSpecType;
        var proteinNames = new HashSet<string>(_document.PeptideGroups.Select(nodePepGroup =>
            specType == RefinementSettings.ProteinSpecType.accession ? nodePepGroup.ProteinMetadata.Accession
            : specType == RefinementSettings.ProteinSpecType.preferred ? nodePepGroup.ProteinMetadata.PreferredName
            : nodePepGroup.Name));
        var notFoundLines = new List<string>();
        var acceptedProteins = new HashSet<string>();
        foreach (var lineText in ProteinsText.Split('\n'))
        {
            var line = lineText.Trim();
            if (string.IsNullOrEmpty(line))
                continue;
            if (!proteinNames.Contains(line))
                notFoundLines.Add(line);
            else
                acceptedProteins.Add(line);
        }

        if (acceptedProteins.Count == 0)
        {
            _proteins.Focus();
            _ = MessageDialog.ShowAsync(this, SkylineResources.RefineListDlgProtein_OkDialog_None_of_the_specified_proteins_are_in_the_document_, MainWindow.AppName);
            return;
        }
        if (notFoundLines.Count == 0)
        {
            Accept(acceptedProteins, specType);
            return;
        }
        string message;
        if (notFoundLines.Count == 1)
        {
            message = string.Format(CultureInfo.CurrentCulture, SkylineResources.RefineListDlgProtein_OkDialog_The_protein___0___is_not_in_the_document__Do_you_want_to_continue_, notFoundLines[0]);
        }
        else if (notFoundLines.Count < 15)
        {
            message = TextUtil.LineSeparate(SkylineResources.RefineListDlgProtein_OkDialog_The_following_proteins_are_not_in_the_document_, string.Empty,
                TextUtil.LineSeparate(notFoundLines), string.Empty,
                SkylineResources.RefineListDlgProtein_OkDialog_Do_you_want_to_continue);
        }
        else
        {
            message = string.Format(CultureInfo.CurrentCulture, SkylineResources.RefineListDlgProtein_OkDialog_Of_the_specified__0__proteins__1__are_not_in_the_document__Do_you_want_to_continue_,
                notFoundLines.Count + acceptedProteins.Count, notFoundLines.Count);
        }
        MessageDialog.ShowAsync(this, message, MainWindow.AppName, MessageButtons.OkCancel).ContinueWith(task =>
        {
            if (task.Result == MessageResult.Ok)
                Accept(acceptedProteins, specType);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void Accept(HashSet<string> acceptedProteins, RefinementSettings.ProteinSpecType specType)
    {
        AcceptedProteins = acceptedProteins;
        Close(new RefinementSettings
        {
            AcceptedProteins = acceptedProteins,
            AcceptProteinType = specType,
        });
    }
}
