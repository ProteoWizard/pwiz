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
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace pwiz.SkylineTesterAvalonia;

/// <summary>
/// SkylineTester's Tests and Output tabs: check the tests to run and the Skyline user interface to run
/// them against, then watch their output.
/// </summary>
internal sealed class MainWindow : Window
{
    private const string LOG_FILE = @"SkylineTesterAvalonia.log";

    private sealed record UserInterface(string Value, string Label);

    // The values AbstractSkylineAppTest takes in SKYLINE_TEST_UI. WinForms runs only on Windows.
    private static readonly UserInterface[] USER_INTERFACES =
        new[]
        {
            new UserInterface(@"winforms", @"WinForms"),
            new UserInterface(@"avalonia", @"Avalonia"),
            new UserInterface(@"avalonia-headless", @"Avalonia Headless"),
        }.Where(ui => OperatingSystem.IsWindows() || ui.Value != @"winforms").ToArray();

    private static readonly FontFamily MONOSPACE = new(@"Consolas, Menlo, DejaVu Sans Mono, monospace");

    private readonly TesterSettings _settings = TesterSettings.Load();
    private readonly TabControl _tabs = new();
    private readonly TabItem _outputTab;
    private readonly TestTree _testTree = new();
    private readonly TextBlock _testsStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly List<RadioButton> _uiButtons = new();
    private readonly Button _runButton = new() { Content = @"Run", MinWidth = 80 };
    private readonly Button _stopButton = new() { Content = @"Stop", MinWidth = 80, IsEnabled = false };
    private readonly Button _openLogButton = new() { Content = @"Open Log", MinWidth = 80 };
    private readonly TextBox _outputBox = CreateOutputBox();
    private readonly TextBox _summaryBox = CreateOutputBox();
    private readonly StringBuilder _output = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly string? _skylineDir = TestAssemblies.FindSkylineDir(AppContext.BaseDirectory);
    private IReadOnlyList<TestAssembly> _assemblies = Array.Empty<TestAssembly>();
    private TestRun? _run;

    public MainWindow()
    {
        Title = @"SkylineTesterAvalonia";
        Width = 1000;
        Height = 720;
        FontSize = 12;

        _tabs.Items.Add(new TabItem { Header = CreateTabHeader(@"Tests"), Content = CreateTestsTab() });
        _outputTab = new TabItem { Header = CreateTabHeader(@"Output"), Content = CreateOutputTab() };
        _tabs.Items.Add(_outputTab);
        Content = _tabs;

        _runButton.Click += (_, _) => Run();
        _stopButton.Click += (_, _) => _run?.Stop();
        _openLogButton.Click += (_, _) => OpenLog();
        _timer.Tick += (_, _) => ShowRunProgress();
        _timer.Start();
        Closing += (_, _) =>
        {
            _run?.Stop();
            SaveSettings();
        };

        new Thread(LoadTests) { IsBackground = true, Name = @"LoadTests" }.Start();
    }

    private string? LogPath => _skylineDir == null ? null : Path.Combine(_skylineDir, LOG_FILE);

    // Fluent's tab headers are sized for a few large tabs, not a desktop tool's
    private static Control CreateTabHeader(string text) => new TextBlock { Text = text, FontSize = 14 };

    private Control CreateTestsTab()
    {
        var options = new StackPanel { Spacing = 6, Margin = new Thickness(12, 0, 0, 0), MinWidth = 180 };
        options.Children.Add(new TextBlock { Text = @"Run against:", FontWeight = FontWeight.SemiBold });
        var savedUi = USER_INTERFACES.FirstOrDefault(ui => ui.Value == _settings.Ui) ?? USER_INTERFACES[0];
        foreach (var ui in USER_INTERFACES)
        {
            var button = new RadioButton { Content = ui.Label, GroupName = @"UserInterface", Tag = ui, IsChecked = ui == savedUi };
            _uiButtons.Add(button);
            options.Children.Add(button);
        }
        _runButton.Margin = new Thickness(0, 12, 0, 0);
        options.Children.Add(_runButton);

        var testsPanel = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(options, Dock.Right);
        DockPanel.SetDock(_testsStatus, Dock.Bottom);
        testsPanel.Children.Add(options);
        testsPanel.Children.Add(_testsStatus);
        testsPanel.Children.Add(new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = _testTree });
        _testsStatus.Text = @"Reading the tests...";
        return testsPanel;
    }

    private Control CreateOutputTab()
    {
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 6, 0, 0),
            Children = { _openLogButton, _stopButton },
        };
        _summaryBox.Height = 110;
        _summaryBox.Margin = new Thickness(0, 6, 0, 0);

        var outputPanel = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        DockPanel.SetDock(_summaryBox, Dock.Bottom);
        outputPanel.Children.Add(buttons);
        outputPanel.Children.Add(_summaryBox);
        outputPanel.Children.Add(_outputBox);
        return outputPanel;
    }

    private static TextBox CreateOutputBox()
    {
        var textBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = MONOSPACE,
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(textBox, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(textBox, ScrollBarVisibility.Auto);
        return textBox;
    }

    // On a thread of its own: reads the tests from the built assemblies, then shows them
    private void LoadTests()
    {
        var assemblies = new List<TestAssembly>();
        var status = new StringBuilder();
        if (_skylineDir == null)
        {
            status.Append(@"This program is not in a Skyline source tree, so it cannot find the tests.");
        }
        else
        {
            var configuration = TestAssemblies.OwnConfiguration();
            foreach (var name in TestAssemblies.NAMES)
            {
                var path = TestAssemblies.FindBuilt(_skylineDir, name, configuration);
                if (path == null)
                {
                    status.AppendLine(string.Format(@"{0} has not been built: build it to list its tests.", name));
                    continue;
                }
                try
                {
                    assemblies.Add(TestAssemblies.Read(name, path));
                    status.AppendLine(string.Format(@"{0}: {1}", name, path));
                }
                catch (Exception exception)
                {
                    status.AppendLine(string.Format(@"{0} could not be read: {1}", path, exception.Message));
                }
            }
        }

        Dispatcher.UIThread.Post(() =>
        {
            _assemblies = assemblies;
            var root = new TestNode(@"Skyline tests");
            foreach (var assembly in assemblies)
            {
                var assemblyNode = new TestNode(assembly.Name, root);
                foreach (var test in assembly.Tests)
                    _ = new TestNode(test.MethodName, assemblyNode, test);
            }
            root.CheckOnly(_settings.CheckedTests.ToHashSet());
            _testTree.Root = root;
            _testsStatus.Text = status.ToString().TrimEnd();
        });
    }

    private UserInterface SelectedUi =>
        _uiButtons.FirstOrDefault(button => button.IsChecked == true)?.Tag as UserInterface ?? USER_INTERFACES[0];

    private IEnumerable<TestCase> CheckedTests =>
        _testTree.Root?.Leaves.Where(leaf => leaf.IsChecked == true && leaf.Test != null).Select(leaf => leaf.Test!)
        ?? Enumerable.Empty<TestCase>();

    private void Run()
    {
        if (_run is { IsFinished: false })
            return;
        var checkedTests = CheckedTests.ToList();
        var steps = _assemblies
                    .Select(assembly => new TestRunStep(assembly, checkedTests.Where(test => test.AssemblyName == assembly.Name).ToList()))
                    .Where(step => step.Tests.Count > 0)
                    .ToList();
        if (steps.Count == 0 || LogPath == null)
        {
            _testsStatus.Text = @"Check the tests to run.";
            return;
        }
        SaveSettings();

        _output.Clear();
        _outputBox.Text = string.Empty;
        _summaryBox.Text = string.Empty;
        var ui = SelectedUi;
        _run = new TestRun(ui.Value, ui.Label, steps, LogPath);
        _run.Start();
        _runButton.IsEnabled = false;
        _stopButton.IsEnabled = true;
        _tabs.SelectedItem = _outputTab;
    }

    private void ShowRunProgress()
    {
        if (_run == null)
            return;
        var output = _run.TakePendingOutput();
        if (output.Length > 0)
        {
            _output.Append(output);
            _outputBox.Text = _output.ToString();
            _outputBox.CaretIndex = _output.Length;
        }
        _summaryBox.Text = _run.Summary;
        if (_run.IsFinished && !_runButton.IsEnabled)
        {
            _runButton.IsEnabled = true;
            _stopButton.IsEnabled = false;
        }
    }

    private void OpenLog()
    {
        if (LogPath == null || !File.Exists(LogPath))
            return;
        Process.Start(new ProcessStartInfo(LogPath) { UseShellExecute = true });
    }

    private void SaveSettings()
    {
        _settings.Ui = SelectedUi.Value;
        // Before the tests are read there is no tree, and what was saved stays as it was
        if (_testTree.Root != null)
            _settings.CheckedTests = CheckedTests.Select(test => test.Id).ToList();
        try
        {
            _settings.Save();
        }
        catch (Exception)
        {
            // Not remembering the checked tests is no reason to stop a run
        }
    }
}
