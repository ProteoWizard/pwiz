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

using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using pwiz.ProteomeDatabase.Fasta;
using pwiz.Skyline;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Tools;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineAvaloniaTestHost;

/// <summary>
/// Runs a test against Avalonia Skyline with real windows. Avalonia starts once in a process, on a thread of
/// its own, and every test gets a new main window. A process can therefore run tests with real windows or
/// headless, not both.
/// </summary>
public class AvaloniaAppHost : ISkylineAppHost
{
    // A test's calls wait for the UI thread as long as the work they start may take
    private const int UI_THREAD_TIMEOUT_MILLIS = 10 * 60 * 1000;

    private static readonly object STARTED_LOCK = new();
    private static bool? _startedHeadless;

    /// <summary>True to run without any window of the operating system.</summary>
    protected virtual bool Headless => false;

    public void Run(AbstractUnitTest test, Action<ISkylineApp> doTest)
    {
        Start(Headless);
        ProgramContext.FunctionalTest = true;
        InitializeSettings();
        test.UnzipTestFiles();
        var app = Dispatcher.UIThread.Invoke(AvaloniaSkylineApp.ShowMainWindow);
        app.UiThreadTimeoutMillis = UI_THREAD_TIMEOUT_MILLIS;
        // A test drives file dialogs as it drives the WinForms Skyline's native ones, headless too
        app.InAppFileDialogs = true;
        // As a functional test of Skyline, protein details are never looked up on the web
        app.ProteinMetadataImporter = new WebEnabledFastaImporter(new WebEnabledFastaImporter.FakeWebSearchProvider());
        try
        {
            doTest(app);
        }
        finally
        {
            app.Close();
            if (test.TestFilesDirs != null)
                test.CleanupPersistentFiles();
            foreach (var dir in test.TestFilesDirs ?? Array.Empty<TestFilesDir>())
                dir?.Cleanup();
        }
    }

    /// <summary>The settings a test starts with: the defaults, as a functional test of Skyline starts with them.</summary>
    private static void InitializeSettings()
    {
        Settings.Default.Reset();
        Settings.Default.SettingsUpgradeRequired = false;
        Settings.Default.SrmSettingsList = Settings.Default.SrmSettingsList.ChangeItemAt(0, SrmSettingsList.GetDefault());
    }

    /// <summary>Starts Avalonia on a thread that runs its dispatcher for the rest of the process.</summary>
    private static void Start(bool headless)
    {
        lock (STARTED_LOCK)
        {
            if (_startedHeadless.HasValue)
            {
                if (_startedHeadless != headless)
                {
                    throw new InvalidOperationException(_startedHeadless.Value
                        ? @"Avalonia already runs headless in this process, so it cannot also show windows."
                        : @"Avalonia already shows windows in this process, so it cannot also run headless.");
                }
                return;
            }

            CommandLineProgram.InitializeProcess();
            var setUp = new ManualResetEventSlim();
            Exception? setUpError = null;
            var uiThread = new Thread(() =>
            {
                try
                {
                    var builder = AvaloniaSkylineApp.Configure();
                    builder = headless
                        ? builder.UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        : builder.UsePlatformDetect();
                    builder.SetupWithoutStarting();
                }
                catch (Exception e)
                {
                    setUpError = e;
                    return;
                }
                finally
                {
                    setUp.Set();
                }
                Dispatcher.UIThread.MainLoop(CancellationToken.None);
            })
            {
                IsBackground = true,
                Name = headless ? @"Avalonia headless UI thread" : @"Avalonia UI thread",
            };
            if (OperatingSystem.IsWindows())
                uiThread.SetApartmentState(ApartmentState.STA);
            uiThread.Start();
            setUp.Wait();
            if (setUpError != null)
                ExceptionDispatchInfo.Capture(setUpError).Throw();
            _startedHeadless = headless;
        }
    }
}

/// <summary>Runs a test against Avalonia Skyline headless: its windows exist, but not as windows of the operating system.</summary>
public sealed class HeadlessAvaloniaAppHost : AvaloniaAppHost
{
    protected override bool Headless => true;
}
