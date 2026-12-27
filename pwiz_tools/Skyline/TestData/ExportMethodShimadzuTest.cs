/*
 * Original author: Kaipo Tamura <kaipot .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2015 University of Washington - Seattle, WA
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
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestData
{
    [TestClass]
    public class ExportMethodShimadzuTest : AbstractUnitTest
    {
        private const string ZIP_FILE = @"TestData\ExportMethodShimadzuTest.zip";

        [TestMethod]
        public void TestExportMethodShimadzu()
        {
            RequireWindows(@"Shimadzu method export runs a program built only for Windows");
            TestFilesDir = new TestFilesDir(TestContext, ZIP_FILE);
            var docPath = TestFilesDir.GetTestPath("bgal.sky");
            var doc = ResultsUtil.DeserializeDocument(docPath);

            var outPath = TestFilesDir.GetTestPath("out.lcm");
            var templatePath = TestFilesDir.GetTestPath("40.lcm");
            var exporter = new ShimadzuMethodExporter(doc) {RunLength = 30};
            exporter.ExportMethod(outPath, templatePath, null);

            // Exported method is a binary file, just check that it's 500-600 kb.
            var size = new FileInfo(outPath).Length;
            Assert.IsTrue(500000 <= size && size <= 600000);
        }
    }
}
