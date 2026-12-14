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
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;

namespace pwiz.SkylineAlgorithms.Formats.Zip
{
    /// <summary>
    /// A read-only, seekable stream over a file on a web server, read with HTTP Range requests, so
    /// that <see cref="ZipDirectoryReader"/> can read a zip's directory, and a caller the entries it
    /// opens, without downloading the rest: a .sky.zip on Panorama need not download the .skyd.
    /// <para>
    /// The end of the file, which holds a zip's directory and often small entries, is fetched on
    /// open and kept. A read elsewhere fetches a window of <see cref="WINDOW_SIZE"/> bytes. A read
    /// that continues where the previous one ended is taken as sequential: it opens one request
    /// running up to the kept end and goes on reading its response, so streaming a large entry
    /// waits for a request once (about 0.3 s on Panorama) rather than once per window. If that
    /// response breaks or stalls, it is reopened at the current position.
    /// </para>
    /// <para>
    /// Reads are synchronous; the asynchronous methods <see cref="Stream"/> provides run them on
    /// another thread. Not thread-safe.
    /// </para>
    /// </summary>
    public sealed class HttpRangeStream : Stream
    {
        /// <summary>The bytes fetched by a read that does not continue the previous one.</summary>
        public const int WINDOW_SIZE = 64 * 1024;

        /// <summary>The end of the file fetched on open: what <see cref="ZipDirectoryReader"/> reads first.</summary>
        public const int TAIL_SIZE = ZipDirectoryReader.TAIL_LENGTH;

        /// <summary>How many times in a row a sequential read tries to open its response.</summary>
        private const int MAX_ATTEMPTS = 5;

        private readonly HttpClient _client;
        private readonly Uri _uri;
        private readonly long _length;

        // The end of the file, kept for the life of the stream
        private readonly long _tailStart;
        private readonly byte[] _tail;

        private long _position;
        private long _windowStart;
        private byte[] _window;

        // The response read by sequential reads, whose next byte is the one at _bodyPosition
        private HttpResponseMessage _bodyResponse;
        private Stream _body;
        private long _bodyPosition;

        private HttpRangeStream(HttpClient client, Uri uri, long length, long tailStart, byte[] tail)
        {
            _client = client;
            _uri = uri;
            _length = length;
            _tailStart = _windowStart = tailStart;
            _tail = _window = tail;
            StallTimeout = TimeSpan.FromSeconds(60);
            RetryDelay = TimeSpan.FromSeconds(1);
        }

        /// <summary>
        /// Opens a file on a web server, fetching the end of it. The length of the file comes from
        /// the Content-Range of that request, because a HEAD request is not reliably answered:
        /// LabKey's WebDAV refuses it for anonymous users.
        /// </summary>
        /// <param name="client">Sends the requests, with whatever credentials it carries. The stream
        /// does not dispose it.</param>
        /// <param name="uri">The file.</param>
        /// <exception cref="HttpRequestException">The server refused the request, with its
        /// <see cref="HttpRequestException.StatusCode"/>, such as 401 for a folder that is not public.</exception>
        /// <exception cref="IOException">The server cannot read part of a file.</exception>
        public static HttpRangeStream Open(HttpClient client, Uri uri)
        {
            ArgumentNullException.ThrowIfNull(client);
            ArgumentNullException.ThrowIfNull(uri);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Range = new RangeHeaderValue { Ranges = { new RangeItemHeaderValue(null, TAIL_SIZE) } };
            using var response = client.Send(request, HttpCompletionOption.ResponseHeadersRead);
            EnsureRangeResponse(response, uri);

            var contentRange = response.Content.Headers.ContentRange;
            if (!contentRange.Length.HasValue)
                throw new IOException(Format(ZipResources.HttpRangeStream_The_server_did_not_report_the_length_of__0_, uri));
            long length = contentRange.Length.Value;
            long tailStart = contentRange.From ?? 0;
            var tail = new byte[length - tailStart];
            using (var body = response.Content.ReadAsStream())
            {
                body.ReadExactly(tail);
            }
            return new HttpRangeStream(client, uri, length, tailStart, tail)
            {
                RequestCount = 1,
                BytesFetched = tail.Length,
            };
        }

        /// <summary>The requests sent so far, including the one that opened the stream.</summary>
        public long RequestCount { get; private set; }

        /// <summary>The bytes downloaded so far.</summary>
        public long BytesFetched { get; private set; }

        /// <summary>The times a sequential read's response broke or stalled and was reopened.</summary>
        public int Reconnects { get; private set; }

        /// <summary>
        /// How long a sequential read waits for data before giving up on the response and reopening
        /// it. One minute by default.
        /// </summary>
        public TimeSpan StallTimeout { get; set; }

        /// <summary>
        /// How long to wait before reopening a response that broke, multiplied by the number of
        /// attempts so far. One second by default.
        /// </summary>
        public TimeSpan RetryDelay { get; set; }

        public override bool CanRead
        {
            get { return true; }
        }

        public override bool CanSeek
        {
            get { return true; }
        }

        public override bool CanWrite
        {
            get { return false; }
        }

        public override long Length
        {
            get { return _length; }
        }

        public override long Position
        {
            get { return _position; }
            set { Seek(value, SeekOrigin.Begin); }
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long newPosition;
            switch (origin)
            {
                case SeekOrigin.Begin:
                    newPosition = offset;
                    break;
                case SeekOrigin.Current:
                    newPosition = _position + offset;
                    break;
                case SeekOrigin.End:
                    newPosition = _length + offset;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(origin));
            }
            ArgumentOutOfRangeException.ThrowIfNegative(newPosition, nameof(offset));
            // The open response is kept: a read back at _bodyPosition goes on with it
            _position = newPosition;
            return _position;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            if (buffer.Length == 0 || _position >= _length)
                return 0;
            if (_position < _windowStart || _position >= _windowStart + _window.Length)
            {
                if (_position >= _tailStart)
                {
                    SetWindow(_tailStart, _tail);
                }
                else if (_body != null && _position == _bodyPosition || _position == _windowStart + _window.Length)
                {
                    return ReadBody(buffer);
                }
                else
                {
                    CloseBody();
                    // Stop at the kept end rather than fetching it again
                    int fetchLength = (int)Math.Min(Math.Max(buffer.Length, WINDOW_SIZE), _tailStart - _position);
                    SetWindow(_position, Fetch(_position, fetchLength));
                }
            }
            return CopyFromWindow(buffer);
        }

        private void SetWindow(long start, byte[] data)
        {
            _windowStart = start;
            _window = data;
        }

        private int CopyFromWindow(Span<byte> buffer)
        {
            int offsetInWindow = (int)(_position - _windowStart);
            int count = Math.Min(buffer.Length, _window.Length - offsetInWindow);
            _window.AsSpan(offsetInWindow, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        /// <summary>Reads at the current position from the sequential read's response, opening it if needed.</summary>
        private int ReadBody(Span<byte> buffer)
        {
            var target = buffer.Slice(0, (int)Math.Min(buffer.Length, _tailStart - _position));
            for (int attempt = 1; ; attempt++)
            {
                bool stalled = false;
                try
                {
                    if (_body == null || _bodyPosition != _position)
                    {
                        CloseBody();
                        OpenBody();
                    }
                    int read;
                    // A synchronous read of a response cannot time out, but disposing the response
                    // ends it with an exception
                    var response = _bodyResponse;
                    using (new Timer(_ =>
                           {
                               stalled = true;
                               response.Dispose();
                           }, null, StallTimeout, Timeout.InfiniteTimeSpan))
                    {
                        read = _body.Read(target);
                    }
                    if (stalled || read == 0)
                        throw new IOException(Format(ZipResources.HttpRangeStream_The_response_from__0__ended_early_at_byte__1_, _uri, _position));
                    _position += read;
                    _bodyPosition = _position;
                    BytesFetched += read;
                    return read;
                }
                catch (Exception exception) when (attempt < MAX_ATTEMPTS && (stalled || IsTransient(exception)))
                {
                    CloseBody();
                    Reconnects++;
                    Thread.Sleep(RetryDelay * attempt);
                }
            }
        }

        /// <summary>
        /// A broken connection, or a server error, which trying again may get past, as opposed to a
        /// refusal or a file that changed.
        /// </summary>
        private static bool IsTransient(Exception exception)
        {
            if (exception is RangeResponseException)
                return false;
            if (exception is HttpRequestException httpRequestException)
                return !httpRequestException.StatusCode.HasValue || httpRequestException.StatusCode >= HttpStatusCode.InternalServerError;
            return exception is IOException;
        }

        private void OpenBody()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _uri);
            request.Headers.Range = new RangeHeaderValue(_position, _tailStart - 1);
            var response = _client.Send(request, HttpCompletionOption.ResponseHeadersRead);
            RequestCount++;
            try
            {
                EnsureRangeResponse(response, _uri);
                CheckContentRange(response, _position);
                _body = response.Content.ReadAsStream();
            }
            catch
            {
                response.Dispose();
                throw;
            }
            _bodyResponse = response;
            _bodyPosition = _position;
        }

        private void CloseBody()
        {
            // Disposing a response that has not been read to the end closes its connection
            _body?.Dispose();
            _bodyResponse?.Dispose();
            _body = null;
            _bodyResponse = null;
        }

        private byte[] Fetch(long start, int length)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _uri);
            request.Headers.Range = new RangeHeaderValue(start, start + length - 1);
            using var response = _client.Send(request, HttpCompletionOption.ResponseHeadersRead);
            RequestCount++;
            EnsureRangeResponse(response, _uri);
            CheckContentRange(response, start);

            var data = new byte[length];
            using (var body = response.Content.ReadAsStream())
            {
                body.ReadExactly(data);
            }
            BytesFetched += length;
            return data;
        }

        /// <summary>
        /// Refuses a response for another part of the file, or for a file of another length. LabKey's
        /// ETags are weak, which If-Range does not accept, so a changed length is the best sign
        /// available that the file was replaced while it was being read.
        /// </summary>
        private void CheckContentRange(HttpResponseMessage response, long start)
        {
            var contentRange = response.Content.Headers.ContentRange;
            if (contentRange.Length != _length || contentRange.From != start)
            {
                throw new RangeResponseException(Format(ZipResources.HttpRangeStream_Unexpected_Content_Range__0__for__1___the_file_may_have_changed,
                    contentRange, _uri));
            }
        }

        private static void EnsureRangeResponse(HttpResponseMessage response, Uri uri)
        {
            if (response.StatusCode == HttpStatusCode.OK)
                throw new RangeResponseException(Format(ZipResources.HttpRangeStream_The_server_ignored_the_Range_request_for__0_, uri));
            if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
            {
                throw new HttpRequestException(Format(ZipResources.HttpRangeStream_Access_denied___0___1___for__2_,
                    (int)response.StatusCode, response.StatusCode, uri.AbsoluteUri), null, response.StatusCode);
            }
            response.EnsureSuccessStatusCode();
            if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange == null)
            {
                throw new RangeResponseException(Format(ZipResources.HttpRangeStream_Unexpected_response__0__to_a_Range_request_for__1_,
                    (int)response.StatusCode, uri));
            }
        }

        private static string Format(string format, params object[] args)
        {
            return string.Format(CultureInfo.CurrentCulture, format, args);
        }

        public override void Flush()
        {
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
            if (disposing)
                CloseBody();
            base.Dispose(disposing);
        }

        /// <summary>A response that trying again will not fix: the server cannot read part of a file, or the file changed.</summary>
        private sealed class RangeResponseException : IOException
        {
            public RangeResponseException(string message) : base(message)
            {
            }
        }
    }
}
