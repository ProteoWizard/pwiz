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
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml;
using Ionic.Zip;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.Skyline.Controls.AuditLog;
using pwiz.Skyline.Controls.Databinding.AuditLog;
using pwiz.Skyline.EditUI;
using pwiz.Skyline.FileUI;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.AuditLog.Databinding;
using pwiz.Skyline.Model.Databinding;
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
                @"Test\PeakBoundaryTest.zip",
                @"TestFunctional\ZeroLengthSpectraTest.zip"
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
            VerifyStoredNameAndHash();
            VerifySizeLimit();
            VerifyResultsFiles();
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

        /// <summary>
        /// Verifies that a file name of the greatest length can be remembered, and that text cannot move between the
        /// attributes of a file without changing the hash of the audit log entry.
        /// </summary>
        private void VerifyStoredNameAndHash()
        {
            var longFilePath = TestFilesDirs[1].GetTestPath(new string('n', 251) + ".tsv");
            File.Copy(BoundariesPath, longFilePath);
            RunUI(() => SkylineWindow.OpenFile(TestFilesDirs[1].GetTestPath("CommandLineBoundaries.sky")));
            WaitForDocumentLoaded();
            var file = AuditLogFile.Create(SkylineWindow.Document, longFilePath, CancellationToken.None);
            Assert.AreEqual(".tsv", Path.GetExtension(file.StoredName));
            var documentPath = TestFilesDirs[1].GetTestPath(@"LongName\LongName.sky");
            Directory.CreateDirectory(Path.GetDirectoryName(documentPath)!);
            file.SaveCopy(documentPath);
            CollectionAssert.AreEqual(File.ReadAllBytes(longFilePath), File.ReadAllBytes(file.FindCopy(documentPath)));

            CollectionAssert.AreNotEqual(GetFileBytesForHash("<file path='run1' size='234' />"),
                GetFileBytesForHash("<file path='run12' size='34' />"));
        }

        private static byte[] GetFileBytesForHash(string xml)
        {
            using var reader = XmlReader.Create(new StringReader(xml));
            reader.MoveToContent();
            return AuditLogFile.Read(reader).GetBytesForHash(Encoding.UTF8);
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

        /// <summary>
        /// Verifies that importing results records where the data files are, and their hashes only if the document's
        /// settings say to, and that the details of an audit log entry can show where its files are.
        /// </summary>
        private void VerifyResultsFiles()
        {
            var dataFilePath = TestFilesDirs[2].GetTestPath("S_1.mzML");
            var secondDataFilePath = TestFilesDirs[2].GetTestPath("S_2.mzML");
            File.Copy(dataFilePath, secondDataFilePath);
            var expectedHash = Convert.ToBase64String(SHA256.HashData(File.ReadAllBytes(dataFilePath)));
            var documentPath = TestFilesDirs[2].GetTestPath("ZeroLengthSpectraTest.sky");
            RunUI(() => SkylineWindow.OpenFile(documentPath));
            WaitForDocumentLoaded();
            Assert.IsFalse(SkylineWindow.Document.Settings.DataSettings.AuditLogSettings.HashResultsFiles);
            ImportResultsFile(dataFilePath);
            VerifyFinishedImporting(SkylineWindow.Document.AuditLog, dataFilePath, null);
            var file = SkylineWindow.Document.AuditLog.AuditLogEntries.Files.Single();
            Assert.AreEqual(dataFilePath, file.FilePath);
            Assert.AreEqual(new FileInfo(dataFilePath).Length, file.Size);
            Assert.IsNull(file.Sha256);
            Assert.IsNull(file.StoredName);
            RunUI(() => SkylineWindow.SaveDocument());
            Assert.IsNull(ReadNewestFile(documentPath).Sha256);

            RunDlg<DocumentSettingsDlg>(() => SkylineWindow.DisplayDocumentSettingsDialogPage(DocumentSettingsDlg.TABS.audit_log), dlg =>
            {
                dlg.HashResultsFiles = true;
                dlg.OkDialog();
            });
            AssertEx.ValidatesAgainstSchema(SkylineWindow.Document);
            var midImportPath = TestFilesDirs[2].GetTestPath("MidImport.sky");
            ImportResultsFile(secondDataFilePath);
            RunUI(() => SkylineWindow.SaveDocument());
            VerifyFinishedImporting(ReadAuditLog(documentPath), secondDataFilePath, expectedHash);

            // Rescoring does not read the data files, so it does not finish importing them
            var entryCount = CountFinishedImporting(SkylineWindow.Document.AuditLog);
            var manageResultsDlg = ShowDialog<ManageResultsDlg>(SkylineWindow.ManageResults);
            var rescoreResultsDlg = ShowDialog<RescoreResultsDlg>(manageResultsDlg.Rescore);
            RunUI(() => rescoreResultsDlg.Rescore(false));
            WaitForClosedForm(rescoreResultsDlg);
            WaitForClosedForm(manageResultsDlg);
            WaitForDocumentLoaded();
            Assert.AreEqual(entryCount, CountFinishedImporting(SkylineWindow.Document.AuditLog));
            RunUI(() => SkylineWindow.SaveDocument());
            RunUI(() => SkylineWindow.NewDocument());
            RunUI(() => SkylineWindow.OpenFile(documentPath));
            WaitForDocumentLoaded();
            Assert.IsTrue(SkylineWindow.Document.Settings.DataSettings.AuditLogSettings.HashResultsFiles);
            VerifyDetails(AuditLogStrings.AuditLogExtraInfoForm_Original_file, secondDataFilePath);

            var commandLineDocumentPath = TestFilesDirs[2].GetTestPath("CommandLineResults.sky");
            var thirdDataFilePath = TestFilesDirs[2].GetTestPath("S_3.mzML");
            File.Copy(dataFilePath, thirdDataFilePath);
            RunCommand("--in=" + documentPath, "--import-file=" + thirdDataFilePath, "--out=" + commandLineDocumentPath);
            VerifyFinishedImporting(ReadAuditLog(commandLineDocumentPath), thirdDataFilePath, expectedHash);

            VerifySavedDuringImport(documentPath, midImportPath, expectedHash);

            // A directory's hash is of the list of hashes of its files
            var directoryPath = TestFilesDirs[2].GetTestPath("Folder.d");
            Directory.CreateDirectory(Path.Combine(directoryPath, "Sub"));
            File.Copy(dataFilePath, Path.Combine(directoryPath, "b.bin"));
            File.WriteAllText(Path.Combine(directoryPath, "Sub", "a.txt"), "text");
            var listing = string.Concat(new[] { "Sub/a.txt", "b.bin" }.Select(name =>
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(directoryPath, name)))).ToLowerInvariant() + "  " + name + "\n"));
            var directoryUri = new MsDataFilePath(directoryPath);
            var directoryFileInfo = new ChromFileInfo(directoryUri).ChangeFileWriteTime(directoryUri.GetFileLastWriteTime());
            // Bytes that were read out of order do not affect the hash
            var hasher = new ResultsFileHasher(directoryUri);
            var firstBytes = File.ReadAllBytes(Path.Combine(directoryPath, "b.bin")).Take(1000).ToArray();
            hasher.Append(Path.Combine(directoryPath, "b.bin"), 0, firstBytes, firstBytes.Length);
            hasher.Append(Path.Combine(directoryPath, "b.bin"), 5000, firstBytes, firstBytes.Length);
            hasher.Finish(directoryFileInfo.FileWriteTime, CancellationToken.None);
            var missingFileInfo = new ChromFileInfo(new MsDataFilePath(TestFilesDirs[2].GetTestPath("Missing.raw")));
            var files = AuditLogFile.CreateForFinishedResults(SkylineWindow.Document,
                new[] { directoryFileInfo, missingFileInfo }, CancellationToken.None);
            Assert.AreEqual(2, files.Length);
            Assert.AreEqual(Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(listing))), files[0].Sha256);
            Assert.AreEqual(new FileInfo(dataFilePath).Length + 4, files[0].Size);
            CollectionAssert.AreEqual(new[] { "Sub/a.txt", "b.bin" }, files[0].ContainedFiles.Select(file => file.Name).ToArray());
            Assert.AreEqual(listing, string.Concat(files[0].ContainedFiles.Select(file => file.Sha256Hex + "  " + file.Name + "\n")));
            CollectionAssert.AreEqual(new[] { 4, new FileInfo(dataFilePath).Length }, files[0].ContainedFiles.Select(file => file.Size).ToArray());
            VerifyContainedFiles(files);
            Assert.AreEqual(0, files[1].ContainedFiles.Count);
            Assert.IsNull(files[1].Size);
            Assert.IsNull(files[1].Sha256);

            // The details show the remembered file instead of the original, unless it is missing
            var boundariesDocumentPath = TestFilesDirs[1].GetTestPath("CommandLineBoundaries.sky");
            RunUI(() => SkylineWindow.OpenFile(boundariesDocumentPath));
            WaitForDocumentLoaded();
            var rememberedPath = GetNewestChange(SkylineWindow.Document.AuditLog).Files.Single().FindCopy(boundariesDocumentPath);
            VerifyDetails(AuditLogStrings.AuditLogExtraInfoForm_Remembered, rememberedPath);
            File.Delete(rememberedPath);
            var originalPath = GetNewestChange(SkylineWindow.Document.AuditLog).Files.Single().FilePath;
            VerifyDetails(AuditLogStrings.AuditLogExtraInfoForm_Original_file__remembered_contents_are_missing, originalPath);
            File.Delete(originalPath);
            VerifyDetails(AuditLogStrings.AuditLogExtraInfoForm_File_not_found, null);
        }

        /// <summary>
        /// Verifies that the files in a folder are in the XML and the hash, and that the details can show them.
        /// </summary>
        private void VerifyContainedFiles(IList<AuditLogFile> files)
        {
            var folder = files[0];
            var xml = new StringBuilder();
            using (var writer = XmlWriter.Create(xml, new XmlWriterSettings { OmitXmlDeclaration = true, Indent = true }))
            {
                folder.Write(writer);
            }
            CollectionAssert.AreEqual(folder.GetBytesForHash(Encoding.UTF8), GetFileBytesForHash(xml.ToString()));
            CollectionAssert.AreNotEqual(folder.GetBytesForHash(Encoding.UTF8),
                GetFileBytesForHash(xml.ToString().Replace("Sub/a.txt", "Sub/b.txt")));

            VerifyDetailsParts("extra", files, true, true);
            VerifyDetailsParts("extra", Array.Empty<AuditLogFile>(), true, false);

            var form = ShowDialog<AuditLogExtraInfoForm>(() =>
            {
                using var dlg = new AuditLogExtraInfoForm("text", string.Empty, files);
                dlg.ShowDialog(SkylineWindow);
            });
            RunUI(() =>
            {
                Assert.IsFalse(form.ExtraInfoVisible);
                Assert.IsTrue(form.FilesVisible);
                CollectionAssert.AreEqual(files.Select(file => file.FilePath).ToArray(), form.FileNames.ToArray());
                form.ExpandFile(0, true);
                CollectionAssert.AreEqual(new[] { folder.FilePath, "Sub/a.txt", "b.bin", files[1].FilePath }, form.FileNames.ToArray());
                CollectionAssert.AreEqual(new[]
                {
                    AuditLogStrings.AuditLogExtraInfoForm_Original_file, AuditLogStrings.AuditLogExtraInfoForm_Original_file,
                    AuditLogStrings.AuditLogExtraInfoForm_Original_file, AuditLogStrings.AuditLogExtraInfoForm_File_not_found
                }, form.FileStatuses.ToArray());
                form.SelectFile(1);
                Assert.AreEqual(Path.Combine(folder.FilePath, "Sub", "a.txt"), form.SelectedFilePath);
                form.ExpandFile(0, false);
                CollectionAssert.AreEqual(files.Select(file => file.FilePath).ToArray(), form.FileNames.ToArray());
                Assert.IsNull(form.SelectedFilePath);
            });
            OkDialog(form, form.OkDialog);
        }

        /// <summary>
        /// Verifies that the details show only the parts which have something in them.
        /// </summary>
        private static void VerifyDetailsParts(string extraInfo, IList<AuditLogFile> files, bool expectExtraInfo, bool expectFiles)
        {
            RunDlg<AuditLogExtraInfoForm>(() =>
            {
                using var dlg = new AuditLogExtraInfoForm("text", extraInfo, files);
                dlg.ShowDialog(SkylineWindow);
            }, form =>
            {
                Assert.AreEqual(expectExtraInfo, form.ExtraInfoVisible);
                Assert.AreEqual(expectFiles, form.FilesVisible);
                form.OkDialog();
            });
        }

        /// <summary>
        /// Verifies that when a document is saved before an import finishes, and closed without saving again, the audit
        /// log says that the import finished when the document is next opened.
        /// </summary>
        private void VerifySavedDuringImport(string documentPath, string midImportPath, string expectedHash)
        {
            var dataFilePath = TestFilesDirs[2].GetTestPath("S_4.mzML");
            File.Copy(TestFilesDirs[2].GetTestPath("S_1.mzML"), dataFilePath);
            RunUI(() => SkylineWindow.OpenFile(documentPath));
            WaitForDocumentLoaded();
            RunUI(() => SkylineWindow.SaveDocument(midImportPath));
            RunUI(() => SkylineWindow.OpenFile(midImportPath));
            WaitForDocumentLoaded();
            var docSaved = SkylineWindow.Document;
            var savedState = GetRecordedState(docSaved, midImportPath);
            Assert.AreEqual(AuditLogRecordStatus.verified, AuditLogPanoramaRecorder.CheckDocument(docSaved, midImportPath, savedState));
            var entryCount = CountFinishedImporting(SkylineWindow.Document.AuditLog);
            ImportResultsFile(dataFilePath);
            // An import which is not saved changes the results file, but nobody changed it outside Skyline
            Assert.AreEqual(AuditLogRecordStatus.newer_than_recorded, AuditLogPanoramaRecorder.CheckDocument(docSaved, midImportPath, savedState));
            Assert.AreEqual(entryCount + 1, CountFinishedImporting(SkylineWindow.Document.AuditLog));
            // The document as it was before the import finished, beside the chromatograms from after it did
            var docFinished = SkylineWindow.Document;
            var docImporting = docFinished.ChangeAuditLog(docFinished.AuditLog.AuditLogEntries.Parent);
            docImporting = docImporting.ChangeSettingsNoDiff(docImporting.Settings.ChangeMeasuredResults(
                docImporting.MeasuredResults.ChangeChromatograms(docImporting.MeasuredResults.Chromatograms.Select(chromatogramSet =>
                    chromatogramSet.ChangeMSDataFileInfos(chromatogramSet.MSDataFileInfos.Select(fileInfo =>
                        fileInfo.FilePath.GetFilePath() == dataFilePath
                            ? fileInfo.ChangeImportTime(null).ChangeFileWriteTime(null).ChangeSavedFileWriteTime(null)
                            : fileInfo).ToList())).ToList())));
            RunUI(() => SkylineWindow.SaveDocument());
            RunUI(() => SkylineWindow.NewDocument());
            docImporting.SerializeToFile(midImportPath, midImportPath, SkylineVersion.CURRENT, new SilentProgressMonitor());

            RunUI(() => SkylineWindow.OpenFile(midImportPath));
            WaitForDocumentLoaded();
            Assert.AreEqual(entryCount + 1, CountFinishedImporting(SkylineWindow.Document.AuditLog));
            VerifyFinishedImporting(SkylineWindow.Document.AuditLog, dataFilePath, expectedHash);
            RunUI(() => SkylineWindow.SaveDocument());
            RunUI(() => SkylineWindow.OpenFile(midImportPath));
            WaitForDocumentLoaded();
            Assert.AreEqual(entryCount + 1, CountFinishedImporting(SkylineWindow.Document.AuditLog));
        }

        /// <summary>
        /// Returns what Panorama would say if the document was recorded as it is now.
        /// </summary>
        private static RecordedAuditLogState GetRecordedState(SrmDocument document, string documentPath)
        {
            var anchor = new JObject
            {
                ["anchorId"] = 1,
                ["headEntryHash"] = document.AuditLog.AuditLogEntries.Hash.HashString,
                ["documentHash"] = document.DocumentHash,
                ["skydHash"] = AuditLogPanoramaRecorder.HashResultsFile(documentPath),
                ["serverTime"] = "2026-12-28T00:00:00Z"
            };
            return RecordedAuditLogState.FromJson(anchor, anchor);
        }

        /// <summary>
        /// Verifies that the newest change says that an import finished, and the one before it that it was asked for.
        /// </summary>
        private static void VerifyFinishedImporting(AuditLogList auditLog, string dataFilePath, string expectedHash)
        {
            var finishedEntry = GetNewestChange(auditLog);
            Assert.AreEqual(1, CountFinishedImporting(auditLog) - CountFinishedImporting(new AuditLogList(finishedEntry.Parent)));
            var finishedFile = finishedEntry.Files.Single();
            Assert.AreEqual(dataFilePath, finishedFile.FilePath);
            Assert.AreEqual(new FileInfo(dataFilePath).Length, finishedFile.Size);
            Assert.AreEqual(expectedHash, finishedFile.Sha256);
            Assert.IsNull(finishedFile.StoredName);
            // The hash was not known when the import started
            var startedFile = finishedEntry.Parent.Files.Single();
            Assert.AreEqual(dataFilePath, startedFile.FilePath);
            Assert.IsNull(startedFile.Sha256);
        }

        private static int CountFinishedImporting(AuditLogList auditLog)
        {
            var englishText = AuditLogMessages.ResourceManager.GetString(nameof(MessageType.finished_importing_result), CultureInfo.InvariantCulture);
            var prefix = englishText!.Substring(0, englishText.IndexOf('"'));
            return auditLog.AuditLogEntries.Enumerate().Count(entry => LocalizationHelper.CallWithCulture(
                CultureInfo.InvariantCulture, () => entry.UndoRedo.ToString()).StartsWith(prefix));
        }

        /// <summary>
        /// Verifies what the details of the newest change show for its only file.
        /// </summary>
        private void VerifyDetails(string expectedStatus, string expectedPath)
        {
            var row = new AuditLogRow(SkylineDataSchema.MemoryDataSchema(SkylineWindow.Document, DataSchemaLocalizer.INVARIANT),
                GetNewestChange(SkylineWindow.Document.AuditLog), 1).UndoRedoMessage;
            RunUI(() =>
            {
                using var column = new AuditLogColumn();
                Assert.IsTrue(column.ShouldDisplay(row, (int) AuditLogColumn.ImageIndex.extra_info));
            });
            RunDlg<AuditLogExtraInfoForm>(() =>
            {
                using var form = new AuditLogExtraInfoForm(row.Text, row.ExtraInfo, row.Files);
                form.ShowDialog(SkylineWindow);
            }, form =>
            {
                CollectionAssert.AreEqual(new[] { expectedStatus }, form.FileStatuses.ToArray());
                Assert.AreEqual(expectedPath, form.SelectedFilePath);
                form.OkDialog();
            });
        }

        private static AuditLogFile ReadNewestFile(string documentPath)
        {
            return GetNewestChange(ReadAuditLog(documentPath)).Files.Single();
        }

        /// <summary>
        /// Returns the newest entry which is not about opening or saving the document.
        /// </summary>
        private static AuditLogEntry GetNewestChange(AuditLogList auditLog)
        {
            return auditLog.AuditLogEntries.Enumerate().First(entry => !entry.IsOpenOrSave);
        }

        private static AuditLogList ReadAuditLog(string documentPath)
        {
            var auditLogPath = SrmDocument.GetAuditLogPath(documentPath);
            AssertEx.ValidateAuditLogAgainstSchema(File.ReadAllText(auditLogPath));
            Assert.IsTrue(AuditLogList.ReadFromFile(auditLogPath, out var auditLog));
            return auditLog;
        }

        /// <summary>
        /// Verifies that the newest change in a saved audit log has the file, and that the copy beside the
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
