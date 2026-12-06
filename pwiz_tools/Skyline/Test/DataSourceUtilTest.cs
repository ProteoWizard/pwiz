/*
 * Original author: Brian Pratt <bspratt .at. proteinms.net>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5) <noreply .at. anthropic.com>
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
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.SystemUtil.PInvoke;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.Results;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// Tests the recognition of vendor data sources from the names and locations of their files: the
    /// directory recognition behind the file open dialogs, and the files the raw file prefetch reads.
    /// Bruker FID is the case that matters for the dialogs: a directory tree with no distinguishing
    /// extension on any of its levels, which the dialogs offered no way to select (issue #4510).
    /// Skeleton trees are enough, since only the names, locations and sizes of the files decide these.
    /// </summary>
    [TestClass]
    public class DataSourceUtilTest : AbstractUnitTest
    {
        /// <summary>
        /// The prefetch reads only the files a vendor format keeps its spectra in, and never anything
        /// else that happens to sit beside or inside the data, however large or however named.
        /// </summary>
        [TestMethod]
        public void TestRawFilePrefetchFiles()
        {
            TestContext.EnsureTestResultsDir();
            var root = Path.Combine(TestContext.GetTestResultsPath(), @"Prefetch");
            Directory.CreateDirectory(root);

            // Other operating systems always share the page cache between handles
            var sharesPageCache = !OperatingSystem.IsWindows() || Kernel32.SharesPageCache(root);
            if (!sharesPageCache && OperatingSystem.IsWindows())
            {
                // If "SharesPageCache" is false for the test folder, make sure it's because we are on a network drive
                Assert.AreEqual(DriveType.Network, GetDriveType(root), @"{0} should be a network drive because it does not share page cache", root);
                // Make sure that SharesPageCache is true for at least some folder on the computer
                Assert.IsTrue(Kernel32.SharesPageCache(Environment.SystemDirectory), @"The system folder {0} should share page cache", Environment.SystemDirectory);
            }

            // A single file, beside a partial cache and an archive named for it and larger than it,
            // as when the document is saved in the same folder as the data
            var thermoRaw = CreateSizedFile(Path.Combine(root, @"Thermo", @"Run.raw"), 4000);
            CreateSizedFile(thermoRaw + @".skyd", 8000);
            CreateSizedFile(thermoRaw + @".zip", 8000);
            AssertPrefetchFiles(thermoRaw, thermoRaw);

            // A Sciex .wiff keeps its spectra in the .wiff.scan beside it
            var wiff = CreateSizedFile(Path.Combine(root, @"Sciex", @"Sample.wiff"), 2000);
            var wiffScan = CreateSizedFile(Path.Combine(root, @"Sciex", @"Sample.wiff.scan"), 4000);
            CreateSizedFile(wiff + @".skyd", 8000);
            AssertPrefetchFiles(wiff, wiffScan, wiff);

            // Formats read through their library's own index (HDF5 and SQLite) get no prefetch
            foreach (var indexedName in new[] { @"Run.mbi", @"Run.mz5", @"Run.mzMLb", @"Run.uimf" })
                AssertPrefetchFiles(CreateSizedFile(Path.Combine(root, @"Indexed", indexedName), 4000));

            // A .wiff2 keeps its own, even with a .wiff.scan of the same name beside it
            var wiff2 = CreateSizedFile(Path.Combine(root, @"Sciex2", @"Sample.wiff2"), 2000);
            CreateSizedFile(Path.Combine(root, @"Sciex2", @"Sample.wiff.scan"), 4000);
            AssertPrefetchFiles(wiff2, wiff2);

            // A Waters .raw: the functions large enough to hold the spectra, not the small lockmass
            // function, not an index, and nothing in a subdirectory or with another name
            var watersRaw = Path.Combine(root, @"Waters.raw");
            var func1 = CreateSizedFile(Path.Combine(watersRaw, @"_FUNC001.DAT"), 4000);
            var func2 = CreateSizedFile(Path.Combine(watersRaw, @"_FUNC002.DAT"), 3000);
            CreateSizedFile(Path.Combine(watersRaw, @"_FUNC003.DAT"), 100);
            CreateSizedFile(Path.Combine(watersRaw, @"_FUNC001.IDX"), 3000);
            CreateSizedFile(Path.Combine(watersRaw, @"Waters.zip"), 100000);
            CreateSizedFile(Path.Combine(watersRaw, @"Copy", @"_FUNC001.DAT"), 100000);
            AssertPrefetchFiles(watersRaw, func1, func2);

            // However many functions hold spectra, all of them are read
            var watersManyRaw = Path.Combine(root, @"WatersMany.raw");
            var manyFunctions = Enumerable.Range(1, 6)
                .Select(n => CreateSizedFile(Path.Combine(watersManyRaw, $@"_FUNC00{n}.DAT"), 4000 - n * 100))
                .ToArray();
            AssertPrefetchFiles(watersManyRaw, manyFunctions);

            // With ion mobility, a function is read from its .cdt file, never from its .DAT file
            var watersImsRaw = Path.Combine(root, @"WatersIms.raw");
            CreateSizedFile(Path.Combine(watersImsRaw, @"_FUNC001.DAT"), 3500);
            CreateSizedFile(Path.Combine(watersImsRaw, @"_FUNC002.DAT"), 3500);
            var cdt1 = CreateSizedFile(Path.Combine(watersImsRaw, @"_func001.cdt"), 4000);
            var cdt2 = CreateSizedFile(Path.Combine(watersImsRaw, @"_func002.cdt"), 3000);
            AssertPrefetchFiles(watersImsRaw, cdt1, cdt2);

            // A Bruker .d: the spectrum data, not its metadata or anything else put there
            var brukerD = Path.Combine(root, @"Bruker.d");
            var tdfBin = CreateSizedFile(Path.Combine(brukerD, @"analysis.tdf_bin"), 4000);
            CreateSizedFile(Path.Combine(brukerD, @"analysis.tdf"), 3000);
            CreateSizedFile(Path.Combine(brukerD, @"Bruker.zip"), 100000);
            AssertPrefetchFiles(brukerD, tdfBin);

            // An Agilent .d keeps profile and centroided spectra in separate files in AcqData, so which
            // one is read depends on whether centroided spectra were requested, as it does for the reader.
            // The much smaller peak file is read alone when both MS levels are centroided.
            var agilentD = Path.Combine(root, @"Agilent.d");
            var profile = CreateSizedFile(Path.Combine(agilentD, @"AcqData", @"MSProfile.bin"), 4000);
            var peak = CreateSizedFile(Path.Combine(agilentD, @"AcqData", @"MSPeak.bin"), 500);
            CreateSizedFile(Path.Combine(agilentD, @"AcqData", @"Backup", @"MSProfile.bin"), 100000);
            CreateSizedFile(Path.Combine(agilentD, @"Agilent.zip"), 100000);
            AssertPrefetchFiles(agilentD, profile);
            AssertPrefetchFiles(agilentD, true, true, peak);

            // Centroided MS1 with profile MS/MS reads from both, however much smaller the peak file, but when
            // MS/MS is not read at all, as when only MS1 is extracted, its profile spectra are not needed
            var agilentMixedD = Path.Combine(root, @"AgilentMixed.d");
            var mixedProfile = CreateSizedFile(Path.Combine(agilentMixedD, @"AcqData", @"MSProfile.bin"), 4000);
            var mixedPeak = CreateSizedFile(Path.Combine(agilentMixedD, @"AcqData", @"MSPeak.bin"), 500);
            AssertPrefetchFiles(agilentMixedD, true, false, mixedProfile, mixedPeak);
            AssertPrefetchFiles(agilentMixedD, true, null, mixedPeak);
            AssertPrefetchFiles(agilentMixedD, null, false, mixedProfile);

            // Without a profile file, the peak file is read whatever was requested
            var agilentPeakD = Path.Combine(root, @"AgilentPeak.d");
            var peakOnly = CreateSizedFile(Path.Combine(agilentPeakD, @"AcqData", @"MSPeak.bin"), 2000);
            AssertPrefetchFiles(agilentPeakD, peakOnly);

            // A directory of no known format, or a path that is not there, gets no prefetch
            var folder = Path.Combine(root, @"Folder.d2");
            CreateSizedFile(Path.Combine(folder, @"analysis.tdf_bin"), 4000);
            AssertPrefetchFiles(folder);
            AssertPrefetchFiles(Path.Combine(root, @"Missing.raw"));

            // Once stopped, the prefetch holds no file open. A file larger than the window keeps the prefetch
            // waiting with the file open, since the reader never moves, until it is stopped. Extending the
            // file's length writes nothing, and reading past what was written returns zeros without disk reads.
            var largeRaw = Path.Combine(root, @"Large.raw");
            using (var stream = File.Create(largeRaw))
            {
                stream.SetLength(RawFilePrefetcher.WINDOW_BYTES + 1024 * 1024);
            }
            using (var prefetcher = RawFilePrefetcher.Create(largeRaw, 10, false, false))
            {
                Assert.IsNotNull(prefetcher);
                var waitStart = DateTime.UtcNow;
                while (sharesPageCache && prefetcher.BytesRead == 0)
                {
                    Assert.IsTrue(DateTime.UtcNow - waitStart < TimeSpan.FromSeconds(10),
                        @"The prefetch read nothing");
                    Thread.Sleep(10);
                }
                if (!sharesPageCache)
                    Assert.AreEqual(0, prefetcher.BytesRead, @"The prefetcher should read zero bytes because the page cache is not shared");
            }
            // Any handle still open, whatever it shares, makes an exclusive open fail
            using (new FileStream(largeRaw, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
            }
            File.Delete(largeRaw);
        }

        private static void AssertPrefetchFiles(string dataPath, params string[] expectedPaths)
        {
            AssertPrefetchFiles(dataPath, false, false, expectedPaths);
        }

        private static void AssertPrefetchFiles(string dataPath, bool? centroidedMs1, bool? centroidedMs2,
            params string[] expectedPaths)
        {
            AssertEx.AreEqualDeep(expectedPaths.Select(Path.GetFullPath).ToArray(),
                RawFilePrefetcher.GetPrefetchFilePaths(dataPath, centroidedMs1, centroidedMs2), dataPath);
        }

        private static DriveType GetDriveType(string path)
        {
            var fullPath = Path.GetFullPath(path);
            // A UNC path is a network share with no drive letter, and DriveInfo cannot be created for it
            if (new Uri(fullPath).IsUnc)
                return DriveType.Network;
            return new DriveInfo(Path.GetPathRoot(fullPath)).DriveType;
        }

        private static string CreateSizedFile(string path, long length)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? string.Empty);
            using (var stream = File.Create(path))
            {
                stream.SetLength(length);
            }
            return path;
        }

        [TestMethod]
        public void TestGetSourceType()
        {
            TestContext.EnsureTestResultsDir();
            var root = TestContext.GetTestResultsPath();

            // A MALDI acquisition, with one spot directory per sample. The reader takes any
            // level of this, rolling up every spot below whichever one it is given.
            var fidSource = Path.Combine(root, @"DSM_105335_FID_File");
            var spotDir = Path.Combine(fidSource, @"0_A5");
            CreateDataFile(Path.Combine(spotDir, @"1", @"1SLin", @"fid"));
            CreateDataFile(Path.Combine(spotDir, @"1", @"1SLin", @"acqus"));
            AssertDataSource(DataSourceUtil.TYPE_BRUKER, fidSource);
            AssertDataSource(DataSourceUtil.TYPE_BRUKER, spotDir);

            // The folder holding the acquisition has to stay navigable, or there would be
            // no way to reach the acquisition in the first place.
            AssertNotDataSource(root);

            // A fid is a file, as is every other vendor file the reader looks for. A
            // directory of one of those names must not make the folder holding it look like
            // an acquisition - lower case is what separates testing for a file from testing
            // for mere existence, and upper case additionally covers Windows, where paths
            // are compared case insensitively.
            AssertFolderHoldingVendorDirectory(root, @"HoldsLowerCaseFid", @"fid");
            AssertFolderHoldingVendorDirectory(root, @"HoldsUpperCaseFid", @"FID");
            AssertFolderHoldingVendorDirectory(root, @"HoldsTdfDirectory", @"analysis.tdf");
            AssertFolderHoldingVendorDirectory(root, @"HoldsBafDirectory", @"analysis.baf");

            // An ordinary folder is still an ordinary folder
            var plainFolder = Path.Combine(root, @"PlainFolder");
            CreateDataFile(Path.Combine(plainFolder, @"Subfolder", @"1", @"notes.txt"));
            AssertNotDataSource(plainFolder);

            // The formats that are a flat directory of files are decided by a file name, but
            // only within a directory named as an acquisition. A flattened copy of one, holding
            // the same files under an ordinary name, has to stay a folder - otherwise it is
            // offered as a source and there is no way to navigate into it.
            var bafSource = Path.Combine(root, @"BafSource.d");
            CreateDataFile(Path.Combine(bafSource, @"analysis.baf"));
            AssertDataSource(DataSourceUtil.TYPE_BRUKER, bafSource);

            var bafCopy = Path.Combine(root, @"FlatCopyOfBaf");
            CreateDataFile(Path.Combine(bafCopy, @"analysis.baf"));
            AssertNotDataSource(bafCopy);

            var u2Source = Path.Combine(root, @"U2Source.d");
            CreateDataFile(Path.Combine(u2Source, @"U2Source.u2"));
            AssertDataSource(DataSourceUtil.TYPE_BRUKER, u2Source);

            // The same for the directory formats the naming rules recognize on their own: a
            // directory holding loose _FUNC files, or an AcqData, is not an acquisition
            var watersCopy = Path.Combine(root, @"FlatCopyOfWaters");
            CreateDataFile(Path.Combine(watersCopy, @"_FUNC001.DAT"));
            AssertNotDataSource(watersCopy);

            var agilentCopy = Path.Combine(root, @"FlatCopyOfAgilent");
            CreateDataFile(Path.Combine(agilentCopy, @"AcqData", @"mspeak.bin"));
            AssertNotDataSource(agilentCopy);

            // The reader is asked about the Bruker directory formats and nothing else, so a
            // directory it recognizes as something else stays a folder. A T2D acquisition is
            // an arbitrarily named directory of .t2d files, leaving nothing but the reader's
            // word for it, and its word here would cost the user a folder they cannot open.
            var t2dShaped = Path.Combine(root, @"FolderHoldingT2dSpectra");
            CreateDataFile(Path.Combine(t2dShaped, @"MS", @"spectrum001.t2d"));
            AssertNotDataSource(t2dShaped);

            // A folder of ordinary files, with nothing below it, is not a data source
            var leafFolder = Path.Combine(root, @"LeafFolder");
            CreateDataFile(Path.Combine(leafFolder, @"notes.txt"));
            AssertNotDataSource(leafFolder);

            TestSourceTypeFromNames();
        }

        /// <summary>
        /// The overload deciding a directory from names alone, which is how sharing a document
        /// reads a zip archive, where there is no directory to look in and no reader to ask.
        /// Vendors are not consistent about the case of these names, and neither the filesystem
        /// they usually come from nor the reader distinguishes it, so this must not either.
        /// </summary>
        private void TestSourceTypeFromNames()
        {
            var noNames = new string[0];
            AssertEx.AreEqual(DataSourceUtil.TYPE_BRUKER,
                DataSourceUtil.GetSourceType(@"Acquisition.d", new[] { @"Analysis.baf" }, noNames));
            AssertEx.AreEqual(DataSourceUtil.TYPE_BRUKER,
                DataSourceUtil.GetSourceType(@"Acquisition.d", new[] { @"analysis.tdf" }, noNames));
            AssertEx.AreEqual(DataSourceUtil.TYPE_AGILENT,
                DataSourceUtil.GetSourceType(@"Acquisition.d", noNames, new[] { @"ACQDATA" }));
            AssertEx.AreEqual(DataSourceUtil.TYPE_WATERS_RAW,
                DataSourceUtil.GetSourceType(@"Acquisition.raw", new[] { @"_func001.dat" }, noNames));

            // A directory holding none of them is a folder, whatever its extension
            AssertEx.AreEqual(DataSourceUtil.FOLDER_TYPE,
                DataSourceUtil.GetSourceType(@"Acquisition.d", new[] { @"notes.txt" }, new[] { @"Subfolder" }));
        }

        private void AssertFolderHoldingVendorDirectory(string root, string folderName, string vendorDirectoryName)
        {
            var holdsVendorFolder = Path.Combine(root, folderName);
            Directory.CreateDirectory(Path.Combine(holdsVendorFolder, vendorDirectoryName));
            AssertNotDataSource(holdsVendorFolder);
        }

        /// <summary>
        /// Checks both that the directory can be picked as a data source and that it is
        /// reported as one of the types the dialogs know. A type they do not know reads as
        /// neither a known format nor a folder, and their "Sources of type" filter then
        /// drops the directory from the list altogether.
        /// </summary>
        private void AssertDataSource(string expectedType, string path)
        {
            AssertEx.AreEqual(expectedType, DataSourceUtil.GetSourceType(path), path);
            AssertEx.IsTrue(DataSourceUtil.IsDataSource(path), path);
        }

        private void AssertNotDataSource(string path)
        {
            AssertEx.AreEqual(DataSourceUtil.FOLDER_TYPE, DataSourceUtil.GetSourceType(path), path);
            AssertEx.IsFalse(DataSourceUtil.IsDataSource(path), path);
        }

        private void CreateDataFile(string path)
        {
            var directoryPath = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directoryPath))
                Directory.CreateDirectory(directoryPath);
            File.WriteAllText(path, string.Empty);
        }
    }
}
