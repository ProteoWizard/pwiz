/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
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

using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.SystemUtil;
using pwiz.Skyline;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Lib;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestData.Results
{
    /// <summary>
    /// Builds a library with BlibBuild.exe from an .ssl file whose spectra are in a Thermo .raw file.
    /// BlibBuild runs in its own process with its own runtime settings, so reading a .raw file in
    /// Skyline proves nothing about whether BlibBuild can.
    /// </summary>
    [TestClass]
    public class BlibBuildThermoRawTest : AbstractUnitTest
    {
        [TestMethod]
        public void TestBlibBuildFromThermoRaw()
        {
            if (!ExtensionTestContext.CanImportThermoRaw)
                return;

            TestFilesDir = new TestFilesDir(TestContext, @"TestData\Results\BlibBuildThermoRawTest.zip");
            // The .raw file repeats MS/MS of three BSA precursors; the .ssl names scans 1, 2 and 3, one of each.
            string sslPath = TestFilesDir.GetTestPath("BlibBuildThermoRawTest.ssl");
            string blibPath = TestFilesDir.GetTestPath("bsa.blib");
            var builder = new BiblioSpecLiteBuilder("bsa", blibPath, new[] { sslPath });
            var output = new StringWriter();
            bool success = builder.BuildLibrary(new CommandProgressMonitor(output, new ProgressStatus()));
            AssertEx.IsTrue(success, output.ToString());

            var library = BiblioSpecLiteLibrary.Load(new BiblioSpecLiteSpec("bsa", blibPath),
                new DefaultFileLoadMonitor(new SilentProgressMonitor()));
            CollectionAssert.AreEquivalent(
                new[] { "HLVDEPQNLIK2", "LVNELTEFAK2", "KVPQVSTPTLVEVSR3" },
                library.Keys.Select(key => key.Sequence + key.Charge).ToArray());
            library.ReadStream.CloseStream();
        }
    }
}
