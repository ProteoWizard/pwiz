/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2009-2010 University of Washington - Seattle, WA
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
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.Collections;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.SkylineTestUtil
{
    /// <summary>
    /// Desired level of clean-up in test directories
    /// </summary>
    public enum DesiredCleanupLevel { none, persistent_files, downloads, all }

    /// <summary>
    /// Creates and cleans up a directory containing the contents of a
    /// test ZIP file.
    /// </summary>
    public sealed class TestFilesDir
    {
        /// <summary>
        /// Environment variable which keeps downloaded test data in the downloads folder at every
        /// <see cref="DesiredCleanupLevel"/>:
        /// <list type="bullet">
        /// <item>unset or "0": no override, the cleanup level decides</item>
        /// <item>"1": keep the downloaded zips, but delete their persistent extractions</item>
        /// <item>"2": keep both the downloaded zips and their persistent extractions</item>
        /// </list>
        /// TestRunner sets the level to "all" on every TeamCity agent, which is right for a
        /// single-run cloud VM but makes a long-lived agent re-download all of its perf and
        /// tutorial data (about 30 minutes per run) every time. Set it on such an agent.
        /// </summary>
        public const string SKYLINE_KEEP_DOWNLOADS = @"SKYLINE_KEEP_DOWNLOADS";

        private static int KeepDownloadsLevel
        {
            get
            {
                return int.TryParse(Environment.GetEnvironmentVariable(SKYLINE_KEEP_DOWNLOADS), out var level)
                    ? level
                    : 0;
            }
        }

        /// <summary>True if downloaded test data zips should be kept (SKYLINE_KEEP_DOWNLOADS is 1 or 2)</summary>
        public static bool IsKeepDownloads()
        {
            return KeepDownloadsLevel >= 1;
        }

        /// <summary>True if persistent extractions of downloaded zips should also be kept (SKYLINE_KEEP_DOWNLOADS is 2)</summary>
        public static bool IsKeepPersistentFiles()
        {
            return KeepDownloadsLevel >= 2;
        }

        private TestContext TestContext { get; set; }

        /// <summary>
        /// Creates a sub-directory of the Test Results directory with the same
        /// basename as a ZIP file in the test project tree.
        /// </summary>
        /// <param name="testContext">The test context for the test creating the directory</param>
        /// <param name="relativePathZip">A root project relative path to the ZIP file</param>
        /// <param name="suffix">Optional suffix to append to the directory name to differentiate tests using the same ZIP file</param>
        public TestFilesDir(TestContext testContext, string relativePathZip, string suffix = null)
            : this(testContext, relativePathZip, null, suffix)
        {
            
        }

        /// <summary>
        /// Creates a sub-directory of the Test Results directory with extracted files
        /// from a ZIP file in the test project tree to a directory in TestResults.
        /// </summary>
        /// <param name="testContext">The test context for the test creating the directory</param>
        /// <param name="relativePathZip">A root project relative path to the ZIP file</param>
        /// <param name="directoryName">Name of directory to create in the test results</param>
        /// <param name="suffix">Optional suffix to append to the directory name to differentiate tests using the same ZIP file</param>
        public TestFilesDir(TestContext testContext, string relativePathZip, string directoryName, string suffix = null)
            : this(testContext, relativePathZip, directoryName, null, false, suffix)
        {

        }

        /// <summary>
        /// Creates a sub-directory of the Test Results directory with extracted files
        /// from a ZIP file in the test project tree to a directory in TestResults.
        /// </summary>
        /// <param name="testContext">The test context for the test creating the directory</param>
        /// <param name="relativePathZip">A root project relative path to the ZIP file</param>
        /// <param name="directoryName">Name of directory to create in the test results</param>
        /// <param name="persistentFiles">List of files we'd like to extract in the ZIP file's directory for (re)use</param>
        /// <param name="isExtractHere">If false then the zip base name is used as the destination directory</param>
        /// <param name="suffix">Optional suffix to append to the directory name to differentiate tests using the same ZIP file</param>
        public TestFilesDir(TestContext testContext, string relativePathZip, string directoryName, string[] persistentFiles, bool isExtractHere = false, string suffix = null)
        {
            TestContext = testContext;
            string zipBaseName = Path.GetFileNameWithoutExtension(relativePathZip);
            if (zipBaseName == null)
                Assert.Fail("Null zip base name");  // Resharper
            // Append suffix to zipBaseName if provided
            if (!string.IsNullOrEmpty(suffix))
            {
                zipBaseName = zipBaseName + suffix;
            }
            DirectoryName = GetExtractDir(directoryName, zipBaseName, false);   // Only persistent files can be extract here
            FullPath = TestContext.GetTestPath(DirectoryName);
            if (Directory.Exists(FullPath))
            {
                TryHelper.TryTwice(() => Directory.Delete(FullPath, true));
            }
            // where to place persistent (usually large, expensive to extract) files if any
            PersistentFiles = persistentFiles;
            IsExtractHere = isExtractHere;
            if (PersistentFiles != null)
                PersistentFilesDir = GetExtractDir(Path.GetDirectoryName(relativePathZip), zipBaseName, isExtractHere);

            TestContext.ExtractTestFiles(relativePathZip, FullPath, PersistentFiles, PersistentFilesDir);
        }

        public void RecordMetrics()
        {
            // record the size of the persistent directory after extracting
            var targetDir = IsExtractHere ? Path.Combine(PersistentFilesDir ?? string.Empty, DirectoryName) : PersistentFilesDir;
            var persistentDirInfo = string.IsNullOrEmpty(PersistentFilesDir) || !Directory.Exists(targetDir) ? null : new DirectoryInfo(targetDir);
            if (persistentDirInfo != null && Directory.Exists(PersistentFilesDir))
            {
                var persistentFileInfos = persistentDirInfo.EnumerateFiles("*", SearchOption.AllDirectories).ToList();
                PersistentFilesDirTotalSize = persistentFileInfos.Sum(f => f.Length);
                PersistentFilesDirFileSizes = persistentFileInfos.ToDictionary(
                    f => PathEx.GetRelativePath(Path.GetDirectoryName(PersistentFilesDir), f.FullName),
                    f => f.Length);
                PersistentFilesDirFileSet = PersistentFilesDirFileSizes.Keys.ToHashSet();
            }
        }

        private static string GetExtractDir(string directoryName, string zipBaseName, bool isExtractHere)
        {
            if (!isExtractHere)
            {
                directoryName = directoryName != null
                    ? Path.Combine(directoryName, zipBaseName)
                    : zipBaseName;
            }
            return directoryName;
        }

        public string DirectoryName { get; private set; }
        public string FullPath { get; private set; }

        public string PersistentFilesDir { get; private set; }

        public string[] PersistentFiles { get; private set; }
        private bool IsExtractHere { get; }

        /// <summary>
        /// The sum of all file sizes in the persistent files dir after extracting the ZIP.
        /// </summary>
        public long? PersistentFilesDirTotalSize { get; private set; }

        /// <summary>
        /// Full list of all file paths in the persistent files dir after extracting the ZIP.
        /// </summary>
        public ISet<string> PersistentFilesDirFileSet { get; private set; }

        /// <summary>
        /// Maps each file path in <see cref="PersistentFilesDirFileSet"/> to its original
        /// size in bytes, recorded at ZIP extraction time.
        /// </summary>
        public IDictionary<string, long> PersistentFilesDirFileSizes { get; private set; }

        /// <summary>
        /// Relative paths (from <see cref="PersistentFilesDir"/>) of files the test
        /// may create in the persistent directory on its initial run (e.g., converted
        /// mzML files created for feature detection tests). These are excluded from the
        /// modification check when they appear as new files after the first run of a test.
        /// On subsequent test runs such files are expected to be unchanged.
        /// </summary>
        public ISet<string> PotentialAdditionalPersistentFileSet { get; set; }

        /// <summary>
        /// Relative paths (from <see cref="PersistentFilesDir"/>) of files that were
        /// present in the ZIP but may be intentionally removed during the test (e.g.,
        /// a subdirectory deleted before taking screenshots). These are excluded from
        /// the modification check when they appear as deleted files.
        /// </summary>
        public ISet<string> PotentialMissingPersistentFileSet { get; set; }

        public string RootPath
        {
            get
            {
                // Handle the case where a DirectoryName has been added to differentiate
                // folders running with the same test files.
                var rootPath = FullPath;
                if (!Equals(TestContext.GetTestPath(string.Empty), Path.GetDirectoryName(rootPath)))
                    rootPath = Path.GetDirectoryName(rootPath);
                return rootPath;
            }
        }

        /// <summary>
        /// Returns a full path to a file in the unzipped directory.
        /// </summary>
        /// <param name="relativePath">Relative path, as stored in the ZIP file, to the file</param>
        /// <returns>Absolute path to the file for use in tests</returns>
        public string GetTestPath(string relativePath)
        {
            if ((PersistentFiles != null) && (PersistentFiles.Contains(relativePath) || PersistentFiles.Any(relativePath.Contains)))
            {
                // persistent file - probably so because it's large. 
                return WithLetterCaseOnDisk(Path.Combine(PersistentFilesDir, ExtensionTestContext.ToSystemPath(relativePath)));
            }
            if (!Directory.Exists(FullPath)) // can happen when all files are in the persistant area, but we're creating a new one as part of the test
                Directory.CreateDirectory(FullPath);
            return WithLetterCaseOnDisk(Path.Combine(FullPath, ExtensionTestContext.ToSystemPath(relativePath)));
        }

        /// <summary>
        /// Tests name their files without regard to letter case ("FullScan.RAW" for FullScan.raw),
        /// which only a case-insensitive file system forgives. Where the path does not exist but
        /// its folder has exactly one entry with that name in other letter case, that entry's path
        /// is returned.
        /// </summary>
        private static string WithLetterCaseOnDisk(string path)
        {
            if (OperatingSystem.IsWindows() || File.Exists(path) || Directory.Exists(path))
                return path;
            string folder = Path.GetDirectoryName(path);
            string name = Path.GetFileName(path);
            if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(name) || !Directory.Exists(folder))
                return path;
            var matches = Directory.EnumerateFileSystemEntries(folder)
                .Where(entry => string.Equals(Path.GetFileName(entry), name, StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : path;
        }

        /// <summary>
        /// Returns a full path to a file in the unzipped directory, with "_Intl" appended.
        /// </summary>
        /// <param name="relativePath">Relative path, as stored in the ZIP file, to the file</param>
        /// <returns>Absolute path to the file for use in tests</returns>
        public string GetTestPathIntl(string relativePath)
        {
            string testPath = GetTestPath(relativePath);
            return Path.Combine(Path.GetDirectoryName(testPath) ?? "",
                    Path.GetFileNameWithoutExtension(testPath) + "_Intl" +
                    Path.GetExtension(testPath));
        }

        /// <summary>
        /// Returns a full path to a file in the unzipped directory, with "_Intl" appended
        /// if the current culture does not use a comma for .csv.
        /// </summary>
        /// <param name="relativePath">Relative path, as stored in the ZIP file, to the file</param>
        /// <returns>Absolute path to the file for use in tests</returns>
        public string GetTestPathLocale(string relativePath)
        {
            if (TextUtil.CsvSeparator == TextUtil.SEPARATOR_CSV)
                return GetTestPath(relativePath);
            return GetTestPathIntl(relativePath);
        }


        public enum VendorDir
        {
            Sciex,
            Agilent,
            Bruker,
            Mobilion,
            Shimadzu,
            Thermo,
            UIMF,
            UNIFI,
            Waters,
            DiaUmpire,
            BiblioSpec
        }

        /// <summary>
        /// Returns full path to the specified vendor reader's test data directory
        /// (e.g. pwiz/data/vendor_readers/Thermo/Reader_Thermo_Test.data)
        /// </summary>
        public static string GetVendorTestData(VendorDir vendorDir)
        {
            string projectDir = ExtensionTestContext.GetProjectDirectory("");
            if (projectDir == null)
                throw new InvalidOperationException("unable to find project directory with Skyline test files");

            string vendorReaderPath;
            string vendorStr = Enum.GetName(typeof(VendorDir), vendorDir) ?? throw new ArgumentException(@"VendorDir value unknown");
            if (File.Exists(Path.Combine(projectDir, @"Skyline.sln")))
            {
                if (vendorDir == VendorDir.DiaUmpire)
                {
                    return Path.Combine(projectDir, @"..\..\pwiz\analysis\spectrum_processing\SpectrumList_DiaUmpireTest.data");
                }
                else if (vendorDir == VendorDir.BiblioSpec)
                {
                    return Path.Combine(projectDir, @"..\..\pwiz_tools\BiblioSpec\tests\inputs");
                }
                else
                {
                    vendorReaderPath = Path.Combine(projectDir, @"..", @"..", @"pwiz", @"data", @"vendor_readers");
                    return Path.Combine(vendorReaderPath, vendorStr, $"Reader_{vendorStr}_Test.data");
                }
            }
            else
            {
                vendorReaderPath = Path.Combine(projectDir, @".."); // one up from TestZipFiles, and no vendorStr intermediate directory
                if (vendorDir == VendorDir.DiaUmpire)
                    return Path.Combine(vendorReaderPath, "SpectrumList_DiaUmpireTest.data");
                else if (vendorDir == VendorDir.BiblioSpec)
                    return Path.Combine(vendorReaderPath, "BiblioSpecTestData");
                else
                    return Path.Combine(vendorReaderPath, $"Reader_{vendorStr}_Test.data");
            }

        }

        /// <summary>
        /// Returns full path to a file in the specified vendor reader's test data directory
        /// (e.g. pwiz/data/vendor_readers/Thermo/Reader_Thermo_Test.data/test_file.raw)
        /// </summary>
        public static string GetVendorTestData(VendorDir vendorDir, string rawname)
        {
            return Path.Combine(GetVendorTestData(vendorDir), rawname);
        }

        /// <summary>
        /// <para>Attempts to move the directory to make sure no file handles are open.
        /// Used to delete the directory, but it can be useful to look at test
        /// artifacts, after the tests complete.</para>
        /// <para>In some contexts, however, it may be more important to be space
        /// efficient, and the chance to look at remaining artifacts is low (e.g. on
        /// TeamCity VMs), so deletion is used again when called for.</para>
        /// </summary>
        public void Cleanup()
        {
            // check that persistent files dir has not changed
            CheckForModifiedPersistentFilesDir();

            var desiredCleanupLevel = TestContext.GetEnumValue("DesiredCleanupLevel", DesiredCleanupLevel.none);

            CheckForFileLocks(RootPath, desiredCleanupLevel == DesiredCleanupLevel.all);
            // Also check for file locks on the persistent files directory
            // since it is essentially an extension of the test directory.
            if (!TestContext.Properties.Contains(TestRunnerContext.PARALLEL_TEST_PROPERTY)) // It is a shared directory in parallel tests, though, so leave it alone in parallel mode
            {
                // A shared downloads folder holds other users' cached data too, so normally
                // leave their extractions alone. Cleanup level "all" is the exception:
                // TestRunner sets it only on a single-run CI VM, or when a developer asks for
                // it with teamcity-cleanup=on - cases where there is no other user and
                // reclaiming the space is the entire point. Without this the CI agents delete
                // every downloaded zip but keep every extraction, which is the worst of both:
                // the perf run re-downloads data it already fetched AND fills the disk anyway.
                // SKYLINE_KEEP_DOWNLOADS=2 keeps the extraction along with its zip, so the next run
                // reuses both, but it is still checked for locks.
                if (!PathEx.IsDownloadsPathShared() || desiredCleanupLevel == DesiredCleanupLevel.all)
                {
                    var deletePersistentFiles = desiredCleanupLevel != DesiredCleanupLevel.none && !IsKeepPersistentFiles();
                    CheckForFileLocks(PersistentFilesDir, deletePersistentFiles);
                }
            }
        }

        private void CheckForModifiedPersistentFilesDir()
        {
            if (!PersistentFilesDirTotalSize.HasValue) return;

            // Do a garbage collection in case any finalizer is supposed to release a file handle
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            var lastDirectoryName = Path.GetFileName(FullPath) ?? "";
            var targetDir = IsExtractHere ? Path.Combine(PersistentFilesDir ?? "", lastDirectoryName) : PersistentFilesDir;
            List<FileInfo> currentFileInfos;
            try
            {
                var persistentDirInfo = new DirectoryInfo(targetDir);
                currentFileInfos = persistentDirInfo.EnumerateFiles("*", SearchOption.AllDirectories).ToList();
            }
            catch (Exception ex)
            {
                Console.WriteLine(@"Warning: while checking for modified persistent files directory, " + ex.Message);
                return;
            }

            long currentSize = currentFileInfos.Sum(f => f.Length);
            var currentFiles = currentFileInfos.Select(f => PathEx.GetRelativePath(Path.GetDirectoryName(PersistentFilesDir), f.FullName)).ToHashSet();
            var newFiles = new HashSet<string>(currentFiles);
            newFiles.ExceptWith(PersistentFilesDirFileSet);
            var deletedFiles = new HashSet<string>(PersistentFilesDirFileSet);
            deletedFiles.ExceptWith(currentFiles);

            // Some tests will create new persistent files on the first run, so in case of mismatch check the
            // possibility that they weren't there when PersistentFilesDirTotalSize was set.
            if (PersistentFilesDirTotalSize != currentSize && PotentialAdditionalPersistentFileSet?.Count > 0)
            {
                var persistentBaseName = Path.GetFileName(PersistentFilesDir) ?? "";
                var expectedFullPaths = new HashSet<string>(
                    PotentialAdditionalPersistentFileSet.Select(f => Path.Combine(persistentBaseName, f)),
                    StringComparer.OrdinalIgnoreCase);
                var expectedNewFiles = newFiles.Where(f => expectedFullPaths.Contains(f)).ToHashSet();
                var excludedPaths = expectedNewFiles
                    .Select(f => Path.Combine(Path.GetDirectoryName(PersistentFilesDir) ?? "", f))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var revisedSize = currentSize - currentFileInfos.Where(fi => excludedPaths.Contains(fi.FullName))
                    .Sum(fi => fi.Length);
                if (PersistentFilesDirTotalSize == revisedSize)
                {
                    // Adjust current size to exclude expected new files for the size comparison
                    currentSize = revisedSize;
                    // Exclude expected new files from newFiles since they are not unexpected changes
                    newFiles.ExceptWith(expectedNewFiles);
                }
            }

            // Some tests intentionally remove persistent files (e.g. deleting a subdirectory
            // before taking screenshots). Exclude those from the modification check.
            if (deletedFiles.Count > 0 && PotentialMissingPersistentFileSet?.Count > 0)
            {
                var persistentBaseName = Path.GetFileName(PersistentFilesDir) ?? "";
                var expectedMissingPaths = new HashSet<string>(
                    PotentialMissingPersistentFileSet.Select(f => Path.Combine(persistentBaseName, f)),
                    StringComparer.OrdinalIgnoreCase);
                var expectedDeletedFiles = deletedFiles.Where(f => expectedMissingPaths.Contains(f)).ToHashSet();
                if (expectedDeletedFiles.Count > 0)
                {
                    deletedFiles.ExceptWith(expectedDeletedFiles);
                    // Subtract the recorded sizes of the expected missing files from the
                    // original total so the size comparison remains accurate.
                    var expectedMissingSize = expectedDeletedFiles
                        .Sum(f => PersistentFilesDirFileSizes != null && PersistentFilesDirFileSizes.TryGetValue(f, out var size) ? size : 0);
                    PersistentFilesDirTotalSize -= expectedMissingSize;
                }
            }

            if (newFiles.Any() || deletedFiles.Any() || PersistentFilesDirTotalSize - currentSize > 0)
            {
                var changeSummary = new StringBuilder($"PersistentFilesDir ({PersistentFilesDir}) has been modified.\r\n");
                changeSummary.AppendLine($"  Original size: {PersistentFilesDirTotalSize}");
                changeSummary.AppendLine($"Size at cleanup: {currentSize}");
                if (newFiles.Any())
                {
                    changeSummary.AppendLine("New files:");
                    changeSummary.Append(TextUtil.LineSeparate(newFiles));
                }

                if (deletedFiles.Any())
                {
                    changeSummary.Append("Deleted files:");
                    changeSummary.Append(TextUtil.LineSeparate(deletedFiles));
                }

                throw new IOException(changeSummary.ToString());
            }
        }

        public static void CheckForFileLocks(string path, bool useDeletion = false)
        {
            if (string.IsNullOrEmpty(path))
                return;

            // Do a garbage collection in case any finalizer is supposed to release a file handle
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            string GetProcessNamesLockingFile(string lockedDirectory, Exception exceptionShowingLockedFileName)
            {
                var output = string.Empty;
                // Only Windows locks open files against deletion, and only it can say who holds them
                if (!OperatingSystem.IsWindows())
                    return output;
                try
                {
                    var fname = exceptionShowingLockedFileName.Message.Split('\'')[1];
                    var fullPathToFile = Path.Combine(lockedDirectory, fname);
                    var names = string.Join(@", ",
                        FileLockingProcessFinder.GetProcessesUsingFile(fullPathToFile).Select(p => p.ProcessName));
                    if (!names.IsNullOrEmpty())
                    {
                        output = $@" ({fullPathToFile} is locked by {names})";
                    }
                }
                catch
                {
                    // ignored - not a disaster if this doesn't always work
                }
                return output;
            }

            if (!Directory.Exists(path)) // Did test already clean up after itself?
                return;

            // If deletion is acceptable, then simply try to delete the directory
            // and the operation will throw a useful exception if it fails
            if (useDeletion)
            {
                RemoveReadonlyFlags(path);
                try
                {
                    TryHelper.TryTwice(() => Directory.Delete(path, true));
                }
                catch (Exception e)
                {
                    // If the directory doesn't exist, it may have been deleted by another test/process.
                    // This can happen when multiple tests use the same ZIP file and run in parallel.
                    // Allow the test to continue in this case.
                    if (!Directory.Exists(path))
                    {
                        return;
                    }
                    throw new IOException($@"Directory.Delete(""{path}"",true) failed with ""{e.Message}""{GetProcessNamesLockingFile(path, e)}");
                }
                return;
            }

            // Move to a new name within the same directory
            string guidName = Guid.NewGuid().ToString();
            string parentPath = Path.GetDirectoryName(path);
            if (parentPath != null)
                guidName = Path.Combine(parentPath, guidName);

            try
            {
                TryHelper.TryTwice(() => Directory.Move(path, guidName));
            }
            catch (IOException)
            {
                // Useful for debugging. Exception names file that is locked.
                try
                {
                    TryHelper.TryTwice(() => Directory.Delete(path, true));
                    return; // If this succeeds then the lock was only temporary and we don't have a GUID folder to move back.
                }
                catch (Exception e)
                {
                    throw new IOException($@"Directory.Move(""{path}"", ""{guidName}"") failed, attempt to delete instead resulted in ""{e.Message}""{GetProcessNamesLockingFile(path, e)}");
                }
            }

            // Move the file back to where it was, and fail if this throws
            try
            {
                TryHelper.TryTwice(() => Directory.Move(guidName, path));
            }
            catch (IOException)
            {
                try
                {
                    // Useful for debugging. Exception names file that is locked.
                    TryHelper.TryTwice(() => Directory.Delete(guidName, true));
                }
                catch (Exception e)
                {
                    throw new IOException($@"Directory.Move(""{guidName}"", ""{path}"") failed, attempt to delete instead resulted in ""{e.Message}""{GetProcessNamesLockingFile(path, e)}");
                }
            }
        }

        /// <summary>
        /// Recursively removes read-only flags from files in a directory
        /// making it possible to delete with Directory.Delete().
        /// Note that it does not check for shortcuts/symbolic links to
        /// other folders.
        /// </summary>
        public static void RemoveReadonlyFlags(string path)
        {
            string[] files = GetSafeArray(() => Directory.GetFiles(path));
            string[] dirs = GetSafeArray(() => Directory.GetDirectories(path));

            foreach (string file in files)
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            foreach (string dir in dirs)
            {
                RemoveReadonlyFlags(dir);
            }
        }

        private static string[] GetSafeArray(Func<string[]> getArray)
        {
            try
            {
                return getArray();
            }
            catch (Exception)
            {
                // Just skip anything that throws an exception
                return Array.Empty<string>();
            }
        }
    }
}
