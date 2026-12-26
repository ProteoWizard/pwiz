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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using pwiz.Skyline.Model.Startup;
using pwiz.Skyline.Model;
using pwiz.Skyline.Properties;
using pwiz.SkylineAvalonia.FileUI;

namespace pwiz.SkylineAvalonia.Controls;

/// <summary>
/// File > Start, as Skyline's StartPage: the recent files down the left, a tab of ways to start a document and a tab of
/// the tutorials. Choosing any of them closes the page and does it in the main window.
/// </summary>
internal sealed class StartPage : Window
{
    // As StartPage's _darkBackground and _darkestHoverColor
    private static readonly IBrush DARK_BACKGROUND = new SolidColorBrush(Color.FromRgb(67, 122, 197));
    private static readonly IBrush DARKEST_HOVER = new SolidColorBrush(Color.FromRgb(25, 85, 157));
    private static readonly IBrush HOVER = new SolidColorBrush(Color.FromRgb(144, 176, 220));
    private const double BOX_WIDTH = 190;
    private const double ICON_HEIGHT = 110;

    // The pictures of tutorials not named for the tutorial
    private static readonly Dictionary<string, string> TUTORIAL_ICONS = new()
    {
        ["DIA_PASEF"] = "DIA-PASEF_start.png",
        ["GroupedStudy"] = "GroupedStudies_start.png",
        ["SmallMolLibraries"] = "SmallMoleculeIMSLibraries_start.png",
        ["TargetedMSMS"] = "PRM_start.png",
        ["DIA_TTOF"] = "DIA-TTOF_start.png",
        ["DIA_Umpire_TTOF"] = "DIA-Umpire-TTOF_start.png",
        ["PeakBoundaryImputation"] = "PeakBoundaryImputation-DIA_start.png",
    };

    private readonly MainWindow _mainWindow;
    private readonly CheckBox _showAtStartup = new()
    {
        Name = "checkBoxShowStartup", Content = "Show start page at startup", Foreground = Brushes.White,
        IsChecked = Settings.Default.ShowStartupForm
    };

    public StartPage(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
        Title = "Start Page";
        Width = 960;
        Height = 640;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var tabs = new TabControl { Name = "tabControlMain", Padding = new Thickness(8) };
        tabs.Items.Add(new TabItem { Header = "Start", Content = CreateWizardPanel() });
        tabs.Items.Add(new TabItem { Header = "Tutorials", Content = CreateTutorialPanel() });
        var left = CreateLeftPanel();
        DockPanel.SetDock(left, PanelDock.Left);
        Content = new DockPanel { Children = { left, tabs } };
        Closed += (_, _) => Settings.Default.ShowStartupForm = _showAtStartup.IsChecked == true;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close();
        };
    }

    private bool IsSmallMolecules => _mainWindow.ModeUI == SrmDocument.DOCUMENT_TYPE.small_molecules;

    private Control CreateLeftPanel()
    {
        var recent = new StackPanel { Spacing = 3 };
        foreach (string path in Settings.Default.MruList)
            recent.Children.Add(LinkButton(Path.GetFileName(path), path, () => _mainWindow.OpenFileAsync(path)));
        var heading = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = MainWindow.AppName, FontSize = 26, Foreground = Brushes.White, Margin = new Thickness(6, 0, 0, 12) },
                new TextBlock { Text = "Recent", FontSize = 16, Foreground = Brushes.White, Margin = new Thickness(6, 0, 0, 6) }
            }
        };
        var bottom = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 10, 0, 0),
            Children = { LinkButton("Open File...", null, _mainWindow.OpenWithDialogAsync), _showAtStartup }
        };
        DockPanel.SetDock(heading, PanelDock.Top);
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        return new Border
        {
            Width = 240,
            Background = DARK_BACKGROUND,
            Padding = new Thickness(10),
            Child = new DockPanel { Children = { heading, bottom, new ScrollViewer { Content = recent } } }
        };
    }

    private Button LinkButton(string text, string? tip, Func<Task> action)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brushes.White },
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        if (tip != null)
            ToolTip.SetTip(button, tip);
        button.PointerEntered += (_, _) => button.Background = DARKEST_HOVER;
        button.PointerExited += (_, _) => button.Background = Brushes.Transparent;
        button.Click += async (_, _) => await DoAction(action);
        return button;
    }

    private Control CreateWizardPanel()
    {
        var panel = new WrapPanel();
        panel.Children.Add(ActionBox("Blank Document", "WizardBlankDocument.bmp", null, _mainWindow.NewDocumentAsync));
        if (!IsSmallMolecules)
        {
            AddPeptideSearchBox(panel, "DDA", "WizardPeptideSearch.png", PeptideSearchWizardDlg.Workflow.dda);
            AddPeptideSearchBox(panel, "DIA", "WizardPeptideSearchDIA.png", PeptideSearchWizardDlg.Workflow.dia);
            AddPeptideSearchBox(panel, "PRM", "WizardPeptideSearchPRM.png", PeptideSearchWizardDlg.Workflow.prm);
            panel.Children.Add(ActionBox("Import FASTA", "WizardFasta.png",
                "Start a new Skyline document with target proteins specified in FASTA format.",
                () => StartDocument(() => _ = _mainWindow.ImportFastaAsync())));
            panel.Children.Add(ActionBox("Import Protein List", "WizardImportProteins.png",
                "Start a new Skyline document with target proteins specified in a tabular list you can paste into a grid.",
                () => StartDocument(() => _mainWindow.ShowPasteDlg(EditUI.PasteDlg.TABS.ProteinList))));
            panel.Children.Add(ActionBox("Import Peptide List", "WizardImportPeptide.png",
                "Start a new Skyline document with targets specified as a list of peptide sequences in a tabular list you can paste into a grid.",
                () => StartDocument(() => _mainWindow.ShowPasteDlg(EditUI.PasteDlg.TABS.PeptideList))));
        }
        panel.Children.Add(ActionBox("Import Transition List", "WizardImportTransition.png",
            "Start a new Skyline document from a complete transition list with peptide sequences, precursor m/z values, and product m/z values, which you can paste into a grid.",
            () => StartDocument(_mainWindow.ShowInsertTransitionListDlg)));
        return new ScrollViewer { Content = panel };
    }

    private void AddPeptideSearchBox(Panel panel, string dataType, string icon, PeptideSearchWizardDlg.Workflow workflow)
    {
        panel.Children.Add(ActionBox(string.Format("Import {0} Peptide Search", dataType), icon,
            string.Format("Use the Skyline Import Peptide Search wizard to build a spectral library from peptide search results on {0} data, and then import the raw data to quantify peptides using Skyline MS1 Filtering.", dataType),
            () => StartPeptideSearch(workflow)));
    }

    /// <summary>Starts with a new document, unless the user keeps the changes of the one open.</summary>
    private async Task StartDocument(Action insert)
    {
        if (await _mainWindow.NewDocumentAsync())
            insert();
    }

    private async Task StartPeptideSearch(PeptideSearchWizardDlg.Workflow workflow)
    {
        // The wizard puts its library and results beside the file of the document
        if (await _mainWindow.NewDocumentAsync() && await _mainWindow.SaveAsync())
            _mainWindow.ShowImportPeptideSearchDlg(workflow);
    }

    private Control CreateTutorialPanel()
    {
        // As StartPage.PopulateTutorialPanel: the small molecule tutorials come first in the molecule interface
        var sections = IsSmallMolecules
            ? TutorialCatalog.SectionOrder.OrderBy(section => section == TutorialCatalog.SECTION_SMALL_MOLECULES ? 0 : 1)
            : TutorialCatalog.SectionOrder.AsEnumerable();
        var panel = new StackPanel();
        foreach (string section in sections)
        {
            panel.Children.Add(new TextBlock
            {
                Text = TutorialCatalog.GetSectionDisplayName(section), FontSize = 16, Margin = new Thickness(6, 10, 0, 2)
            });
            var boxes = new WrapPanel();
            foreach (var tutorial in TutorialCatalog.Tutorials.Where(tutorial => tutorial.Section == section))
            {
                string icon = TUTORIAL_ICONS.TryGetValue(tutorial.ResourcePrefix, out var name) ? name : tutorial.ResourcePrefix + "_start.png";
                boxes.Children.Add(ActionBox(tutorial.Caption, icon, tutorial.Description,
                    () => new TutorialDownload(_mainWindow, tutorial).Start()));
            }
            panel.Children.Add(boxes);
        }
        return new ScrollViewer { Content = panel };
    }

    private Button ActionBox(string caption, string icon, string? description, Func<Task> action)
    {
        var content = new StackPanel { Width = BOX_WIDTH, Spacing = 6 };
        content.Children.Add(new Image { Source = LoadIcon(icon), Height = ICON_HEIGHT, Stretch = Stretch.Uniform });
        content.Children.Add(new TextBlock
        {
            Text = caption, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontWeight = FontWeight.SemiBold, MinHeight = 36
        });
        var button = new Button { Content = content, Background = Brushes.Transparent, Margin = new Thickness(4) };
        Avalonia.Automation.AutomationProperties.SetName(button, caption);
        if (!string.IsNullOrEmpty(description))
            ToolTip.SetTip(button, new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
        button.PointerEntered += (_, _) => button.Background = HOVER;
        button.PointerExited += (_, _) => button.Background = Brushes.Transparent;
        button.Click += async (_, _) => await DoAction(action);
        return button;
    }

    private static Bitmap? LoadIcon(string name)
    {
        var uri = new Uri("avares://SkylineAvalonia/Resources/StartPage/" + name);
        if (!AssetLoader.Exists(uri))
            return null;
        using var stream = AssetLoader.Open(uri);
        return new Bitmap(stream);
    }

    private async Task DoAction(Func<Task> action)
    {
        Close();
        await action();
    }
}
