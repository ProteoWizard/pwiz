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

using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Ionic.Zip;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.EditUI;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.SettingsUI;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestFunctional
{
    /// <summary>
    /// Verifies that the files used by "Associate Proteins" and "Import Peak Boundaries" are copied to
    /// the folder beside the document, and are included when the document is shared.
    /// </summary>
    [TestClass]
    public class AuditLogFilesTest : AbstractFunctionalTestEx
    {
        [TestMethod]
        public void TestAuditLogFiles()
        {
            TestFilesZipPaths = new[]
            {
                @"TestFunctional\AssociateProteinsTest.zip",
                @"Test\PeakBoundaryTest.zip"
            };
            RunFunctionalTest();
        }

        private string FastaPath
        {
            get { return TestFilesDirs[0].GetTestPath("AssociateProteinMatches.fasta"); }
        }

        private string BoundariesPath
        {
            get { return TestFilesDirs[1].GetTestPath("PeakBoundaryTsv.tsv"); }
        }

        protected override void DoTest()
        {
            VerifyAssociateProteins();
            VerifyPeakBoundaries();
            VerifySharedFolder();
            VerifyCommandLine();
            VerifySizeLimit();
        }

        private void VerifyAssociateProteins()
        {
            var documentPath = TestFilesDirs[0].GetTestPath("AssociateProteinsTest.sky");
            var fastaBytes = File.ReadAllBytes(FastaPath);
            RunUI(() => SkylineWindow.OpenFile(documentPath));
            WaitForDocumentLoaded();
            var associateProteinsDlg = ShowDialog<AssociateProteinsDlg>(SkylineWindow.ShowAssociateProteinsDlg);
            RunUI(() => associateProteinsDlg.FastaFileName = FastaPath);
            WaitForConditionUI(() => associateProteinsDlg.IsOkEnabled);
            OkDialog(associateProteinsDlg, associateProteinsDlg.OkDialog);

            // Nothing is written beside the document until it is saved
            Assert.IsFalse(Directory.Exists(AuditLogFile.GetFolder(documentPath)));
            // An undone change leaves no copy, and a redone one still has its copy
            RunUI(SkylineWindow.Undo);
            RunUI(() => SkylineWindow.SaveDocument());
            Assert.IsFalse(Directory.Exists(AuditLogFile.GetFolder(documentPath)));
            RunUI(SkylineWindow.Redo);
            // The copy was made when the file was used, so changing the original has no effect
            File.WriteAllText(FastaPath, string.Empty);
            RunUI(() => SkylineWindow.SaveDocument());
            VerifySavedFile(documentPath, FastaPath, fastaBytes);

            // Reopen, save with a new name, and share
            RunUI(() => SkylineWindow.OpenFile(documentPath));
            var copyPath = TestFilesDirs[0].GetTestPath("Copy.sky");
            RunUI(() => SkylineWindow.SaveDocument(copyPath));
            VerifySavedFile(copyPath, FastaPath, fastaBytes);
            var storedEntry = GetZipEntryName(SkylineWindow.Document.AuditLog.Files.Single().StoredName);
            foreach (var complete in new[] { true, false })
            {
                var zipPath = TestFilesDirs[0].GetTestPath("Shared" + complete + ".sky.zip");
                RunUI(() => SkylineWindow.ShareDocument(zipPath, new ShareType(complete, null)));
                CollectionAssert.Contains(GetZipEntries(zipPath), storedEntry);
                RunUI(() => SkylineWindow.OpenSharedFile(zipPath));
                VerifySavedFile(SkylineWindow.DocumentFilePath, FastaPath, fastaBytes);
                RunUI(() => SkylineWindow.OpenFile(copyPath));
            }

            // Earlier versions cannot read an audit log with files
            var oldZipPath = TestFilesDirs[0].GetTestPath("SharedOld.sky.zip");
            RunUI(() => SkylineWindow.ShareDocument(oldZipPath, new ShareType(false, SkylineVersion.V26_1)));
            Assert.IsFalse(GetZipEntries(oldZipPath).Any(name => name.Contains('/')));
            RunUI(() => SkylineWindow.OpenSharedFile(oldZipPath));
            Assert.AreEqual(0, SkylineWindow.Document.AuditLog.Files.Count());
            File.WriteAllBytes(FastaPath, fastaBytes);
        }

        private void VerifyPeakBoundaries()
        {
            var documentPath = TestFilesDirs[1].GetTestPath("Chrom05.sky");
            RunUI(() => SkylineWindow.OpenFile(documentPath));
            WaitForDocumentLoaded();
            RunUI(() => SkylineWindow.ImportPeakBoundariesFile(BoundariesPath));
            RunUI(() => SkylineWindow.SaveDocument());
            VerifySavedFile(documentPath, BoundariesPath, File.ReadAllBytes(BoundariesPath));
            RunUI(() => SkylineWindow.NewDocument());
        }

        /// <summary>
        /// Verifies that documents in the same directory use the same folder, but only share their own files,
        /// and that a file in the folder with the wrong contents is neither used nor replaced.
        /// </summary>
        private void VerifySharedFolder()
        {
            var firstPath = TestFilesDirs[1].GetTestPath("Chrom05.sky");
            var firstStoredName = ReadNewestFile(firstPath).StoredName;
            var boundariesBytes = File.ReadAllBytes(BoundariesPath);

            // A second document uses the copy that is already there
            RunUI(() => SkylineWindow.OpenFile(firstPath));
            WaitForDocumentLoaded();
            var secondPath = TestFilesDirs[1].GetTestPath("Second.sky");
            RunUI(() => SkylineWindow.SaveDocument(secondPath));
            Assert.AreEqual(AuditLogFile.GetFolder(firstPath), AuditLogFile.GetFolder(secondPath));
            CollectionAssert.AreEqual(new[] { firstStoredName }, GetStoredNames(secondPath));

            // A file that only the second document used is not shared with the first
            var secondBoundariesPath = TestFilesDirs[1].GetTestPath("PeakBoundaryUS.csv");
            RunUI(() => SkylineWindow.ImportPeakBoundariesFile(secondBoundariesPath));
            RunUI(() => SkylineWindow.SaveDocument());
            VerifySavedFile(secondPath, secondBoundariesPath, File.ReadAllBytes(secondBoundariesPath));
            var secondStoredName = ReadNewestFile(secondPath).StoredName;
            CollectionAssert.AreEquivalent(new[] { firstStoredName, secondStoredName }, GetStoredNames(secondPath));
            CollectionAssert.AreEquivalent(new[] { firstStoredName, secondStoredName }, ShareAndGetStoredNames("SharedSecond.sky.zip"));
            RunUI(() => SkylineWindow.OpenFile(firstPath));
            WaitForDocumentLoaded();
            CollectionAssert.AreEqual(new[] { firstStoredName }, ShareAndGetStoredNames("SharedFirst.sky.zip"));

            // A renamed document still finds its file
            RunUI(() => SkylineWindow.NewDocument());
            var renamedPath = TestFilesDirs[1].GetTestPath("Renamed.sky");
            File.Move(secondPath, renamedPath);
            File.Move(SrmDocument.GetAuditLogPath(secondPath), SrmDocument.GetAuditLogPath(renamedPath));
            var chromatogramsPath = ChromatogramCache.FinalPathForName(secondPath, null);
            if (File.Exists(chromatogramsPath))
                File.Move(chromatogramsPath, ChromatogramCache.FinalPathForName(renamedPath, null));
            RunUI(() => SkylineWindow.OpenFile(renamedPath));
            WaitForDocumentLoaded();
            Assert.IsTrue(SkylineWindow.Document.AuditLog.Files.All(file => file.FindCopy() != null));

            // The same length, so that only the hash shows that the contents are different
            var damagedPath = Path.Combine(AuditLogFile.GetFolder(firstPath), firstStoredName);
            var damagedBytes = boundariesBytes.ToArray();
            damagedBytes[0]++;
            var otherFolderPath = TestFilesDirs[1].GetTestPath(@"Other\Other.sky");
            Directory.CreateDirectory(Path.GetDirectoryName(otherFolderPath)!);
            Directory.CreateDirectory(AuditLogFile.GetFolder(otherFolderPath));
            var otherDamagedPath = Path.Combine(AuditLogFile.GetFolder(otherFolderPath), firstStoredName);
            File.WriteAllBytes(otherDamagedPath, damagedBytes);
            RunUI(() => SkylineWindow.SaveDocument(otherFolderPath));
            CollectionAssert.AreEqual(damagedBytes, File.ReadAllBytes(otherDamagedPath));
            var otherCopyPath = SkylineWindow.Document.AuditLog.Files
                .Single(file => file.StoredName == firstStoredName).FindCopy(otherFolderPath);
            Assert.AreNotEqual(otherDamagedPath, otherCopyPath);
            CollectionAssert.AreEqual(boundariesBytes, File.ReadAllBytes(otherCopyPath));
            CollectionAssert.AreEquivalent(new[] { Path.GetFileName(otherCopyPath), secondStoredName },
                ShareAndGetStoredNames("SharedOther.sky.zip"));
            // Saving again adds nothing
            RunUI(() => SkylineWindow.SaveDocument());
            Assert.AreEqual(3, GetStoredNames(otherFolderPath).Length);

            // A lost copy does not prevent saving
            RunUI(() => SkylineWindow.OpenFile(firstPath));
            WaitForDocumentLoaded();
            File.WriteAllBytes(damagedPath, damagedBytes);
            Assert.IsNull(SkylineWindow.Document.AuditLog.Files.Single().FindCopy());
            RunUI(() => SkylineWindow.SaveDocument());
            CollectionAssert.AreEqual(damagedBytes, File.ReadAllBytes(damagedPath));
            File.WriteAllBytes(damagedPath, boundariesBytes);
            RunUI(() => SkylineWindow.NewDocument());
        }

        private string[] ShareAndGetStoredNames(string zipName)
        {
            var zipPath = TestFilesDirs[1].GetTestPath(zipName);
            RunUI(() => SkylineWindow.ShareDocument(zipPath, new ShareType(true, null)));
            var folderPrefix = GetZipEntryName(string.Empty);
            return GetZipEntries(zipPath).Where(name => name.StartsWith(folderPrefix) && name != folderPrefix)
                .Select(name => name.Substring(folderPrefix.Length)).ToArray();
        }

        private static string[] GetStoredNames(string documentPath)
        {
            return Directory.GetFiles(AuditLogFile.GetFolder(documentPath)).Select(Path.GetFileName).ToArray();
        }

        private static string GetZipEntryName(string storedName)
        {
            return AuditLogFile.FOLDER_NAME + "/" + storedName;
        }

        private void VerifyCommandLine()
        {
            var fastaDocumentPath = TestFilesDirs[0].GetTestPath("CommandLineFasta.sky");
            RunCommand("--in=" + TestFilesDirs[0].GetTestPath("AssociateProteinsTest-NoBG.sky"),
                "--associate-proteins-fasta=" + FastaPath, "--out=" + fastaDocumentPath);
            VerifySavedFile(fastaDocumentPath, FastaPath, File.ReadAllBytes(FastaPath));

            // The document already has the other boundaries
            var boundariesPath = TestFilesDirs[1].GetTestPath("PeakBoundaryUS.csv");
            var boundariesDocumentPath = TestFilesDirs[1].GetTestPath("CommandLineBoundaries.sky");
            RunCommand("--in=" + TestFilesDirs[1].GetTestPath("Chrom05.sky"),
                "--import-peak-boundaries=" + boundariesPath, "--out=" + boundariesDocumentPath);
            VerifySavedFile(boundariesDocumentPath, boundariesPath, File.ReadAllBytes(boundariesPath));
        }

        private void VerifySizeLimit()
        {
            RunUI(() => SkylineWindow.OpenFile(TestFilesDirs[1].GetTestPath("CommandLineBoundaries.sky")));
            WaitForDocumentLoaded();
            Assert.AreEqual(AuditLogSettings.DEFAULT_MAX_FILE_MEGABYTES, GetMaxMegabytes());
            // A file over the limit has a hash but no copy
            SetMaxMegabytes(0);
            var documentPath = TestFilesDirs[1].GetTestPath("Limit.sky");
            // A file whose name differs from the one that an earlier entry in this audit log has a copy of
            var largeFilePath = TestFilesDirs[1].GetTestPath("OverLimit.tsv");
            File.Copy(BoundariesPath, largeFilePath);
            RunUI(() => SkylineWindow.ImportPeakBoundariesFile(largeFilePath));
            RunUI(() => SkylineWindow.SaveDocument(documentPath));
            var file = ReadNewestFile(documentPath);
            Assert.IsNull(file.StoredName);
            Assert.AreEqual(Convert.ToBase64String(SHA256.HashData(File.ReadAllBytes(largeFilePath))), file.Sha256);
            Assert.IsFalse(GetStoredNames(documentPath).Any(name => name.EndsWith(Path.GetFileName(largeFilePath))));

            // The limit is in the document
            RunUI(() => SkylineWindow.NewDocument());
            RunUI(() => SkylineWindow.OpenFile(documentPath));
            WaitForDocumentLoaded();
            Assert.AreEqual(0, GetMaxMegabytes());
            Assert.IsNull(SkylineWindow.Document.AuditLog.Files.First().StoredName);
            var oldZipPath = TestFilesDirs[1].GetTestPath("LimitOld.sky.zip");
            RunUI(() => SkylineWindow.ShareDocument(oldZipPath, new ShareType(false, SkylineVersion.V26_1)));

            SetMaxMegabytes(null);
            // Without a limit, only the check box keeps the contents out of the log
            VerifyFilesNotRemembered(TestFilesDirs[1].GetTestPath("PeakBoundaryUS.csv"));
            Assert.IsNull(GetMaxMegabytes());
            AssertEx.ValidatesAgainstSchema(SkylineWindow.Document);
            RunUI(() => SkylineWindow.SaveDocument());
            RunUI(() => SkylineWindow.NewDocument());
            RunUI(() => SkylineWindow.OpenFile(documentPath));
            WaitForDocumentLoaded();
            Assert.IsNull(GetMaxMegabytes());
        }

        private void VerifyFilesNotRemembered(string filePath)
        {
            ChangeRememberFiles(false);
            RunUI(() => SkylineWindow.ImportPeakBoundariesFile(filePath));
            var file = SkylineWindow.Document.AuditLog.AuditLogEntries.Files.Single();
            Assert.IsNull(file.StoredName);
            Assert.AreEqual(new FileInfo(filePath).Length, file.Size);
            AssertEx.ValidatesAgainstSchema(SkylineWindow.Document);
            ChangeRememberFiles(true);
        }

        private static void ChangeRememberFiles(bool rememberFiles)
        {
            RunDlg<DocumentSettingsDlg>(() => SkylineWindow.DisplayDocumentSettingsDialogPage(DocumentSettingsDlg.TABS.audit_log), dlg =>
            {
                dlg.RememberFiles = rememberFiles;
                dlg.OkDialog();
            });
            Assert.AreEqual(rememberFiles, SkylineWindow.Document.Settings.DataSettings.AuditLogSettings.RememberFiles);
            var logText = SkylineWindow.Document.AuditLog.AuditLogEntries.UndoRedo.ToString();
            StringAssert.Contains(logText, PropertyNames.DataSettings_AuditLogSettings);
            StringAssert.Contains(logText, PropertyNames.AuditLogSettings_RememberFiles);
        }

        private static int? GetMaxMegabytes()
        {
            return SkylineWindow.Document.Settings.DataSettings.AuditLogSettings.MaxFileMegabytes;
        }

        private static void SetMaxMegabytes(int? maxMegabytes)
        {
            RunDlg<DocumentSettingsDlg>(() => SkylineWindow.DisplayDocumentSettingsDialogPage(DocumentSettingsDlg.TABS.audit_log), dlg =>
            {
                dlg.MaxFileMegabytesText = maxMegabytes?.ToString() ?? string.Empty;
                dlg.OkDialog();
            });
            Assert.AreEqual(maxMegabytes, GetMaxMegabytes());
        }

        private static AuditLogFile ReadNewestFile(string documentPath)
        {
            var auditLogPath = SrmDocument.GetAuditLogPath(documentPath);
            AssertEx.ValidateAuditLogAgainstSchema(File.ReadAllText(auditLogPath));
            Assert.IsTrue(AuditLogList.ReadFromFile(auditLogPath, out var auditLog));
            return auditLog.AuditLogEntries.Files.Single();
        }

        /// <summary>
        /// Verifies that the newest entry of a saved audit log has the file, and that the copy beside the
        /// document has the expected contents.
        /// </summary>
        private static void VerifySavedFile(string documentPath, string originalPath, byte[] expectedBytes)
        {
            var file = ReadNewestFile(documentPath);
            Assert.AreEqual(originalPath, file.FilePath);
            Assert.AreEqual(expectedBytes.Length, file.Size);
            Assert.AreEqual(Convert.ToBase64String(SHA256.HashData(expectedBytes)), file.Sha256);
            CollectionAssert.AreEqual(expectedBytes,
                File.ReadAllBytes(Path.Combine(AuditLogFile.GetFolder(documentPath), file.StoredName)));
        }

        private static string[] GetZipEntries(string zipPath)
        {
            using var zipFile = ZipFile.Read(zipPath);
            return zipFile.EntryFileNames.ToArray();
        }
    }
}
