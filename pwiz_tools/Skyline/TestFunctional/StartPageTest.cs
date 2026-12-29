/*
 * Original author: Yuval Boss <yuval .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2014 University of Washington - Seattle, WA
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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls.Startup;
using pwiz.Skyline.EditUI;
using pwiz.Skyline.FileUI.PeptideSearch;
using pwiz.Skyline.SettingsUI;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestFunctional
{
    /// <summary>
    /// Tests for opening file from the Start Page.
    /// </summary>
    [TestClass]
    public class StartPageOpenFileTest : AbstractFunctionalTest
    {
        [TestMethod]
        public void TestStartPageOpenFile()
        {
            TestFilesZip = @"TestFunctional\StartPageTest.zip";
            RunFunctionalTest();
        }

        protected override bool ShowStartPage
        {
            get { return true; }
        }

        protected override void DoTest()
        {
            var startPage = WaitForOpenForm<StartPage>();
            // A path whose "host" System.Uri cannot parse, like \\wsl$\... or \\server@SSL\DavWWWRoot\...
            // Opening one used to throw UriFormatException.
            var documentPath = @"\\?\" + TestFilesDir.GetTestPath("StartPageTest.sky");
            RunUI(() => startPage.OpenFile(documentPath));
            WaitForOpenForm<SkylineWindow>();
            WaitForDocumentLoaded();
            RunUI(() => AssertEx.AreEqual(documentPath, SkylineWindow.DocumentFilePath));
        }
    }

    /// <summary>
    /// Tests opening a document from the --opendoc argument Windows Explorer passes,
    /// with a path that System.Uri cannot parse.
    /// </summary>
    [TestClass]
    public class OpenDocUnparseableUriTest : AbstractFunctionalTest
    {
        [TestMethod]
        public void TestOpenDocUnparseableUri()
        {
            TestFilesZip = @"TestFunctional\StartPageTest.zip";
            RunFunctionalTest();
        }

        private string DocumentPath => @"\\?\" + TestFilesDir.GetTestPath("StartPageTest.sky");

        protected override string[] LaunchArgs => new[] { @"--opendoc", DocumentPath };

        protected override void DoTest()
        {
            WaitForDocumentLoaded();
            RunUI(() => AssertEx.AreEqual(DocumentPath, SkylineWindow.DocumentFilePath));
        }
    }

    /// <summary>
    /// Tests that an --opendoc argument with no parent folder, a drive root, reports
    /// an error instead of throwing.
    /// </summary>
    [TestClass]
    public class OpenDocDriveRootTest : AbstractFunctionalTest
    {
        [TestMethod]
        public void TestOpenDocDriveRoot()
        {
            RunFunctionalTest();
        }

        protected override string[] LaunchArgs => new[] { @"--opendoc", Path.GetPathRoot(Environment.SystemDirectory) };

        protected override void DoTest()
        {
            var errorDlg = WaitForOpenForm<MessageDlg>();
            OkDialog(errorDlg, errorDlg.OkDialog);
            RunUI(() => Assert.IsNull(SkylineWindow.DocumentFilePath));
        }
    }

    /// <summary>
    /// Tests that an --opendoc argument Path.GetFullPath rejects reports an error instead of throwing.
    /// </summary>
    [TestClass]
    public class OpenDocInvalidPathTest : AbstractFunctionalTest
    {
        [TestMethod]
        public void TestOpenDocInvalidPath()
        {
            RunFunctionalTest();
        }

        protected override string[] LaunchArgs => new[] { @"--opendoc", "Invalid\0Path.sky" };

        protected override void DoTest()
        {
            var errorDlg = WaitForOpenForm<MessageDlg>();
            OkDialog(errorDlg, errorDlg.OkDialog);
            RunUI(() => Assert.IsNull(SkylineWindow.DocumentFilePath));
        }
    }

    /// <summary>
    /// Tests that recent file panel is populated and that the recent file action works correctly.
    /// </summary>
    [TestClass]
    public class StartPageOpenRecentTest : AbstractFunctionalTest
    {
        private const string SKYLINE_FILENAME = "StartPageTest.sky";

        [TestMethod]
        public void TestStartPageOpenRecent()
        {
            TestFilesZip = @"TestFunctional\StartPageTest.zip";
            RunFunctionalTest();
        }

        protected override bool ShowStartPage
        {
            get { return true; }
        }

        protected override void DoTest()
        {
            var startPage = WaitForOpenForm<StartPage>();
            RunUI(() =>
            {
                var recentFileControls = startPage.GetRecentFileControls();
                Assert.IsTrue(recentFileControls.First().FileName.Equals(SKYLINE_FILENAME));
                startPage.OpenRecentFile(TestFilesDir.GetTestPath(SKYLINE_FILENAME));
            });
            WaitForOpenForm<SkylineWindow>();
        }

        protected override List<String> SetMru
        {
            get { return new List<string> { TestFilesDir.GetTestPath(SKYLINE_FILENAME) }; }
        }
    }

    /// <summary>
    /// Checks that the StartPage is populated with all the BoxPanels.
    /// </summary>
    [TestClass]
    public class StartPageCheckActıonBoxesTest : AbstractFunctionalTest
    {
        [TestMethod]
        public void TestStartPageCheckActionBoxes()
        {
            RunFunctionalTest();
        }

        protected override bool ShowStartPage
        {
            get { return true; }
        }

        protected override void DoTest()
        {
            CheckBoxes();
        }

        private void CheckBoxes()
        {
            var startPage = WaitForOpenForm<StartPage>();
            RunUI(() => startPage.SelectedTab = StartPage.TABS.Tutorial);
            WaitForOpenForm<StartPage>();   // Wait for tutorial tab
            RunUI(() =>
            {
                startPage.SelectedTab = StartPage.TABS.Tutorial;

                Assert.IsTrue(AllBoxPanelsExist(startPage));
                Assert.IsTrue(AllTutorialLinksExist(startPage));
                startPage.DoAction(skylineWindow=>true);
            });
            WaitForOpenForm<SkylineWindow>();
        }

        private bool AllBoxPanelsExist(StartPage startPage)
        {
            var boxPanels = new List<ActionBoxControl>();
            GetControlsOfType(boxPanels, startPage);
            var openBoxPanels = startPage.GetVisibleBoxPanels();
            return boxPanels.Count == openBoxPanels.Count;
        }

        private bool AllTutorialLinksExist(StartPage startPage)
        {
            using var httpClient = new HttpClient();
            var tutorialActionOriginal = startPage.Tutorial;
            try
            {
                startPage.Tutorial = (s, p, z) =>
                    TutorialLinksExist(httpClient, s, p, z);

                var boxPanels = new List<ActionBoxControl>();
                GetControlsOfType(boxPanels, startPage);
                foreach (var boxPanel in startPage.GetVisibleBoxPanels())
                {
                    if (boxPanel is TutorialActionBoxControl t)
                        t.EventAction(); // Trigger the action to cause the link test
                }
            }
            finally
            {
                startPage.Tutorial = tutorialActionOriginal;
            }

            return true;
        }

        private void TutorialLinksExist(HttpClient httpClient, string skyFileLocation, string pdfFileLocation, string zipSkyFileLocation)
        {
            // See if data URIs are accessible
            foreach (var uri in new[] { skyFileLocation, pdfFileLocation, zipSkyFileLocation })
            {
                if (!string.IsNullOrEmpty(uri) && uri.StartsWith(@"http"))
                {
                    using var response = httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).Result;
                    Assert.IsTrue(response.IsSuccessStatusCode, @"Could not access tutorial doc at " + uri);
                }
            }
        }

        private void GetControlsOfType<T>(List<T> controls, Control root) where T :Control 
        {
            var tControl = root as T;
            if (null != tControl)
            {
                controls.Add(tControl);
            }
            foreach (Control child in root.Controls)
            {
                GetControlsOfType(controls, child);
            }
        } 
    }

    /// <summary>
    /// Checks that the NewDocument action works correctly.
    /// </summary>
    [TestClass]
    public class StartPageNewDocumentTest : AbstractFunctionalTest
    {
        [TestMethod]
        public void TestStartPageNewDocument()
        {
            RunFunctionalTest();
        }

        protected override bool ShowStartPage
        {
            get { return true; }
        }

        protected override void DoTest()
        {
            var startPage = WaitForOpenForm<StartPage>();
            RunUI(() => startPage.DoAction(skylineWindow => true));
            WaitForOpenForm<SkylineWindow>();
        }
    }

    /// <summary>
    /// Checks that the Import Action works, randomly test either peptide, protein, or fasta import.
    /// </summary>
    [TestClass]
    public class StartPageImportTest : AbstractFunctionalTest
    {
        [TestMethod]
        public void TestStartPageImport()
        {
            RunFunctionalTest();
        }

        protected override bool ShowStartPage
        {
            get { return true; }
        }

        protected override void DoTest()
        {
            Directory.CreateDirectory(TestContext.TestRunDirectory);
            {
                var types = new List<PasteDlgTab>
                {
                    new PasteDlgTab(ActionImport.DataType.fasta, typeof(PasteDlg.FastaTab)),
                    new PasteDlgTab(ActionImport.DataType.proteins, typeof(PasteDlg.ProteinListTab)),
                };
                var random = new Random(DateTime.UtcNow.Millisecond);
                int rand = random.Next(0, 2);
                var selectedImport = types[rand];
                var startPage = FindOpenForm<StartPage>();
                RunUI(() => startPage.TestImportAction(selectedImport.DType));
                WaitForOpenForm<SkylineWindow>();
                var settings = WaitForOpenForm<StartPageSettingsUI>();
                RunDlg<PasteDlg>(() => settings.AcceptButton.PerformClick(), paste =>
                {
                    Assert.AreEqual(selectedImport.TabType, paste.ShowingFormView.GetType());
                    paste.OkDialog();
                });
            }
        }
    }

    public class PasteDlgTab
    {
        public PasteDlgTab(ActionImport.DataType dataType, Type tabType)
        {
            DType = dataType;
            TabType = tabType;
        }

        public ActionImport.DataType DType { get; private set; }
        public Type TabType { get; private set; }
    }

    /// <summary>
    /// Checks that the Import Peptide Search action works correctly.
    /// </summary>
    [TestClass]
    public class StartPagePeptideSearchTest : AbstractFunctionalTest
    {
        [TestMethod]
        public void TestStartPagePeptideSearch()
        {
            TestFilesZip = @"TestFunctional\StartPageTest.zip";
            RunFunctionalTest();
        }

        protected override bool ShowStartPage
        {
            get { return true; }
        }

        protected override void DoTest()
        {
            Directory.CreateDirectory(TestContext.TestRunDirectory);

            var startPage = WaitForOpenForm<StartPage>();
            RunUI(() => startPage.TestImportAction(ActionImport.DataType.peptide_search_dda,
                TestFilesDir.GetTestPath("StartPageTest.sky")));
            WaitForOpenForm<SkylineWindow>();
            var peptideSearchDlg = WaitForOpenForm<ImportPeptideSearchDlg>();
            OkDialog(peptideSearchDlg, peptideSearchDlg.CancelDialog);
        }
    }

    /// <summary>
    /// Checks that the Import Peptide Search action works correctly.
    /// </summary>
    [TestClass]
    public class StartPageShowPathChooser : AbstractFunctionalTestEx
    {
        [TestMethod]
        public void TestStartPageShowPathChooser()
        {
            RunFunctionalTest();
        }

        protected override bool ShowStartPage
        {
            get { return true; }
        }

        protected override void DoTest()
        {
            var startPage = WaitForOpenForm<StartPage>();
            
            // Original test - just show PathChooserDlg then cancel
            var pathChooser = ShowDialog<PathChooserDlg>(startPage.TestTutorialAction);
            OkDialog(pathChooser, pathChooser.CancelDialog);
            RunUI(() => startPage.DoAction(skylineWindow => true));

            WaitForOpenForm<SkylineWindow>();

            // Test tutorial download with network failures and cancellation
            TestTutorialDownloadNetworkFailures();
        }

        private void TestTutorialDownloadNetworkFailures()
        {
            // Test user cancellation
            using (var helper = HttpClientTestHelper.SimulateCancellationClickWithException())
            {
                TestTutorialDownloadNetworkFailure(helper);
            }

            // Test network failure - no network interface
            using (var helper = HttpClientTestHelper.SimulateNoNetworkInterface())
            {
                TestTutorialDownloadNetworkFailure(helper);
            }

            // Test connection loss during download
            using (var helper = HttpClientTestHelper.SimulateConnectionLoss())
            {
                TestTutorialDownloadNetworkFailure(helper);
            }
        }

        private void TestTutorialDownloadNetworkFailure(HttpClientTestHelper helper)
        {
            string testTutorialDir = TestContext.GetTestResultsPath("TestTutorial");
            DirectoryEx.SafeDelete(testTutorialDir);

            var startPage = ShowDialog<StartPage>(SkylineWindow.OpenStartPageTutorial);
            var pathChooser = ShowDialog<PathChooserDlg>(startPage.TestTutorialAction);
            RunUI(() => pathChooser.ExtractionPath = testTutorialDir);
            
            var expectedMessage = helper.GetExpectedMessage();
            if (string.IsNullOrEmpty(expectedMessage))
            {
                TestCancellationWithoutMessageDlg(pathChooser.OkDialog);
            }
            else
            {
                TestMessageDlgShown(pathChooser.OkDialog, expectedMessage);
            }

            // These forms just go away in these failure cases
            WaitForConditionUI(() => FindOpenForm<StartPage>() == null && FindOpenForm<PathChooserDlg>() == null);
        }
    }

    /// <summary>
    /// Checks that the Import Peptide Search action works correctly.
    /// </summary>
    [TestClass]
    public class StartPageShowFromSkyline : AbstractFunctionalTest
    {
        [TestMethod]
        public void TestStartPageShowFromSkyline()
        {
            TestFilesZip = @"TestFunctional\StartPageTest.zip";
            RunFunctionalTest();
        }

        protected override void DoTest()
        {
            Directory.CreateDirectory(TestContext.TestRunDirectory);

            var skylineWindow = WaitForOpenForm<SkylineWindow>();
            var startPage = ShowDialog<StartPage>(skylineWindow.OpenStartPage);
            RunUI(() => Assert.AreEqual(startPage.SelectedTab, StartPage.TABS.Wizard));
            var peptideSearchDlg = ShowDialog<ImportPeptideSearchDlg>(() =>
                startPage.TestImportAction(ActionImport.DataType.peptide_search_dda,
                    TestFilesDir.GetTestPath("StartPageTest.sky")));
            OkDialog(peptideSearchDlg, peptideSearchDlg.CancelDialog);
            RunUI(() => SkylineWindow.SaveDocument());
            RunDlg<StartPage>(skylineWindow.OpenStartPageTutorial, start =>
            {
                Assert.IsNotNull(start);
                Assert.AreEqual(start.SelectedTab, StartPage.TABS.Tutorial);
                start.Close();
            });
        }
    }
}
