/*
 * Copyright 2024 University of Washington - Seattle, WA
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
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using JetBrains.Annotations;
using Microsoft.Win32.SafeHandles;
using pwiz.Common.CommonResources;

namespace pwiz.Common.SystemUtil.PInvoke
{
    public static class Kernel32
    {
        public static void AttachConsoleToParentProcess()
        {
            const int parentProcessId = -1;

            AttachConsole(parentProcessId);
        }

        /// <summary>
        /// Copies a file while providing progress updates to a callback
        /// </summary>
        /// <exception cref="IOException">For all errors including cancelled.</exception>
        public static void CopyFileWithProgress(string source, string destination, bool overwrite,
            CancellationToken cancellationToken, [InstantHandle] Action<int> onProgress)
        {
            var progressRoutine = new CopyProgressRoutine(
                (totalFileSize, totalBytesTransferred, streamSize, streamBytesTransferred, dwStreamNumber,
                    dwCallbackReason, hSourceFile, hDestinationFile, lpData) =>
                {
                    int progressValue = (int) (totalBytesTransferred * 100 / totalFileSize);
                    onProgress(progressValue);
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return CopyProgressResult.PROGRESS_CANCEL;
                    }
                    return CopyProgressResult.PROGRESS_CONTINUE;
                });
            var dwCopyFlags = overwrite ? 0 : CopyFileFlags.COPY_FILE_FAIL_IF_EXISTS;
            bool cancelled = false;
            if (!CopyFileEx(source, destination, progressRoutine, IntPtr.Zero, ref cancelled, dwCopyFlags))
            {
                int errorCode = Marshal.GetLastWin32Error();
                var message = MessageResources.Kernel32_CopyFileWithProgress_Failed_to_copy___0___to___1__;
                throw new IOException(message, new Win32Exception(errorCode));
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

        // Non-destructively checks a pipe's state without consuming data. Returns false (with a
        // broken-pipe error) when the peer has disconnected -- a reliable disconnect check that
        // NamedPipeServerStream.IsConnected does not provide without an I/O operation.
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PeekNamedPipe(IntPtr hNamedPipe, IntPtr lpBuffer, uint nBufferSize,
            IntPtr lpBytesRead, IntPtr lpTotalBytesAvail, IntPtr lpBytesLeftThisMessage);

        [DllImport("kernel32.dll")]
        public static extern int GetCurrentThreadId();

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentProcessId();
        
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr GetModuleHandle([MarshalAs(UnmanagedType.LPWStr)] string lpModuleName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
        public static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        public static extern uint GetTempFileName(string lpPathName, string lpPrefixString, uint uUnique, [Out] StringBuilder lpTempFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        public static extern int GetShortPathName(string lpszLongPath, StringBuilder lpszShortPath, int cchBuffer);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);

        #region Page cache sharing

        /// <summary>
        /// Returns true when pages the operating system caches for a read of a file in this folder can be
        /// used by other handles on the same file. They can for a local folder, and for a network folder
        /// over SMB 2 or later to a server that offers leasing. Without a lease, the client caches a network
        /// file only under an oplock, which a second open with different sharing breaks, and from then on
        /// every read on every handle goes to the server. The folder is opened only to read its attributes,
        /// which breaks no oplock on the files in it. A folder whose protocol cannot be read is treated as
        /// sharing the cache.
        /// </summary>
        public static bool SharesPageCache(string folderPath)
        {
            using (var folder = CreateFile(folderPath, FILE_READ_ATTRIBUTES,
                       FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING,
                       FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
            {
                // A local folder has no remote protocol
                if (folder.IsInvalid || !TryGetRemoteProtocol(folder, out var protocol, out var majorVersion,
                        out var smb2ServerCapabilities))
                    return true;
                return protocol == WNNC_NET_SMB && majorVersion >= 2 &&
                       (smb2ServerCapabilities & SMB2_GLOBAL_CAP_LEASING) != 0;
            }
        }

        // CreateFile arguments that open a folder only to read its attributes, sharing it fully
        private const uint FILE_READ_ATTRIBUTES = 0x80;
        private const uint FILE_SHARE_READ = 0x1;
        private const uint FILE_SHARE_WRITE = 0x2;
        private const uint FILE_SHARE_DELETE = 0x4;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;  // Required to open a folder

        // The network provider type of an SMB connection
        private const uint WNNC_NET_SMB = 0x00020000;
        // Server capability flag: the SMB 2+ server offers leasing
        private const uint SMB2_GLOBAL_CAP_LEASING = 0x2;

        // FILE_REMOTE_PROTOCOL_INFO and the offsets of the fields read from it
        private const int FILE_REMOTE_PROTOCOL_INFO_CLASS = 13;
        private const int FILE_REMOTE_PROTOCOL_INFO_SIZE = 116;
        private const int PROTOCOL_OFFSET = 4;
        private const int PROTOCOL_MAJOR_VERSION_OFFSET = 8;
        private const int SMB2_SERVER_CAPABILITIES_OFFSET = 52;

        /// <summary>
        /// Gets the network protocol behind an open file: the network provider type, the protocol's major
        /// version, and for SMB 2 and later the server's capability flags. Returns false for a local file,
        /// which has no remote protocol, or when the information cannot be read.
        /// </summary>
        private static bool TryGetRemoteProtocol(SafeFileHandle file, out uint protocol, out ushort majorVersion,
            out uint smb2ServerCapabilities)
        {
            protocol = 0;
            majorVersion = 0;
            smb2ServerCapabilities = 0;
            var info = new byte[FILE_REMOTE_PROTOCOL_INFO_SIZE];
            if (!GetFileInformationByHandleEx(file, FILE_REMOTE_PROTOCOL_INFO_CLASS, info, info.Length))
                return false;
            protocol = BitConverter.ToUInt32(info, PROTOCOL_OFFSET);
            majorVersion = BitConverter.ToUInt16(info, PROTOCOL_MAJOR_VERSION_OFFSET);
            smb2ServerCapabilities = BitConverter.ToUInt32(info, SMB2_SERVER_CAPABILITIES_OFFSET);
            return true;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle hFile, int fileInformationClass,
            byte[] lpFileInformation, int dwBufferSize);

        #endregion

        #region Exit Code Formatting

        /// <summary>
        /// Common NTSTATUS codes returned as process exit codes.
        /// Values can be compared directly to process exit codes cast to this enum.
        /// </summary>
        public enum NtStatus : uint
        {
            STATUS_BREAKPOINT = 0x80000003,
            STATUS_ACCESS_VIOLATION = 0xC0000005,
            STATUS_INVALID_HANDLE = 0xC0000008,
            STATUS_NO_MEMORY = 0xC0000017,
            STATUS_ILLEGAL_INSTRUCTION = 0xC000001D,
            STATUS_DLL_NOT_FOUND = 0xC0000135,
            STATUS_CONTROL_C_EXIT = 0xC000013A,
            STATUS_DLL_INIT_FAILED = 0xC0000142,
            STATUS_POSSIBLE_DEADLOCK = 0xC0000194,
            STATUS_HEAP_CORRUPTION = 0xC0000374,
            STATUS_STACK_BUFFER_OVERRUN = 0xC0000409,
            STATUS_STACK_OVERFLOW = 0xC00000FD,
            STATUS_DELAY_LOAD_FAILED = 0xC06D007E,
            STATUS_MODULE_NOT_FOUND = 0xC06D007F,
        }

        /// <summary>
        /// Formats a process exit code for human-readable display.
        /// Shows decimal, hex, and a name for common NTSTATUS codes.
        /// </summary>
        /// <param name="exitCode">The process exit code</param>
        /// <returns>A formatted string like "-1073741819 (0xC0000005 STATUS_ACCESS_VIOLATION)"</returns>
        public static string FormatExitCode(int exitCode)
        {
            uint unsigned = unchecked((uint)exitCode);
            string hex = @"0x" + unsigned.ToString(@"X8");
            string name = Enum.GetName(typeof(NtStatus), unsigned);
            return name != null ? $@"{exitCode} ({hex} {name})" : $@"{exitCode} ({hex})";
        }

        #endregion

        #region CopyFileEx
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool CopyFileEx(string lpExistingFileName, string lpNewFileName,
            CopyProgressRoutine lpProgressRoutine, IntPtr lpData,
            ref bool pbCancel, CopyFileFlags dwCopyFlags);
        private delegate CopyProgressResult CopyProgressRoutine(
            long totalFileSize, long totalBytesTransferred,
            long streamSize, long streamBytesTransferred,
            uint dwStreamNumber, CopyProgressCallbackReason dwCallbackReason,
            IntPtr hSourceFile, IntPtr hDestinationFile, IntPtr lpData);
        private enum CopyProgressCallbackReason : uint
        {
            CALLBACK_CHUNK_FINISHED = 0x00000000,
            CALLBACK_STREAM_SWITCH = 0x00000001
        }
        [Flags]
        private enum CopyFileFlags : uint
        {
            COPY_FILE_FAIL_IF_EXISTS = 0x00000001,
            COPY_FILE_RESTARTABLE = 0x00000002,
            COPY_FILE_OPEN_SOURCE_FOR_WRITE = 0x00000004,
            COPY_FILE_ALLOW_DECRYPTED_DESTINATION = 0x00000008,
            COPY_FILE_COPY_SYMLINK = 0x00000800, //NT 6.0+
            COPY_FILE_NO_BUFFERING = 0x00001000 //NT 6.0+
        }
        private enum CopyProgressResult : uint
        {
            PROGRESS_CONTINUE = 0,
            PROGRESS_CANCEL = 1,
            PROGRESS_STOP = 2,
            PROGRESS_QUIET = 3
        }
        #endregion
    }
}
