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
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using SkylineTool;

namespace SkylineMcpServer
{
    /// <summary>
    /// Finds out which <see cref="IJsonToolService"/> methods a running Skyline has, from the metadata
    /// of that Skyline's own SkylineTool.dll, without loading it: the caller has its own copy of the
    /// interface, which may be newer or older. Compiled into both the MCP server and the AI Connector.
    /// </summary>
    public static class SkylineToolMetadata
    {
        private const string SKYLINE_TOOL_DLL = "SkylineTool.dll";

        /// <summary>
        /// The SkylineTool.dll beside the executable of the Skyline process, or null when the process
        /// has exited, its modules cannot be read (e.g. Skyline elevated and the caller not), or it has
        /// no SkylineTool.dll.
        /// </summary>
        public static string GetSkylineToolPath(int processId)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                string exePath = process.MainModule?.FileName;
                if (exePath == null)
                    return null;
                string dllPath = Path.Combine(Path.GetDirectoryName(exePath) ?? string.Empty, SKYLINE_TOOL_DLL);
                return File.Exists(dllPath) ? dllPath : null;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException ||
                                       ex is System.ComponentModel.Win32Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Reads the <see cref="IJsonToolService"/> method names from a SkylineTool.dll. Returns an empty
        /// set when the DLL predates the interface.
        /// Throws <see cref="IOException"/>, <see cref="UnauthorizedAccessException"/> or
        /// <see cref="BadImageFormatException"/> when the DLL cannot be read.
        /// </summary>
        public static HashSet<string> ReadJsonToolServiceMethods(string dllPath)
        {
            using var stream = File.OpenRead(dllPath);
            using var peReader = new PEReader(stream);
            var reader = peReader.GetMetadataReader();
            foreach (var typeHandle in reader.TypeDefinitions)
            {
                var type = reader.GetTypeDefinition(typeHandle);
                if (reader.GetString(type.Name) != nameof(IJsonToolService) ||
                    reader.GetString(type.Namespace) != typeof(IJsonToolService).Namespace)
                {
                    continue;
                }
                return new HashSet<string>(type.GetMethods()
                    .Select(methodHandle => reader.GetString(reader.GetMethodDefinition(methodHandle).Name)));
            }
            return new HashSet<string>();
        }
    }
}
