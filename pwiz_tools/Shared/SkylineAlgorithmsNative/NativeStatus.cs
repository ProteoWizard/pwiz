/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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
using System.Text;

namespace pwiz.SkylineAlgorithmsNative
{
    /// <summary>
    /// The values every export returns: skyline_status in skyline_algorithms.h.
    /// The numbers are the C interface, so they never change.
    /// </summary>
    public static class NativeStatus
    {
        public const int OK = 0;
        /// <summary>The calculation ran but has no answer (no curve, no limit of detection)</summary>
        public const int NO_VALUE = 1;
        /// <summary>The fit failed; the curve says why</summary>
        public const int FIT_FAILED = 2;
        public const int INVALID_ARGUMENT = -1;
        public const int UNEXPECTED_ERROR = -2;
    }

    /// <summary>
    /// The text that skyline_get_last_error_message returns, kept per thread like errno.
    /// </summary>
    public static class LastError
    {
        [ThreadStatic] private static string _message;

        public static void Clear()
        {
            _message = null;
        }

        public static int Set(int status, string message)
        {
            _message = message;
            return status;
        }

        /// <summary>
        /// Copies the message as NUL-terminated UTF-8 when it fits, and returns the number of
        /// bytes it needs including the NUL, so a caller can size a buffer and ask again.
        /// </summary>
        public static unsafe int CopyTo(byte* buffer, int bufferSize)
        {
            var bytes = Encoding.UTF8.GetBytes(_message ?? string.Empty);
            int needed = bytes.Length + 1;
            if (buffer != null && bufferSize >= needed)
            {
                bytes.AsSpan().CopyTo(new Span<byte>(buffer, bufferSize));
                buffer[bytes.Length] = 0;
            }
            return needed;
        }
    }
}
