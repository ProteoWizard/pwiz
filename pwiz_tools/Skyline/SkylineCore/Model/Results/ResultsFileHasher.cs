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
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using pwiz.Common.Collections;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// Calculates the SHA-256 hashes of a mass spectrometry data file while results are imported from it, for the
    /// audit log. A <see cref="RawFilePrefetcher"/> passes along what it reads, and <see cref="Finish"/> reads the
    /// rest, which can be everything, because many imports have no prefetch and it stops when the import has
    /// what it needs.
    /// </summary>
    public sealed class ResultsFileHasher
    {
        private const int BUFFER_SIZE = 1024 * 1024;

        /// <summary>
        /// The hashes of files that this process imported, by path. The document gets them later, when it gets
        /// the results.
        /// </summary>
        private static readonly Dictionary<string, FinishedFile> FINISHED = new Dictionary<string, FinishedFile>();
        /// <summary>
        /// Held while hashing a file with many samples, so that samples imported at the same time do not each hash it.
        /// </summary>
        private static readonly object MULTI_SAMPLE_LOCK = new object();

        private readonly MsDataFilePath _dataFile;
        private readonly Dictionary<string, PartialHash> _partialHashes = new Dictionary<string, PartialHash>();
        private bool _finishing;

        /// <summary>
        /// Returns null if the document's settings do not say to hash results files, or the data is not in a file.
        /// </summary>
        public static ResultsFileHasher Create(SrmDocument document, MsDataFileUri dataFile)
        {
            return document.Settings.DataSettings.AuditLogSettings?.HashResultsFiles == true &&
                   dataFile is MsDataFilePath msDataFilePath
                ? new ResultsFileHasher(msDataFilePath)
                : null;
        }

        public ResultsFileHasher(MsDataFilePath dataFile)
        {
            _dataFile = dataFile;
        }

        /// <summary>
        /// Adds bytes that were read from one of the files. Ignored unless they follow the ones already added.
        /// </summary>
        public void Append(string path, long position, byte[] buffer, int count)
        {
            lock (_partialHashes)
            {
                if (_finishing)
                    return;
                path = Path.GetFullPath(path);
                if (!_partialHashes.TryGetValue(path, out var partialHash))
                {
                    if (position != 0)
                        return;
                    partialHash = new PartialHash(path);
                    _partialHashes.Add(path, partialHash);
                }
                if (partialHash.Position == position)
                    partialHash.Append(buffer, count);
            }
        }

        /// <summary>
        /// Reads whatever has not been hashed yet, and remembers the hashes for <see cref="GetHashes"/>.
        /// </summary>
        /// <param name="fileWriteTime">The modified time that the results have for the data file</param>
        /// <param name="cancellationToken">Stops the reading</param>
        public void Finish(DateTime? fileWriteTime, CancellationToken cancellationToken)
        {
            lock (_partialHashes)
            {
                _finishing = true;
            }

            try
            {
                if (_dataFile.GetSampleIndex() < 0)
                {
                    HashFiles(fileWriteTime, cancellationToken);
                    return;
                }
                lock (MULTI_SAMPLE_LOCK)
                {
                    if (FindFinished(_dataFile, fileWriteTime) == null)
                        HashFiles(fileWriteTime, cancellationToken);
                }
            }
            finally
            {
                foreach (var partialHash in _partialHashes.Values)
                    partialHash.Dispose();
                _partialHashes.Clear();
            }
        }

        private void HashFiles(DateTime? fileWriteTime, CancellationToken cancellationToken)
        {
            var hashes = ImmutableList.ValueOf(DataSourceUtil.GetCompanionFiles(_dataFile.FilePath)
                .Select(path => HashFileOrDirectory(path, cancellationToken)));
            lock (FINISHED)
            {
                FINISHED[_dataFile.FilePath] = new FinishedFile(fileWriteTime, hashes);
            }
        }

        /// <summary>
        /// Returns the hash of a data file that results were imported from, and of any file that goes with it.
        /// Hashes it now if this process did not import it, which happens when Skyline exited after importing it
        /// but before the document got the results, or another process imported it. Returns null if it is no
        /// longer the file that was imported, or cannot be read.
        /// </summary>
        public static IList<ResultsFileHash> GetHashes(ChromFileInfo chromFileInfo, CancellationToken cancellationToken)
        {
            if (!(chromFileInfo.FilePath is MsDataFilePath dataFile))
                return null;
            var hashes = FindFinished(dataFile, chromFileInfo.FileWriteTime);
            if (hashes != null)
                return hashes;
            try
            {
                if (!Equals(dataFile.GetFileLastWriteTime(), chromFileInfo.FileWriteTime))
                    return null;
                new ResultsFileHasher(dataFile).Finish(chromFileInfo.FileWriteTime, cancellationToken);
                return FindFinished(dataFile, chromFileInfo.FileWriteTime);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static IList<ResultsFileHash> FindFinished(MsDataFilePath dataFile, DateTime? fileWriteTime)
        {
            lock (FINISHED)
            {
                return FINISHED.TryGetValue(dataFile.FilePath, out var finishedFile) && Equals(finishedFile.FileWriteTime, fileWriteTime)
                    ? finishedFile.Hashes
                    : null;
            }
        }

        /// <summary>
        /// The hash of a directory is the hash of what "sha256sum" writes for the files in it, in ordinal order
        /// of their paths relative to the directory, so that it can be checked without Skyline.
        /// </summary>
        private ResultsFileHash HashFileOrDirectory(string path, CancellationToken cancellationToken)
        {
            if (!Directory.Exists(path))
                return HashFile(path, cancellationToken);

            long totalSize = 0;
            var lines = new StringBuilder();
            var containedFiles = new List<ResultsFileHash>();
            foreach (var name in Directory.EnumerateFiles(path, @"*", SearchOption.AllDirectories)
                         .Select(file => Path.GetRelativePath(path, file).Replace('\\', '/'))
                         .OrderBy(name => name, StringComparer.Ordinal))
            {
                var fileHash = HashFile(Path.Combine(path, name), cancellationToken);
                totalSize += fileHash.Size;
                containedFiles.Add(new ResultsFileHash(name, fileHash.Size, fileHash.Sha256));
                lines.Append(Convert.ToHexString(fileHash.Sha256).ToLowerInvariant()).Append(@"  ").Append(name).Append('\n');
            }
            return new ResultsFileHash(path, totalSize, SHA256.HashData(Encoding.UTF8.GetBytes(lines.ToString())),
                containedFiles);
        }

        private ResultsFileHash HashFile(string path, CancellationToken cancellationToken)
        {
            var fullPath = Path.GetFullPath(path);
            if (!_partialHashes.TryGetValue(fullPath, out var partialHash) || !partialHash.IsCurrent)
            {
                partialHash?.Dispose();
                _partialHashes[fullPath] = partialHash = new PartialHash(fullPath);
            }

            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Seek(partialHash.Position, SeekOrigin.Begin);
            var buffer = new byte[BUFFER_SIZE];
            int count;
            while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                partialHash.Append(buffer, count);
            }
            return new ResultsFileHash(path, partialHash.Position, partialHash.GetHash());
        }

        private sealed class FinishedFile
        {
            public FinishedFile(DateTime? fileWriteTime, IList<ResultsFileHash> hashes)
            {
                FileWriteTime = fileWriteTime;
                Hashes = hashes;
            }

            public DateTime? FileWriteTime { get; }
            public IList<ResultsFileHash> Hashes { get; }
        }

        /// <summary>
        /// The hash of the start of a file.
        /// </summary>
        private sealed class PartialHash : IDisposable
        {
            private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            private readonly string _path;
            private readonly DateTime _lastWriteTimeUtc;

            public PartialHash(string path)
            {
                _path = path;
                _lastWriteTimeUtc = File.GetLastWriteTimeUtc(path);
            }

            public long Position { get; private set; }

            public bool IsCurrent
            {
                get { return File.GetLastWriteTimeUtc(_path) == _lastWriteTimeUtc; }
            }

            public void Append(byte[] buffer, int count)
            {
                _hash.AppendData(buffer, 0, count);
                Position += count;
            }

            public byte[] GetHash()
            {
                return _hash.GetHashAndReset();
            }

            public void Dispose()
            {
                _hash.Dispose();
            }
        }
    }

    /// <summary>
    /// The SHA-256 hash of a file, or of a directory that a mass spectrometer wrote.
    /// </summary>
    public class ResultsFileHash
    {
        public ResultsFileHash(string path, long size, byte[] sha256, IEnumerable<ResultsFileHash> containedFiles = null)
        {
            Path = path;
            Size = size;
            Sha256 = sha256;
            ContainedFiles = ImmutableList.ValueOfOrEmpty(containedFiles);
        }

        public string Path { get; }
        public long Size { get; }
        public byte[] Sha256 { get; }

        /// <summary>
        /// The files in a directory, whose paths are relative to it and have forward slashes.
        /// </summary>
        public IList<ResultsFileHash> ContainedFiles { get; }
    }
}
