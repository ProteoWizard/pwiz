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
using System.IO;
using System.IO.Pipelines;
using System.Threading;

namespace pwiz.Skyline.RemoteReports
{
    /// <summary>
    /// Reads another stream on a thread of its own, ahead of the consumer, holding up to
    /// <see cref="MAX_BUFFERED_BYTES"/>. For a zip entry on a web server, that thread makes the
    /// requests and decompresses the data, so downloading overlaps with parsing instead of
    /// alternating with it. Disposing it disposes the other stream.
    /// </summary>
    public sealed class ReadAheadStream : Stream
    {
        public const int MAX_BUFFERED_BYTES = 64 * 1024 * 1024;
        private const int READ_SIZE = 256 * 1024;

        private readonly Stream _source;
        private readonly Pipe _pipe = new Pipe(new PipeOptions(pauseWriterThreshold: MAX_BUFFERED_BYTES,
            resumeWriterThreshold: MAX_BUFFERED_BYTES / 2, useSynchronizationContext: false));
        private readonly Stream _reader;
        private readonly CancellationTokenSource _cancellationTokenSource = new CancellationTokenSource();
        private readonly Thread _thread;
        private bool _disposed;

        public ReadAheadStream(Stream source)
        {
            _source = source;
            _reader = _pipe.Reader.AsStream();
            _thread = new Thread(ReadSource) { IsBackground = true, Name = nameof(ReadAheadStream) };
            _thread.Start();
        }

        public override bool CanRead
        {
            get { return true; }
        }

        public override bool CanSeek
        {
            get { return false; }
        }

        public override bool CanWrite
        {
            get { return false; }
        }

        public override long Length
        {
            get { throw new NotSupportedException(); }
        }

        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return _reader.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            return _reader.Read(buffer);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                // Ends a wait for room in the buffer; a read already in progress finishes first
                _cancellationTokenSource.Cancel();
                _pipe.Reader.Complete();
                _thread.Join();
                _source.Dispose();
                _cancellationTokenSource.Dispose();
            }
            base.Dispose(disposing);
        }

        private void ReadSource()
        {
            var writer = _pipe.Writer;
            try
            {
                int count;
                while ((count = _source.Read(writer.GetMemory(READ_SIZE).Span)) > 0)
                {
                    writer.Advance(count);
                    // Waits while the buffer is full
                    if (writer.FlushAsync(_cancellationTokenSource.Token).AsTask().GetAwaiter().GetResult().IsCompleted)
                        break;
                }
                writer.Complete();
            }
            catch (Exception exception)
            {
                // The consumer's next read throws it
                writer.Complete(exception);
            }
        }
    }
}
