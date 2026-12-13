/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 4) <noreply .at. anthropic.com>
 *
 * Based on osprey (https://github.com/MacCossLab/osprey)
 *   by Michael J. MacCoss, MacCoss Lab, Department of Genome Sciences, UW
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
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using pwiz.Osprey.Core;

namespace pwiz.Osprey.Tasks
{
    /// <summary>
    /// Thin wrapper around JetBrains.Profiler.Api so Osprey's per-file
    /// scoring can be profiled without the once-per-process library load and
    /// decoy generation. Matches the pattern in
    /// <c>Skyline/TestRunnerLib/MemoryProfiler.cs</c>: the JetBrains call is
    /// isolated in a non-inlineable method so a missing assembly fails the
    /// try/catch instead of tripping JIT of the caller.
    ///
    /// Usage (from PerFileScoringTask.Run, around the per-file loop: each
    /// file's spectra load, calibration, main search and parquet write):
    ///   ProfilerHooks.StartMeasure();
    ///   ...  per-file loop  ...
    ///   ProfilerHooks.SaveAndStopMeasure();
    ///
    /// When the binary is launched with <c>dottrace attach ... --profiling-
    /// api</c> or equivalent, these calls bracket the captured trace; in
    /// ordinary runs they are inexpensive no-ops.
    /// </summary>
    public static class ProfilerHooks
    {
        public static bool MeasureReady
        {
            get
            {
                try { return MeasureReadyInternal(); }
                catch { return false; }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool MeasureReadyInternal()
        {
            return 0 != (JetBrains.Profiler.Api.MeasureProfiler.GetFeatures()
                         & JetBrains.Profiler.Api.MeasureFeatures.Ready);
        }

        public static void StartMeasure()
        {
            try { StartMeasureInternal(); }
            catch { /* profiler not attached or API not available */ }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StartMeasureInternal()
        {
            JetBrains.Profiler.Api.MeasureProfiler.StartCollectingData();
        }

        /// <summary>
        /// Stop collecting data, flush the snapshot, detach. Closes the
        /// bracket opened by <see cref="StartMeasure"/>, so the .dtp snapshot
        /// contains only the per-file scoring hot paths.
        /// </summary>
        public static void SaveAndStopMeasure()
        {
            try { SaveAndStopMeasureInternal(); }
            catch { /* profiler not attached or API not available */ }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SaveAndStopMeasureInternal()
        {
            JetBrains.Profiler.Api.MeasureProfiler.StopCollectingData();
            JetBrains.Profiler.Api.MeasureProfiler.SaveData();
            JetBrains.Profiler.Api.MeasureProfiler.Detach();
        }

        /// <summary>
        /// True when a dotMemory session is attached and ready to accept an
        /// API-triggered snapshot -- i.e. the binary was launched under
        /// <c>dotMemory start --use-api</c> (Profile-Osprey.ps1 -MemoryProfile).
        /// The dotMemory analogue of <see cref="MeasureReady"/>: false, a caught
        /// no-op, on ordinary and headless-batch runs where nothing is attached,
        /// so the retention capture never fires outside a deliberate profiling run.
        /// </summary>
        public static bool SnapshotReady
        {
            get
            {
                try { return SnapshotReadyInternal(); }
                catch { return false; }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool SnapshotReadyInternal()
        {
            return 0 != (JetBrains.Profiler.Api.MemoryProfiler.GetFeatures()
                         & JetBrains.Profiler.Api.MemoryFeatures.Ready);
        }

        /// <summary>
        /// Capture a named dotMemory retention snapshot, but ONLY when a dotMemory
        /// session is attached (<see cref="SnapshotReady"/>). This is the "who holds
        /// it" companion to the forced-GC <c>[MEM ...] managed_heap</c> probe: call it
        /// at the same post-GC boundary and the snapshot's live set is the same
        /// category of number as the logged floor (dotMemory forces its own full GC
        /// before a snapshot), so the retention paths / dominators reconcile with the
        /// number just logged. A no-op when no profiler is attached -- the printf
        /// [MEM ...] layer and the real 82-file batch run are unaffected. Isolated in a
        /// non-inlineable method so a missing JetBrains assembly is caught here rather
        /// than tripping JIT of the caller (same shape as the MeasureProfiler wrappers).
        ///
        /// This guards ONLY on <see cref="SnapshotReady"/> (profiler attached), NOT on
        /// <see cref="MemoryLoggingEnabled"/>: that is what keeps it safe on normal runs
        /// (nothing is attached there). Callers that want the snapshot to line up with a
        /// <c>[MEM ...]</c> line must themselves gate on <see cref="MemoryLoggingEnabled"/>
        /// and call at a post-GC point. The sole caller,
        /// <see cref="LogManagedHeapAfterGcIfEnabled"/>, does both -- and its own
        /// <c>GC.Collect()</c> pair (not dotMemory's implicit pre-snapshot GC) is what
        /// makes the captured live set reconcile with the logged floor.
        /// </summary>
        public static void CaptureRetentionSnapshot(string name)
        {
            WriteHeapReport(name);
            if (!SnapshotReady)
                return;
            try { CaptureRetentionSnapshotInternal(name); }
            catch { /* profiler detached mid-run or API not available */ }
        }

        private static int _heapReportCount;

        /// <summary>
        /// The text companion to <see cref="CaptureRetentionSnapshot"/>: when
        /// <see cref="OspreyEnvironment.HeapReportExe"/> names the HeapReport developer tool, collect
        /// and run it on this process, waiting for it, so the report shows what is held at this
        /// boundary. A no-op otherwise, and a failure to run the tool never stops the run.
        /// </summary>
        private static void WriteHeapReport(string label)
        {
            string exe = OspreyEnvironment.HeapReportExe;
            if (string.IsNullOrEmpty(exe) || !IsHeapReportLabel(label))
                return;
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
                    Interlocked.Increment(ref _heapReportCount), fileName));
                // The report counts whatever is on the heap, so only what is held should be there.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                var startInfo = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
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

        private static bool IsHeapReportLabel(string label)
        {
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

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CaptureRetentionSnapshotInternal(string name)
        {
            JetBrains.Profiler.Api.MemoryProfiler.GetSnapshot(name);
        }

        /// <summary>
        /// Log peak working set and managed heap size to the given
        /// writer. Cheap to call; suitable for per-stage and end-of-run
        /// snapshots.
        ///
        /// NONE OF THESE NUMBERS IS A LIVE SET. Read them with the caveats below,
        /// or use <see cref="LogManagedHeapAfterGcIfEnabled"/>, which forces a
        /// collection first and is the only probe here that answers "will this fit".
        ///
        /// <c>managed_heap</c> is <c>GC.GetTotalMemory(false)</c>: bytes allocated
        /// since the last collection, WITHOUT forcing one. It therefore includes
        /// uncollected garbage, and two runs doing identical work can differ by tens
        /// of GB purely on whether a gen-2 happened to land before the probe.
        ///
        /// <c>working_set</c> is resident memory, but Server GC expands heaps until it
        /// nears the high-memory-load threshold (~90% of physical) before collecting,
        /// so on a large box the working set reflects available RAM at least as much
        /// as demand. Peak working set is close to useless for sizing.
        ///
        /// The net8.0 <c>GCMemoryInfo</c> triple is measured AS OF THE LAST GC,
        /// not now -- <c>GC.GetGCMemoryInfo()</c> with no argument returns the most
        /// recent collection's snapshot. Hence the <c>_last_gc</c> suffixes. Do NOT
        /// subtract them from the live figures above: <c>working_set - gc_committed</c>
        /// mixes a current value with a stale one and can go negative (it did, by
        /// 10 GB, on an 82-file run).
        ///   gc_committed_last_gc  - bytes the GC had committed from the OS.
        ///   gc_heap_last_gc       - heap size, including fragmentation.
        ///   gc_fragmented_last_gc - free bytes stranded between live objects.
        /// </summary>
        public static void LogMemoryStats(IOspreyLog log, string label)
        {
            if (log == null)
                return;
            var proc = Process.GetCurrentProcess();
            long peakWs = proc.PeakWorkingSet64;
            long peakPaged = proc.PeakPagedMemorySize64;
            long curWs = proc.WorkingSet64;
            long managed = GC.GetTotalMemory(false);

            const double gb = 1024.0 * 1024.0 * 1024.0;
            string gcDetail = string.Empty;
#if NETCOREAPP || NET5_0_OR_GREATER
            var gcInfo = GC.GetGCMemoryInfo();
            gcDetail = string.Format(CultureInfo.InvariantCulture,
                @", gc_committed_last_gc={0:F2} GB, gc_heap_last_gc={1:F2} GB, gc_fragmented_last_gc={2:F2} GB",
                gcInfo.TotalCommittedBytes / gb,
                gcInfo.HeapSizeBytes / gb,
                gcInfo.FragmentedBytes / gb);
#endif

            log.LogInfo(LogTag.Mem(label), @"working_set={0:F2} GB (peak={1:F2} GB), managed_heap={2:F2} GB, peak_paged={3:F2} GB, gen2_count={4}, loh_count={5}{6}",
                curWs / gb,
                peakWs / gb,
                managed / gb,
                peakPaged / gb,
                GC.CollectionCount(2),
                // Large Object Heap collection count is same as gen-2 in
                // standard GC; report it explicitly to document intent.
                GC.CollectionCount(2),
                gcDetail);
        }

        /// <summary>
        /// True when OSPREY_LOG_MEMORY is set to anything but <c>0</c>. Gates the per-stage
        /// [MEM ...] snapshots so ordinary runs stay quiet; set it for a memory-profiling run
        /// (issue #4355). See <see cref="OspreyEnvironment.LogMemory"/> for why <c>0</c> has to
        /// count as off here.
        /// </summary>
        public static readonly bool MemoryLoggingEnabled = OspreyEnvironment.LogMemory;

        /// <summary>
        /// <see cref="LogMemoryStats"/> guarded by <see cref="MemoryLoggingEnabled"/> so
        /// stage-boundary probes can stay in the pipeline at zero cost when disabled.
        /// </summary>
        public static void LogMemoryStatsIfEnabled(IOspreyLog log, string label)
        {
            if (MemoryLoggingEnabled)
                LogMemoryStats(log, label);
        }

        /// <summary>
        /// Force a full blocking collection, then log the resulting PERSISTENT managed
        /// heap size -- the post-GC floor with transient garbage reclaimed -- as a
        /// <c>[MEM {label}]</c> line. Guarded by <see cref="MemoryLoggingEnabled"/> so it
        /// is a zero-cost no-op INCLUDING the collection on ordinary runs.
        /// <paramref name="detail"/> is appended verbatim for run context (e.g.
        /// <c>"(files=82, file_parallelism=1)"</c>).
        ///
        /// When a dotMemory session is also attached (Profile-Osprey.ps1
        /// -MemoryProfile), this additionally captures a retention snapshot named
        /// <paramref name="label"/> at this same post-GC boundary via
        /// <see cref="CaptureRetentionSnapshot"/>, so the "who holds this live set"
        /// view reconciles with the <c>managed_heap</c> number just logged. That
        /// capture is a no-op when no profiler is attached, so the batch path is
        /// unchanged.
        /// </summary>
        public static void LogManagedHeapAfterGcIfEnabled(IOspreyLog log, string label, string detail)
        {
            if (!MemoryLoggingEnabled || log == null)
                return;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            log.LogInfo(LogTag.Mem(label), @"managed_heap={0:F2} GB {1}",
                GC.GetTotalMemory(false) / (1024.0 * 1024.0 * 1024.0), detail);
            CaptureRetentionSnapshot(label);
        }
    }
}
