/*
 * Original author: Brian Pratt <bspratt .at. proteinms.net>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using pwiz.Common.SystemUtil;
using pwiz.Common.SystemUtil.PInvoke;
using pwiz.CommonMsData;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// Reads a raw data file front to back on a low-priority thread, staying a fixed window ahead of the
    /// spectrum reader's position, so the pages the vendor reader asks for are already in the operating
    /// system's file cache. Vendor readers often touch a file in an order that makes a hard drive seek for
    /// nearly every spectrum, while a sequential read runs at the drive's full speed. The bytes read are
    /// discarded; only the cache is affected. Network paths are read the same way, since a scattered read
    /// over a network costs a round trip per request, but only from a server that offers SMB leasing:
    /// without it, the reader gets none of the prefetched pages and each byte crosses the network twice.
    ///
    /// Only files a vendor format is known to keep its spectra in are read, found by name (see
    /// <see cref="GetPrefetchFilePaths"/>). Of those, the largest is read along with any other at least a
    /// quarter its size, for example the functions of a Waters MSe acquisition, which are read side by side.
    /// Several files are read in turn, one chunk at a time, from a single thread.
    ///
    /// The position in each file is estimated as the fraction of spectra read so far, which assumes spectra
    /// are stored roughly in acquisition order and that the files hold a single sample. Any failure stops
    /// the prefetch without affecting the import.
    ///
    /// With a <see cref="ResultsFileHasher"/>, the bytes read are also hashed, so nothing is skipped.
    /// </summary>
    public sealed class RawFilePrefetcher : IDisposable
    {
        private const int CHUNK_SIZE = 1024 * 1024;
        public const long WINDOW_BYTES = 256L * 1024 * 1024;   // How far ahead of the reader to read
        private const int WAIT_TIMEOUT_MS = 200;
        private const int DISPOSE_JOIN_TIMEOUT_MS = 1000;
        private const int MIN_FRACTION_OF_LARGEST = 4;  // Other files at least 1/4 the size of the largest

        // Formats read through the reading library's own index rather than from front to back, which get
        // no prefetch. A Mobilion .mbi is an HDF5 file: opening it walks HDF5's internal index and reads the
        // data in small pieces (a 107 MB file took about 41,000 reads averaging 2.5 KB), and the open costs
        // as much time as reading all the spectra afterward. The prefetch starts only after the reader has
        // opened the file, so that a reader that does not share its files simply gets no prefetch, which
        // leaves it too late to help: measured on a hard drive, an NVMe drive and a network share, it saved
        // nothing while reading every file a second time. The .mz5 and .mzMLb formats are also HDF5, and
        // .uimf is a SQLite database read through its indexes, so they are excluded for the same reason
        // without having been measured.
        private static readonly string[] INDEXED_FILE_EXTENSIONS =
        {
            DataSourceUtil.EXT_MOBILION_MBI, DataSourceUtil.EXT_MZ5, DataSourceUtil.EXT_MZMLB, DataSourceUtil.EXT_UIMF
        };
        // The position estimate was measured as far as 17% of a Thermo file, and 300 MB of a 4.6 GB Waters
        // function file, ahead of the reader, so the larger of the window and a quarter of the file is read
        // behind it
        private const int TRAILING_FRACTION_OF_FILE = 4;

        // The files inside a data directory that hold its spectra, relative to the directory: the functions
        // of a Waters .raw, and the spectrum files of a Bruker or Agilent .d
        private const string WATERS_DATA_FILES = @"_FUNC*.DAT";
        private const string WATERS_MOBILITY_DATA_FILES = @"_FUNC*.CDT";
        private static readonly string[] BRUKER_DATA_FILES = { @"analysis.baf", @"analysis.tdf_bin", @"analysis.tsf_bin" };
        private static readonly string AGILENT_PROFILE_DATA_FILE = Path.Combine(@"AcqData", @"MSProfile.bin");
        private static readonly string AGILENT_PEAK_DATA_FILE = Path.Combine(@"AcqData", @"MSPeak.bin");

        private readonly string _dataPath;
        private readonly int _spectrumCount;
        private readonly bool? _centroidedMs1;
        private readonly bool? _centroidedMs2;
        private readonly ResultsFileHasher _hasher;
        private readonly object _lock = new object();
        private Thread _thread;
        private int _spectrumIndex = -1;
        private int _waiting;
        private bool _stopped;
        private long _bytesRead;

        /// <summary>
        /// Starts a prefetch of a data source, or returns null when there is nothing to do or it cannot start.
        /// Which MS levels are read, and whether centroided, decides which files some formats read them from.
        /// </summary>
        /// <param name="dataPath">The data source</param>
        /// <param name="spectrumCount">The number of spectra in the source, for the reader's position</param>
        /// <param name="centroidedMs1">Whether vendor centroided MS1 spectra are read, or null if MS1 spectra are not read</param>
        /// <param name="centroidedMs2">Whether vendor centroided MS/MS spectra are read, or null if MS/MS spectra are not read</param>
        /// <param name="hasher">Hashes the files, or null if their hashes are not needed</param>
        public static RawFilePrefetcher Create(string dataPath, int spectrumCount, bool? centroidedMs1, bool? centroidedMs2,
            ResultsFileHasher hasher = null)
        {
            try
            {
                if (spectrumCount <= 0 || string.IsNullOrEmpty(dataPath))
                    return null;
                var prefetcher = new RawFilePrefetcher(dataPath, spectrumCount, centroidedMs1, centroidedMs2, hasher);
                prefetcher.Start();
                return prefetcher;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Returns the files to read for a data source: only files a vendor format is known to keep its
        /// spectra in, found by name, so that nothing else a user or Skyline has put beside or inside the
        /// data (a partial cache .raw.skyd, an archive, a converted copy) is ever read. A source that is a
        /// file is read together with the .wiff.scan file beside a Sciex .wiff. A source that is a
        /// directory is read only when it is a Waters .raw or an Agilent or Bruker .d; any other directory
        /// gets no prefetch, nor do formats read through an index (<see cref="INDEXED_FILE_EXTENSIONS"/>).
        /// Of a file and its .wiff.scan, or of Waters functions, those too small to hold much of the spectra
        /// are dropped; Agilent and Bruker files are kept by what the reader reads.
        /// </summary>
        /// <param name="dataPath">The data source</param>
        /// <param name="centroidedMs1">Whether vendor centroided MS1 spectra are read, or null if MS1 spectra are not read</param>
        /// <param name="centroidedMs2">Whether vendor centroided MS/MS spectra are read, or null if MS/MS spectra are not read</param>
        public static string[] GetPrefetchFilePaths(string dataPath, bool? centroidedMs1, bool? centroidedMs2)
        {
            string extension = Path.GetExtension(dataPath);
            if (INDEXED_FILE_EXTENSIONS.Any(ext => IsExtension(extension, ext)))
                return Array.Empty<string>();
            IEnumerable<FileInfo> files;
            if (File.Exists(dataPath))
            {
                var fileList = new List<FileInfo> { new FileInfo(dataPath) };
                if (IsExtension(extension, DataSourceUtil.EXT_WIFF))
                    fileList.Add(new FileInfo(Path.ChangeExtension(dataPath, null) + DataSourceUtil.EXT_WIFF_SCAN));
                files = KeepLargest(fileList.Where(f => f.Exists));
            }
            else if (Directory.Exists(dataPath) && IsExtension(extension, DataSourceUtil.EXT_WATERS_RAW))
            {
                // The functions that hold the spectra, and not small ones such as a lockmass function
                files = KeepLargest(GetWatersDataFiles(dataPath));
            }
            else if (Directory.Exists(dataPath) && IsExtension(extension, DataSourceUtil.EXT_AGILENT_BRUKER_D))
            {
                // Chosen by what the reader reads rather than by size: an Agilent peak file is normally far
                // smaller than the profile file, and both are read when one MS level is centroided and the
                // other is not
                files = GetDataFiles(dataPath, BRUKER_DATA_FILES)
                    .Concat(GetAgilentDataFiles(dataPath, centroidedMs1, centroidedMs2))
                    .OrderByDescending(f => f.Length);
            }
            else
            {
                return Array.Empty<string>();
            }
            return files.Select(f => f.FullName).ToArray();
        }

        /// <summary>
        /// Returns the largest of the given files and any others at least a fraction of its size, largest
        /// first, dropping files too small to hold much of the spectra.
        /// </summary>
        private static IEnumerable<FileInfo> KeepLargest(IEnumerable<FileInfo> candidates)
        {
            var files = candidates.OrderByDescending(f => f.Length).ToArray();
            if (files.Length == 0)
                return files;
            long minLength = files[0].Length / MIN_FRACTION_OF_LARGEST;
            return files.Where(f => f.Length >= minLength);
        }

        /// <summary>
        /// Returns the function files of a Waters .raw directory. A function with ion mobility data is read
        /// from its .CDT file, which the reader uses instead of the function's .DAT file.
        /// </summary>
        private static IEnumerable<FileInfo> GetWatersDataFiles(string dataPath)
        {
            var mobilityFiles = GetDataFiles(dataPath, new[] { WATERS_MOBILITY_DATA_FILES }).ToArray();
            var mobilityFunctions = new HashSet<string>(
                mobilityFiles.Select(f => Path.GetFileNameWithoutExtension(f.Name)), StringComparer.OrdinalIgnoreCase);
            var scanFiles = GetDataFiles(dataPath, new[] { WATERS_DATA_FILES })
                .Where(f => !mobilityFunctions.Contains(Path.GetFileNameWithoutExtension(f.Name)));
            return mobilityFiles.Concat(scanFiles);
        }

        /// <summary>
        /// Returns the spectrum files of an Agilent .d, which keeps profile and centroided (peak) spectra in
        /// separate files. Like the reader, an MS level is read from the profile file when there is one and
        /// centroided spectra are not requested for that level, and from the peak file otherwise. A level
        /// that is not read at all, such as MS/MS when only MS1 is extracted, needs neither.
        /// </summary>
        private static IEnumerable<FileInfo> GetAgilentDataFiles(string dataPath, bool? centroidedMs1, bool? centroidedMs2)
        {
            var profileFile = new FileInfo(Path.Combine(dataPath, AGILENT_PROFILE_DATA_FILE));
            var peakFile = new FileInfo(Path.Combine(dataPath, AGILENT_PEAK_DATA_FILE));
            bool readsProfile = centroidedMs1 == false || centroidedMs2 == false;
            bool readsPeaks = centroidedMs1 == true || centroidedMs2 == true;
            if (profileFile.Exists && readsProfile)
                yield return profileFile;
            if (peakFile.Exists && (readsPeaks || (readsProfile && !profileFile.Exists)))
                yield return peakFile;
        }

        private static bool IsExtension(string extension, string expected)
        {
            return string.Equals(extension, expected, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Returns the files in a data directory matching the given patterns, each searched for only in the
        /// one subdirectory it names, never recursively.
        /// </summary>
        private static IEnumerable<FileInfo> GetDataFiles(string dataPath, IEnumerable<string> relativePatterns)
        {
            foreach (var pattern in relativePatterns)
            {
                var directory = new DirectoryInfo(Path.Combine(dataPath, Path.GetDirectoryName(pattern) ?? string.Empty));
                if (!directory.Exists)
                    continue;
                // Ignoring case on every file system: instruments name these files on Windows, in either
                // case (Waters writes _FUNC001.DAT beside _func001.cdt)
                var options = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, RecurseSubdirectories = false };
                foreach (var file in directory.EnumerateFiles(Path.GetFileName(pattern), options))
                    yield return file;
            }
        }

        private RawFilePrefetcher(string dataPath, int spectrumCount, bool? centroidedMs1, bool? centroidedMs2, ResultsFileHasher hasher)
        {
            _dataPath = dataPath;
            _spectrumCount = spectrumCount;
            _centroidedMs1 = centroidedMs1;
            _centroidedMs2 = centroidedMs2;
            _hasher = hasher;
        }

        private void Start()
        {
            // Background from the start, so it never holds the process open, and below normal priority, so
            // it yields the CPU to the import's own threads. Thread priority does not lower I/O priority: its
            // reads share the disk with the reader's, which is the point, and the measured imports were
            // never slower for it.
            _thread = new Thread(() => CommonActionUtil.RunNow(Run, @"Raw file prefetch"))
            {
                IsBackground = true,
                Priority = ThreadPriority.BelowNormal
            };
            _thread.Start();
        }

        /// <summary>
        /// Tells the prefetcher which spectrum the reader is about to read. Cheap enough to call for every
        /// spectrum: it only signals the prefetch thread when that thread is waiting.
        /// </summary>
        public void ReadingSpectrum(int spectrumIndex)
        {
            if (spectrumIndex <= Volatile.Read(ref _spectrumIndex))
                return;
            // A full fence between publishing the position and checking for a waiting thread
            Interlocked.Exchange(ref _spectrumIndex, spectrumIndex);
            if (Volatile.Read(ref _waiting) != 0)
            {
                lock (_lock)
                {
                    Monitor.Pulse(_lock);
                }
            }
        }

        /// <summary>
        /// The number of bytes the prefetch has read so far.
        /// </summary>
        public long BytesRead
        {
            get { return Interlocked.Read(ref _bytesRead); }
        }

        /// <summary>
        /// Stops the prefetch and waits up to a second for its thread to finish the read in progress and
        /// close the files, so that a caller that moves or deletes the data right after the import normally
        /// finds no handles left open. A single read that takes longer, as on a very slow network share,
        /// can leave the files open a little past the return.
        /// </summary>
        public void Dispose()
        {
            lock (_lock)
            {
                _stopped = true;
                Monitor.Pulse(_lock);
            }
            _thread?.Join(DISPOSE_JOIN_TIMEOUT_MS);
        }

        private void Run()
        {
            var files = new List<PrefetchFile>();
            try
            {
                // Pages the reader cannot get from the cache would only cross the network twice. The folder
                // holding the data is checked once, because opening a data file with sharing different from
                // the reader's can itself keep the reader's pages out of the cache. Other operating systems
                // always share the page cache between handles.
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) &&
                    !Kernel32.SharesPageCache(Path.GetDirectoryName(_dataPath)))
                    return;
                // Listing a directory's files happens here rather than on the import thread
                foreach (var filePath in GetPrefetchFilePaths(_dataPath, _centroidedMs1, _centroidedMs2))
                {
                    if (Volatile.Read(ref _stopped))
                        return;
                    // A file that cannot be opened, for example because the vendor reader holds it without
                    // sharing it, is simply not prefetched
                    var file = PrefetchFile.TryOpen(filePath);
                    if (file != null)
                        files.Add(file);
                }
                var buffer = new byte[CHUNK_SIZE];
                while (files.Any(f => !f.IsDone))
                {
                    if (Volatile.Read(ref _stopped))
                        return;
                    // One chunk from each file that is behind its target, so the files advance together
                    bool readAny = false;
                    foreach (var file in files)
                    {
                        // Skip ahead when the reader is far past the prefetch, for example after it skips
                        // the part of a run outside the retention time range of interest. The reader's
                        // position is only an estimate, and it runs ahead of the reader when the spectra
                        // so far are smaller than the file's average, as at the sparse start of a gradient,
                        // so a margin behind it is still read. A hash needs every byte in order, so then
                        // nothing is skipped.
                        long readerOffset = GetReaderOffset(file);
                        long trailingOffset = readerOffset - Math.Max(WINDOW_BYTES, file.Length / TRAILING_FRACTION_OF_FILE);
                        if (_hasher == null && file.Position < trailingOffset)
                            file.SeekTo(trailingOffset);
                        long target = Math.Min(file.Length, readerOffset + WINDOW_BYTES);
                        if (file.Position < target)
                        {
                            int count = (int)Math.Min(CHUNK_SIZE, target - file.Position);
                            long position = file.Position;
                            int read = file.Read(buffer, count);
                            _hasher?.Append(file.FilePath, position, buffer, read);
                            Interlocked.Add(ref _bytesRead, count);
                            readAny = true;
                        }
                    }
                    if (readAny)
                        continue;
                    lock (_lock)
                    {
                        if (_stopped)
                            return;
                        Interlocked.Exchange(ref _waiting, 1);
                        // Recheck after publishing the wait, so a position update is not missed
                        if (files.All(f => f.Position >= Math.Min(f.Length, GetReaderOffset(f) + WINDOW_BYTES)))
                            Monitor.Wait(_lock, WAIT_TIMEOUT_MS);
                        Volatile.Write(ref _waiting, 0);
                    }
                }
            }
            catch (Exception)
            {
                // The prefetch only warms the file cache, so a failure is never reported
            }
            finally
            {
                foreach (var file in files)
                    file.Dispose();
            }
        }

        private long GetReaderOffset(PrefetchFile file)
        {
            int spectrumIndex = Volatile.Read(ref _spectrumIndex);
            return Math.Min(file.Length, (long)(file.Length * ((double)Math.Max(0, spectrumIndex) / _spectrumCount)));
        }

        private sealed class PrefetchFile : IDisposable
        {
            private readonly FileStream _stream;

            /// <summary>
            /// Opens a file for prefetching, sharing it fully with the reader, or returns null when it
            /// cannot be opened.
            /// </summary>
            public static PrefetchFile TryOpen(string filePath)
            {
                FileStream stream = null;
                try
                {
                    // Consider: FileOptions.None instead of FileOptions.SequentialScan. Under memory pressure,
                    // SequentialScan makes the operating system less likely to keep the pages in memory until
                    // the reader gets to them.
                    stream = new FileStream(filePath, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
                    return new PrefetchFile(filePath, stream, stream.Length);
                }
                catch (Exception)
                {
                    stream?.Dispose();
                    return null;
                }
            }

            private PrefetchFile(string filePath, FileStream stream, long length)
            {
                FilePath = filePath;
                _stream = stream;
                Length = length;
            }

            public string FilePath { get; }
            public long Length { get; }
            public long Position { get; private set; }
            public bool IsDone { get { return Position >= Length; } }

            public void SeekTo(long position)
            {
                Position = _stream.Seek(position, SeekOrigin.Begin);
            }

            public int Read(byte[] buffer, int count)
            {
                int read = _stream.Read(buffer, 0, count);
                // A file that ends early is finished
                Position = read > 0 ? Position + read : Length;
                return read;
            }

            public void Dispose()
            {
                _stream.Dispose();
            }
        }
    }
}
