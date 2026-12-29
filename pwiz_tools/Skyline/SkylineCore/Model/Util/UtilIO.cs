/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2009 University of Washington - Seattle, WA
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
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.IO;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using NHibernate;
using pwiz.Common.Collections;
using pwiz.Common.Database.NHibernate;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.Util
{
    /// <summary>
    /// Interface to a "file system" which will access the disk in production
    /// and remain completely in memory during unit tests.
    /// </summary>
    public interface IStreamManager
    {
        /// <summary>
        /// Proxy for <see cref="FileStream"/> constructor.
        /// </summary>
        /// <param name="path">Path to a file</param>
        /// <param name="mode">Mode for the stream</param>
        /// <param name="buffer">True if file i/o should be buffered</param>
        /// <returns>A newly created stream</returns>
        Stream CreateStream(string path, FileMode mode, bool buffer);

        /// <summary>
        /// Proxy for <see cref="Stream.Close"/>, since the in-memory version
        /// has extra book keeping to do, and this is simpler than implementing
        /// a whole <see cref="Stream"/> override for the purpose.
        /// </summary>
        /// <param name="stream">The <see cref="Stream"/> to close</param>
        void Finish(Stream stream);

        /// <summary>
        /// Creates a <see cref="FileMode.Open"/> stream that is added to a
        /// <see cref="ConnectionPool"/> for later use with <see cref="IPooledStream.Stream"/>.
        /// The stream should be deterministacally closed with <see cref="IPooledStream.CloseStream"/>
        /// when it is no longer in use, though subsequent access of
        /// <see cref="IPooledStream.Stream"/> will reopen the underlying stream.
        /// <para>
        /// For use with streams that are held open as long as they are
        /// associated with the active document, but must be closed when the
        /// referencing document moves into the undo buffer, or is just released.
        /// </para><para>
        /// This extra level of indirection is required to maintain the
        /// immutable nature of the document tree.
        /// </para>
        /// </summary>
        /// <param name="path">Path to a file</param>
        /// <param name="buffer">True if file i/o should be buffered</param>
        /// <returns>A newly opened stream for the file</returns>
        IPooledStream CreatePooledStream(string path, bool buffer);

        /// <summary>
        /// The <see cref="ConnectionPool"/> used to manage <see cref="IPooledStream"/>
        /// instances returned from <see cref="CreatePooledStream"/>, but
        /// which also may be used for other connection types.
        /// </summary>
        ConnectionPool ConnectionPool { get; }

        /// <summary>
        /// Proxy for <see cref="StreamReader"/> constructor.
        /// </summary>
        /// <param name="path">Path to a file</param>
        /// <returns>A newly created <see cref="TextReader"/></returns>
        TextReader CreateReader(string path);

        /// <summary>
        /// Proxy for <see cref="StreamWriter"/> constructor.
        /// </summary>
        /// <param name="path">Path to a file</param>
        /// <returns>A newly created <see cref="TextWriter"/></returns>
        TextWriter CreateWriter(string path);

        /// <summary>
        /// Proxy for <see cref="TextWriter.Close"/>, since the in-memory version
        /// has extra book keeping to do, and this is simpler than implementing
        /// a whole <see cref="TextWriter"/> override for the purpose.
        /// </summary>
        /// <param name="writer">The <see cref="TextWriter"/> to close</param>
        void Finish(TextWriter writer);

        /// <summary>
        /// Proxy for <see cref="File.GetAttributes(string)"/>.
        /// </summary>
        /// <param name="path">Path to get file attributes for</param>
        /// <returns>The file attributes if the file system is on disk, or ?? if not</returns>
        FileAttributes GetAttributes(string path);

        /// <summary>
        /// Gets the length of the specified file.
        /// </summary>
        /// <param name="path">Path to get file length for</param>
        /// <returns>Length of the file</returns>
        long GetLength(string path);

        /// <summary>
        /// Proxy for <see cref="File.Exists"/>.
        /// </summary>
        /// <param name="path">The path to check for existence</param>
        /// <returns>True if the file exists in the managed "file system"</returns>
        bool Exists(string path);

        /// <summary>
        /// Proxy for <see cref="File.Delete"/>.
        /// </summary>
        /// <param name="path">The path to delete from the managed "file system"</param>
        void Delete(string path);

        /// <summary>
        /// Moves a temporary file into its desired final destination, using atomic
        /// operations, possibly overwriting an existing file in the process.
        /// </summary>
        /// <param name="pathTemp">Temporary file path</param>
        /// <param name="pathDestination">Destination file path</param>
        /// <param name="streamDest">A pooled stream that may be connected to the destination</param>
        void Commit(string pathTemp, string pathDestination, IPooledStream streamDest);

        /// <summary>
        /// Gets a guaranteed unique temporary file name for this "file system".
        /// </summary>
        /// <param name="basePath">Destination directory for the temporary file</param>
        /// <param name="prefix">Prefix for the file name</param>
        /// <returns>The temporary file path</returns>
        string GetTempFileName(string basePath, string prefix);

        /// <summary>
        /// Synchronizes modification times on disk.
        /// </summary>
        /// <param name="path">Path being cached</param>
        /// <param name="pathCache">Path to the cache that will have its modified time changed</param>
        void SetCache(string path, string pathCache);

        /// <summary>
        /// Determines whether a file is cached by another file.  True when modified
        /// times are identical on disk.
        /// </summary>
        /// <param name="path">Path that may be cached</param>
        /// <param name="pathCache">Path of potential cache</param>
        /// <returns>True if path is cached</returns>
        bool IsCached(string path, string pathCache);
    }

    /// <summary>
    /// Allows pooling of long-lived connections, like file streams, or database
    /// connections, which should remain open as long as they associated with
    /// the currently active document, but should be deterministically closed
    /// when their only references live on the undo buffer.
    /// </summary>
    public sealed class ConnectionPool
    {
        /// <summary>
        /// When true, connect/disconnect events are recorded for diagnostic
        /// reporting. Default false - negligible overhead when disabled.
        /// Managed by <see cref="StartTrackingHistory"/> and <see cref="EndTrackingHistory"/>.
        /// </summary>
        private bool _trackHistory;

        /// <summary>
        /// Begin recording connect/disconnect events with stack traces.
        /// Clears any stale history from a previous tracking session.
        /// </summary>
        public void StartTrackingHistory()
        {
            ClearHistory();
            _trackHistory = true;
        }

        /// <summary>
        /// Stop recording events and release all history memory.
        /// </summary>
        public void EndTrackingHistory()
        {
            _trackHistory = false;
            ClearHistory();
        }

        private readonly Dictionary<ReferenceValue<Identity>, IDisposable> _connections =
            new Dictionary<ReferenceValue<Identity>, IDisposable>();

        // Tracking data keyed by GlobalIndex: persists across connect/disconnect cycles
        private readonly Dictionary<int, List<PoolEvent>> _history =
            new Dictionary<int, List<PoolEvent>>();

        /// <summary>
        /// True if the connection for this <see cref="Identity"/> is currently
        /// pooled.
        /// </summary>
        /// <param name="id">The identity used to get the original connection</param>
        /// <returns>True if the connection is pooled</returns>
        public bool IsInPool(Identity id)
        {
            lock (this)
            {
                return _connections.ContainsKey(id);
            }
        }

        /// <summary>
        /// Gets or creates a connection associated with an <see cref="Identity"/>.
        /// If the connection is already in the pool, it is returned.  Otherwise,
        /// a new connection is created.
        /// </summary>
        /// <param name="id">The identity to associate with this connection</param>
        /// <param name="connect">A function for creating a new connection, if necessary</param>
        /// <returns>The pooled connection, or a newly created connection, if no pooled
        ///     connection exists</returns>
        public IDisposable GetConnection(Identity id, Func<IDisposable> connect)
        {
            lock (this)
            {
                IDisposable connection;
                if (_connections.TryGetValue(id, out connection))
                    return connection;
                // Connection must be made inside lock to keep the get and add
                // within a single synchronized block.
                connection = connect();
                _connections.Add(id, connection);
                if (_trackHistory)
                    RecordEvent(id.GlobalIndex, PoolEventType.Connect);
                return connection;
            }
        }

        /// <summary>
        /// Disposes a pooled connection.  This must be called, if the connection
        /// is not on the active document.
        /// </summary>
        /// <param name="id">The identity used to get the original connection</param>
        public void Disconnect(Identity id)
        {
            lock (this)
            {
                IDisposable connection;
                if (!_connections.TryGetValue(id, out connection))
                    return;
                _connections.Remove(id);
                if (_trackHistory)
                    RecordEvent(id.GlobalIndex, PoolEventType.Disconnect);
                // Disconnect inside lock, since a new attempt to connect
                // may fail if the old connection is not fully disconnected.
                connection.Dispose();
            }
        }

        public void DisconnectWhile(IPooledStream stream, Action act)
        {
            lock (this)
            {
                using (stream.ReaderWriterLock.CancelAndGetWriteLock())
                {
                    if (_trackHistory)
                        RecordEvent(stream.GlobalIndex, PoolEventType.DisconnectWhile);
                    stream.CloseStream();
                    act();
                }
            }
        }

        public bool HasPooledConnections
        {
            get
            {
                lock (this)
                {
                    return _connections.Count > 0;
                }
            }
        }

        public static string FormatConnectionLine(Identity id)
        {
            return string.Format(@"{0}. {1}", id.GlobalIndex, id); // Not L10N - debug only
        }

        internal static string FormatEventLine(PoolEvent poolEvent)
        {
            return poolEvent.StackTrace == null
                ? $@"    {poolEvent}" // Not L10N - debug only
                : $@"    {poolEvent.ToDetailString()}"; // Not L10N - debug only
        }

        public string ReportPooledConnections()
        {
            lock (this)
            {
                if (_connections.Count == 0)
                    return null;

                var sb = new StringBuilder();
                foreach (var connection in _connections)
                {
                    var id = connection.Key.Value;
                    sb.AppendLine(FormatConnectionLine(id));
                    if (_trackHistory && _history.TryGetValue(id.GlobalIndex, out var events))
                    {
                        foreach (var poolEvent in events)
                            sb.AppendLine(FormatEventLine(poolEvent));
                    }
                }
                return sb.ToString();
            }
        }

        public void DisposeAll()
        {
            lock (this)
            {
                foreach (var connection in _connections.Values)
                    connection.Dispose();
                _connections.Clear();
                _history.Clear();
            }
        }

        /// <summary>
        /// Clear all tracking history. Does not affect open connections.
        /// </summary>
        public void ClearHistory()
        {
            lock (this)
            {
                _history.Clear();
            }
        }

        // Must be called inside lock(this)
        private void RecordEvent(int globalIndex, PoolEventType eventType)
        {
            if (!_history.TryGetValue(globalIndex, out var events))
            {
                events = new List<PoolEvent>();
                _history[globalIndex] = events;
            }
            events.Add(new PoolEvent(eventType, DateTime.Now, new StackTrace(true)));
        }
    }

    internal enum PoolEventType
    {
        Connect,        // Not L10N
        Disconnect,     // Not L10N
        DisconnectWhile // Not L10N
    }

    internal struct PoolEvent
    {
        public PoolEventType EventType { get; }
        public DateTime Timestamp { get; }
        public StackTrace StackTrace { get; }

        public PoolEvent(PoolEventType eventType, DateTime timestamp, StackTrace stackTrace)
        {
            EventType = eventType;
            Timestamp = timestamp;
            StackTrace = stackTrace;
        }

        public override string ToString()
        {
            return $@"[{Timestamp:HH:mm:ss.fff}] {EventType}"; // Not L10N - debug only
        }

        /// <summary>
        /// Full diagnostic output including stack trace.
        /// </summary>
        public string ToDetailString()
        {
            return $@"[{Timestamp:HH:mm:ss.fff}] {EventType}{Environment.NewLine}{StackTrace}"; // Not L10N - debug only
        }
    }

    /// <summary>
    /// Abstract class for a specific long-lived connection.  Must be subclassed
    /// for each new connection type.
    /// </summary>
    /// <typeparam name="TDisp">Type of connection being managed</typeparam>
    public abstract class ConnectionId<TDisp> : Identity
        where TDisp : IDisposable
    {
        private readonly ConnectionPool _connectionPool;
        private QueryLock _readerWriterLock = new QueryLock(CancellationToken.None);

        /// <summary>
        /// Creates the immutable identifier for a long-lived connection.
        /// </summary>
        /// <param name="connectionPool">The pool which will manage this connection</param>
        protected ConnectionId(ConnectionPool connectionPool)
        {
            _connectionPool = connectionPool;
        }

        /// <summary>
        /// The pool managing this connection
        /// </summary>
        protected ConnectionPool ConnectionPool { get { return _connectionPool; } }

        /// <summary>
        /// Must be implemented to actually make the underlying connection that
        /// will be cached, and closed as needed.
        /// </summary>
        /// <returns>A connection that may be disposed</returns>
        protected abstract IDisposable Connect();

        /// <summary>
        /// The actual connection as stored in the pool, or newly created.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        public TDisp Connection
        {
            get { return (TDisp) _connectionPool.GetConnection(this, Connect); }
        }

        /// <summary>
        /// Closes the underlying connection and removes it from the pool.
        /// </summary>
        public void Disconnect()
        {
            using (ReaderWriterLock.CancelAndGetWriteLock())
            {
                _connectionPool.Disconnect(this);
            }
        }

        public QueryLock ReaderWriterLock 
        {
            get
            {
                return _readerWriterLock;
            }
        }
    }

    /// <summary>
    /// Interface for a long-lived read-only stream that is held in a
    /// <see cref="ConnectionPool"/>, while it is associated with the active
    /// document.
    /// </summary>
    public interface IPooledStream
    {
        /// <summary>
        /// Globally unique index by which to identify the stream.
        /// </summary>
        int GlobalIndex { get; }

        /// <summary>
        /// Path of the file associated with this pooled stream.
        /// </summary>
        string FilePath { get; }

        /// <summary>
        /// The pooled stream.  Use of this property may actually create
        /// the connection.
        /// </summary>
        Stream Stream { get; }

        /// <summary>
        /// True if the stream has been modified, since it was first opened.
        /// May be used to avoid a <see cref="FileModifiedException"/> accessing
        /// the <see cref="Stream"/> property.
        /// </summary>
        bool IsModified { get; }

        /// <summary>
        /// An explanation of the modified state of this stream. Useful in
        /// debugging issues in testing.
        /// </summary>
        string ModifiedExplanation { get; }

        /// <summary>
        /// True if the stream is currently open.
        /// </summary>
        bool IsOpen { get; }

        /// <summary>
        /// Used to close the stream when it is not associated with the active
        /// document.
        /// </summary>
        void CloseStream();

        QueryLock ReaderWriterLock { get; }
    }

    /// <summary>
    /// Concrete implementation of a long-lived pooled stream for a file on disk.
    /// </summary>
    public sealed class PooledFileStream : ConnectionId<Stream>, IPooledStream
    {
        private const int MILLISECOND_TICKS = 10*1000;

        public PooledFileStream(IStreamManager streamManager, string filePath, bool buffered)
            : base(streamManager.ConnectionPool)
        {
            StreamManager = streamManager;
            FilePath = filePath;
            Buffered = buffered;
            FileTime = PathEx.GetTargetLastWriteTime(FilePath);
            FileSizeAtOpen = FileSize(FilePath);
        }

        public IStreamManager StreamManager { get; private set; }
        public string FilePath { get; private set; }
        public bool Buffered { get; private set; }
        public DateTime FileTime { get; private set; }
        public long? FileSizeAtOpen { get; private set; }

        /// <summary>
        /// Handles actually opening the stream.
        /// </summary>
        /// <returns>A new stream</returns>
        protected override IDisposable Connect()
        {
            // Check to see if the file was modified, during the time
            // it was closed.
            if (IsModified)
            {
                // Say BY HOW MUCH, and whether the size moved with it. "Has been modified" alone
                // cannot distinguish a genuine rewrite from a last-write-time that Windows had not
                // yet flushed to the directory entry when it was first read - the file is unchanged
                // in the second case, and the two want opposite fixes.
                throw new FileModifiedException(TextUtil.LineSeparate(
                    string.Format(UtilResources.PooledFileStream_Connect_The_file__0__has_been_modified_since_it_was_first_opened, FilePath),
                    ModifiedExplanation, SizeExplanation));
            }
            // Create the stream
            return StreamManager.CreateStream(FilePath, FileMode.Open, Buffered);
        }

        /// <summary>
        /// True if the file has been modified since it was first opened.
        /// </summary>
        public bool IsModified
        {
            get
            {
                // If it is still in the pool, then it can't have been modified
                // Otherwise, if the modified time is less than a millisecond different
                // from when it was opened, then it is considered unmodified.  This is
                // because, differences of ~70 ticks (< 0.01 millisecond) where seen
                // after ZIP file extraction of shared files to a network drive.
                try
                {
                    return !IsOpen && Math.Abs(FileTime.Ticks - PathEx.GetTargetLastWriteTime(FilePath).Ticks) > MILLISECOND_TICKS;
                }
                catch (UnauthorizedAccessException)
                {
                    // May have had access privileges changed, reporting IsModified better than throwing an unhandled exception
                    return true;
                }
                catch (IOException)
                {
                    // May have been removed, reporting IsModified better than throwing an unhandled exception
                    return true;
                }
            }
        }

        public string ModifiedExplanation
        {
            get
            {
                if (!IsModified)
                    return @"Unmodified";
                try
                {
                    // A missing file is the case this check cannot state for itself. GetLastWriteTime
                    // does not throw for one, it returns the 1601 epoch, so the subtraction below
                    // yields a nonsense span and the failure reads as "modified" - which sent an
                    // investigation after a rewrite that never happened.
                    if (!File.Exists(FilePath))
                        return @"File no longer exists";
                    return FileEx.GetElapsedTimeExplanation(FileTime, PathEx.GetTargetLastWriteTime(FilePath));
                }
                catch (Exception exception)
                {
                    return string.Format(@"Unable to read file time: {0}", exception.Message);
                }
            }
        }

        /// <summary>
        /// The file's size now against its size when first opened. A timestamp that moved while the
        /// size did not is the signature of a last-write-time that had simply not been flushed to
        /// the directory entry yet, rather than of anything having rewritten the file.
        /// </summary>
        public string SizeExplanation
        {
            get
            {
                try
                {
                    var sizeNow = PathEx.GetTargetFileInfo(FilePath)?.Length ?? throw new FileNotFoundException(null, FilePath);
                    if (!FileSizeAtOpen.HasValue)
                    {
                        // The size could not be read when the stream was first opened
                        return string.Format(@"Size is {0} bytes, and was unknown when first opened", sizeNow);
                    }
                    return Equals(sizeNow, FileSizeAtOpen.Value)
                        ? string.Format(@"Size unchanged at {0} bytes", sizeNow)
                        : string.Format(@"Size was {0} bytes, now {1}", FileSizeAtOpen.Value, sizeNow);
                }
                catch (Exception exception)
                {
                    return string.Format(@"Unable to read file size: {0}", exception.Message);
                }
            }
        }

        public bool IsOpen
        {
            get { return ConnectionPool.IsInPool(this); }
        }

        /// <summary>
        /// The size of a file, or null where it could not be read. Only ever reported alongside a
        /// failure, never acted on.
        /// </summary>
        private static long? FileSize(string filePath)
        {
            try
            {
                return PathEx.GetTargetFileInfo(filePath)?.Length;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// The pooled stream.  Use of this property may actually create
        /// the connection.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        public Stream Stream
        {
            get { return Connection; }
        }

        /// <summary>
        /// Used to close the stream when it is not associated with the active
        /// document.
        /// </summary>
        public void CloseStream()
        {
            Disconnect();
        }

        public override string ToString()
        {
            return $@"PooledFileStream({FilePath})"; // Not L10N - debug only
        }
    }

    public sealed class PooledSessionFactory : ConnectionId<ISessionFactory>, IPooledStream
    {
        public PooledSessionFactory(ConnectionPool connectionPool, Type typeDb, string filePath)
            : base(connectionPool)
        {
            TypeDb = typeDb;
            FilePath = filePath;
            FileTime = PathEx.GetTargetLastWriteTime(FilePath);
        }

        private Type TypeDb { get; set; }
        public string FilePath { get; private set; }
        private DateTime FileTime { get; set; }

        protected override IDisposable Connect()
        {
            return SessionFactoryFactory.CreateSessionFactory(FilePath, TypeDb, false);
        }

        Stream IPooledStream.Stream
        {
            get { throw new InvalidOperationException(); }
        }

        public bool IsModified
        {
            get
            {
                // If it is still in the pool, then it can't have been modified
                return !IsOpen && !Equals(FileTime, PathEx.GetTargetLastWriteTime(FilePath));
            }
        }

        public string ModifiedExplanation
        {
            get
            {
                if (!IsModified)
                    return @"Unmodified";
                return FileEx.GetElapsedTimeExplanation(FileTime, PathEx.GetTargetLastWriteTime(FilePath));
            }
        }

        public bool IsOpen
        {
            get { return ConnectionPool.IsInPool(this); }
        }

        public void CloseStream()
        {
            Disconnect();
        }

        public override string ToString()
        {
            return $@"PooledSessionFactory({FilePath})"; // Not L10N - debug only
        }
    }

    public class FileStreamManager : IStreamManager
    {
        static FileStreamManager()
        {
            Default = new FileStreamManager();
        }

        public static FileStreamManager Default { get; private set; }

        private readonly ConnectionPool _connectionPool = new ConnectionPool();

        private FileStreamManager()
        {            
        }

        public bool HasPooledStreams
        {
            get { return _connectionPool.HasPooledConnections; }
        }

        public string ReportPooledStreams()
        {
            return _connectionPool.ReportPooledConnections();
        }

        public void StartTrackingHistory()
        {
            _connectionPool.StartTrackingHistory();
            FileSaver.StartTrackingHistory();
        }

        public void EndTrackingHistory()
        {
            _connectionPool.EndTrackingHistory();
            FileSaver.EndTrackingHistory();
        }

        public void CloseAllStreams()
        {
            _connectionPool.DisposeAll();
        }

        public Stream CreateStream(string path, FileMode mode, bool buffered)
        {
            Stream stream;
            try
            {
                if (mode != FileMode.Open)
                    stream = new FileStream(path, mode);
                else
                    stream = new FileStream(path, mode, FileAccess.Read, FileShare.Read);
            }
            catch (Exception x)
            {
                // Make sure exceptions thrown from this method are only IOExceptions
                if (!(x is IOException))
                    throw new IOException(string.Format(UtilResources.FileStreamManager_CreateStream_Unexpected_error_opening__0__, path), x);
                throw;
            }

            // If writing make sure the stream is buffered.
            if (buffered)
                stream = new BufferedStream(stream, 32*1024);
            return stream;
        }

        public void Finish(Stream stream)
        {
            stream.Close();
        }

        public IPooledStream CreatePooledStream(string path, bool buffer)
        {
            return new PooledFileStream(this, path, buffer);
        }

        public ConnectionPool ConnectionPool
        {
            get { return _connectionPool; }
        }

        public TextReader CreateReader(string path)
        {
            return new StreamReader(path);
        }

        public TextWriter CreateWriter(string path)
        {
            try
            {
                return new StreamWriter(path);
            }
            catch (Exception x)
            {
                // Make sure exceptions thrown from this method are only IOExceptions
                if ((x is IOException))
                    throw new IOException(string.Format(UtilResources.FileStreamManager_CreateStream_Unexpected_error_opening__0__, path), x);
                throw;
            }
        }

        public void Finish(TextWriter writer)
        {
            writer.Close();
        }

        public FileAttributes GetAttributes(string path)
        {
            return File.GetAttributes(path);
        }

        public long GetLength(string path)
        {
            return PathEx.GetTargetFileLength(path);
        }

        public bool Exists(string path)
        {
            return File.Exists(path) || Directory.Exists(path);
        }

        public void Delete(string path)
        {
            try
            {
                if (File.Exists(path))
                    FileEx.SafeDelete(path);
                else if (Directory.Exists(path))
                    DirectoryForceDelete(path);

            }
            catch (FileNotFoundException)
            {
            }
            catch(DirectoryNotFoundException)
            {                
            }
        }

        public void Commit(string pathTemp, string pathDestination, IPooledStream streamDest)
        {
            if (streamDest == null)
                Commit(pathTemp, pathDestination);
            else
            {
                _connectionPool.DisconnectWhile(streamDest, () => Commit(pathTemp, pathDestination));
            }
        }

        private static void Commit(string pathTemp, string pathDestination)
        {
            if (Directory.Exists(pathTemp))
            {
                try
                {
                    if (Directory.Exists(pathDestination))
                        DirectoryForceDelete(pathDestination);
                }
                catch (DirectoryNotFoundException)
                {
                }
                TryHelper.TryTwice(() => Directory.Move(pathTemp, pathDestination));
            }
            else
            {
                try
                {
                    string backupFile = GetBackupFileName(pathDestination);
                    FileEx.SafeDelete(backupFile, true);

                    // First try replacing the destination file, if it exists
                    if (File.Exists(pathDestination))
                    {
                        File.Replace(pathTemp, pathDestination, backupFile, true);
                        FileEx.SafeDelete(backupFile, true);
                        return;
                    }
                }
                catch (FileNotFoundException)
                {
                }

                // Or just move, if it does not.
                TryHelper.TryTwice(() => File.Move(pathTemp, pathDestination));
            }
        }

        private static string GetBackupFileName(string pathDestination)
        {
            string backupFile = FileSaver.TEMP_PREFIX + Path.GetFileName(pathDestination) + @".bak";
            string dirName = Path.GetDirectoryName(pathDestination);
            if (!string.IsNullOrEmpty(dirName))
                backupFile = Path.Combine(dirName, backupFile);
            // CONSIDER: Handle failure by trying a different name, or use a true temporary name?
            FileEx.SafeDelete(backupFile);
            return backupFile;
        }

        /// <summary>
        /// Recursive delete of a directory that removes the read-only flag
        /// from all files before attempting to remove them.  Necessary for
        /// deleting Analyst methods (*.m directories).
        /// </summary>
        private static void DirectoryForceDelete(string path)
        {
            foreach (var file in Directory.GetFiles(path))
            {
                var attr = File.GetAttributes(file);
                if ((attr & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(file,  attr & ~FileAttributes.ReadOnly);
                string fileLocal = file;
                FileEx.SafeDelete(fileLocal);
            }
            foreach (var directory in Directory.GetDirectories(path))
                DirectoryForceDelete(directory);
            DirectoryEx.SafeDelete(path);
        }

        public void SetCache(string path, string pathCache)
        {
            // Cache is only valid, if it has the same time stamp as the cached file.
            File.SetLastWriteTime(pathCache, PathEx.GetTargetLastWriteTime(path));
        }

        public bool IsCached(string path, string pathCache)
        {
            return Exists(pathCache) &&
                Equals(File.GetLastWriteTime(pathCache), PathEx.GetTargetLastWriteTime(path));
        }

        public string GetTempFileName(string basePath, string prefix)
        {
            return GetTempFileName(basePath, prefix, 0);
        }

        [SupportedOSPlatform("windows")]
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        static extern uint GetTempFileName(string lpPathName, string lpPrefixString,
            uint uUnique, [Out] StringBuilder lpTempFileName);

        private static string GetTempFileName(string basePath, string prefix, uint unique)
        {
            // 260 is MAX_PATH in Win32 windows.h header
            // 'sb' needs >0 size else GetTempFileName throws IndexOutOfRangeException.  260 is the most you'd want.
            StringBuilder sb = new StringBuilder(260);

            Directory.CreateDirectory(basePath);
            if (!OperatingSystem.IsWindows())
                return CreateTempFile(basePath, prefix);
            uint result = GetTempFileName(basePath, prefix, unique, sb);
            if (result == 0)
            {
                var lastWin32Error = Marshal.GetLastWin32Error();
                if (lastWin32Error == 5)
                {
                    throw new IOException(string.Format(UtilResources.FileStreamManager_GetTempFileName_Access_Denied__unable_to_create_a_file_in_the_folder___0____Adjust_the_folder_write_permissions_or_retry_the_operation_after_moving_or_copying_files_to_a_different_folder_, basePath));
                }
                else
                {
                    throw new IOException(TextUtil.LineSeparate(string.Format(UtilResources.FileStreamManager_GetTempFileName_Failed_attempting_to_create_a_temporary_file_in_the_folder__0__with_the_following_error_, basePath),
                        string.Format(UtilResources.FileStreamManager_GetTempFileName_Win32_Error__0__, lastWin32Error)));
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// What Win32 GetTempFileName does: creates an empty file named for up to three characters
        /// of the prefix followed by hex digits and .tmp, and returns its path.
        /// </summary>
        private static string CreateTempFile(string basePath, string prefix)
        {
            var namePrefix = prefix.Length > 3 ? prefix.Substring(0, 3) : prefix;
            var random = new Random();
            for (int attempt = 0; ; attempt++)
            {
                var path = Path.Combine(basePath, namePrefix + random.Next(0x10000).ToString(@"X") + @".tmp");
                try
                {
                    using (new FileStream(path, FileMode.CreateNew))
                    {
                    }
                    return path;
                }
                catch (Exception) when (attempt < 0x10000 && File.Exists(path))
                {
                    // Taken, so try another name
                }
            }
        }
    }

    [Serializable]
    public class FileModifiedException : IOException
    {
        public FileModifiedException()
        {
        }

        public FileModifiedException(string message) : base(message)
        {
        }

        public FileModifiedException(string message, Exception inner) : base(message, inner)
        {
        }

        // Formatter-based serialization: obsolete on .NET 8, which dropped BinaryFormatter, but this
        // constructor is part of the type's shape on both legs and subclasses chain to it.
#pragma warning disable SYSLIB0051
        protected FileModifiedException(
            SerializationInfo info,
            StreamingContext context) : base(info, context)
        {
        }
#pragma warning restore SYSLIB0051
    }

    public static class FileTimeEx
    {
        private const string TIME_STAMP_FORMAT = @"yyyy-MM-dd_HH-mm-ss";

        /// <summary>
        /// Appends a time stamp value to the given Skyline file name.
        /// </summary>
        /// <param name="fileName"></param>
        public static string GetTimeStampedFileName(string fileName)
        {
            string path;
            do
            {
                path = Path.Combine(Path.GetDirectoryName(fileName) ?? String.Empty,
                    Path.GetFileNameWithoutExtension(fileName) + @"_" +
                    DateTime.Now.ToString(TIME_STAMP_FORMAT) +
                    SrmDocumentSharing.EXT_SKY_ZIP);
            }
            while (File.Exists(path));
            return path;
        }

        /// <summary>
        /// The path a file rolls to: its name with <paramref name="time"/> before the extension
        /// (<c>name_yyyy-MM-dd_HH-mm-ss.ext</c>).
        /// </summary>
        public static string GetTimeStampedPath(string path, DateTime time)
        {
            return Path.Combine(Path.GetDirectoryName(path) ?? String.Empty,
                Path.GetFileNameWithoutExtension(path) + @"_" + time.ToString(TIME_STAMP_FORMAT) + Path.GetExtension(path));
        }

        /// <summary>
        /// Moves an existing file aside to <see cref="GetTimeStampedPath"/> stamped with its last
        /// write rather than with now, so a rolled log is named for when its run ended, not for when
        /// the next run started. A same-second collision takes a numeric suffix rather than
        /// overwriting. Returns the path the file moved to, or null when there was no file.
        /// </summary>
        public static string RollWithTimeStamp(string path)
        {
            if (!File.Exists(path))
                return null;
            string rolled = GetTimeStampedPath(path, File.GetLastWriteTime(path));
            string rolledStem = Path.Combine(Path.GetDirectoryName(rolled) ?? String.Empty, Path.GetFileNameWithoutExtension(rolled));
            for (int n = 1; File.Exists(rolled); n++)
                rolled = rolledStem + @"-" + n.ToString(CultureInfo.InvariantCulture) + Path.GetExtension(path);
            File.Move(path, rolled);
            return rolled;
        }
    }

    public static class DirectoryEx
    {
        /// <summary>
        /// Creates the parent directory for a file path, throwing if the
        /// path has no directory component (e.g. a root or invalid path).
        /// </summary>
        public static void CreateForFilePath(string filePath)
        {
            string dir = Path.GetDirectoryName(filePath);
            if (dir == null)
                throw new ArgumentException(@"Invalid file path: " + filePath);
            Directory.CreateDirectory(dir);
        }

        public static void SafeDelete(string path)
        {
            try
            {
                TryHelper.TryTwice(() =>
                    {
                        if (path != null && Directory.Exists(path)) // Don't waste time trying to delete something that's already deleted
                        {
                            Directory.Delete(path, true);
                        }
                    }, $@"Directory.Delete({path})");
            }
// ReSharper disable EmptyGeneralCatchClause
            catch (Exception) { }
// ReSharper restore EmptyGeneralCatchClause
        }

        public static string GetUniqueName(string dirName)
        {
            return Directory.Exists(dirName)
                       ? Helpers.GetUniqueName(dirName, value => !Directory.Exists(value))
                       : dirName;
        }

        public static void DirectoryCopy(string sourceDirName, string destDirName, bool copySubDirs)
        {
            // Get the subdirectories for the specified directory.
            DirectoryInfo dir = new DirectoryInfo(sourceDirName);           

            if (!dir.Exists)
            {
                throw new DirectoryNotFoundException(
                    UtilResources.DirectoryEx_DirectoryCopy_Source_directory_does_not_exist_or_could_not_be_found__
                    + sourceDirName);
            }
            DirectoryInfo[] dirs = dir.GetDirectories();

            // If the destination directory doesn't exist, create it. 
            if (!Directory.Exists(destDirName))
            {
                Directory.CreateDirectory(destDirName);
            }

            // Get the files in the directory and copy them to the new location.
            FileInfo[] files = dir.GetFiles();
            foreach (FileInfo file in files)
            {
                string temppath = Path.Combine(destDirName, file.Name);
                file.CopyTo(temppath, false);
            }

            // If copying subdirectories, copy them and their contents to new location. 
            if (copySubDirs)
            {
                foreach (DirectoryInfo subdir in dirs)
                {
                    string temppath = Path.Combine(destDirName, subdir.Name);
                    DirectoryCopy(subdir.FullName, temppath, true);
                }
            }
        }

        /// <summary>
        /// Checks to see if the path looks like it is a temporary folder that Windows extracts zip contents to
        /// when a user opens a file inside of the zip.
        /// Sets zipFileName to the name of the .zip file.
        /// </summary>
        public static bool IsTempZipFolder(string path, out string zipFileName)
        {
            zipFileName = null;
            int indexAppData = path.IndexOf(@"appdata\local\temp", StringComparison.OrdinalIgnoreCase);
            if (indexAppData < 0)
            {
                return false;
            }

            int indexZipExtension = path.IndexOf(@".zip\", indexAppData, StringComparison.OrdinalIgnoreCase);
            if (indexZipExtension < 0)
            {
                return false;
            }

            zipFileName = Path.GetFileName(path.Substring(0, indexZipExtension + 4));

            // Windows usually prepends "Temp1_" to the name of the folder, so strip that off if present
            if (zipFileName.StartsWith(@"Temp1_"))
            {
                zipFileName = zipFileName.Substring(6);
            }
            return true;
        }

        /// <summary>
        /// Returns true if a new file can be created in directoryPath.
        /// </summary>
        public static bool IsWritable(string directoryPath)
        {
            if (!Directory.Exists(directoryPath))
                throw new DirectoryNotFoundException(directoryPath);

            try
            {
                // generate random filenames until the path doesn't exist (technically has a race condition, but extremely unlikely)
                string randomFilepath;
                do
                {
                    randomFilepath = Path.Combine(directoryPath, Path.GetRandomFileName());
                } while (File.Exists(randomFilepath));

                // create the file with write permission
                using (new FileStream(randomFilepath, FileMode.Create, FileAccess.ReadWrite))
                {
                }

                // cleanup the file
                File.Delete(randomFilepath);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static void CreateLongPath(string path)
        {
            try
            {
                string longPath = path.ToLongPath();
                TryHelper.TryTwice(() =>
                {
                    if (path != null && !Directory.Exists(longPath)) // Don't waste time trying to create a directory that already exists
                    {
                        Directory.CreateDirectory(longPath);
                    }
                });
            }
            // ReSharper disable EmptyGeneralCatchClause
            catch (Exception) { }
            // ReSharper restore EmptyGeneralCatchClause
        }

        public static void SafeDeleteLongPath(string path)
        {
            try
            {
                string longPath = path.ToLongPath();
                TryHelper.TryTwice(() =>
                    {
                        if (path != null && Directory.Exists(longPath)) // Don't waste time trying to delete something that's already deleted
                        {
                            Directory.Delete(longPath, true);
                        }
                    }, $@"Directory.Delete({longPath})");
            }
            // ReSharper disable EmptyGeneralCatchClause
            catch (Exception) { }
            // ReSharper restore EmptyGeneralCatchClause
        }

        public static bool ExistsLongPath(string path)
        {
            return Directory.Exists(path.ToLongPath());
        }
    }

    /// <summary>
    /// Utility class to update progress while reading a large file line by line.
    /// </summary>
    public sealed class LineReaderWithProgress : StreamReader
    {
        private readonly IProgressMonitor _progressMonitor;
        private IProgressStatus _status;
        private long _totalChars;
        private long _charsRead;

        /// <param name="path">File to read</param>
        /// <param name="progressMonitor">Told how much has been read</param>
        /// <param name="status">Initial status</param>
        /// <param name="displayPath">File to name in progress messages, if the one being read is a copy of it</param>
        public LineReaderWithProgress(string path, IProgressMonitor progressMonitor, IProgressStatus status = null, string displayPath = null) : base(path, Encoding.UTF8)
        {
            _progressMonitor = progressMonitor;
            _status = (status ?? new ProgressStatus()).ChangeMessage(Path.GetFileName(displayPath ?? path));
            _totalChars = PathEx.GetTargetFileLength(PathEx.SafePath(path));
        }

        public override string ReadLine()
        {
            var result = base.ReadLine();
            if (result != null)
            {
                _charsRead += result.Length + 1; // This will be increasingly wrong if file has CRLF instead of just LF but should be good enough for a progress bar 
            }
            if (_progressMonitor != null)
            {
                if (_progressMonitor.IsCanceled)
                {
                    throw new OperationCanceledException();
                }
                _status = _status.UpdatePercentCompleteProgress(_progressMonitor, _charsRead, _totalChars);
            }
            return result;
        }

        protected override void Dispose(bool disposing)
        {
            // Make sure we reach 100%
            if (_progressMonitor != null)
                _status.UpdatePercentCompleteProgress(_progressMonitor, _totalChars, _totalChars);

            base.Dispose(disposing);
        }
    }



    /// <summary>
    /// Utility class to update progress while reading a Skyline document.
    /// </summary>
    public sealed class HashingStreamReaderWithProgress : StreamReader
    {
        private readonly IProgressMonitor _progressMonitor;
        private IProgressStatus _status;
        private long _totalChars;
        private long _charsRead;

        public HashingStreamReaderWithProgress(string path, IProgressMonitor progressMonitor)
            : base(HashingStream.CreateReadStream(path), Encoding.UTF8)
        {
            _progressMonitor = progressMonitor;
            _status = new ProgressStatus(Path.GetFileName(path));
            _totalChars = PathEx.GetTargetFileLength(PathEx.SafePath(path));
        }

        public HashingStream Stream
        {
            get { return (HashingStream) BaseStream; }
        }

        public override int Read(char[] buffer, int index, int count)
        {
            if (_progressMonitor.IsCanceled)
                throw new OperationCanceledException();
            var byteCount = base.Read(buffer, index, count);
            _charsRead += byteCount;
            _status = _status.UpdatePercentCompleteProgress(_progressMonitor, _charsRead, _totalChars);
            return byteCount;
        }
    }

    public sealed class StringListReader : TextReader
    {
        private readonly IList<string> _lines;
        private int _currentLine;

        public StringListReader(IList<string> lines)
        {
            _lines = lines;
        }

        public override string ReadLine()
        {
            if (_currentLine < _lines.Count)
                return _lines[_currentLine++];
            return null;
        }
    }


    public sealed class FileSaver : IDisposable
    {
        public const string TEMP_PREFIX = "~SK";

        /// <summary>
        /// When true, undisposed <see cref="FileSaver"/> instances are recorded with the
        /// stack that created them. Default false - even capturing frames is more than a
        /// temporary file should pay for outside a test. Driven by
        /// <see cref="FileStreamManager.StartTrackingHistory"/> along with the pooled streams,
        /// so a test turns on one switch and gets both.
        /// </summary>
        private static bool _trackHistory;

        private static readonly Dictionary<string, StackTrace> UNDISPOSED_HISTORY =
            new Dictionary<string, StackTrace>();

        public static void StartTrackingHistory()
        {
            lock (UNDISPOSED_HISTORY)
            {
                UNDISPOSED_HISTORY.Clear();
                _trackHistory = true;
            }
        }

        public static void EndTrackingHistory()
        {
            lock (UNDISPOSED_HISTORY)
            {
                _trackHistory = false;
                UNDISPOSED_HISTORY.Clear();
            }
        }

        /// <summary>
        /// Reports every temporary file still held by an undisposed <see cref="FileSaver"/>,
        /// with the stack that created it, or null when there are none. These do not reach
        /// <see cref="ConnectionPool.ReportPooledConnections"/>, because a FileSaver stream is
        /// a plain <see cref="FileStream"/> that never enters the pool - which is what made a
        /// leaked one show up only as a locked file with no explanation.
        /// </summary>
        public static string ReportUndisposed()
        {
            lock (UNDISPOSED_HISTORY)
            {
                if (UNDISPOSED_HISTORY.Count == 0)
                    return null;

                var sb = new StringBuilder();
                foreach (var entry in UNDISPOSED_HISTORY)
                {
                    sb.AppendLine(string.Format(@"Undisposed FileSaver: {0}", entry.Key));
                    sb.AppendLine(entry.Value.ToString()); // Resolves the frames to text, here and only here
                }
                return sb.ToString();
            }
        }

        private readonly IStreamManager _streamManager;
        private Stream _stream;

        /// <summary>
        /// Construct an instance of <see cref="FileSaver"/> to manage saving to a temporary
        /// file, and then renaming to the final destination.
        /// </summary>
        /// <param name="fileName">File path to the final destination</param>
        /// <param name="createStream">If true, create a Stream for the temporary file</param>
        /// <throws>IOException</throws>
        public FileSaver(string fileName, bool createStream = false)
            : this(fileName, FileStreamManager.Default, createStream)
        {
        }

        /// <summary>
        /// Construct an instance of <see cref="FileSaver"/> to manage saving to a temporary
        /// file, and then renaming to the final destination.
        /// </summary>
        /// <param name="fileName">File path to the final destination</param>
        /// <param name="streamManager">A stream manager for either disk or memory access</param>
        /// <param name="createStream">If true, create a Stream for the temporary file</param>
        /// <throws>IOException</throws>
        public FileSaver(string fileName, IStreamManager streamManager, bool createStream = false)
        {
            _streamManager = streamManager;

            RealName = fileName;

            string dirName = Path.GetDirectoryName(fileName);
            string tempName = _streamManager.GetTempFileName(dirName, TEMP_PREFIX);
            // If the directory name is returned, then starting path was bogus.
            if (!Equals(dirName, tempName))
                SafeName = tempName;
            if (_trackHistory && SafeName != null)
            {
                // A StackTrace only captures the frames. Resolving them to text is what costs,
                // and that is deferred to ReportUndisposed(), which runs once per failure
                // rather than on every temporary file created.
                lock (UNDISPOSED_HISTORY) { UNDISPOSED_HISTORY[SafeName] = new StackTrace(true); }
            }
            if (createStream)
                CreateStream();
        }

        public void CreateStream()
        {
            if (_stream == null)
                _stream = new FileStream(SafeName, FileMode.Create, FileAccess.ReadWrite);
        }

        public Stream Stream
        {
            get { return _stream; }
            set { _stream = value; }
        }

        public FileStream FileStream
        {
            get { return _stream as FileStream; }
        }

        /// <summary>
        /// True if the file can be saved. The Skyline UI has an overload that also tells the
        /// user why not.
        /// </summary>
        public bool CanSave()
        {
            try
            {
                CheckException();
                return true;
            }
            catch (FileNotFoundException) { }
            catch (UnauthorizedAccessException) { }

            return false;
        }

        public void CheckException()
        {
            if (SafeName == null)
            {
                throw new DirectoryNotFoundException(
                    string.Format(UtilResources.FileSaver_CanSave_Cannot_save_to__0__Check_the_path_to_make_sure_the_directory_exists, RealName));
            }

            if (_streamManager.Exists(RealName))
            {
                try
                {
                    if ((_streamManager.GetAttributes(RealName) & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                    {
                        throw new UnauthorizedAccessException(
                            string.Format(UtilResources.FileSaver_CanSave_Cannot_save_to__0__The_file_is_read_only, RealName));
                    }
                }
                catch (FileNotFoundException)
                {
                }
            }
        }

        public string SafeName { get; private set; }

        public string RealName { get; private set; }

        public void CopyFile(string sourceFile)
        {
            // Copy the specified file to the new name using a FileSaver
            CheckException();
            File.Copy(sourceFile, SafeName, true);
        }

        public bool Commit()
        {
            return Commit(null);
        }

        public bool Commit(IPooledStream streamDest)
        {
            // This is where the file that got written is renamed to the desired file.
            // Dispose() will do any necessary temporary file clean-up.

            if (string.IsNullOrEmpty(SafeName))
                return false;

            if (_stream != null)
            {
                _stream.Close();
                _stream = null;
            }

            _streamManager.Commit(SafeName, RealName, streamDest);

            // Also move any files with maching basenames (useful for debugging with extra output files
//            foreach (var baseMatchFile in Directory.EnumerateFiles(Path.GetDirectoryName(SafeName) ?? @".", Path.GetFileNameWithoutExtension(SafeName) + @".*"))
//            {
//                _streamManager.Commit(baseMatchFile, Path.ChangeExtension(RealName, baseMatchFile.Substring(SafeName.LastIndexOf('.'))), null);
//            }

            Dispose();

            return true;
        }

        public void Dispose()
        {
            if (_trackHistory && SafeName != null)
            {
                lock (UNDISPOSED_HISTORY) { UNDISPOSED_HISTORY.Remove(SafeName); }
            }
            if (_stream != null)
            {
                try
                {
                    _stream.Close();
                }
                catch (Exception e)
                {
                    Messages.WriteAsyncDebugMessage(@"Exception in FileSaver.Dispose: {0}", e);
                }
                _stream = null;
            }

            // Get rid of the temporary file, if it still exists.

            if (!string.IsNullOrEmpty(SafeName))
            {
                try
                {
                    if (_streamManager.Exists(SafeName))
                        _streamManager.Delete(SafeName);
                }
                catch (Exception e)
                {
                    Messages.WriteAsyncDebugMessage(@"Exception in FileSaver.Dispose: {0}", e);
                }
                // Make sure any further calls to Dispose() do nothing.
                SafeName = null;
            }          
        }
    }

    public class TemporaryDirectory : IDisposable
    {
        public const string TEMP_PREFIX = "~SK";

        public TemporaryDirectory(string dirPath = null, string tempPrefix = TEMP_PREFIX)
        {
            if (string.IsNullOrEmpty(dirPath))
                DirPath = Path.Combine(Path.GetTempPath(), tempPrefix + PathEx.GetRandomFileName()); // N.B. FileEx.GetRandomFileName adds unusual characters in test mode
            else
                DirPath = dirPath;
            TryHelper.TryTwice(() => Directory.CreateDirectory(DirPath));
        }

        public string DirPath { get; private set; }

        public void Dispose()
        {
            DirectoryEx.SafeDelete(DirPath);
        }
    }

    public class TemporaryEnvironmentVariable : IDisposable
    {
        public TemporaryEnvironmentVariable(string name, string newValue)
        {
            Name = name;
            OldValue = Environment.GetEnvironmentVariable(name);
            NewValue = newValue;
            Environment.SetEnvironmentVariable(name, newValue);
        }

        public string Name { get; }
        public string OldValue { get; }
        public string NewValue { get; }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable(Name, OldValue);
        }
    }

    public static class FastRead
    {
        /// <summary>
        /// Direct read of a byte array using p-invoke of Win32 ReadFile.  This seems
        /// to coexist with FileStream reading that the write version, but its use case
        /// is tightly limited.
        /// <para>
        /// Contributed by Randy Kern.  See:
        /// http://randy.teamkern.net/2009/02/reading-arrays-from-files-in-c-without-extra-copy.html
        /// </para>
        /// </summary>
        /// <param name="file">File handler returned from <see cref="FileStream.SafeFileHandle"/></param>
        /// <param name="bytes">Pointer to buffer for results</param>
        /// <param name="byteCount">How many bytes to read</param>
        public static unsafe void ReadBytes(SafeHandle file, byte* bytes, int byteCount)
        {
            // Callers read the slow way when this fails
            if (!OperatingSystem.IsWindows())
                throw new BulkReadException();
            uint bytesRead;
            bool ret = Kernel32Unsafe.ReadFile(file, bytes, (uint)byteCount, &bytesRead, null);
            if (!ret || bytesRead != byteCount)
            {
                // If nothing was read, it may be possible to recover by
                // reading the slow way.
                if (bytesRead == 0)
                    throw new BulkReadException();
                throw new InvalidDataException();
            }
        }

        /// <summary>
        /// Read an array of floats from a file using p-invoke of Win32 ReadFile.
        /// This might seem like a good candidate for a generic template, but C# can't
        /// "fix" the address of a managed type.
        /// </summary>
        /// <param name="file">File handler returned from <see cref="FileStream.SafeFileHandle"/></param>
        /// <param name="data">Array of floats to be read</param>
        /// <param name="itemCount">How many floats to read</param>
        /// <param name="offset">Optional offset specifies where to put items in the array</param>
        public static unsafe void ReadFloats(SafeHandle file, float[] data, int itemCount, int offset = 0)
        {
            fixed (float* p = &data[offset])
            {
                ReadBytes(file, (byte*)p, itemCount * sizeof(float));
            }
        }

        /// <summary>
        /// Set file pointer position.
        /// </summary>
        /// <param name="file"></param>
        /// <param name="position"></param>
        public static unsafe void SetFilePointer(SafeHandle file, long position)
        {
            if (!OperatingSystem.IsWindows())
                throw new BulkReadException();
            Kernel32Unsafe.SetFilePointerEx(file, position, null, 0);
        }
    }

    public static class FastWrite
    {
        /// <summary>
        /// Direct write of byte array using p-invoke of Win32 WriteFile.  This cannot
        /// be mixed with standard writes to a FileStream, or .NET throws an exception
        /// about the file location not being what it expected.
        /// </summary>
        /// <param name="file">File handler returned from <see cref="FileStream.SafeFileHandle"/></param>
        /// <param name="bytes">Pointer to buffer to be written</param>
        /// <param name="byteCount">How many bytes to write</param>
        public static unsafe void WriteBytes(SafeHandle file, byte* bytes, int byteCount)
        {
            // Callers write the slow way when this fails
            if (!OperatingSystem.IsWindows())
                throw new BulkReadException();
            uint bytesWritten;
            bool ret = Kernel32Unsafe.WriteFile(file, bytes, (uint)byteCount, &bytesWritten, null);
            if (!ret || bytesWritten != byteCount)
                throw new IOException();
        }

        /// <summary>
        /// Write an array of floats to a file using p-invoke of Win32 WriteFile.
        /// This might seem like a good candidate for a generic template, but C# can't
        /// "fix" the address of a managed type.
        /// </summary>
        /// <param name="file">File handler returned from <see cref="FileStream.SafeFileHandle"/></param>
        /// <param name="data">Array of floats to be written</param>
        /// <param name="index">Index in data array to write from</param>
        /// <param name="itemCount">Number of elements to write</param>
        public static unsafe void WriteFloats(SafeHandle file, float[] data, int index, int itemCount)
        {
            fixed (float* p = &data[index])
            {
                WriteBytes(file, (byte*)p, itemCount * sizeof(float));
            }
        }

        /// <summary>
        /// Write an array of ints to a file using p-invoke of Win32 WriteFile.
        /// This might seem like a good candidate for a generic template, but C# can't
        /// "fix" the address of a managed type.
        /// </summary>
        /// <param name="file">File handler returned from <see cref="FileStream.SafeFileHandle"/></param>
        /// <param name="data">Array of ints to be written</param>
        /// <param name="index">Index in data array to write from</param>
        /// <param name="itemCount">Number of elements to write</param>
        public static unsafe void WriteInts(SafeHandle file, int[] data, int index, int itemCount)
        {
            fixed (int* p = &data[index])
            {
                WriteBytes(file, (byte*)p, itemCount * sizeof(int));
            }
        }

        /// <summary>
        /// Write an array of shorts to a file using p-invoke of Win32 WriteFile.
        /// This might seem like a good candidate for a generic template, but C# can't
        /// "fix" the address of a managed type.
        /// </summary>
        /// <param name="file">File handler returned from <see cref="FileStream.SafeFileHandle"/></param>
        /// <param name="data">Array of shorts to be written</param>
        /// <param name="index">Index in data array to write from</param>
        /// <param name="itemCount">Number of elements to write</param>
        public static unsafe void WriteShorts(SafeHandle file, short[] data, int index, int itemCount)
        {
            fixed (short* p = &data[index])
            {
                WriteBytes(file, (byte*)p, itemCount * sizeof(short));
            }
        }
    }

    /// <summary>
    /// A TextWriter that writes to two underlying writers simultaneously.
    /// Useful for capturing command output to a buffer while still echoing it
    /// to a live destination (log, immediate window, console).
    /// </summary>
    public class TeeTextWriter : TextWriter
    {
        private readonly TextWriter _writer1;
        private readonly TextWriter _writer2;

        public TeeTextWriter(TextWriter writer1, TextWriter writer2)
        {
            _writer1 = writer1 ?? Null;
            _writer2 = writer2 ?? Null;
        }

        public override Encoding Encoding => _writer1.Encoding;

        public override void Write(char value)
        {
            _writer1.Write(value);
            _writer2.Write(value);
        }

        public override void Write(string value)
        {
            _writer1.Write(value);
            _writer2.Write(value);
        }

        public override void WriteLine(string value)
        {
            _writer1.WriteLine(value);
            _writer2.WriteLine(value);
        }

        public override void WriteLine()
        {
            _writer1.WriteLine();
            _writer2.WriteLine();
        }

        public override void Flush()
        {
            _writer1.Flush();
            _writer2.Flush();
        }
    }

    public class NamedPipeServerConnector
    {
        private static readonly object SERVER_CONNECTION_LOCK = new object();
        private bool _connected;
        
        public bool WaitForConnection(NamedPipeServerStream serverStream, string outPipeName)
        {
            Thread connector = new Thread(() =>
            {
                serverStream.WaitForConnection();

                lock (SERVER_CONNECTION_LOCK)
                {
                    _connected = true;
                    Monitor.Pulse(SERVER_CONNECTION_LOCK);
                }
            });

            connector.Start();

            bool connected;
            lock (SERVER_CONNECTION_LOCK)
            {
                Monitor.Wait(SERVER_CONNECTION_LOCK, 5 * 1000);
                connected = _connected;
            }

            if (!connected)
            {
                // Clear the waiting thread.
                try
                {
                    using (var pipeFake = new NamedPipeClientStream(@"SkylineOutputPipe"))
                    {
                        pipeFake.Connect(10);
                    }
                    return false;
                }
                catch (Exception)
                {
                    return false;
                }
            }
            return true;
        }
    }

    public static class SkylineProcessRunner
    {
        /// <summary>
        /// Kill a process, and all of its children, grandchildren, etc.
        /// </summary>
        /// <param name="pid">The Process ID of the process to be killed</param>
        private static void KillProcessAndDescendants(int pid)
        {
            // Cannot close 'system idle process'.
            if (pid == 0)
            {
                return;
            }
            if (!OperatingSystem.IsWindows())
            {
                KillProcessTree(pid);
                return;
            }
            var searcher = new ManagementObjectSearcher(@"Select * From Win32_Process Where ParentProcessID=" + pid);
            var moc = searcher.Get();
            foreach (var mo in moc)
            {
                KillProcessAndDescendants(Convert.ToInt32(mo[@"ProcessID"]));
            }
            try
            {
                var proc = Process.GetProcessById(pid);
                if (!proc.HasExited)
                    proc.Kill();
            }
            catch (ArgumentException)
            {
                // Process already exited.
            }
        }

        /// <summary>
        /// Off Windows, where there is no WMI to walk the descendants with.
        /// </summary>
        private static void KillProcessTree(int pid)
        {
            try
            {
                var proc = Process.GetProcessById(pid);
                if (!proc.HasExited)
                    proc.Kill(true);
            }
            catch (Exception) when (!IsProcessRunning(pid))
            {
                // Exited before it could be killed
            }
        }

        private static bool IsProcessRunning(int pid)
        {
            try
            {
                return !Process.GetProcessById(pid).HasExited;
            }
            catch (ArgumentException)
            {
                // No process has the id
                return false;
            }
        }

        /// <summary>
        /// Runs the SkylineProcessRunner executable file with the given arguments. These arguments
        /// are passed to CMD.exe within the NamedPipeProcessRunner
        /// </summary>
        /// <param name="arguments">The arguments to run at the command line</param>
        /// <param name="runAsAdministrator">If true, this process will be run as administrator, which
        ///     allows for the CMD.exe process to be ran with elevated privileges</param>
        /// <param name="writer">The textwriter to which the command lines output will be written to</param>
        /// <param name="createNoWindow">Whether or not execution runs in its own window</param>
        /// <param name="cancellationToken">Allows to Cancel</param>
        /// <returns>The exitcode of the CMD process ran with the specified arguments</returns>
        public static int RunProcess(string arguments, bool runAsAdministrator, TextWriter writer, bool createNoWindow = false, CancellationToken cancellationToken = default )
        {
            // create GUID
            string guidSuffix = string.Format(@"-{0}", Guid.NewGuid());
            var startInfo = new ProcessStartInfo
            {
                CreateNoWindow = createNoWindow,
                UseShellExecute = !createNoWindow,
                FileName = GetSkylineProcessRunnerExePath(),
                Arguments = guidSuffix + @" " + arguments,
            };
                
            if (runAsAdministrator)
                startInfo.Verb = @"runas";

            var process = new Process {StartInfo = startInfo};
            string pipeName = @"SkylineProcessRunnerPipe" + guidSuffix;

            using (var pipeStream = new NamedPipeServerStream(pipeName))
            {
                try
                {
                    process.Start();
                }
                catch (System.ComponentModel.Win32Exception win32Exception)
                {
                    const int ERROR_CANCELLED = 1223;
                    // If the user cancelled running as an administrator, then try again
                    // not as administrator
                    if (runAsAdministrator && win32Exception.NativeErrorCode == ERROR_CANCELLED)
                    {
                        return RunProcess(arguments, false, writer, createNoWindow, cancellationToken);
                    }
                    throw;
                }

                var namedPipeServerConnector = new NamedPipeServerConnector();
                if (namedPipeServerConnector.WaitForConnection(pipeStream, pipeName))
                {
                    var reader = new StreamReader(pipeStream, new UTF8Encoding(false, true), true, 1024 * 1024);

                    using var registration = cancellationToken.Register(o =>
                    {
                        // Nothing may escape here. A token cancelled by a timer runs this on a
                        // ThreadPool thread, where an exception is unhandled and takes the process
                        // down; KillProcessAndDescendants queries WMI and calls Process.Kill, both of
                        // which throw for reasons that have nothing to do with us (WMI busy, an
                        // elevated child, a PID that exited in between). Failing to kill leaves the
                        // wait below to run its course, which is the same place we were without it.
                        try
                        {
                            KillProcessAndDescendants(process.Id);
                        }
                        catch (Exception x)
                        {
                            Messages.WriteAsyncDebugMessage(@"Could not kill process tree {0}: {1}", pipeName, x.Message);
                        }
                    }, null);

                    while (reader.ReadLine() is { } line)
                    {
                        writer.WriteLine(line);
                    }

                    // Block rather than spinning on a flag set from Process.Exited. That flag was a
                    // non-volatile captured local written on a ThreadPool thread, so once this loop
                    // got hot the JIT hoisted the read into a register and never observed the write.
                    // The thread then spun on a core forever and RunProcess never returned, which
                    // made everything downstream of the caller unreachable - including any caller's
                    // timeout, which cannot fire from a call that never returns. A race, so it was intermittent: when Exited fired before the loop got
                    // hot the flag was already set and the call returned normally.
                    process.WaitForExit();

                    return process.ExitCode;
                }
                else
                {
                    throw new IOException(@"Error running process"); // CONSIDER: localize? Does user see this?
                }
            }
        }

        private static string GetSkylineProcessRunnerExePath()
        {
            string skylineFolder = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            return Path.Combine(skylineFolder ?? string.Empty, @"SkylineProcessRunner.exe");
        }
    }
    
    [SupportedOSPlatform("windows")]
    internal static class Kernel32Unsafe
    {
        [DllImport("kernel32", SetLastError = true)]
        internal static extern unsafe bool ReadFile(
            SafeHandle hFile,
            byte* lpBuffer,
            UInt32 numberOfBytesToRead,
            UInt32* lpNumberOfBytesRead,
            NativeOverlapped* lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern unsafe bool WriteFile(
            SafeHandle handle,
            byte* lpBuffer,
            UInt32 numBytesToWrite,
            UInt32* numBytesWritten,
            NativeOverlapped* lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern unsafe bool SetFilePointerEx(
            SafeHandle handle,
            Int64 liDistanceToMove,
            Int64* lpNewFilePointer,
            UInt32 dwMoveMethod);
    }
}
