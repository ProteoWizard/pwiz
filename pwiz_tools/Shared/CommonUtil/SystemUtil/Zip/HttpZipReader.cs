/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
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
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace pwiz.Common.SystemUtil.Zip
{
    /// <summary>
    /// Reads a zip on a web server with HTTP Range requests. The end of the file, where a zip
    /// keeps its directory, is fetched on open and kept, so that reading the directory costs no
    /// further request.
    /// </summary>
    public sealed class HttpZipReader : PartialZipReader
    {
        private readonly HttpClientWithProgress _httpClient;
        private readonly Uri _uri;
        private readonly LongRange _tailRange;
        private readonly byte[] _tail;

        /// <summary>
        /// Fetches the last <paramref name="tailLength"/> bytes of the file. The length of the file
        /// comes from the Content-Range of that request, because a HEAD request is not reliably
        /// answered (LabKey WebDAV refuses it for anonymous users).
        /// Throws <see cref="IOException"/> if the server does not answer with part of the file.
        /// </summary>
        public HttpZipReader(HttpClientWithProgress httpClient, Uri uri, int tailLength = ZipDirectoryReader.TAIL_LENGTH)
        {
            _httpClient = httpClient;
            _uri = uri;
            ContentRangeHeaderValue contentRange;
            try
            {
                _tail = Fetch(new RangeHeaderValue(null, tailLength), tailLength, out contentRange);
            }
            catch (NetworkRequestException exception) when (exception.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                // A file shorter than the tail. HTTP says to send all of it, but LabKey's WebDAV
                // refuses instead, so ask for all of it
                _tail = Fetch(new RangeHeaderValue(0, null), tailLength, out contentRange);
            }
            FileLength = contentRange.Length ?? throw new IOException(string.Format(@"{0} did not report its length", uri));
            _tailRange = new LongRange(contentRange.From ?? FileLength - _tail.Length, _tail.Length);
        }

        public override long FileLength { get; }

        protected override byte[] ReadRange(LongRange range)
        {
            if (_tailRange.Contains(range))
            {
                var bytes = new byte[range.Length];
                Array.Copy(_tail, range.Start - _tailRange.Start, bytes, 0, range.Length);
                return bytes;
            }
            if (range.Length == 0)
                return Array.Empty<byte>();
            var data = Fetch(new RangeHeaderValue(range.Start, range.End - 1), range.Length, out var contentRange);
            if (contentRange.From != range.Start || contentRange.Length != FileLength || data.Length != range.Length)
            {
                throw new IOException(string.Format(@"Unexpected Content-Range '{0}' from {1}; the file may have changed",
                    contentRange, _uri));
            }
            return data;
        }

        /// <summary>
        /// Fetches a range of at most <paramref name="maxLength"/> bytes. The body is read only
        /// once the server has answered with part of the file, so that one which ignores Range and
        /// sends the whole zip costs no more than its headers.
        /// </summary>
        private byte[] Fetch(RangeHeaderValue range, long maxLength, out ContentRangeHeaderValue contentRange)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _uri);
            request.Headers.Range = range;
            using var response = _httpClient.SendRequest(request, HttpCompletionOption.ResponseHeadersRead);
            contentRange = response.Content.Headers.ContentRange;
            if (response.StatusCode != HttpStatusCode.PartialContent || contentRange == null)
            {
                throw new IOException(string.Format(@"{0} answered a Range request with {1} {2}",
                    _uri, (int)response.StatusCode, response.StatusCode));
            }
            return _httpClient.ReadContent(response, maxLength);
        }
    }
}
