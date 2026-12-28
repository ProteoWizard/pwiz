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
using pwiz.Common.Collections;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.AuditLog
{
    /// <summary>
    /// A file that a change to the document read, such as a FASTA file. Skyline keeps a copy of it in
    /// a folder beside the document, unless the document's settings say not to, and the audit log entry has
    /// the hash of its contents. All of the documents in a directory share the folder, so nothing in it can
    /// be deleted or replaced just because one document does not need it.
    /// </summary>
    public class AuditLogFile
    {
        public const string XML_ROOT = "file";
        private const string XML_CONTAINED_FILE = "contained_file";
        public const string FOLDER_NAME = "AuditLogFiles";
        private const string NEUTRAL_SUFFIX = @"_";
        private const int HASH_PREFIX_LENGTH = 16;
        /// <summary>
        /// Leaves room for a full hash and a suffix within the 255 characters that a file name can have.
        /// </summary>
        private const int MAX_NAME_LENGTH = 100;
        private const long BYTES_PER_MEGABYTE = 1024 * 1024;

        /// <summary>
        /// Files found by their extension in a .sky.zip, so a stored copy must not end with one of these.
        /// </summary>
        private static readonly string[] DOCUMENT_EXTENSIONS = { @".sky", @".skyl", @".skyd", @".view", @".blib" };

        /// <summary>
        /// Holds copies until the document is saved. The undo buffer can bring back an entry at any time,
        /// so copies stay until Skyline exits.
        /// </summary>
        private static TemporaryDirectory _unsavedFolder;
        private static readonly object UNSAVED_FOLDER_LOCK = new object();

        static AuditLogFile()
        {
            AppDomain.CurrentDomain.ProcessExit += (sender, args) => DeleteUnsavedCopies();
        }

        /// <summary>
        /// Deletes the copies of files used by changes that were never saved.
        /// </summary>
        public static void DeleteUnsavedCopies()
        {
            lock (UNSAVED_FOLDER_LOCK)
            {
                _unsavedFolder?.Dispose();
                _unsavedFolder = null;
            }
        }

        private ImmutableList<string> _folders;
        /// <summary>
        /// The copy whose contents were last found to have the right hash, so that saving again does not
        /// read it again unless it has changed.
        /// </summary>
        private (string Path, long Length, DateTime LastWriteTimeUtc) _verifiedCopy;

        private AuditLogFile(string path, string storedName, long? size, string sha256, params string[] folders)
        {
            FilePath = path;
            StoredName = storedName;
            Size = size;
            Sha256 = sha256;
            _folders = ImmutableList.ValueOf(folders);
        }

        /// <summary>
        /// Describes a file that a change to the document is about to read, and makes a copy unless the
        /// document's settings say not to, or the file is larger than their limit. Returns null if the document does not have audit logging.
        /// The caller should read the copy if there is one, so that the hash is of what was actually used.
        /// </summary>
        public static AuditLogFile Create(SrmDocument document, string path, CancellationToken cancellationToken)
        {
            var auditLogSettings = document.Settings.DataSettings.AuditLogSettings;
            if (auditLogSettings == null)
                return null;

            using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (!auditLogSettings.RememberFiles || source.Length > auditLogSettings.MaxFileMegabytes * BYTES_PER_MEGABYTE)
            {
                var hashOnly = CopyAndHash(source, Stream.Null, cancellationToken, out var hashedSize);
                return new AuditLogFile(path, null, hashedSize, Convert.ToBase64String(hashOnly));
            }

            var folder = GetUnsavedFolder();
            var tempPath = Path.Combine(folder, Guid.NewGuid().ToString());
            try
            {
                long size;
                byte[] hash;
                using (var target = File.Create(tempPath))
                {
                    hash = CopyAndHash(source, target, cancellationToken, out size);
                }

                var storedName = GetStoredName(path, hash);
                MoveIfAbsent(tempPath, Path.Combine(folder, storedName));
                return new AuditLogFile(path, storedName, size, Convert.ToBase64String(hash), folder);
            }
            finally
            {
                File.Delete(tempPath);
            }
        }

        /// <summary>
        /// Describes mass spectrometry data files whose results are about to be imported. Their contents are never
        /// kept, and their hashes are not known until the import has read them.
        /// </summary>
        public static AuditLogFile[] CreateForResults(SrmDocument document, IEnumerable<MsDataFileUri> dataFiles)
        {
            if (!document.Settings.DataSettings.AuditLogging)
                return Array.Empty<AuditLogFile>();
            return dataFiles.OfType<MsDataFilePath>()
                .SelectMany(dataFile => DataSourceUtil.GetCompanionFiles(dataFile.FilePath)).Distinct()
                .Select(path => new AuditLogFile(path, null, GetTotalSize(path), null)).ToArray();
        }

        /// <summary>
        /// Describes mass spectrometry data files whose results have been imported, with their hashes if the
        /// document's settings say to have them.
        /// </summary>
        public static AuditLogFile[] CreateForFinishedResults(SrmDocument document, IEnumerable<ChromFileInfo> dataFiles, CancellationToken cancellationToken)
        {
            if (document.Settings.DataSettings.AuditLogSettings?.HashResultsFiles != true)
                return CreateForResults(document, dataFiles.Select(file => file.FilePath));
            return dataFiles.SelectMany(file =>
            {
                var hashes = ResultsFileHasher.GetHashes(file, cancellationToken);
                return hashes == null
                    ? CreateForResults(document, new[] { file.FilePath })
                    : hashes.Select(hash => new AuditLogFile(hash.Path, null, hash.Size, Convert.ToBase64String(hash.Sha256))
                    {
                        ContainedFiles = ImmutableList.ValueOf(hash.ContainedFiles.Select(containedFile =>
                            new ContainedFile(containedFile.Path, containedFile.Size, Convert.ToBase64String(containedFile.Sha256))))
                    });
            }).GroupBy(file => file.FilePath).Select(group => group.First()).ToArray();
        }

        /// <summary>
        /// The size of a file, or of all of the files in a directory, or null if that cannot be found out.
        /// </summary>
        private static long? GetTotalSize(string path)
        {
            try
            {
                return Directory.Exists(path)
                    ? new DirectoryInfo(path).EnumerateFiles(@"*", SearchOption.AllDirectories).Sum(file => file.Length)
                    : new FileInfo(path).Length;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// The folder beside a document that holds the files its audit log refers to. Its name does not depend
        /// on the document's, so that renaming the document does not separate it from its files.
        /// </summary>
        public static string GetFolder(string documentPath)
        {
            return Path.Combine(Path.GetDirectoryName(documentPath) ?? string.Empty, FOLDER_NAME);
        }

        /// <summary>
        /// The path that the user chose.
        /// </summary>
        public string FilePath { get; }

        /// <summary>
        /// The name of the copy, which starts with part of the hash so that different files with the same
        /// name can be in the folder together. Null if there is no copy.
        /// </summary>
        public string StoredName { get; }

        /// <summary>
        /// Null if the file was not there, or could not be read.
        /// </summary>
        public long? Size { get; }

        /// <summary>
        /// Null for mass spectrometry data files, unless the document's settings say to calculate their hashes.
        /// </summary>
        public string Sha256 { get; }

        public string Sha256Hex
        {
            get { return ToHex(Sha256); }
        }

        /// <summary>
        /// The files in a folder that a mass spectrometer wrote, if their hashes were calculated. When the folder's
        /// hash is different, these show whether it is because of a file which matters.
        /// </summary>
        public IList<ContainedFile> ContainedFiles { get; private set; } = ImmutableList<ContainedFile>.EMPTY;

        private static string ToHex(string sha256)
        {
            return sha256 == null ? null : Convert.ToHexString(Convert.FromBase64String(sha256)).ToLowerInvariant();
        }

        /// <summary>
        /// The path to a copy of the file which still has the contents that the hash is of, or null if there is none.
        /// </summary>
        public string FindCopy()
        {
            return _folders.Select(FindCopyInFolder).FirstOrDefault(path => path != null);
        }

        /// <summary>
        /// The path to the copy that is beside a document, or null if there is none.
        /// </summary>
        public string FindCopy(string documentPath)
        {
            return FindCopyInFolder(GetFolder(documentPath));
        }

        private string FindCopyInFolder(string folder)
        {
            return GetPossiblePaths(folder).FirstOrDefault(IsCopy);
        }

        /// <summary>
        /// The places in a folder where the copy can be. The second is for when a file with other contents
        /// has the stored name, which cannot change because the hash of the audit log entry covers it.
        /// </summary>
        private IEnumerable<string> GetPossiblePaths(string folder)
        {
            if (StoredName == null)
                yield break;
            yield return Path.Combine(folder, StoredName);
            yield return Path.Combine(folder,
                Sha256Hex + StoredName.Substring(Math.Min(HASH_PREFIX_LENGTH, StoredName.Length)));
        }

        private bool IsCopy(string path)
        {
            var fileInfo = new FileInfo(path);
            if (!fileInfo.Exists || fileInfo.Length != Size)
                return false;
            var candidate = (path, fileInfo.Length, fileInfo.LastWriteTimeUtc);
            lock (this)
            {
                if (_verifiedCopy == candidate)
                    return true;
            }

            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (Convert.ToBase64String(CopyAndHash(stream, Stream.Null, CancellationToken.None, out _)) != Sha256)
                    return false;
            }
            catch (Exception)
            {
                // A copy which cannot be read is no better than one which is missing
                return false;
            }

            lock (this)
            {
                _verifiedCopy = candidate;
            }
            return true;
        }

        /// <summary>
        /// Makes sure that the folder beside a document has a copy of the file, without replacing anything
        /// that is already there. A copy which has been lost does not prevent the document from being saved.
        /// </summary>
        public void SaveCopy(string documentPath)
        {
            if (StoredName == null)
                return;
            if (FindCopy(documentPath) == null)
            {
                var folder = GetFolder(documentPath);
                var source = FindCopy();
                var target = GetPossiblePaths(folder).FirstOrDefault(path => !File.Exists(path));
                if (source == null || target == null)
                    return;
                Directory.CreateDirectory(folder);
                using var fileSaver = new FileSaver(target);
                File.Copy(source, fileSaver.SafeName, true);
                fileSaver.Commit();
            }
            AddFolder(documentPath);
        }

        /// <summary>
        /// Remembers that the folder beside a document may have a copy of the file.
        /// </summary>
        public void AddFolder(string documentPath)
        {
            var folder = GetFolder(documentPath);
            lock (this)
            {
                if (!_folders.Contains(folder))
                    _folders = ImmutableList.ValueOf(_folders.Prepend(folder));
            }
        }

        /// <summary>
        /// The name and value of each attribute, with a null character after each one. XML cannot hold that
        /// character, so moving text from one attribute to another always changes the hash.
        /// </summary>
        public byte[] GetBytesForHash(Encoding encoding)
        {
            var text = new StringBuilder();
            foreach (var (attribute, value) in GetAttributes().Concat(ContainedFiles.SelectMany(file => file.GetAttributes())))
                text.Append(attribute).Append('\0').Append(value).Append('\0');
            return encoding.GetBytes(text.ToString());
        }

        private IEnumerable<(Enum, string)> GetAttributes()
        {
            yield return (ATTR.path, FilePath);
            if (StoredName != null)
                yield return (ATTR.stored_name, StoredName);
            if (Size.HasValue)
                yield return (ATTR.size, Size.Value.ToString(CultureInfo.InvariantCulture));
            if (Sha256 != null)
                yield return (ATTR.sha256, Sha256);
        }

        private enum ATTR
        {
            path,
            name,
            stored_name,
            size,
            sha256
        }

        public static AuditLogFile Read(XmlReader reader)
        {
            // Without a folder, so that an audit log cannot name a file somewhere else
            var storedName = Path.GetFileName(reader.GetAttribute(ATTR.stored_name));
            var size = reader.GetAttribute(ATTR.size);
            var file = new AuditLogFile(reader.GetAttribute(ATTR.path) ?? string.Empty, storedName,
                size == null ? null : long.Parse(size, CultureInfo.InvariantCulture),
                reader.GetAttribute(ATTR.sha256));
            if (reader.IsEmptyElement)
            {
                reader.Read();
                return file;
            }

            reader.ReadStartElement();
            var containedFiles = new List<ContainedFile>();
            while (reader.IsStartElement(XML_CONTAINED_FILE))
            {
                containedFiles.Add(ContainedFile.Read(reader));
                reader.Skip();
            }
            reader.ReadEndElement();
            file.ContainedFiles = ImmutableList.ValueOf(containedFiles);
            return file;
        }

        public void Write(XmlWriter writer)
        {
            writer.WriteStartElement(XML_ROOT);
            foreach (var (attribute, value) in GetAttributes())
                writer.WriteAttributeString(attribute, value);
            foreach (var containedFile in ContainedFiles)
            {
                writer.WriteStartElement(XML_CONTAINED_FILE);
                foreach (var (attribute, value) in containedFile.GetAttributes())
                    writer.WriteAttributeString(attribute, value);
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }

        public override string ToString()
        {
            return FilePath;
        }

        private static string GetUnsavedFolder()
        {
            lock (UNSAVED_FOLDER_LOCK)
            {
                _unsavedFolder ??= new TemporaryDirectory();
                // Something else may have cleaned up the temporary folder
                Directory.CreateDirectory(_unsavedFolder.DirPath);
                return _unsavedFolder.DirPath;
            }
        }

        private static byte[] CopyAndHash(Stream source, Stream target, CancellationToken cancellationToken, out long size)
        {
            using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[BYTES_PER_MEGABYTE];
            size = 0;
            int count;
            while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                sha256.AppendData(buffer, 0, count);
                target.Write(buffer, 0, count);
                size += count;
            }
            return sha256.GetHashAndReset();
        }

        private static string GetStoredName(string path, byte[] hash)
        {
            var fileName = Path.GetFileName(path);
            if (fileName.Length > MAX_NAME_LENGTH)
            {
                var extension = Path.GetExtension(fileName);
                if (extension.Length > MAX_NAME_LENGTH / 2)
                    extension = string.Empty;
                int length = MAX_NAME_LENGTH - extension.Length;
                if (char.IsHighSurrogate(fileName[length - 1]))
                    length--;
                fileName = fileName.Substring(0, length) + extension;
            }
            var name = Convert.ToHexString(hash).Substring(0, HASH_PREFIX_LENGTH).ToLowerInvariant() + '-' + fileName;
            return DOCUMENT_EXTENSIONS.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)
                ? name + NEUTRAL_SUFFIX
                : name;
        }

        private static void MoveIfAbsent(string source, string target)
        {
            try
            {
                File.Move(source, target);
            }
            catch (Exception)
            {
                // The same file was copied before, perhaps just now by another thread
                if (!File.Exists(target))
                    throw;
            }
        }

        /// <summary>
        /// A file in a folder that a mass spectrometer wrote.
        /// </summary>
        public class ContainedFile
        {
            public ContainedFile(string name, long size, string sha256)
            {
                Name = name;
                Size = size;
                Sha256 = sha256;
            }

            /// <summary>
            /// The path relative to the folder, with forward slashes.
            /// </summary>
            public string Name { get; }
            public long Size { get; }
            public string Sha256 { get; }

            public string Sha256Hex
            {
                get { return ToHex(Sha256); }
            }

            /// <summary>
            /// The first attribute is not one that a "file" element has, so that the hash of the audit log entry
            /// shows which files are in a folder.
            /// </summary>
            internal IEnumerable<(Enum, string)> GetAttributes()
            {
                yield return (ATTR.name, Name);
                yield return (ATTR.size, Size.ToString(CultureInfo.InvariantCulture));
                yield return (ATTR.sha256, Sha256);
            }

            internal static ContainedFile Read(XmlReader reader)
            {
                return new ContainedFile(reader.GetAttribute(ATTR.name) ?? string.Empty,
                    long.Parse(reader.GetAttribute(ATTR.size) ?? string.Empty, CultureInfo.InvariantCulture),
                    reader.GetAttribute(ATTR.sha256));
            }
        }
    }
}
