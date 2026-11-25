/*
 * Original author: Tobias Rohde <tobiasr .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2018 University of Washington - Seattle, WA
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
using System.Security.Cryptography;
using pwiz.Skyline.Model.Serialization;

namespace pwiz.Skyline.Model.AuditLog
{
    public class BlockHash
    {
        private readonly HashAlgorithm _hashAlgorithm;
        private readonly byte[] _buffer;
        private int _bufferIndex;

        public BlockHash(HashAlgorithm hashAlgorithm, int bufferSize = 1024 * 1024)
        {
            if (bufferSize <= 0 || hashAlgorithm == null)
                throw new ArgumentException();

            _hashAlgorithm = hashAlgorithm;
            _buffer = new byte[bufferSize];
        }

        public byte[] HashBytes { get; private set; }

        // Adds the given bytes to the hash
        public void ProcessBytes(byte[] bytes, int length = 0)
        {
            if (bytes == null)
                return;

            var inputIndex = 0;
            var bytesLength = length > 0 ? length : bytes.Length;
            var newIndex = _bufferIndex + bytesLength;

            while (newIndex > _buffer.Length)
            {
                // Copy bytes from the new buffer until _buffer is full
                var copySize = _buffer.Length - _bufferIndex;
                Array.Copy(bytes, inputIndex, _buffer, _bufferIndex, copySize);
                inputIndex += copySize;

                // Update hash
                _hashAlgorithm.TransformBlock(_buffer, 0, _buffer.Length, _buffer, 0);
                _bufferIndex = 0;

                newIndex -= _buffer.Length;
            }

            // Copy remaining bytes into _buffer
            Array.Copy(bytes, inputIndex, _buffer, _bufferIndex, bytesLength - inputIndex);
            _bufferIndex = newIndex;
        }

        // Finalizes the hash and returns the hash, which after calling this method
        // is accessible using the HashBytes property
        public byte[] FinalizeHashBytes()
        {
            if (_bufferIndex <= 0 || HashBytes != null)
                return null;

            _hashAlgorithm.TransformFinalBlock(_buffer, 0, _bufferIndex);
            HashBytes = new byte[_hashAlgorithm.Hash.Length];
            Array.Copy(_hashAlgorithm.Hash, HashBytes, HashBytes.Length);

            return HashBytes;
        }

        public static string SafeToBase64(byte[] hash)
        {
            return hash != null ? Convert.ToBase64String(hash) : null;
        }

        public byte[] HashFile(string path)
        {

            using var fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
                FileOptions.SequentialScan);

            var fileBuffer = new byte[4096];
            while (true)
            {
                var bytesRead = fileStream.Read(fileBuffer, 0, 4096);
                if (bytesRead <= 0)
                    break;
                ProcessBytes(fileBuffer, bytesRead);
            }

            FinalizeHashBytes();
            return HashBytes;
        }
    }

    /// <summary>
    /// Audit log hash algorithms. Format <see cref="DocumentFormat.SHA256_LOG_HASH"/> and later hash the document,
    /// the root and new entries with SHA-256; earlier formats use SHA-1, which no longer resists collisions.
    /// </summary>
    public static class AuditLogHashAlgorithm
    {
        private const int SHA256_LENGTH = 32;

        public static bool UsesSha256(DocumentFormat format)
        {
            return format >= DocumentFormat.SHA256_LOG_HASH;
        }

        /// <summary>
        /// True when a stored hash was made with SHA-256. Entries keep the algorithm they were first saved with, so
        /// hashes already recorded elsewhere (Panorama) stay valid.
        /// </summary>
        public static bool IsSha256(Hash hash)
        {
            return hash?.HashString != null && Convert.FromBase64String(hash.HashString).Length == SHA256_LENGTH;
        }

        public static HashAlgorithm Create(bool sha256)
        {
            return sha256 ? SHA256.Create() : SHA1.Create();
        }
    }

    /// <summary>
    /// SHA-1 and SHA-256 hashes of the same bytes, so a file read before its audit log can be compared with whichever
    /// algorithm the audit log used.
    /// </summary>
    public class FileHashes
    {
        public FileHashes(string sha1, string sha256)
        {
            Sha1 = sha1;
            Sha256 = sha256;
        }

        public string Sha1 { get; }
        public string Sha256 { get; }

        public string ForFormat(DocumentFormat format)
        {
            return AuditLogHashAlgorithm.UsesSha256(format) ? Sha256 : Sha1;
        }

        /// <summary>
        /// The hash made with the same algorithm as <paramref name="stored"/>.
        /// </summary>
        public string Matching(Hash stored)
        {
            return AuditLogHashAlgorithm.IsSha256(stored) ? Sha256 : Sha1;
        }
    }

    public class HashingStream : Stream
    {
        private readonly Stream _inner;
        private readonly HashAlgorithm _sha1;
        private readonly HashAlgorithm _sha256;
        private readonly BlockHash _blockHashSha1;
        private readonly BlockHash _blockHashSha256;
        private readonly bool _keepOpen;

        public HashingStream(Stream inner, bool keepOpen)
        {
            _inner = inner;
            _keepOpen = keepOpen;
            _sha1 = AuditLogHashAlgorithm.Create(false);
            _sha256 = AuditLogHashAlgorithm.Create(true);
            _blockHashSha1 = new BlockHash(_sha1);
            _blockHashSha256 = new BlockHash(_sha256);
        }

        public static Stream CreateWriteStream(string path)
        {
            return new HashingStream(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 0x20000,
                FileOptions.SequentialScan), false);
        }

        public static Stream CreateReadStream(string path)
        {
            return new HashingStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
                FileOptions.SequentialScan), false);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var bytesRead = _inner.Read(buffer, offset, count);
            if (bytesRead <= 0)
                return bytesRead;
            _blockHashSha1.ProcessBytes(buffer, bytesRead);
            _blockHashSha256.ProcessBytes(buffer, bytesRead);

            return bytesRead;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            _inner.Write(buffer, offset, count);

            _blockHashSha1.ProcessBytes(buffer, count);
            _blockHashSha256.ProcessBytes(buffer, count);
        }

        public FileHashes Done()
        {
            _blockHashSha1.FinalizeHashBytes();
            _blockHashSha256.FinalizeHashBytes();
            return new FileHashes(BlockHash.SafeToBase64(_blockHashSha1.HashBytes),
                BlockHash.SafeToBase64(_blockHashSha256.HashBytes));
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);

            if (disposing)
            {
                if (!_keepOpen)
                {
                    _inner.Dispose();
                }
                _sha1.Dispose();
                _sha256.Dispose();
            }
        }

        #region Unused wrappers
        public override void Flush()
        {
            _inner.Flush();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            return _inner.Seek(offset, origin);
        }

        public override void SetLength(long value)
        {
            _inner.SetLength(value);
        }

        public override bool CanRead
        {
            get { return _inner.CanRead; }
        }

        public override bool CanSeek
        {
            get { return _inner.CanSeek; }
        }

        public override bool CanWrite
        {
            get { return _inner.CanWrite; }
        }

        public override long Length
        {
            get { return _inner.Length; }
        }

        public override long Position
        {
            get { return _inner.Position; }
            set { _inner.Position = value; }
        }
        #endregion
    }
}
