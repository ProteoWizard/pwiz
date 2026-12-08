/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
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
using System.Threading;
using Microsoft.Data.Sqlite;
using pwiz.Common.Properties;

namespace pwiz.Common.Database
{
    /// <summary>
    /// A connection to one of Skyline's SQLite file formats, open while this holds the reader or
    /// writer side of the lock that the format's object shares with its clones. Foreign keys are
    /// enforced, as they were on every connection NHibernate opened for these formats.
    /// </summary>
    public sealed class SqliteConnectionWithLock : IDisposable
    {
        private readonly ReaderWriterLock _lock;
        private readonly bool _writeLock;
        private readonly CancellationTokenRegistration _cancellationRegistration;

        public SqliteConnectionWithLock(string path, ReaderWriterLock readerWriterLock, bool writeLock)
            : this(path, readerWriterLock, writeLock, CancellationToken.None)
        {
        }

        /// <summary>
        /// A connection whose running statement stops, throwing a <see cref="SqliteException"/>,
        /// when <paramref name="cancellationToken"/> is canceled.
        /// </summary>
        public SqliteConnectionWithLock(string path, ReaderWriterLock readerWriterLock, bool writeLock,
            CancellationToken cancellationToken)
        {
            _lock = readerWriterLock;
            _writeLock = writeLock;
            if (_writeLock)
            {
                if (_lock.IsReaderLockHeld)
                {
                    throw new InvalidOperationException(
                        Resources.SessionWithLock_SessionWithLock_Cant_acquire_write_lock_while_holding_read_lock);
                }
                _lock.AcquireWriterLock(int.MaxValue);
            }
            else
            {
                _lock.AcquireReaderLock(int.MaxValue);
            }
            try
            {
                Connection = SqliteOperations.OpenConnection(path, true);
            }
            catch
            {
                ReleaseLock();
                throw;
            }
            var connection = Connection;
            _cancellationRegistration = cancellationToken.Register(() => SQLitePCL.raw.sqlite3_interrupt(connection.Handle));
        }

        public SqliteConnection Connection { get; }

        public void Dispose()
        {
            // The lock must be released even if closing the connection throws, or every later
            // connection on the format's object and its clones would wait forever.
            try
            {
                // Waits for an interrupt already running, so it never reaches a closed connection
                _cancellationRegistration.Dispose();
                Connection.Dispose();
            }
            finally
            {
                ReleaseLock();
            }
        }

        private void ReleaseLock()
        {
            if (_writeLock)
                _lock.ReleaseWriterLock();
            else
                _lock.ReleaseReaderLock();
        }
    }
}
