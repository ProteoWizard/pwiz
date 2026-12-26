/*
 * Original author: Shannon Joyner <sjoyner .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2011 University of Washington - Seattle, WA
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
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Serialization;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.Util
{
    /// <summary>
    /// An unexpected error, as it is posted to the exceptions board on skyline.ms: the title the board
    /// lists it by, the message body, and any attachments. Each version of Skyline's user interface shows
    /// its own dialog and posts through this.
    /// </summary>
    public class ErrorReport
    {
        /// <summary>
        /// The maximum size of an attachment to include in an error report.
        /// This number needs to be less than the "Maximum file size, in bytes, to allow in database BLOBs"
        /// setting on the Skyline website (which is currently set to 50,000,000)
        /// </summary>
        public const int MAX_ATTACHMENT_SIZE = 10_000_000;

        private const string REPORT_URL = @"https://skyline.ms/announcements/home/issues/exceptions/insert.view";
        private const string SESSION_URL = @"https://skyline.ms/project/home/begin.view?";
        private const string LABKEY_CSRF = @"X-LABKEY-CSRF";

        public ErrorReport(string exceptionType, string exceptionMessage, string stackTraceText)
        {
            ExceptionType = exceptionType;
            ExceptionMessage = exceptionMessage;
            StackTraceText = stackTraceText;
        }

        public ErrorReport(Exception exception, StackTrace stackTraceExceptionCaughtAt)
            : this(exception.GetType().Name, exception.Message, ExceptionUtil.GetExceptionText(exception, stackTraceExceptionCaughtAt))
        {
        }

        public string ExceptionType { get; }
        public string ExceptionMessage { get; }
        public string StackTraceText { get; }

        /// <summary>The address the user gave to be contacted about the error, if any.</summary>
        public string Email { get; set; }

        /// <summary>What the user wrote about what they were doing, if anything.</summary>
        public string Message { get; set; }

        /// <summary>
        /// Whether the error is posted without asking the user: what Skyline-daily does, since its users
        /// have agreed to help find errors.
        /// </summary>
        public static bool IsSentAutomatically
        {
            get { return Install.Type == Install.InstallType.daily; }
        }

        public static string UserGuid
        {
            get
            {
                string guid = Settings.Default.InstallationId;
                if (String.IsNullOrEmpty(guid))
                    guid = Settings.Default.InstallationId = Guid.NewGuid().ToString();
                return guid;
            }
        }

        /// <summary>
        /// The title the board lists the error by: whether the user gave an address (*) or a message (+),
        /// the exception type, the line of Skyline's code it came from, the version and the end of the
        /// installation's ID. The same error from the same place gets the same title.
        /// </summary>
        public string PostTitle
        {
            get
            {
                var stackTraceReader = new StringReader(StackTraceText);
                string line;
                while ((line = stackTraceReader.ReadLine()) != null)
                {
                    if (line.Contains(@"pwiz.Skyline"))
                    {
                        // ReSharper disable LocalizableElement
                        int iSuffix = line.LastIndexOf("\\", StringComparison.Ordinal);
                        // ReSharper restore LocalizableElement
                        if (iSuffix == -1)
                            iSuffix = line.LastIndexOf(@".", StringComparison.Ordinal);

                        string location = line.Substring(iSuffix + 1);
                        string userInputIndicator = string.Empty;
                        if (!string.IsNullOrEmpty(Email))
                            userInputIndicator = @"*";
                        else if (!string.IsNullOrEmpty(Message))
                            userInputIndicator = @"+";
                        string version = Install.Version;
                        string guid = UserGuid;
                        guid = guid.Substring(guid.LastIndexOf('-') + 1);
                        return userInputIndicator + ExceptionType + @" | " + location + @" | " + version + @" | " + guid;
                    }
                }
                return ExceptionType;
            }
        }

        public string MessageBody
        {
            get
            {
                var sb = new StringBuilder();
                if (!String.IsNullOrEmpty(Email))
                    sb.Append(@"User email address: ").AppendLine(Email);

                if (!String.IsNullOrEmpty(Message))
                    sb.Append(@"User comments:").AppendLine().AppendLine(Message).AppendLine();

                sb.Append(@"Skyline version: ").Append(Install.Version);
                if (Install.Is64Bit)
                    sb.Append(@" (64-bit)");
                sb.AppendLine();

                sb.Append(@"Installation ID: ").AppendLine(UserGuid);
                sb.Append(@"Exception type: ").AppendLine(ExceptionType);
                sb.Append(@"Error message: ").AppendLine(ExceptionMessage).AppendLine();
                sb.Append(@"--------------------").AppendLine().AppendLine();
                // Stack trace with any inner exceptions
                sb.AppendLine(StackTraceText);

                return sb.ToString();
            }
        }

        /// <summary>
        /// Posts the error to skyline.ms with the given title and attachments (file name and contents).
        /// Attachments larger than <see cref="MAX_ATTACHMENT_SIZE"/> are left out. Throws if the server
        /// cannot be reached, so the user can be told the report was not sent.
        /// </summary>
        public void Post(string title, IEnumerable<KeyValuePair<string, byte[]>> attachments)
        {
            var fields = new[]
            {
                new KeyValuePair<string, string>(@"title", title),
                new KeyValuePair<string, string>(@"body", MessageBody),
                new KeyValuePair<string, string>(@"fromDiscussion", @"false"),
                new KeyValuePair<string, string>(@"allowMultipleDiscussions", @"false"),
                new KeyValuePair<string, string>(@"rendererType", @"TEXT_WITH_LINKS")
            };
            HttpUploadFiles(REPORT_URL, @"image/jpeg", fields, attachments.Where(entry => entry.Value.Length <= MAX_ATTACHMENT_SIZE));
        }

        public static void HttpUploadFiles(string url, string contentType, IEnumerable<KeyValuePair<string, string>> fields,
            IEnumerable<KeyValuePair<string, byte[]>> files)
        {
            try
            {
                using var httpClient = new HttpClientWithProgress(null, null, new CookieContainer());
                SetCSRFToken(httpClient);

                using var content = new MultipartFormDataContent();
                foreach (var field in fields)
                    content.Add(CreateFormPart(Encoding.UTF8.GetBytes(field.Value ?? string.Empty), field.Key));
                int fileCount = 0;
                foreach (var fileEntry in files)
                {
                    // Missing its closing bracket, but the server has always received this name.
                    string paramName = string.Format(@"formFiles[{0:D2}", fileCount);
                    content.Add(CreateFormPart(fileEntry.Value, paramName, fileEntry.Key, contentType));
                    fileCount++;
                }

                using var request = new HttpRequestMessage(HttpMethod.Post, url);
                request.Content = content;
                using var response = httpClient.SendRequest(request);
                // ReSharper disable once LocalizableElement
                Console.WriteLine(@"File uploaded, server response is: {0}", response.Content.ReadAsStringAsync().Result); // Purposely using Console here
            }
            // Only a server that answered with an error is logged and ignored. A failure to reach
            // the server at all propagates, so the user is told the report was not sent.
            catch (NetworkRequestException ex) when (ex.StatusCode.HasValue)
            {
                // ReSharper disable once LocalizableElement
                Console.WriteLine(@"Error uploading file: {0}", ex); // Purposely using Console here
            }
        }

        private static HttpContent CreateFormPart(byte[] data, string name, string fileName = null, string contentType = null)
        {
            var part = new ByteArrayContent(data);
            // Built by hand to keep the wire format the server has always received.
            // ContentDispositionHeaderValue leaves values unquoted unless they are quoted here, and the
            // MultipartFormDataContent.Add(content, name, fileName) overload also adds a filename* parameter.
            part.Headers.ContentDisposition = new ContentDispositionHeaderValue(@"form-data")
            {
                Name = name.Quote(),
                FileName = fileName?.Quote()
            };
            if (contentType != null)
                part.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            return part;
        }

        private static void SetCSRFToken(HttpClientWithProgress httpClient)
        {
            try
            {
                httpClient.DownloadString(SESSION_URL);
                var csrf = httpClient.GetCookie(new Uri(SESSION_URL), LABKEY_CSRF);
                if (csrf != null)
                {
                    // The server set a cookie called X-LABKEY-CSRF. Send its value back as a header on the POST.
                    httpClient.AddHeader(LABKEY_CSRF, csrf);
                }
                else
                {
                    Console.WriteLine(@"CSRF token not found."); // Purposely using Console here
                }
            }
            catch (Exception e)
            {
                Console.WriteLine(@"Error establishing a session and getting a CSRF token: {0}", e); // Purposely using Console here
            }
        }

        /// <summary>
        /// The document as a .sky file, cut off at <paramref name="maxBytes"/>: the start of a large
        /// document is enough to see its settings.
        /// </summary>
        public static byte[] GetDocumentBytes(SrmDocument document, int maxBytes)
        {
            var xmlSerializer = new XmlSerializer(typeof(SrmDocument));
            MemoryStream memoryStream = new MemoryStream();
            try
            {
                xmlSerializer.Serialize(
                    new StreamWriter(new MaxLengthStream(memoryStream, maxBytes), new UTF8Encoding(false)), // UTF-8 without BOM
                    document);
            }
            catch (Exception)
            {
                // ignore
            }

            if (memoryStream.Length > maxBytes)
            {
                memoryStream.SetLength(maxBytes);
            }

            return memoryStream.ToArray();
        }

        /// <summary>
        /// Write-only wrapper around a Stream which throws an exception after MaxLength bytes have been written.
        /// </summary>
        private class MaxLengthStream : Stream
        {
            public MaxLengthStream(MemoryStream stream, int maxLength)
            {
                MemoryStream = stream;
                MaxLength = maxLength;
            }

            public MemoryStream MemoryStream { get; }
            public int MaxLength { get; }

            public override void Flush()
            {
                MemoryStream.Flush();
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
                MemoryStream.Write(buffer, offset, count);
                if (MemoryStream.Length >= MaxLength)
                {
                    throw new ApplicationException(@"Maximum number of bytes written");
                }
            }

            public override bool CanRead
            {
                get { return false; }
            }

            public override bool CanSeek
            {
                get { return false; }
            }

            public override bool CanWrite
            {
                get { return true; }
            }

            public override long Length
            {
                get { return MemoryStream.Length; }
            }

            public override long Position
            {
                get { return MemoryStream.Position; }
                set { MemoryStream.Position = value; }
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                throw new NotSupportedException();
            }
        }
    }
}
