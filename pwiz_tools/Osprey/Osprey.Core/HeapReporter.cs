/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace pwiz.Osprey.Core
{
    /// <summary>
    /// DIAGNOSTIC. Runs the HeapReport developer tool on this process when
    /// <see cref="OspreyEnvironment.HeapReportExe"/> names it, so a run writes what its managed
    /// heap holds - by type and by holding field - as text files: the held-memory breakdown of a
    /// dotMemory workspace without its GUI. A no-op otherwise, and a failure to run the tool
    /// never stops the run.
    /// </summary>
    public static class HeapReporter
    {
        private static int _reportCount;
        private static int _reportsInPhases;

        /// <summary>
        /// Report what is held at a boundary named <paramref name="label"/>, waiting for the
        /// report so the run does not move on from the state it describes.
        /// </summary>
        public static void Write(string label)
        {
            if (IsWanted(label))
                Run(label);
        }

        /// <summary>
        /// Report what a memory phase named <paramref name="label"/> holds while it works,
        /// <see cref="OspreyEnvironment.HeapReportDelay"/> seconds from now. The phase is not
        /// held up: the tool reads a snapshot of the process. One such report runs at a time,
        /// so a phase that starts while another's is being written gets none.
        /// </summary>
        public static void WriteDuring(string label)
        {
            int? delay = OspreyEnvironment.HeapReportDelay;
            if (!delay.HasValue || !IsWanted(label))
                return;
            var thread = new Thread(() =>
            {
                Thread.Sleep(TimeSpan.FromSeconds(Math.Max(0, delay.Value)));
                if (Interlocked.CompareExchange(ref _reportsInPhases, 1, 0) != 0)
                    return;
                try
                {
                    Run(label);
                }
                finally
                {
                    Interlocked.Exchange(ref _reportsInPhases, 0);
                }
            });
            thread.IsBackground = true;
            thread.Name = @"HeapReport";
            thread.Start();
        }

        private static bool IsWanted(string label)
        {
            if (string.IsNullOrEmpty(OspreyEnvironment.HeapReportExe))
                return false;
            string filter = OspreyEnvironment.HeapReportAt;
            if (string.IsNullOrEmpty(filter))
                return true;
            foreach (string part in filter.Split(','))
            {
                if (part.Length > 0 && label.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static void Run(string label)
        {
            try
            {
                string dir = OspreyEnvironment.HeapReportDir;
                if (string.IsNullOrEmpty(dir))
                    dir = Directory.GetCurrentDirectory();
                Directory.CreateDirectory(dir);
                var fileName = new StringBuilder();
                foreach (char c in label)
                    fileName.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
                string outPath = Path.Combine(dir, string.Format(CultureInfo.InvariantCulture, @"heap-{0:D3}-{1}.txt",
                    Interlocked.Increment(ref _reportCount), fileName));
                // The report counts whatever is on the heap, so only what is held should be there.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                var startInfo = new ProcessStartInfo(OspreyEnvironment.HeapReportExe) { UseShellExecute = false, CreateNoWindow = true };
                startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
                startInfo.ArgumentList.Add(@"--label");
                startInfo.ArgumentList.Add(label);
                startInfo.ArgumentList.Add(@"--out");
                startInfo.ArgumentList.Add(outPath);
                using (var process = Process.Start(startInfo))
                {
                    process?.WaitForExit();
                }
            }
            catch
            {
                // A diagnostic only.
            }
        }
    }
}
