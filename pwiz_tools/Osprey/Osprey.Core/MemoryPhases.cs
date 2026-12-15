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
using System.Threading;

namespace pwiz.Osprey.Core
{
    /// <summary>
    /// Memory by phase, under <c>OSPREY_LOG_MEMORY</c> only: what separates one step's memory
    /// from the step before it.
    ///
    /// <para>A peak read off the process is the sum of what the earlier steps left behind - live
    /// objects they still hold, garbage not yet collected, and heap the collector has not given
    /// back - and what this step needs. So a phase starts by collecting and releasing the heap to
    /// the operating system, records that floor, and samples from there. Its
    /// <c>[MEM phase ...]</c> line, written when it ends, gives:</para>
    /// <list type="bullet">
    /// <item><c>live_start</c>: the managed heap after that collection - what the phase inherits
    /// and cannot be blamed for;</item>
    /// <item><c>peak_allocated</c>: the highest managed heap sampled, garbage included;</item>
    /// <item><c>peak_live</c>: the largest heap left by a gen-2 collection during the phase, less
    /// its free space - the nearest thing to what the phase must have resident, and 0 when no
    /// gen-2 ran in it;</item>
    /// <item><c>private</c>: private bytes at the start and at their highest.</item>
    /// </list>
    /// The numbers are of the process, so with several files at once (<c>--parallel-files</c>)
    /// one lane's phase includes the other lanes' work: measure a phase with one lane. The
    /// collections cost seconds each, so a run with them is not a timing.
    /// </summary>
    public static class MemoryPhases
    {
        /// <summary>
        /// Ends the phase in <paramref name="phase"/>, if any, and starts the one named
        /// <paramref name="label"/>. Without <c>OSPREY_LOG_MEMORY</c>, <paramref name="phase"/>
        /// stays null and nothing is collected or sampled.
        /// </summary>
        public static void Next(ref IDisposable phase, IOspreyLog log, string label)
        {
            End(ref phase);
            if (OspreyEnvironment.LogMemory && log != null)
                phase = new Phase(log, label);
        }

        /// <summary>Ends the phase in <paramref name="phase"/>, if any, and writes its line.</summary>
        public static void End(ref IDisposable phase)
        {
            phase?.Dispose();
            phase = null;
        }

        /// <summary>One phase: the floor it starts from and the peaks sampled in it.</summary>
        private sealed class Phase : IDisposable
        {
            private const int SAMPLE_MS = 100;
            private const double GB = 1024.0 * 1024.0 * 1024.0;

            private readonly IOspreyLog _log;
            private readonly string _label;
            private readonly Stopwatch _elapsed;
            private readonly long _liveStart;
            private readonly long _privateStart;
            private readonly long _gcIndexStart;
            private readonly int _gen2Start;
            private readonly Timer _timer;
            private long _peakAllocated;
            private long _peakLive;
            private long _peakPrivate;

            public Phase(IOspreyLog log, string label)
            {
                _log = log;
                _label = label;
                // Aggressive: a full compacting collection that also gives the freed heap back
                // to the operating system, so private bytes start from this phase's floor too.
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
                _liveStart = GC.GetTotalMemory(false);
                _privateStart = PrivateBytes();
                _gcIndexStart = GC.GetGCMemoryInfo(GCKind.Any).Index;
                _gen2Start = GC.CollectionCount(GC.MaxGeneration);
                _peakAllocated = _liveStart;
                _peakPrivate = _privateStart;
                _elapsed = Stopwatch.StartNew();
                _timer = new Timer(_ => Sample(), null, SAMPLE_MS, SAMPLE_MS);
                HeapReporter.WriteDuring(label);
            }

            public void Dispose()
            {
                using (var stopped = new ManualResetEvent(false))
                {
                    // Waits for a sample in progress, so none lands after the line is written.
                    if (_timer.Dispose(stopped))
                        stopped.WaitOne();
                }
                Sample();
                _log.LogInfo(LogTag.Mem(@"phase " + _label),
                    @"{0:F1}s, live_start={1:F2} GB, peak_allocated={2:F2} GB, peak_live={3:F2} GB over {4} gen-2, private={5:F2} GB at start, peak {6:F2} GB",
                    _elapsed.Elapsed.TotalSeconds, _liveStart / GB, Interlocked.Read(ref _peakAllocated) / GB,
                    Interlocked.Read(ref _peakLive) / GB, GC.CollectionCount(GC.MaxGeneration) - _gen2Start,
                    _privateStart / GB, Interlocked.Read(ref _peakPrivate) / GB);
            }

            private void Sample()
            {
                RaiseTo(ref _peakAllocated, GC.GetTotalMemory(false));
                RaiseTo(ref _peakPrivate, PrivateBytes());
                // The last gen-2 of either kind, when it ran in this phase.
                SampleLive(GC.GetGCMemoryInfo(GCKind.FullBlocking));
                SampleLive(GC.GetGCMemoryInfo(GCKind.Background));
            }

            private void SampleLive(GCMemoryInfo info)
            {
                if (info.Index > _gcIndexStart)
                    RaiseTo(ref _peakLive, info.HeapSizeBytes - info.FragmentedBytes);
            }

            private static void RaiseTo(ref long peak, long value)
            {
                long seen = Interlocked.Read(ref peak);
                while (value > seen)
                {
                    long was = Interlocked.CompareExchange(ref peak, value, seen);
                    if (was == seen)
                        return;
                    seen = was;
                }
            }

            private static long PrivateBytes()
            {
                using (var process = Process.GetCurrentProcess())
                {
                    return process.PrivateMemorySize64;
                }
            }
        }
    }
}
