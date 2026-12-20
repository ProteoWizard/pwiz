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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Ionic.Zip;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.ProteowizardWrapper;
using pwiz.Skyline;
using pwiz.Skyline.Model.Util;

namespace pwiz.SkylineTestUtil
{
    public static class ExtensionTestContext
    {
        // Vendor readers creep under code coverage analysis, and they're opaque to us anyway, so avoid in that context
        // Also honor the ProgramContext.NoVendorReaders flag for test purposes
        private static bool AllowVendorReaders
        {
            get
            {
                return !(ProgramContext.NoVendorReaders || (@"1").Equals(Environment.GetEnvironmentVariable(@"COR_ENABLE_PROFILING")));
            }
        }

        /// <summary>
        /// For the vendors whose reader needs libraries that exist only for Windows (Agilent, Mobilion, Sciex
        /// and Shimadzu). Elsewhere a test reads the mzML it keeps for when vendor readers are off.
        /// </summary>
        private static bool AllowWindowsVendorReaders
        {
            get { return AllowVendorReaders && OperatingSystem.IsWindows(); }
        }

        // The types of ProteoWizard's vendor readers, as MsDataFileImpl.GetFileExtensionsByType names them
        private const string READER_AGILENT = @"Agilent MassHunter";
        private const string READER_MOBILION = @"Mobilion MBI";
        private const string READER_SCIEX = @"Sciex";
        private const string READER_SHIMADZU = @"Shimadzu LCD";
        private const string READER_THERMO = @"Thermo RAW";
        private const string READER_WATERS = @"Waters RAW";

        /// <summary>
        /// True when this build of ProteoWizard can read Thermo raw files at all. Unlike
        /// <see cref="CanImportThermoRaw"/>, which also says whether a test should use them now (not in
        /// pass 0, not when profiling), this is only about what the build can do: it is false when
        /// ProteoWizard was built without the vendor's libraries.
        /// </summary>
        public static bool CanReadThermoRaw
        {
            get { return MsDataFileImpl.IsReadSupported(READER_THERMO); }
        }

        /// <summary>
        /// True when this build of ProteoWizard can read SCIEX wiff files at all (see <see cref="CanReadThermoRaw"/>)
        /// </summary>
        public static bool CanReadAbWiff
        {
            get { return MsDataFileImpl.IsReadSupported(READER_SCIEX); }
        }

        public static bool GetBoolValue(this TestContext testContext, string property, bool defaultValue)
        {
            var value = testContext.Properties[property];
            return (value == null) ? defaultValue :
                string.Compare(value.ToString(), "true", true, CultureInfo.InvariantCulture) == 0;
        }

        public static long GetLongValue(this TestContext testContext, string property, long defaultValue)
        {
            var value = testContext.Properties[property];
            return (value == null) ? defaultValue : Convert.ToInt64(value.ToString());
        }

        public static TValue GetEnumValue<TValue>(this TestContext testContext, string property, TValue defaultValue)
        {
            var value = testContext.Properties[property];
            return (value == null) ? defaultValue :
                (TValue)Enum.Parse(typeof(TValue), value.ToString());
        }


        public static string GetTestDir(this TestContext testContext)
        {
            // when run with VSTest/MSTest (when .runsettings file is used), use the CustomTestResultsDirectory property if available
            // because there's no other way to override the TestDir
            var dir = testContext.Properties["CustomTestResultsDirectory"]?.ToString() ?? testContext.TestRunDirectory;
            var decoration = testContext.Properties[@"UnicodeDecoration"]?.ToString(); // Helps check unicode handling N.B. "UnicodeDecoration" must agree with RunTests.cs
            if (string.IsNullOrEmpty(decoration))
            {
                return dir;
            }

            // ReSharper disable once AssignNullToNotNullAttribute
            return Path.Combine(dir, decoration);
        }

        /// <summary>
        /// Tests write relative paths with Windows separators. Elsewhere a backslash is an ordinary
        /// file name character, so it becomes the system's separator.
        /// </summary>
        public static string ToSystemPath(string relativePath)
        {
            return relativePath?.Replace('\\', Path.DirectorySeparatorChar);
        }

        public static string GetTestPath(this TestContext testContext, string relativePath)
        {
            return Path.GetFullPath(Path.Combine(GetProjectDirectory(), testContext.GetTestDir(), ToSystemPath(relativePath) ?? string.Empty));
        }

        public static string GetTestResultsPath(this TestContext testContext, string relativePath = null)
        {
            return Path.GetFullPath(Path.Combine(GetProjectDirectory(), testContext.GetTestDir(), testContext.TestName, ToSystemPath(relativePath) ?? string.Empty));
        }

        /// <summary>
        /// Ensures the <see cref="GetTestResultsPath"/> root folder is created and empty.
        /// </summary>
        public static void EnsureTestResultsDir(this TestContext testContext)
        {
            var testResultsDir = testContext.GetTestResultsPath();
            if (testResultsDir != null)
            {
                if (Directory.Exists(testResultsDir))
                    DirectoryEx.SafeDelete(testResultsDir);

                Directory.CreateDirectory(testResultsDir);
            }
        }

        public static String GetProjectDirectory()
        {
            for (String directory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                 directory != null && directory.Length > 10;
                 directory = Path.GetDirectoryName(directory))
            {
                var testZipFiles = Path.Combine(directory, "TestZipFiles");
                if (Directory.Exists(testZipFiles))
                    return testZipFiles;
                if (File.Exists(Path.Combine(directory, "Skyline.sln")))
                    return directory;
            }

            // As last resort, hunt around the current working directory and its subdirectories to find the pwiz repository root
            // (e.g. when running TestRunner in Docker container or from SkylineTester.zip)
            var up = string.Empty;
            var relPath = @".";
            for (var depth = 0; depth < 10; depth++)
            {
                foreach(var subdir in Directory.GetDirectories(relPath).Append(relPath))
                    if (File.Exists(Path.Combine(subdir, "pwiz_tools", "Skyline", "Skyline.sln")))
                        return Path.GetFullPath(Path.Combine(subdir, "pwiz_tools", "Skyline"));
                up = Path.Combine(up, @"..");
                relPath = Path.Combine(Directory.GetCurrentDirectory(), up);
            }

            return null;
        }

        public static String GetProjectDirectory(string relativePath)
        {
            var projectDir = GetProjectDirectory();
            if (projectDir == null)
                return null;
            return Path.Combine(projectDir, ToSystemPath(relativePath));
        }

        public static String GetProjectDirectory(this TestContext testContext, string relativePath)
        {
            return GetProjectDirectory(relativePath);
        }

        public static void ExtractTestFiles(this TestContext testContext, string relativePathZip, string destDir, string[] persistentFiles, string persistentFilesDir)
        {
            string pathZip = testContext.GetProjectDirectory(relativePathZip);
            bool zipFileExists = File.Exists(pathZip);
            if (zipFileExists)
            {
                try
                {
                    TryHelper.Try<Exception>(() =>
                    {
                        using ZipFile zipFile = ZipFile.Read(pathZip);
                        foreach (ZipEntry zipEntry in zipFile)
                        {
                            if (zipEntry.IsDirectory && !IsPersistentDir(persistentFiles, zipEntry.FileName))
                            {
                                // Directory creation is implicitly handled by Extract of files
                                // so skip that and avoid occasional "file in use" exceptions on directory creation.
                                // N.B. some tests expect the persisted directory structure to be duplicated locally,
                                // even if the files are not, so for those do the directory creation.
                                continue; 
                            }
                            if (IsPersistent(persistentFiles, zipEntry.FileName))
                                ExtractPersistentFile(zipEntry, persistentFilesDir);
                            else
                                zipEntry.Extract(destDir, ExtractExistingFileAction.OverwriteSilently);
                        }
                    });
                }
                catch (Exception ex)
                {
                    throw new ApplicationException("Error reading test zip file: " + pathZip, ex);
                }
            }

            // If there exists a ".data" folder with the same base name as the .zip, copy all files from this.
            // This allows overriding some of the files from the .zip, or checking the entire .zip in as an exploded
            // .data folder
            var dataFolderName = Path.ChangeExtension(pathZip, ".data");
            if (Directory.Exists(dataFolderName))
            {
                CopyRecursively(dataFolderName, destDir, zipFileExists);
            }
            else if (!zipFileExists)
            {
                throw new ApplicationException(string.Format(
                    "Test zip file {0} and test folder {1} do not exist", pathZip, dataFolderName));
            }
        }

        /// <summary>
        /// Extracts a file that stays in the downloads folder for later tests, leaving any existing one
        /// alone. Tests running in parallel share that folder, and another one may extract the same file
        /// while this one does. The file is renamed into place once complete, so the failed rename means
        /// the other test's copy is ready to use. Checking for the file instead can get a stale answer
        /// in a container.
        /// </summary>
        private static void ExtractPersistentFile(ZipEntry zipEntry, string persistentFilesDir)
        {
            const int hresultAlreadyExists = unchecked((int) 0x800700B7); // ERROR_ALREADY_EXISTS
            try
            {
                zipEntry.Extract(persistentFilesDir, ExtractExistingFileAction.DoNotOverwrite);
            }
            catch (IOException x) when (x.HResult == hresultAlreadyExists)
            {
                Console.WriteLine(@"# Another test extracted {0}", zipEntry.FileName);
            }
        }

        private static bool IsPersistent(string[] persistentFiles, string zipEntryFileName)
        {
            return persistentFiles != null && persistentFiles.Any(f => zipEntryFileName.Replace('\\', '/').Contains(f.Replace('\\', '/')));
        }

        private static bool IsPersistentDir(string[] persistentFiles, string zipEntryDirName)
        {
            return persistentFiles != null && persistentFiles.Any(f => f.Replace('\\', '/').Contains(zipEntryDirName.Replace('\\', '/')));
        }

        public static string ExtMzml
        {
            get
            {
                return ".mzML"; //DataSourceUtil.EXT_MZML; ** Tests rely on capitalization
            }
        }

        public static bool CanImportMz5
        {
            get
            {
                return false;    // TODO: mz5 leaks and increases total memory variance
            }
        }

        public static string ExtMz5
        {
            get { return CanImportMz5 ? DataSourceUtil.EXT_MZ5 : ExtMzml; }
        }

        public static bool CanImportThermoRaw
        {
            get
            {
                return AllowVendorReaders && CanReadThermoRaw;
            }
        }

        public static string ExtThermoRaw
        {
            get { return CanImportThermoRaw ? DataSourceUtil.EXT_THERMO_RAW.ToUpperInvariant() : ExtMzml; } // *** Case matters to ConsoleImportNonSRMFile
        }

        public static bool CanImportAgilentRaw
        {
            get
            {
                // return false to import mzML
                return AllowWindowsVendorReaders && MsDataFileImpl.IsReadSupported(READER_AGILENT);
            }
        }

        public static string ExtAbWiff
        {
            get { return CanImportAbWiff ? DataSourceUtil.EXT_WIFF : ExtMzml; }
        }

        public static bool CanImportAbWiff
        {
            get
            {
                // return false to import mzML
                return AllowWindowsVendorReaders && CanReadAbWiff;
            }
        }

        public static string ExtAbWiff2
        {
            get { return CanImportAbWiff2 ? DataSourceUtil.EXT_WIFF2 : ExtMzml; }
        }

        public static bool CanImportAbWiff2
        {
            get
            {
                // return false to import mzML
                return AllowWindowsVendorReaders && CanReadAbWiff;
            }
        }

        public static string ExtAgilentRaw
        {
            get { return CanImportAgilentRaw ? DataSourceUtil.EXT_AGILENT_BRUKER_D : ExtMzml; }
        }

        public static bool CanImportMobilionRaw
        {
            get
            {
                // return false to import mzML
                return Environment.Is64BitProcess && AllowWindowsVendorReaders && MsDataFileImpl.IsReadSupported(READER_MOBILION);
            }
        }

        public static string ExtMobilionRaw
        {
            get { return CanImportMobilionRaw ? DataSourceUtil.EXT_MOBILION_MBI : ExtMzml; }
        }

        public static bool CanImportShimadzuRaw
        {
            get
            {
                // return false to import mzML
                return OperatingSystem.IsWindows() && MsDataFileImpl.IsReadSupported(READER_SHIMADZU) && !CommonApplicationSettings.Offscreen;    // currently leaks to process heap, so avoid it during nightly tests when offscreen
            }
        }

        public static string ExtShimadzuRaw
        {
            get { return CanImportShimadzuRaw ? DataSourceUtil.EXT_SHIMADZU_RAW : ExtMzml; }
        }

        public static bool CanImportWatersRaw
        {
            get
            {
                // return false to import mzML
                return AllowVendorReaders && MsDataFileImpl.IsReadSupported(READER_WATERS);
            }
        }

        public static string ExtWatersRaw
        {
            get { return CanImportWatersRaw ? DataSourceUtil.EXT_WATERS_RAW : ExtMzml; }
        }

        public static bool IsDebugMode
        {
            get
            {
#if DEBUG
                return true;
#else
                return false;
#endif
            }
        }

        private static void CopyRecursively(string sourcePath, string destinationPath, bool overwrite)
        {
            Directory.CreateDirectory(destinationPath);
            foreach (string file in Directory.GetFiles(sourcePath))
            {
                string destinationFile = Path.Combine(destinationPath, Path.GetFileName(file));
                File.Copy(file, destinationFile, overwrite);
            }

            // Copy each subdirectory using recursion.
            foreach (string directory in Directory.GetDirectories(sourcePath))
            {
                string destinationDirectory = Path.Combine(destinationPath, Path.GetFileName(directory));
                CopyRecursively(directory, destinationDirectory, overwrite);
            }
        }
    }
}
