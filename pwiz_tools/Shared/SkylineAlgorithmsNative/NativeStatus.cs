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
using System.Runtime.InteropServices;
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
        public const int FIT_FAILED = 2;
        public const int INVALID_ARGUMENT = -1;
        public const int UNEXPECTED_ERROR = -2;
        /// <summary>The read callback failed</summary>
        public const int IO_ERROR = -3;
        /// <summary>The data is not what the format says it should be</summary>
        public const int INVALID_DATA = -4;
    }

    /// <summary>
    /// skyline_error_code in skyline_algorithms.h: what went wrong, for a caller that acts on it
    /// rather than showing the message. The numbers are the C interface, so they never change.
    /// </summary>
    public static class NativeErrorCode
    {
        public const int NONE = 0;
        public const int NON_POSITIVE_POINT_IN_LOG_SPACE = 1;
    }

    /// <summary>
    /// skyline_error in skyline_algorithms.h. A failing export allocates one for the caller,
    /// who releases it with skyline_error_free, so nothing about a failure is kept in the
    /// library: the error stays valid however the caller schedules its threads.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct NativeError
    {
        public int Status;
        public int Code;
        public byte* Message;

        public static NativeError* Allocate(int status, int code, string message)
        {
            var error = (NativeError*) NativeMemory.Alloc((nuint) sizeof(NativeError));
            error->Status = status;
            error->Code = code;
            var bytes = Encoding.UTF8.GetBytes(message ?? string.Empty);
            error->Message = (byte*) NativeMemory.Alloc((nuint) bytes.Length + 1);
            bytes.AsSpan().CopyTo(new Span<byte>(error->Message, bytes.Length));
            error->Message[bytes.Length] = 0;
            return error;
        }

        public static void Free(NativeError* error)
        {
            if (error == null)
            {
                return;
            }
            NativeMemory.Free(error->Message);
            NativeMemory.Free(error);
        }
    }

    /// <summary>
    /// Thrown inside an export to fail it with a status other than
    /// <see cref="NativeStatus.UNEXPECTED_ERROR"/>; the export turns it into a skyline_error.
    /// </summary>
    public class NativeErrorException : Exception
    {
        public NativeErrorException(int status, int code, string message) : base(message)
        {
            Status = status;
            Code = code;
        }

        public int Status { get; }
        public int Code { get; }

        public static NativeErrorException InvalidArgument(string message)
        {
            return new NativeErrorException(NativeStatus.INVALID_ARGUMENT, NativeErrorCode.NONE, message);
        }
    }
}
