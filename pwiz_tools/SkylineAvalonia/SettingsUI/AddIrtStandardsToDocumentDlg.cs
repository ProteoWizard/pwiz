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
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// Add Standard Peptides, as Skyline's AddIrtStandardsToDocumentDlg: asks whether to add the iRT standard peptides
/// the document does not have, and with how many transitions. Yes closes with the number of transitions, No with null.
/// </summary>
internal sealed class AddIrtStandardsToDocumentDlg : Window
{
    private readonly NumericUpDown _transitions = new()
        { Minimum = 2, Maximum = 6, Value = 3, Increment = 1, FormatString = "0", Width = 120, HorizontalAlignment = HorizontalAlignment.Left };

    public AddIrtStandardsToDocumentDlg()
    {
        Title = "Add Standard Peptides";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var yes = new Button { Content = "Yes", IsDefault = true, MinWidth = 80 };
        yes.Click += (_, _) => Close((int?)(_transitions.Value ?? 3));
        var no = new Button { Content = "No", IsCancel = true, MinWidth = 80 };
        no.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(yes);
        buttons.Children.Add(no);
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = "The document does not contain its iRT standard peptides.\nWould you like to add them to the document?" });
        panel.Children.Add(new TextBlock { Text = "Maximum transitions per peptide:", Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_transitions);
        panel.Children.Add(buttons);
        Content = panel;
    }

    /// <summary>
    /// As SkylineWindow.HandleStandardsChanged: offers to add the standard peptides of the document's iRT calculator
    /// which the document does not have, when they are not <paramref name="oldStandard"/>.
    /// </summary>
    public static async Task OfferStandards(MainWindow mainWindow, ICollection<Target> oldStandard, Func<string, string, string?> findSpectralLibrary)
    {
        if (mainWindow.Document is not { } document || RCalcIrt.Calculator(document) is not { } calculator)
            return;
        IrtStandardsToAdd? standards = null;
        try
        {
            await LongWaitDlg.PerformWork(mainWindow, MainWindow.AppName, "Reading the iRT database...", _ =>
            {
                if (calculator.Initialize(null) is RCalcIrt initialized)
                    standards = IrtStandardsToAdd.Find(document, oldStandard, initialized);
            });
        }
        catch (Exception x)
        {
            await MessageDlg.Show(mainWindow, TextUtil.LineSeparate(string.Format(CultureInfo.CurrentCulture,
                "An error occurred while attempting to load the iRT database {0}. iRT standards cannot be automatically added to the document.",
                calculator.DatabasePath), x.Message));
            return;
        }
        if (standards == null || await new AddIrtStandardsToDocumentDlg().ShowDialog<int?>(mainWindow) is not { } transitions)
            return;
        try
        {
            SrmDocument? newDocument = null;
            document = mainWindow.Document;
            bool finished = await LongWaitDlg.PerformWork(mainWindow, MainWindow.AppName, "Adding standard peptides...",
                _ => newDocument = standards.AddToDocument(document, transitions, (name, fileName) => findSpectralLibrary(name, fileName)));
            if (!finished || newDocument == null)
                return;
            mainWindow.DocumentWindow.ModifyDocument("Add standard peptides", current =>
            {
                if (!ReferenceEquals(current, document))
                    newDocument = standards.AddToDocument(current, transitions, (_, _) => null) ?? current;
                return newDocument;
            }, new AddIrtStandardsToDocumentSettings(transitions, mainWindow.ModeUI).EntryCreator.Create);
        }
        catch (Exception x)
        {
            await MessageDlg.Show(mainWindow, x.Message);
        }
    }
}
