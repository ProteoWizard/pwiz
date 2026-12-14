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
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.SkylineAlgorithms.Formats.Zip;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// Checks that <see cref="HttpRangeStream"/> reads the same bytes as the file on the server,
    /// downloading little more than what is read, against a server simulated in memory.
    /// </summary>
    [TestClass]
    public class HttpRangeStreamTest : AbstractUnitTest
    {
        private static readonly Uri FILE_URI = new Uri(@"https://example.com/webdav/Folder/@files/Document.sky.zip");

        /// <summary>Larger than the kept end of the file and several windows.</summary>
        private const int FILE_LENGTH = HttpRangeStream.TAIL_SIZE + 10 * HttpRangeStream.WINDOW_SIZE + 12345;

        [TestMethod]
        public void TestHttpRangeStreamReadsWholeFile()
        {
            var file = MakeFile();
            var server = new RangeServer(file);
            using var stream = Open(server);
            Assert.AreEqual(file.Length, stream.Length);

            var copy = new MemoryStream();
            var buffer = new byte[10000];
            int count;
            while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                copy.Write(buffer, 0, count);
            CollectionAssert.AreEqual(file, copy.ToArray());

            // The end on open, one window at the start, then one response for the rest
            Assert.AreEqual(3, stream.RequestCount);
            Assert.AreEqual(file.Length, stream.BytesFetched, @"No part of the file should be fetched twice");
        }

        [TestMethod]
        public void TestHttpRangeStreamRandomAccess()
        {
            var file = MakeFile();
            using var stream = Open(new RangeServer(file));
            var random = new Random(1);
            for (int i = 0; i < 50; i++)
            {
                int offset = random.Next(file.Length);
                int length = random.Next(1, 3 * HttpRangeStream.WINDOW_SIZE);
                stream.Position = offset;
                var buffer = new byte[length];
                int total = 0;
                int count;
                while (total < length && (count = stream.Read(buffer, total, length - total)) > 0)
                    total += count;
                Assert.AreEqual(Math.Min(length, file.Length - offset), total);
                CollectionAssert.AreEqual(file.Skip(offset).Take(total).ToArray(), buffer.Take(total).ToArray());
            }
        }

        [TestMethod]
        public void TestHttpRangeStreamReconnects()
        {
            var file = MakeFile();
            // The response that streams the file breaks partway, once
            var server = new RangeServer(file) { BreakAfterBytes = 3 * HttpRangeStream.WINDOW_SIZE };
            using var stream = Open(server);
            stream.RetryDelay = TimeSpan.Zero;
            var copy = new MemoryStream();
            stream.CopyTo(copy);
            CollectionAssert.AreEqual(file, copy.ToArray());
            Assert.AreEqual(1, stream.Reconnects);
        }

        [TestMethod]
        public void TestHttpRangeStreamReconnectsAfterStall()
        {
            var file = MakeFile();
            // The response that streams the file stops sending partway, without closing, once
            var server = new RangeServer(file) { StallAfterBytes = 3 * HttpRangeStream.WINDOW_SIZE };
            using var stream = Open(server);
            stream.RetryDelay = TimeSpan.Zero;
            stream.StallTimeout = TimeSpan.FromMilliseconds(200);
            var copy = new MemoryStream();
            stream.CopyTo(copy);
            CollectionAssert.AreEqual(file, copy.ToArray());
            Assert.AreEqual(1, stream.Reconnects);
        }

        [TestMethod]
        public void TestHttpRangeStreamRefusesChangedFile()
        {
            var file = MakeFile();
            var server = new RangeServer(file);
            using var stream = Open(server);
            // Replaced on the server after it was opened
            server.File = MakeFile(FILE_LENGTH + 1);
            stream.RetryDelay = TimeSpan.Zero;
            var buffer = new byte[100];
            AssertEx.ThrowsException<IOException>(() => stream.Read(buffer, 0, buffer.Length));
            Assert.AreEqual(0, stream.Reconnects, @"A changed file should not be retried");
        }

        [TestMethod]
        public void TestHttpRangeStreamServerIgnoresRange()
        {
            var server = new RangeServer(MakeFile()) { IgnoreRange = true };
            AssertEx.ThrowsException<IOException>(() => Open(server));
        }

        [TestMethod]
        public void TestHttpRangeStreamAccessDenied()
        {
            var server = new RangeServer(MakeFile()) { RefuseWith = HttpStatusCode.Unauthorized };
            AssertEx.ThrowsException<HttpRequestException>(() =>
                {
                    using var stream = Open(server);
                },
                exception => Assert.AreEqual(HttpStatusCode.Unauthorized, exception.StatusCode));
        }

        [TestMethod]
        public void TestHttpRangeStreamSmallFile()
        {
            // Shorter than the end fetched on open, which is then the whole file
            var file = MakeFile(1000);
            var server = new RangeServer(file);
            using var stream = Open(server);
            var copy = new MemoryStream();
            stream.CopyTo(copy);
            CollectionAssert.AreEqual(file, copy.ToArray());
            Assert.AreEqual(1, stream.RequestCount);
        }

        private static byte[] MakeFile(int length = FILE_LENGTH)
        {
            var bytes = new byte[length];
            new Random(length).NextBytes(bytes);
            return bytes;
        }

        private static HttpRangeStream Open(RangeServer server)
        {
            return HttpRangeStream.Open(new HttpClient(server), FILE_URI);
        }

        /// <summary>
        /// Answers GET requests for one file the way LabKey's WebDAV does: a Range request with a
        /// 206 and the bytes asked for, cut short at the end of the file.
        /// </summary>
        private sealed class RangeServer : HttpMessageHandler
        {
            public RangeServer(byte[] file)
            {
                File = file;
            }

            public byte[] File { get; set; }

            /// <summary>Answer with the whole file and a 200, as a server that cannot read part of a file does.</summary>
            public bool IgnoreRange { get; set; }

            /// <summary>Refuse every request with this status.</summary>
            public HttpStatusCode? RefuseWith { get; set; }

            /// <summary>Break the first response longer than this after this many bytes.</summary>
            public int? BreakAfterBytes { get; set; }

            /// <summary>Stop sending the first response longer than this after this many bytes, until it is disposed.</summary>
            public int? StallAfterBytes { get; set; }

            protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (RefuseWith.HasValue)
                    return new HttpResponseMessage(RefuseWith.Value);
                var range = request.Headers.Range?.Ranges.Single();
                if (range == null || IgnoreRange)
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File) };

                long start, end;
                if (!range.From.HasValue)
                {
                    start = Math.Max(0, File.Length - range.To.Value);
                    end = File.Length - 1;
                }
                else
                {
                    start = range.From.Value;
                    end = Math.Min(File.Length - 1, range.To ?? File.Length - 1);
                }
                var bytes = File.Skip((int)start).Take((int)(end - start + 1)).ToArray();
                Stream body = new MemoryStream(bytes);
                if (BreakAfterBytes.HasValue && bytes.Length > BreakAfterBytes.Value)
                {
                    body = new BreakingStream(body, BreakAfterBytes.Value);
                    BreakAfterBytes = null;
                }
                else if (StallAfterBytes.HasValue && bytes.Length > StallAfterBytes.Value)
                {
                    body = new BreakingStream(body, StallAfterBytes.Value) { Stall = true };
                    StallAfterBytes = null;
                }
                var content = new StreamContent(body);
                content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, File.Length);
                return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return Task.FromResult(Send(request, cancellationToken));
            }
        }

        /// <summary>A response body whose connection drops, or goes quiet, after some bytes.</summary>
        private sealed class BreakingStream : Stream
        {
            private readonly Stream _inner;
            private readonly ManualResetEventSlim _disposed = new ManualResetEventSlim();
            private long _remaining;

            public BreakingStream(Stream inner, long breakAfter)
            {
                _inner = inner;
                _remaining = breakAfter;
            }

            /// <summary>Wait, after the bytes, until disposed rather than failing at once.</summary>
            public bool Stall { get; set; }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_remaining <= 0)
                {
                    if (Stall)
                        _disposed.Wait();
                    throw new IOException(@"The connection was reset");
                }
                int read = _inner.Read(buffer, offset, (int)Math.Min(count, _remaining));
                _remaining -= read;
                return read;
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

            public override void Flush()
            {
            }

            protected override void Dispose(bool disposing)
            {
                _disposed.Set();
                base.Dispose(disposing);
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
        }
    }
}
