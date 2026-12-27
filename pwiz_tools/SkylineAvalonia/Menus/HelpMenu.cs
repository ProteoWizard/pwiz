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

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Alerts;

namespace pwiz.SkylineAvalonia.Menus;

/// <summary>
/// Help, as Skyline's Help menu: the skyline.ms pages it links to, opened in the web browser, and About. The start
/// page's tutorials, the command line, report and keyboard shortcut documentation, and Check for Updates are not
/// here.
/// </summary>
internal sealed class HelpMenu
{
    private readonly MainWindow _mainWindow;

    public HelpMenu(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
    }

    public MenuItem CreateMenu()
    {
        var help = new MenuItem { Header = "_Help" };
        help.Items.Add(LinkItem("_Home", @"https://skyline.ms/skyline.url"));
        help.Items.Add(LinkItem("_Videos", @"https://skyline.ms/videos.url"));
        help.Items.Add(LinkItem("_Webinars", @"https://skyline.ms/webinars.url"));
        var documentation = new MenuItem { Header = "_Documentation" };
        documentation.Items.Add(PageItem("_Reports", () => _mainWindow.Document is { } document
            ? HelpDocumentation.WriteReports(document, _mainWindow.DocumentWindow, _mainWindow.ModeUI)
            : null));
        documentation.Items.Add(PageItem("_Command Line", HelpDocumentation.WriteCommandLine));
        documentation.Items.Add(PageItem("_Keyboard Shortcuts",
            () => help.Parent is Menu menu ? HelpDocumentation.WriteKeyboardShortcuts(menu) : null));
        documentation.Items.Add(LinkItem("_Other", @"https://skyline.ms/docs.url"));
        help.Items.Add(documentation);
        help.Items.Add(new Separator());
        help.Items.Add(LinkItem("_Support", @"https://skyline.ms/support.url"));
        help.Items.Add(LinkItem("_Issues", @"https://skyline.ms/issues.url"));
        help.Items.Add(new Separator());
        var about = new MenuItem { Header = "_About" };
        about.Click += (_, _) => _ = new AboutDlg().ShowDialog(_mainWindow);
        help.Items.Add(about);
        // As Skyline: only for a user who holds Shift while opening the menu
        var submitErrorReport = new MenuItem { Header = "Submit _Error Report...", IsVisible = false };
        submitErrorReport.Click += (_, _) => _ = new ReportErrorWindow(
            new ErrorReport(new ApplicationException("Submitting an unhandled error report"), new StackTrace(1, true)),
            () => _mainWindow.Document).ShowDialog(_mainWindow);
        help.Items.Add(submitErrorReport);
        bool isShift = false;
        _mainWindow.AddHandler(InputElement.PointerPressedEvent, (_, e) => isShift = e.KeyModifiers.HasFlag(KeyModifiers.Shift),
            RoutingStrategies.Tunnel, true);
        _mainWindow.AddHandler(InputElement.KeyDownEvent, (_, e) => isShift = e.KeyModifiers.HasFlag(KeyModifiers.Shift),
            RoutingStrategies.Tunnel, true);
        help.SubmenuOpened += (_, e) =>
        {
            if (ReferenceEquals(e.Source, help))
                submitErrorReport.IsVisible = isShift;
        };
        return help;
    }

    // Opens a page written when the item is chosen, which can fail to be
    private MenuItem PageItem(string header, Func<string?> writePage)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) =>
        {
            try
            {
                if (writePage() is { } path)
                    OpenLink(_mainWindow, path);
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                _ = MessageDialog.ShowAsync(_mainWindow, x.Message, MainWindow.AppName);
            }
        };
        return item;
    }

    private MenuItem LinkItem(string header, string url)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => OpenLink(_mainWindow, url);
        return item;
    }

    /// <summary>As WebHelpers.OpenLink: the page opens in the web browser, or a message says it could not.</summary>
    public static void OpenLink(Window owner, string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception)
        {
            _ = MessageDialog.ShowAsync(owner, "Failure opening " + url + "." + Environment.NewLine +
                "No browser may be installed on this computer.", MainWindow.AppName);
        }
    }

    /// <summary>As Skyline's AboutDlg: the program's name and version, its links and copyright.</summary>
    private sealed class AboutDlg : Window
    {
        public AboutDlg()
        {
            Title = "About Skyline";
            Width = 420;
            SizeToContent = SizeToContent.Height;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var panel = new StackPanel { Margin = new Thickness(16), Spacing = 6 };
            panel.Children.Add(new TextBlock { Text = Install.ProgramNameAndVersion, FontWeight = Avalonia.Media.FontWeight.Bold });
            panel.Children.Add(new TextBlock { Text = "A ProteoWizard Application" });
            panel.Children.Add(Link("skyline.ms", @"https://skyline.ms"));
            panel.Children.Add(Link("github.com/ProteoWizard", @"https://github.com/ProteoWizard"));
            panel.Children.Add(new TextBlock
            {
                Text = "Copyright (c) 2008-2026 University of Washington, all rights reserved",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0),
            });
            var ok = new Button { Content = "OK", IsDefault = true, IsCancel = true, MinWidth = 80, HorizontalAlignment = HorizontalAlignment.Right };
            ok.Click += (_, _) => Close();
            panel.Children.Add(ok);
            Content = panel;
        }

        private Button Link(string text, string url)
        {
            var link = new Button
            {
                Content = text,
                Padding = new Thickness(0),
                Background = Avalonia.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = Avalonia.Media.Brushes.Blue,
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            };
            link.Click += (_, _) => OpenLink(this, url);
            return link;
        }
    }
}
