/*
 * Original author: Trevor Killeen <killeent .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2013 University of Washington - Seattle, WA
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
using Ionic.Crc;
using Ionic.Zip;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Properties;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace pwiz.Skyline.Model.Util
{
    public interface IAsynchronousDownloadClient : IDisposable
    {
        /// <summary>
        /// Downloads the file and throws on error or cancellation.
        /// </summary>
        void DownloadFileAsyncOrThrow(Uri address, string path);
    }
    
    public class MultiFileAsynchronousDownloadClient : IAsynchronousDownloadClient
    {
        // A download that fails in a way that may not happen again (see NetworkRequestException.IsTransient)
        // is retried this many times
        public const int MAX_DOWNLOAD_RETRIES = 3;
        private const int DOWNLOAD_RETRY_DELAY_MILLISECONDS = 1000;

        private readonly IProgressMonitor _progressMonitor;
        private IProgressStatus _progressStatus;


        /// <summary>
        /// The asynchronous download client links a webClient to a LongWaitBroker. It supports
        /// multiple asynchronous downloads, and updates the associated broker's progress value.
        /// </summary>
        /// <param name="waitBroker">The associated LongWaitBroker</param>
        /// <param name="files">The numbers of file this instance is expected to download. This
        /// is used to accurately update the broker's progress value</param>
        public MultiFileAsynchronousDownloadClient(IProgressMonitor waitBroker, int files)
        {
            _progressMonitor = waitBroker;
            _progressStatus = new ProgressStatus().ChangeSegments(0, files);
        }


        public void DownloadFileAsyncOrThrow(Uri address, string path)
        {
            var file = Regex.Match(address.AbsolutePath, @"[^/]*$");
            _progressStatus = _progressStatus.ChangeMessage(string.Format(UtilResources.MultiFileAsynchronousDownloadClient_DownloadFileAsync_Downloading__0_, file));
            _progressMonitor.UpdateProgress(_progressStatus);

            // Each attempt overwrites the file from the start
            for (int retry = 0; ; retry++)
            {
                try
                {
                    using var httpClient = new HttpClientWithProgress(_progressMonitor, _progressStatus);
                    httpClient.DownloadFile(address, path);
                    return;
                }
                catch (NetworkRequestException x) when (retry < MAX_DOWNLOAD_RETRIES && x.IsTransient() && !_progressMonitor.IsCanceled)
                {
                    DetailedTrace.WriteLine($@"Download of {address} failed, retry {retry + 1} of {MAX_DOWNLOAD_RETRIES}: {x.Message}");
                    Thread.Sleep(DOWNLOAD_RETRY_DELAY_MILLISECONDS);
                }
            }
        }
 
        #region IDisposable Members

        public void Dispose()
        {
            // nothing to dispose currently
        }

        #endregion
    }

    public struct FileDownloadInfo
    {
        /// <summary>
        /// The name of the file after downloading. For ZIP files (Unzip is true), the file will be deleted after unzipping.
        /// </summary>
        public string Filename;

        /// <summary>
        /// Optional distinctive name to use on the S3 test mirror and in the local download cache. Defaults
        /// to the DownloadUrl's last path segment. Set this for tools whose URL ends in a generic filename
        /// (e.g. GitHub "raw/.../latest.zip") so the mirrored copy and the cache entry don't collide with
        /// other tools. Include the extension (e.g. "MSAmanda-3.0.22.864.zip"). The original DownloadUrl is
        /// still used for direct/originalurls downloads; only the mirror URL and cache filename change.
        /// </summary>
        public string MirrorFilename;

        /// <summary>
        /// The path to download the file to, and to unzip if Unzip is true.
        /// </summary>
        public string InstallPath;

        /// <summary>
        /// If not null, the path to a file or directory which if present indicates the file has been installed.
        /// </summary>
        public string CheckInstalledPath;

        /// <summary>
        /// The online location of the file to download.
        /// </summary>
        public Uri DownloadUrl;

        /// <summary>
        /// If true, existing files will be overwritten (including during the unzip step).
        /// </summary>
        public bool OverwriteExisting;

        /// <summary>
        /// If true, the file must be a ZIP file and it will unzipped into InstallPath after downloading.
        /// </summary>
        public bool Unzip;
        
        /// <summary>
        /// The enum-based value for this kind of tool in the SearchTool system (that allows users to provide their own local versions of tools).
        /// </summary>
        public SearchToolType ToolType;

        /// <summary>
        /// The final path to the executable tool.
        /// </summary>
        public string ToolPath;

        /// <summary>
        /// Extra argument to pass to the tool's command-line.
        /// </summary>
        public string ToolExtraArgs;
    }

    public static class JavaDownloadInfo
    {
        static string JRE_FILENAME = @"jre-17.0.1";

        /// <summary>
        /// This custom OpenJDK JRE was created with https://justinmahar.github.io/easyjre/
        /// </summary>
        static Uri JRE_URL = new Uri($@"https://ci.skyline.ms/skyline_tool_testing_mirror/{JRE_FILENAME}.zip");
        public static string JavaDirectory => Path.Combine(ToolDescriptionHelpers.GetToolsDirectory(), JRE_FILENAME);
        public static string JavaBinary => Settings.Default.SearchToolList.GetToolPathOrDefault(SearchToolType.Java, Path.Combine(JavaDirectory, JRE_FILENAME, @"bin", @"java.exe"));
        public static string JavaExtraArgs => Settings.Default.SearchToolList.GetToolArgsOrDefault(SearchToolType.Java, DefaultJavaMaxHeap);

        // TODO: Try to find a pre-existing installation of Java instead of downloading: https://stackoverflow.com/questions/3038140/how-to-determine-windows-java-installation-location
        public static FileDownloadInfo[] FilesToDownload => new[]
        {
            new FileDownloadInfo
            {
                Filename = JRE_FILENAME, InstallPath = JavaDirectory, DownloadUrl = JRE_URL, OverwriteExisting = true, Unzip = true,
                ToolType = SearchToolType.Java, ToolPath = JavaBinary, ToolExtraArgs = JavaExtraArgs
            }
        }; // N.B. lazy evaluation so that JavaDirectory reflects current Tools directory, which may change from test to test

        public static string DefaultJavaMaxHeap => TryHelper.IsParallelClient ? JavaMaxHeapArg(8L * 1024 * 1024 * 1024) : JavaMaxHeapArg(2 * MemoryInfo.TotalBytes / 3);
        public static string JavaMaxHeapArg(long maxHeapBytes) => $@"-Xmx{maxHeapBytes / 1024 / 1024}M";
    }

    public static class Java8DownloadInfo
    {
        static string JRE_FILENAME = @"openlogic-openjdk-jre-8u342-b07-windows-x64";
        private static string JRE_SUBDIRECTORY = @"openlogic-openjdk-jre-8u342-b07-windows-64";

        /// <summary>
        /// This custom OpenJDK JRE was created with https://justinmahar.github.io/easyjre/
        /// </summary>
        static Uri JRE_URL = new Uri($@"https://ci.skyline.ms/skyline_tool_testing_mirror/{JRE_FILENAME}.zip");
        public static string JavaDirectory => Path.Combine(ToolDescriptionHelpers.GetToolsDirectory());
        public static string JavaBinary => Settings.Default.SearchToolList.GetToolPathOrDefault(SearchToolType.Java8, Path.Combine(JavaDirectory, JRE_SUBDIRECTORY, @"bin", @"java.exe"));
        public static string JavaExtraArgs => Settings.Default.SearchToolList.GetToolArgsOrDefault(SearchToolType.Java8, JavaDownloadInfo.JavaMaxHeapArg(2 * MemoryInfo.TotalBytes / 3));

        public static FileDownloadInfo[] FilesToDownload => new[]
        {
            new FileDownloadInfo
            {
                Filename = JRE_FILENAME, InstallPath = JavaDirectory, CheckInstalledPath = JavaBinary, DownloadUrl = JRE_URL, OverwriteExisting = true, Unzip = true,
                ToolType = SearchToolType.Java8, ToolPath = JavaBinary, ToolExtraArgs = JavaExtraArgs
            }
        }; // N.B. lazy evaluation so that JavaDirectory reflects current Tools directory, which may change from test to test
    }

    public static class SimpleFileDownloader
    {
        private static readonly string SKYLINE_TOOL_TESTING_MIRROR_URL = @"https://ci.skyline.ms/skyline_tool_testing_mirror";

        // The UI thread and a functional test's thread can both add a tool at once, and each
        // replaces the whole list, so an addition made between another's read and write would be lost
        private static readonly object _searchToolListLock = new object();

        private static void AddSearchTool(FileDownloadInfo requiredFile, bool onlyIfMissing)
        {
            lock (_searchToolListLock)
            {
                var searchTools = Settings.Default.SearchToolList;
                if (onlyIfMissing && searchTools.ContainsKey(requiredFile.ToolType))
                    return;
                Settings.Default.SearchToolList = searchTools.ChangeAdd(new SearchTool(requiredFile.ToolType,
                    requiredFile.ToolPath, requiredFile.ToolExtraArgs, requiredFile.InstallPath, true));
            }
        }

        public static bool FileAlreadyDownloaded(FileDownloadInfo requiredFile)
        {
            string requiredFilePath;
            if (requiredFile.CheckInstalledPath != null)
            {
                // Caller pinned the exact location to verify (e.g. version-specific
                // binary). Don't let the SearchToolList registry remap us to a sibling
                // install of the same ToolType — that's how a registered DIA-NN 2.5.0
                // entry would mask the absence of a freshly-requested 1.9.1.
                requiredFilePath = requiredFile.CheckInstalledPath;
            }
            else
            {
                requiredFilePath = requiredFile.Unzip
                    ? requiredFile.InstallPath
                    : Path.Combine(requiredFile.InstallPath, requiredFile.Filename);
                requiredFilePath = Settings.Default.SearchToolList.GetToolPathOrDefault(requiredFile.ToolType, requiredFilePath);
            }

            bool alreadyDownloaded = File.Exists(requiredFilePath) || Directory.Exists(requiredFilePath);

            if (!alreadyDownloaded)
                return false;
            
            AddSearchTool(requiredFile, true);
            return true;
        }

        public static IEnumerable<FileDownloadInfo> FilesNotAlreadyDownloaded(IEnumerable<FileDownloadInfo> requiredFiles)
        {
            return requiredFiles.Where(f => !FileAlreadyDownloaded(f));
        }

        public static IEnumerable<SearchTool> SearchToolsConfiguredButMissing(IEnumerable<FileDownloadInfo> requiredFiles)
        {
            foreach(var requiredFile in requiredFiles)
            {
                if (Settings.Default.SearchToolList.ContainsKey(requiredFile.ToolType))
                {
                    var searchTool = Settings.Default.SearchToolList[requiredFile.ToolType];
                    if (!searchTool.AutoInstalled && !File.Exists(searchTool.Path))
                        yield return searchTool;
                }
            }
        }

        private static void LogToConsole(string message)
        {
            if (TryHelper.RunningResharperAnalysis)
            {
                Trace.WriteLine(@"# (ReSharper Analysis Trace) " + message);
            }
            Console.WriteLine(@"# " + message); // Purposely using Console here
        }

        public static bool DownloadRequiredFiles(IEnumerable<FileDownloadInfo> filesToDownload, IProgressMonitor waitBroker)
        {
            var filesNotAlreadyDownloaded = FilesNotAlreadyDownloaded(filesToDownload).ToList();
            using (var client = new MultiFileAsynchronousDownloadClient(waitBroker, filesNotAlreadyDownloaded.Count))
            {
                Stopwatch downloadTimer = null;
                Stopwatch unzipTimer = null;
                if (ProgramContext.UnitTest)
                {
                    downloadTimer = new Stopwatch();
                    unzipTimer = new Stopwatch();
                }

                void addSearchToolsForRequiredFilesGroup(IEnumerable<FileDownloadInfo> requiredFiles)
                {
                    foreach(var requiredFile in requiredFiles)
                        AddSearchTool(requiredFile, false);
                }

                foreach (var requiredFileGroup in filesNotAlreadyDownloaded.GroupBy(f => f.Filename))
                {
                    var requiredFile = requiredFileGroup.First();
                    
                    // The name used on the S3 test mirror and in the local download cache. Defaults to the
                    // download URL's last path segment, but a tool whose URL ends in a generic name (e.g.
                    // GitHub "raw/.../latest.zip") sets MirrorFilename to something distinctive so it doesn't
                    // collide with other tools on the mirror or in the shared cache.
                    var mirrorFilename = requiredFile.MirrorFilename ?? requiredFile.DownloadUrl.Segments.Last();

                    // For testing, replace the whole URL with the Skyline tool testing mirror path on AWS.
                    var downloadUrl = requiredFile.DownloadUrl;
                    if (ProgramContext.UnitTest && !ProgramContext.UseOriginalURLs)
                        downloadUrl = new Uri($@"{SKYLINE_TOOL_TESTING_MIRROR_URL}/{mirrorFilename}");

                    var useCachedDownloads = ProgramContext.UnitTest; // Cache downloads in case of tests running in parallel
                    var destinationFilename = Path.Combine(requiredFile.InstallPath, requiredFile.Filename);
                    string downloadFilename = useCachedDownloads
                        ? Path.Combine(GetCachedDownloadsDirectory(), mirrorFilename) :
                        requiredFile.Unzip ? Path.GetTempFileName() : destinationFilename;

                    // Set when this download lost the race to publish to the shared cache
                    bool isUnpublishedDownload = false;
                    if (useCachedDownloads && File.Exists(downloadFilename))
                    {
                        LogToConsole($@"Using cached test data from {downloadUrl} in {downloadFilename} as {destinationFilename}...");
                        if (!requiredFile.Unzip)
                        {
                            TryHelper.TryTwice(() => File.Copy(downloadFilename, destinationFilename));
                        }
                        downloadTimer = null;
                    }
                    else
                    {
                        if (downloadTimer != null)
                        {
                            LogToConsole($@"Downloading test data file {downloadUrl} to {downloadFilename}...");
                            downloadTimer.Start();
                        }

                        using (var fileSaver = new FileSaver(downloadFilename))
                        {
                            client.DownloadFileAsyncOrThrow(downloadUrl, fileSaver.SafeName);
                            try
                            {
                                fileSaver.Commit();
                            }
                            catch (IOException) when (useCachedDownloads)
                            {
                                // Tests running in parallel share the download cache, and another one
                                // downloaded this file while this one did. The failed rename is what
                                // says so, and is the only thing that can: a parallel test worker in a
                                // container goes on being told a file is not there for about 5 seconds
                                // after another worker creates it, so asking whether the cached file
                                // exists, or how big it is, gets a stale answer. This test installs
                                // from the copy it downloaded, which it can see, and leaves the cache
                                // to the worker that got there first.
                                string unpublishedFilename = Path.GetTempFileName();
                                File.Move(fileSaver.SafeName, unpublishedFilename, true);
                                downloadFilename = unpublishedFilename;
                                isUnpublishedDownload = true;
                            }
                        }

                        if (downloadTimer != null)
                        {
                            downloadTimer.Stop();
                            LogToConsole($@"Done downloading test data file {downloadUrl} to {downloadFilename}");
                        }
                    }

                    if (!requiredFile.Unzip)
                    {
                        if (useCachedDownloads && !File.Exists(destinationFilename))
                            File.Copy(downloadFilename, destinationFilename);
                        if (isUnpublishedDownload)
                            FileEx.SafeDelete(downloadFilename);
                        addSearchToolsForRequiredFilesGroup(requiredFileGroup);
                        continue;
                    }

                    if (unzipTimer != null)
                    {
                        LogToConsole($@"Unzipping test data file {Path.GetFileName(downloadFilename)} to {requiredFile.InstallPath}...");
                        unzipTimer.Start();
                    }

                    Directory.CreateDirectory(requiredFile.InstallPath);
                    try
                    {
                        var installPath = requiredFile.InstallPath;
                        var overwrite = requiredFile.OverwriteExisting;
                        TryHelper.Try<Exception>(() => ExtractChangedFiles(downloadFilename, installPath, overwrite),
                            4, 1000);
                    }
                    catch (Exception x) when (x is UnauthorizedAccessException || x is IOException)
                    {
                        // Still locked after retrying. "Access to the path is denied" on its own cannot
                        // be acted on, so name whatever is holding the file.
                        // Only Windows can say which process holds a file
                        var described = OperatingSystem.IsWindows()
                            ? FileLockingProcessFinder.ToFileLockingException(x, requiredFile.InstallPath)
                            : x;
                        if (ReferenceEquals(described, x))
                            throw;  // Nothing to add, so keep the original stack trace
                        throw described;
                    }

                    if (unzipTimer != null)
                    {
                        unzipTimer.Stop();

                        LogToConsole($@"Done unzipping test data file {Path.GetFileName(downloadFilename)} to {requiredFile.InstallPath}...");
                    }

                    if (!useCachedDownloads || isUnpublishedDownload)
                    {
                        FileEx.SafeDelete(downloadFilename);
                    }
                    addSearchToolsForRequiredFilesGroup(requiredFileGroup);
                }

                if (downloadTimer != null)
                {
                    LogToConsole($@"Total download time {downloadTimer.ElapsedMilliseconds / 1000.0:F2} sec ");
                }

                if (unzipTimer != null)
                {
                    LogToConsole($@"Total unzip time {unzipTimer.ElapsedMilliseconds / 1000.0:F2} sec ");
                }
            }
            return true;
        }

        public static string GetCachedDownloadsDirectory()
        {
            return Path.Combine(ToolDescriptionHelpers.GetSkylineInstallationPath(), @"CachedDownloadsForTests");
        }

        /// <summary>
        /// Extracts an archive, leaving alone any file that already matches the archive's size and
        /// CRC.
        /// <para>These archives hold version-pinned tool executables and the MSVC runtime DLLs beside
        /// them, so re-extracting rewrites files that are already byte for byte correct. That is not
        /// merely wasteful: overwriting renames the existing file aside and deletes it, and Windows
        /// lets a DLL that some process has LOADED be renamed but never deleted. A tool process
        /// launched out of this directory - crux or comet, which load their neighbours - therefore
        /// made every re-extraction fail with nothing but "access to the path is denied", on a file
        /// that did not need replacing at all. Skipping what already matches removes the collision
        /// rather than racing it.</para>
        /// </summary>
        private static void ExtractChangedFiles(string zipPath, string installPath, bool overwriteExisting)
        {
            var existingAction = overwriteExisting
                ? ExtractExistingFileAction.OverwriteSilently
                : ExtractExistingFileAction.DoNotOverwrite;
            using (var zipFile = new ZipFile(zipPath))
            {
                foreach (var entry in zipFile.Entries)
                {
                    if (!entry.IsDirectory && IsAlreadyExtracted(entry, installPath))
                        continue;
                    entry.Extract(installPath, existingAction);
                }
            }
        }

        private static bool IsAlreadyExtracted(ZipEntry entry, string installPath)
        {
            var destination = Path.Combine(installPath, entry.FileName.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(destination) || new FileInfo(destination).Length != entry.UncompressedSize)
                return false;
            // Length alone is not enough to call a file already extracted. A rebuilt binary
            // republished at the same version, or a partially written file from an interrupted
            // extraction that happened to reach full length, would both be skipped forever, since
            // nothing here ever repairs the install directory. The archive carries a CRC for
            // exactly this comparison, and reading the file takes no write lock on it.
            // A file that cannot be read is not a file that can be called already extracted. Reading
            // takes no write lock, but it still fails when something else holds the file exclusively -
            // which is the very situation this extraction path exists to survive. Answering "not
            // extracted" sends it down the normal extraction route, which reports a locked file
            // properly, instead of aborting the whole install from a check that was only an optimization.
            try
            {
                return GetFileCrc(destination) == entry.Crc;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static int GetFileCrc(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var crcStream = new CrcCalculatorStream(stream))
            {
                crcStream.CopyTo(Stream.Null);
                return crcStream.Crc;
            }
        }
    }

    public interface ISkylineProcessRunnerWrapper
    {
        /// <summary>
        /// Wrapper interface for the NamedPipeProcessRunner class
        /// </summary>
        int RunProcess(string arguments, bool runAsAdministrator, TextWriter writer, bool createNoWindow = false, CancellationToken cancellationToken = default);
    }

    public class SkylineProcessRunnerWrapper : ISkylineProcessRunnerWrapper
    {
        public int RunProcess(string arguments, bool runAsAdministrator, TextWriter writer, bool createNoWindow = false, CancellationToken cancellationToken = default)
        {
            return SkylineProcessRunner.RunProcess(arguments, runAsAdministrator, writer, createNoWindow, cancellationToken);
        }
    }

    // The test Named PipeProcess Runner allows us to simulate running NamedPipeProcessRunner.exe
    // by specifying its return code and whether the pipe connected or not

    /// <summary>
    /// The IProcessRunner serves as a wrapper class for running a process synchronously
    /// </summary>
    public interface IRunProcess
    {
        /// <summary>
        /// Returns the exit code that results from running a process
        /// </summary>
        int RunProcess(Process process);
    }

    public class SynchronousRunProcess : IRunProcess
    {
        public int RunProcess(Process process)
        {
            process.Start();
            process.WaitForExit();
            return process.ExitCode;
        }
    }
}
