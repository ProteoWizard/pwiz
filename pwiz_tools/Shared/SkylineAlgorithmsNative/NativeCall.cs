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
using System.IO;
using System.Runtime.InteropServices;

namespace pwiz.SkylineAlgorithmsNative
{
    /// <summary>
    /// What every export does around its work. An exception must never leave an
    /// UnmanagedCallersOnly method (it ends the caller's process), so each export runs its body
    /// here, which turns any exception into a status and a skyline_error.
    /// </summary>
    public static unsafe class NativeCall
    {
        /// <summary>
        /// Runs an export's body and returns its status. On failure, allocates the skyline_error
        /// the caller asked for (error not NULL); on success the caller's pointer is set to NULL.
        /// </summary>
        public static int Run(NativeError** error, Func<int> body)
        {
            if (error != null)
            {
                *error = null;
            }
            int status;
            int code = NativeErrorCode.NONE;
            string message;
            try
            {
                return body();
            }
            catch (NativeErrorException e)
            {
                status = e.Status;
                code = e.Code;
                message = e.Message;
            }
            catch (InvalidDataException e)
            {
                status = NativeStatus.INVALID_DATA;
                message = e.Message;
            }
            catch (IOException e)
            {
                status = NativeStatus.IO_ERROR;
                message = e.Message;
            }
            catch (Exception e)
            {
                status = NativeStatus.UNEXPECTED_ERROR;
                message = e.ToString();
            }
            if (error != null)
            {
                try
                {
                    *error = NativeError.Allocate(status, code, message);
                }
                catch (Exception)
                {
                    // Out of memory: the status still says what happened
                }
            }
            return status;
        }

        /// <summary>
        /// The managed object behind a handle the caller holds.
        /// </summary>
        public static T FromHandle<T>(void* handle) where T : class
        {
            if (handle == null)
            {
                throw NativeErrorException.InvalidArgument(typeof(T).Name + @" is NULL");
            }
            return GCHandle.FromIntPtr((IntPtr) handle).Target as T ??
                   throw NativeErrorException.InvalidArgument(@"Not a " + typeof(T).Name);
        }

        public static void* ToHandle(object target)
        {
            return (void*) GCHandle.ToIntPtr(GCHandle.Alloc(target));
        }

        public static void FreeHandle(void* handle)
        {
            if (handle != null)
            {
                GCHandle.FromIntPtr((IntPtr) handle).Free();
            }
        }

        public static void CheckNotNull(void* pointer, string name)
        {
            if (pointer == null)
            {
                throw NativeErrorException.InvalidArgument(name + @" is NULL");
            }
        }

        /// <summary>
        /// Checks that start and count select items of a list of the given size.
        /// </summary>
        public static void CheckRange(int start, int count, int size)
        {
            if (start < 0 || count < 0 || start > size - count)
            {
                throw NativeErrorException.InvalidArgument(string.Format(@"{0} items from {1} are outside the {2} there are",
                    count, start, size));
            }
        }
    }
}
