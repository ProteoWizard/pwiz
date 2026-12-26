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

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Model.Ui;

namespace pwiz.SkylineTestUtil
{
    /// <summary>
    /// Starts a Skyline user interface in this process for one test, runs the test against it and closes it.
    /// </summary>
    public interface ISkylineAppHost
    {
        /// <summary>
        /// Unzips <paramref name="test"/>'s files, shows a main window with no document, calls
        /// <paramref name="doTest"/> on a thread other than the user interface's, then closes the window and
        /// cleans up the files. Rethrows what <paramref name="doTest"/> threw.
        /// </summary>
        void Run(AbstractUnitTest test, Action<ISkylineApp> doTest);
    }

    /// <summary>
    /// A test that runs against whichever Skyline user interface the run asks for, through
    /// <see cref="ISkylineApp"/> alone, so it passes against each of them. The run says which with the
    /// environment variable <see cref="UI_VARIABLE"/>: <see cref="UI_WINFORMS"/> (the default),
    /// <see cref="UI_AVALONIA"/> or <see cref="UI_AVALONIA_HEADLESS"/>.
    /// </summary>
    public abstract class AbstractSkylineAppTest : AbstractUnitTest
    {
        public const string UI_VARIABLE = @"SKYLINE_TEST_UI";
        public const string UI_WINFORMS = @"winforms";
        public const string UI_AVALONIA = @"avalonia";
        public const string UI_AVALONIA_HEADLESS = @"avalonia-headless";

        private const int WAIT_TIME_MILLIS = 60 * 1000;
        private const int SLEEP_MILLIS = 50;

        // The hosts, named so that this assembly needs neither user interface to build
        private const string HOST_WINFORMS = @"pwiz.SkylineTestUtil.WinFormsAppHost, TestUtil";
        private const string HOST_AVALONIA = @"pwiz.SkylineAvaloniaTestHost.AvaloniaAppHost, SkylineAvaloniaTestHost";
        private const string HOST_AVALONIA_HEADLESS = @"pwiz.SkylineAvaloniaTestHost.HeadlessAvaloniaAppHost, SkylineAvaloniaTestHost";

        /// <summary>The Skyline the test runs against, while <see cref="DoTest"/> runs.</summary>
        protected ISkylineApp App { get; private set; }

        /// <summary>The user interface this run tests: the value of <see cref="UI_VARIABLE"/>, or WinForms.</summary>
        public static string UiName
        {
            get
            {
                var ui = Environment.GetEnvironmentVariable(UI_VARIABLE);
                return string.IsNullOrEmpty(ui) ? UI_WINFORMS : ui.ToLowerInvariant();
            }
        }

        /// <summary>
        /// Whether the run saves tutorial screenshots, as SkylineTester's Auto-Screenshot mode asks TestRunner to.
        /// TestRunner sets the property for each test.
        /// </summary>
        protected bool IsAutoScreenshotMode => TestContext.GetBoolValue(@"AutoScreenshots", false);

        /// <summary>Runs <see cref="DoTest"/> against the user interface the run asks for.</summary>
        protected void RunSkylineAppTest()
        {
            CreateHost(UiName).Run(this, app =>
            {
                App = app;
                try
                {
                    DoTest();
                }
                finally
                {
                    App = null;
                }
            });
        }

        protected abstract void DoTest();

        private static ISkylineAppHost CreateHost(string ui)
        {
            string typeName = ui switch
            {
                UI_WINFORMS => HOST_WINFORMS,
                UI_AVALONIA => HOST_AVALONIA,
                UI_AVALONIA_HEADLESS => HOST_AVALONIA_HEADLESS,
                _ => throw new ArgumentException(string.Format(@"{0}={1} names no Skyline user interface. Use {2}, {3} or {4}.",
                    UI_VARIABLE, ui, UI_WINFORMS, UI_AVALONIA, UI_AVALONIA_HEADLESS))
            };
            var type = Type.GetType(typeName) ?? LoadTypeBesideTests(typeName) ?? throw new InvalidOperationException(string.Format(
                @"The host for {0}, {1}, is not beside the tests. Build the user interface's test host.", ui, typeName));
            return (ISkylineAppHost)Activator.CreateInstance(type);
        }

        /// <summary>
        /// Loads the type named <paramref name="assemblyQualifiedName"/> from its assembly's file beside this one.
        /// A runner whose dependency list does not name the assembly, as TestRunner's does not name an Avalonia
        /// host, does not look for it by name.
        /// </summary>
        private static Type LoadTypeBesideTests(string assemblyQualifiedName)
        {
            var parts = assemblyQualifiedName.Split(',');
            var folder = Path.GetDirectoryName(typeof(AbstractSkylineAppTest).Assembly.Location);
            if (parts.Length != 2 || folder == null)
                return null;
            var path = Path.Combine(folder, parts[1].Trim() + @".dll");
            if (!File.Exists(path))
                return null;
            // LoadFrom also finds the assembly's own dependencies in the same folder
            return Assembly.LoadFrom(path).GetType(parts[0].Trim(), true);
        }

        /// <summary>Waits until the document and everything it refers to have loaded.</summary>
        protected void WaitForDocumentLoaded(int millis = WAIT_TIME_MILLIS)
        {
            WaitForCondition(() => App.IsDocumentLoaded, millis, @"Expecting a loaded document");
        }

        /// <summary>Waits until the document's background proteome, if it has one, has its protein details looked
        /// up. A loaded document does not wait for that, and the lookup changes the document when it finishes.</summary>
        protected void WaitForBackgroundProteomeLoaderCompleted(int millis = WAIT_TIME_MILLIS)
        {
            WaitForCondition(() => BackgroundProteomeManager.DocumentHasLoadedBackgroundProteomeOrNone(App.Document, true),
                millis, @"Expecting the background proteome to be loaded");
        }

        /// <summary>Waits until <paramref name="condition"/> holds, and fails with <paramref name="message"/> and what
        /// the open dialogs say if it does not in time.</summary>
        protected void WaitForCondition(Func<bool> condition, int millis = WAIT_TIME_MILLIS, string message = null)
        {
            var stopwatch = Stopwatch.StartNew();
            while (!condition())
            {
                if (stopwatch.ElapsedMilliseconds > millis)
                {
                    Assert.Fail(@"{0} after {1} seconds with open windows: {2}", message ?? @"Condition not met", millis / 1000,
                        string.Join(Environment.NewLine, App.OpenWindows.Select(DescribeWindow)));
                }
                Thread.Sleep(SLEEP_MILLIS);
            }
        }

        private static string DescribeWindow(IUiWindow window)
        {
            var message = window.GetFormInfo().DetailedMessage;
            if (string.IsNullOrEmpty(message))
            {
                // Text enough to tell what a wait dialog is doing
                message = string.Join(@" | ", window.GetTexts().Take(6));
            }
            return window.FormId + @" " + message;
        }
    }
}
