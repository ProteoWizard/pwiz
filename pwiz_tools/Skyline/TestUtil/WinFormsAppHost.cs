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
using pwiz.Skyline;
using pwiz.Skyline.ToolsUI;
using pwiz.Skyline.Model.Ui;

namespace pwiz.SkylineTestUtil
{
    /// <summary>
    /// Runs a test against the WinForms Skyline, started and checked afterwards as every functional test is:
    /// the test runs as the <see cref="AbstractFunctionalTest.DoTest"/> of a functional test made for it.
    /// </summary>
    public sealed class WinFormsAppHost : ISkylineAppHost
    {
        public void Run(AbstractUnitTest test, Action<ISkylineApp> doTest)
        {
            new HostedTest(test, doTest).Run();
        }

        private sealed class HostedTest : AbstractFunctionalTest
        {
            private readonly AbstractUnitTest _test;
            private readonly Action<ISkylineApp> _doTest;

            public HostedTest(AbstractUnitTest test, Action<ISkylineApp> doTest)
            {
                _test = test;
                _doTest = doTest;
                TestContext = test.TestContext;
                if (test.TestFilesZipPaths != null)
                    TestFilesZipPaths = test.TestFilesZipPaths;
                TestFilesPersistent = test.TestFilesPersistent;
                TestFilesZipExtractHere = test.TestFilesZipExtractHere;
            }

            public void Run()
            {
                RunFunctionalTest();
            }

            // A tutorial's audit log is recorded for its TestTutorial test; the other hosts have no such check,
            // so a portable test named for a tutorial is not held to it here either
            public override bool AuditLogCompareLogs => false;

            protected override void CleanupPersistentDir()
            {
                _test.TestFilesDirs = TestFilesDirs;
                _test.CleanupPersistentFiles();
            }

            protected override void DoTest()
            {
                // The files this test unzipped are the ones the hosted test reads
                _test.TestFilesDirs = TestFilesDirs;
                RunUI(Program.StartToolService);
                _doTest(new SkylineWindowApp());
            }
        }
    }
}
