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
        public const string FOLDER_NAME = "AuditLogFiles";
        private const string NEUTRAL_SUFFIX = @"_";
        private const int HASH_PREFIX_LENGTH = 16;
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

        private AuditLogFile(string path, string storedName, long size, string sha256, params string[] folders)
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
        public long Size { get; }
        public string Sha256 { get; }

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
                Convert.ToHexString(Convert.FromBase64String(Sha256)).ToLowerInvariant() + StoredName.Substring(Math.Min(HASH_PREFIX_LENGTH, StoredName.Length)));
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

        public IEnumerable<byte[]> GetBytesForHash(Encoding encoding)
        {
            yield return encoding.GetBytes(FilePath);
            if (StoredName != null)
                yield return encoding.GetBytes(StoredName);
            yield return encoding.GetBytes(Size.ToString(CultureInfo.InvariantCulture));
            yield return Convert.FromBase64String(Sha256);
        }

        private enum ATTR
        {
            path,
            stored_name,
            size,
            sha256
        }

        public static AuditLogFile Read(XmlReader reader)
        {
            // Without a folder, so that an audit log cannot name a file somewhere else
            var storedName = Path.GetFileName(reader.GetAttribute(ATTR.stored_name));
            var file = new AuditLogFile(reader.GetAttribute(ATTR.path) ?? string.Empty, storedName,
                long.Parse(reader.GetAttribute(ATTR.size) ?? string.Empty, CultureInfo.InvariantCulture),
                reader.GetAttribute(ATTR.sha256) ?? string.Empty);
            reader.Skip();
            return file;
        }

        public void Write(XmlWriter writer)
        {
            writer.WriteStartElement(XML_ROOT);
            writer.WriteAttributeString(ATTR.path, FilePath);
            if (StoredName != null)
                writer.WriteAttributeString(ATTR.stored_name, StoredName);
            writer.WriteAttributeString(ATTR.size, Size.ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString(ATTR.sha256, Sha256);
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
            var name = Convert.ToHexString(hash).Substring(0, HASH_PREFIX_LENGTH).ToLowerInvariant() + '-' +
                       Path.GetFileName(path);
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
    }
}
