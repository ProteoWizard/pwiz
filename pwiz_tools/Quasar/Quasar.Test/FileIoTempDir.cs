/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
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

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// A fresh folder under the system temp folder for the files one file I/O test writes,
    /// deleted with everything in it when disposed.
    /// </summary>
    public sealed class FileIoTempDir : IDisposable
    {
        public FileIoTempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), @"quasar-io-" + Guid.NewGuid().ToString(@"N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        /// <summary>The path of <paramref name="fileName"/> in this folder.</summary>
        public string File(string fileName)
        {
            return System.IO.Path.Combine(Path, fileName);
        }

        public void Dispose()
        {
            Directory.Delete(Path, true);
        }
    }
}
