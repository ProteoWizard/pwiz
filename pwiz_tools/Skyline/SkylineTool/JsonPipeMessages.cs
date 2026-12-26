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
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Threading;
#if NET5_0_OR_GREATER
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
#endif

namespace SkylineTool
{
    /// <summary>
    /// How one JSON-RPC request or response travels over Skyline's JSON tool pipe: as one line of compact
    /// JSON followed by a newline, written in a single write. Compact JSON has no newline of its own, so
    /// the same bytes work whatever the pipe's transmission mode. In message mode, which only Windows has,
    /// each write arrives as one message, whose end is the end of the JSON, and the newline is ignored:
    /// tools and Skylines from before the newline send and expect messages without one. In byte mode the
    /// newline ends the message. A named pipe elsewhere is a Unix domain socket, which has only bytes, so
    /// the newline is what ends a message there.
    /// </summary>
    public static class JsonPipeMessages
    {
        private const byte NEWLINE = (byte)'\n';

        /// <summary>
        /// Bytes read past the end of a message in a byte-mode pipe, kept for the next read. Every reader
        /// sends one message and waits for one in reply, so normally there are none.
        /// </summary>
        private static readonly ConditionalWeakTable<PipeStream, MemoryStream> _unreadBytes =
            new ConditionalWeakTable<PipeStream, MemoryStream>();

        /// <summary>
        /// Creates the first server instance of a pipe, and gives the address the next ones are created at.
        /// On Windows the address is the name. Elsewhere it is the path of a Unix domain socket in the first
        /// of the socket folders where one can be created.
        /// </summary>
        public static NamedPipeServerStream CreateFirstServerStream(string pipeName, out string pipeAddress)
        {
#if NET5_0_OR_GREATER
            if (!IsWindows)
            {
                var failures = new List<string>();
                foreach (string folder in GetSocketFolders())
                {
                    string address = Path.Combine(folder, pipeName);
                    if (Encoding.UTF8.GetByteCount(address) >= MAX_SOCKET_PATH_BYTES)
                    {
                        failures.Add(address + @": longer than a socket path may be");
                        continue;
                    }
                    try
                    {
                        Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                        var stream = CreateServerStream(address);
                        pipeAddress = address;
                        return stream;
                    }
                    catch (Exception ex)
                    {
                        failures.Add(address + @": " + ex.Message);
                    }
                }
                throw new IOException(@"Skyline could not create the pipe tools connect to:" + Environment.NewLine +
                                      string.Join(Environment.NewLine, failures));
            }
#endif
            pipeAddress = pipeName;
            return CreateServerStream(pipeName);
        }

        /// <summary>
        /// A server instance Skyline listens on, at an address from <see cref="CreateFirstServerStream"/>. There
        /// is one for each connection being served and one waiting for the next. On Windows they are message
        /// mode, because tools built before the newline set message read mode, which fails on a byte-mode
        /// pipe. Elsewhere only the same user's processes may connect, and the next instance must be created
        /// while another is still open: a Unix domain socket stops listening when its last instance is disposed.
        /// </summary>
        public static NamedPipeServerStream CreateServerStream(string pipeAddress)
        {
#if NET5_0_OR_GREATER
            if (!IsWindows)
            {
                return new NamedPipeServerStream(pipeAddress, PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
            }
#endif
            return new NamedPipeServerStream(pipeAddress, PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Message);
        }

        /// <summary>
        /// The address a client opens a pipe by. On Windows its name. Elsewhere the socket with that name in
        /// the first socket folder that has one.
        /// </summary>
        public static string GetPipeAddress(string pipeName)
        {
#if NET5_0_OR_GREATER
            if (!IsWindows && !Path.IsPathRooted(pipeName))
            {
                var addresses = GetSocketFolders().Select(folder => Path.Combine(folder, pipeName)).ToList();
                return addresses.FirstOrDefault(File.Exists) ?? addresses[0];
            }
#endif
            return pipeName;
        }

#if NET5_0_OR_GREATER
        /// <summary>
        /// Where a pipe's Unix domain socket may be, in the order tried. Not where .NET puts it by default,
        /// $TMPDIR/CoreFxPipe_name: on macOS $TMPDIR is a long per-user folder, and the path of a socket named
        /// as Skyline's pipe is too long. $XDG_RUNTIME_DIR, which Linux usually has, is the user's own and is
        /// not cleaned up while they are logged in; /tmp exists on both macOS and Linux.
        /// </summary>
        private static IEnumerable<string> GetSocketFolders()
        {
            string runtimeFolder = Environment.GetEnvironmentVariable(@"XDG_RUNTIME_DIR");
            if (!string.IsNullOrEmpty(runtimeFolder))
                yield return Path.Combine(runtimeFolder, SOCKET_FOLDER);
            yield return @"/tmp/" + SOCKET_FOLDER + @"-" + GetUserNameHash();
            yield return Path.Combine(Path.GetTempPath(), SOCKET_FOLDER);
        }

        /// <summary>The user's own name in /tmp, as short whatever the user name is.</summary>
        private static string GetUserNameHash()
        {
            using var sha256 = SHA256.Create();
            byte[] hash = sha256.ComputeHash(Encoding.UTF8.GetBytes(Environment.UserName));
            return BitConverter.ToString(hash, 0, 4).Replace(@"-", string.Empty).ToLowerInvariant();
        }

        private const string SOCKET_FOLDER = @"skyline-mcp";

        /// <summary>The bytes a socket path can have on macOS, with the null that ends it; Linux allows 108.</summary>
        private const int MAX_SOCKET_PATH_BYTES = 104;
#endif

        /// <summary>
        /// Connects a client, reading in message mode if the server's pipe is a message-mode pipe. Asynchronous is what lets a caller abandon a call
        /// it has waited on long enough: on Windows, cancelling an overlapped read releases the pipe handle so
        /// disposing the stream really disconnects.
        /// </summary>
        public static NamedPipeClientStream Connect(string pipeName, int timeoutMillis)
        {
            var options = PipeOptions.Asynchronous;
#if NET5_0_OR_GREATER
            if (!IsWindows)
                options |= PipeOptions.CurrentUserOnly;
#endif
            var pipe = new NamedPipeClientStream(@".", GetPipeAddress(pipeName), PipeDirection.InOut, options);
            try
            {
                pipe.Connect(timeoutMillis);
                if (IsWindows && pipe.TransmissionMode == PipeTransmissionMode.Message)
                    pipe.ReadMode = PipeTransmissionMode.Message;
                return pipe;
            }
            catch
            {
                pipe.Dispose();
                throw;
            }
        }

        /// <summary>
        /// True if a client pipe can read every Skyline's responses: a client of a message-mode pipe must read
        /// in message mode, because Skylines from before the newline end a response only with the end of its
        /// message.
        /// </summary>
        public static bool IsFramed(NamedPipeClientStream pipe)
        {
            return !IsWindows || !pipe.IsConnected || pipe.TransmissionMode == PipeTransmissionMode.Byte ||
                   pipe.ReadMode == PipeTransmissionMode.Message;
        }

        /// <summary>
        /// Writes one line of compact JSON, which must not contain a newline, and the newline that ends it.
        /// </summary>
        public static void Write(PipeStream pipe, byte[] message)
        {
            var line = new byte[message.Length + 1];
            Array.Copy(message, line, message.Length);
            line[message.Length] = NEWLINE;
            pipe.Write(line, 0, line.Length);
            pipe.Flush();
            if (IsWindows)
                pipe.WaitForPipeDrain();
        }

        /// <summary>
        /// Reads one whole message, without its newline, or returns an empty array when the other end has
        /// closed the pipe.
        /// </summary>
        public static byte[] Read(PipeStream pipe, CancellationToken cancellationToken)
        {
            if (IsWindows && pipe.ReadMode == PipeTransmissionMode.Message)
                return TrimNewline(ReadMessage(pipe, cancellationToken));
            return ReadLine(pipe, cancellationToken);
        }

        private static byte[] ReadMessage(PipeStream pipe, CancellationToken cancellationToken)
        {
            var memoryStream = new MemoryStream();
            var buffer = new byte[65536];
            do
            {
                int count = pipe.ReadAsync(buffer, 0, buffer.Length, cancellationToken).GetAwaiter().GetResult();
                if (count == 0)
                    break;
                memoryStream.Write(buffer, 0, count);
            } while (!pipe.IsMessageComplete);
            return memoryStream.ToArray();
        }

        private static byte[] TrimNewline(byte[] message)
        {
            int length = message.Length;
            while (length > 0 && (message[length - 1] == NEWLINE || message[length - 1] == (byte)'\r'))
                length--;
            if (length == message.Length)
                return message;
            var trimmed = new byte[length];
            Array.Copy(message, trimmed, length);
            return trimmed;
        }

        private static byte[] ReadLine(PipeStream pipe, CancellationToken cancellationToken)
        {
            var line = new MemoryStream();
            if (_unreadBytes.TryGetValue(pipe, out var unread))
            {
                _unreadBytes.Remove(pipe);
                if (TakeLine(unread.ToArray(), (int)unread.Length, line, pipe))
                    return line.ToArray();
            }
            var buffer = new byte[65536];
            while (true)
            {
                int count = pipe.ReadAsync(buffer, 0, buffer.Length, cancellationToken).GetAwaiter().GetResult();
                if (count == 0)
                {
                    if (line.Length == 0)
                        return Array.Empty<byte>();
                    throw new EndOfStreamException();
                }
                if (TakeLine(buffer, count, line, pipe))
                    return line.ToArray();
            }
        }

        /// <summary>
        /// Adds the bytes before a newline to the line, and keeps any after it for the next read. Returns
        /// true if the line is complete.
        /// </summary>
        private static bool TakeLine(byte[] bytes, int count, MemoryStream line, PipeStream pipe)
        {
            int newline = Array.IndexOf(bytes, NEWLINE, 0, count);
            if (newline < 0)
            {
                line.Write(bytes, 0, count);
                return false;
            }
            line.Write(bytes, 0, newline);
            int rest = newline + 1;
            if (rest < count)
            {
                var unread = new MemoryStream();
                unread.Write(bytes, rest, count - rest);
                _unreadBytes.Add(pipe, unread);
            }
            return true;
        }

#if !NET5_0_OR_GREATER
        // .NET Framework, directly or through the package's .NET Standard 2.0 build, runs only on Windows
        private static bool IsWindows => true;
#else
        [SupportedOSPlatformGuard(@"windows")]
        private static bool IsWindows => OperatingSystem.IsWindows();
#endif
    }
}
