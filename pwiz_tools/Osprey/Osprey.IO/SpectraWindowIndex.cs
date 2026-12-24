/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 4.8) <noreply .at. anthropic.com>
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
using System.Collections.Generic;
using System.IO;
using pwiz.Osprey.Core;

namespace pwiz.Osprey.IO
{
    /// <summary>
    /// A seekable index over a <c>.spectra.bin</c> cache that groups the MS2
    /// records by isolation-window key WITHOUT loading their peaks. Built from the
    /// cache's acquisition-order EOF index (one compact contiguous read, no record
    /// walk), after which a window's spectra are decoded on demand via
    /// <see cref="LoadWindow"/> and released once that window is scored. This lets
    /// scoring hold only a few windows' peaks resident at a time instead of the
    /// whole ~6 GB MS2 list. Because the v4 cache body is written window-grouped,
    /// each window's records are contiguous, so <see cref="LoadWindow"/> reads a
    /// window in one sequential run.
    ///
    /// The window key reproduces the in-memory grouping scoring uses exactly:
    /// <see cref="SpectraCache.WindowKey"/> of each record's self-declared isolation
    /// center (no isolation-scheme model is inferred). Decoding reuses
    /// <see cref="SpectraCache.ReadMs2Record"/>, so a streamed window is
    /// byte-for-byte identical to the same records read by
    /// <see cref="SpectraCache.LoadSpectraCache"/>.
    ///
    /// Thread-safety: <see cref="LoadWindow"/> opens its own <see cref="FileStream"/>
    /// per call and shares no mutable state, so windows load concurrently (scoring
    /// runs one Parallel.For body per window). <see cref="AllMs2Rts"/> and the
    /// offset map are immutable after <see cref="BuildFromCache(string,string,string)"/>.
    /// </summary>
    public sealed class SpectraWindowIndex
    {
        // Shared by every index under OSPREY_SERIAL_READ_SCOPE=process.
        private static readonly object PROCESS_BLOCK_READ_LOCK = new object();

        private readonly string _cachePath;
        private readonly Dictionary<int, List<long>> _windowKeyToOffsets;
        private readonly Dictionary<int, IsolationWindow> _windowKeyToFirstIso;
        private readonly List<int> _windowKeysInFileOrder;
        private readonly long _ms1SectionOffset;
        // Every window's spectra, when the index was built from a source file read in full
        // instead of from a cache; null for a cache index.
        private readonly Dictionary<int, List<Spectrum>> _windowKeyToSpectra;
        // Set once scoring takes each resident window for the last time: a load then hands the
        // window's own spectra over and drops them (see ReleaseWindowsAsLoaded).
        private bool _releaseOnLoad;
        private readonly HashSet<int> _releasedKeys = new HashSet<int>();
        private Action<long> _peakBytesReleased;
        // Held by LoadWindowSerialRead only while it reads a block from disk.
        private readonly object _blockReadLock = new object();

        private SpectraWindowIndex(string cachePath,
            Dictionary<int, List<long>> windowKeyToOffsets, double[] allMs2Rts,
            Dictionary<int, IsolationWindow> windowKeyToFirstIso, List<int> windowKeysInFileOrder,
            long ms1SectionOffset, List<MS1Spectrum> ms1Spectra, List<IsolationWindow> isolationWindows)
        {
            _cachePath = cachePath;
            _windowKeyToOffsets = windowKeyToOffsets;
            _windowKeyToFirstIso = windowKeyToFirstIso;
            _windowKeysInFileOrder = windowKeysInFileOrder;
            _ms1SectionOffset = ms1SectionOffset;
            AllMs2Rts = allMs2Rts;
            Ms1Spectra = ms1Spectra;
            IsolationWindows = isolationWindows;
        }

        private SpectraWindowIndex(Dictionary<int, List<Spectrum>> windowKeyToSpectra, double[] allMs2Rts,
            Dictionary<int, IsolationWindow> windowKeyToFirstIso, List<int> windowKeysInFileOrder,
            List<MS1Spectrum> ms1Spectra, List<IsolationWindow> isolationWindows)
            : this(null, null, allMs2Rts, windowKeyToFirstIso, windowKeysInFileOrder, 0, ms1Spectra, isolationWindows)
        {
            _windowKeyToSpectra = windowKeyToSpectra;
        }

        /// <summary>
        /// The MS1 spectra, loaded in full (small in DIA and needed resident for the global
        /// precursor RT search). Read from the cache's MS1 section (located via the EOF
        /// index), so streaming Stages 1-4 get MS1 without materializing the full MS2 list.
        /// Byte-identical to <see cref="SpectraCache.LoadSpectraCache"/>'s MS1 (shared
        /// <see cref="SpectraCache.ReadMs1Record"/>).
        /// </summary>
        public IReadOnlyList<MS1Spectrum> Ms1Spectra { get; }

        /// <summary>
        /// Every distinct isolation window in the run, deduplicated on the rounded center key
        /// (each as the window of its first record in file order) and sorted by center,
        /// rebuilt from the index without materializing the full MS2 list. For ordinary DIA
        /// this is the first cycle's windows; for a demultiplexed or randomized run it also
        /// includes windows that first appear after a key has repeated.
        /// </summary>
        public IReadOnlyList<IsolationWindow> IsolationWindows { get; }

        /// <summary>
        /// The window keys in first-encounter (file) order -- the same order the resident
        /// calibration grouping (<c>spectraByWindowKey</c>) inserts them, so a linear-scan
        /// window fallback enumerates them identically. Used only by the streaming
        /// calibration resolution pre-pass.
        /// </summary>
        public IReadOnlyList<int> WindowKeysInFileOrder { get { return _windowKeysInFileOrder; } }

        /// <summary>
        /// The isolation window of the FIRST spectrum recorded for a key (file order) --
        /// the same one the resident grouping exposes as <c>windowSpectra[0].IsolationWindow</c>
        /// for its <c>.Contains(precursorMz)</c> key-collision and linear-scan checks.
        /// Reconstructed byte-identically to <see cref="SpectraCache.ReadMs2Record"/>
        /// (<c>new IsolationWindow(isoCenter, isoLower, isoUpper)</c>), so streaming
        /// calibration resolves each entry's window exactly as the resident path does,
        /// WITHOUT loading any peaks. Returns false for an absent key.
        /// </summary>
        public bool TryGetWindowIsolation(int windowKey, out IsolationWindow isolationWindow)
        {
            return _windowKeyToFirstIso.TryGetValue(windowKey, out isolationWindow);
        }

        /// <summary>
        /// Retention time of every MS2 record, in file order. The double-counting
        /// dedup needs only the RT multiset (it sorts internally), so this is the
        /// resident MS2 list's sole surviving dependency once scoring is streamed.
        /// </summary>
        public IReadOnlyList<double> AllMs2Rts { get; }

        /// <summary>
        /// The number of MS2 records indexed (matches the cache's <c>n_ms2</c>).
        /// </summary>
        public int Ms2Count { get { return AllMs2Rts.Count; } }

        /// <summary>
        /// The cache file this index reads: the <c>.spectra.bin</c>, or the
        /// <c>.demux-spectra.bin</c> when the run was demultiplexed.
        /// </summary>
        public string CachePath { get { return _cachePath; } }

        /// <summary>
        /// Whether the run is MSX (<see cref="AcquisitionInfo.IsMultiplexed"/>), set for an index over spectra just
        /// read. Null for one over a cache, whose acquisition sidecar records it, and when it is not known.
        /// </summary>
        public bool? IsMultiplexed { get; set; }

        /// <summary>
        /// Build the index from a <c>.spectra.bin</c> cache. Returns null when the
        /// file is absent or its header fails validation (bad magic/version, or the
        /// source fingerprint no longer matches) -- the SAME rejection rules as
        /// <see cref="SpectraCache.LoadSpectraCache"/>, so a caller can fall back to
        /// a full resident load when the index cannot be built.
        /// </summary>
        public static SpectraWindowIndex BuildFromCache(string cachePath, string sourcePath = null,
            string demuxDescriptor = null)
        {
            return BuildFromCache(cachePath, sourcePath, out _, demuxDescriptor);
        }

        /// <summary>
        /// Same, reporting WHICH validation rule refused the cache. A caller that recovers by
        /// re-parsing the mzML has no use for the distinction and takes the overload above; a
        /// caller that FAILS needs it, because the refusals have different remedies. A non-null
        /// <paramref name="demuxDescriptor"/> expects a demultiplexed cache with that descriptor.
        /// </summary>
        public static SpectraWindowIndex BuildFromCache(string cachePath, string sourcePath,
            out SpectraCacheRejection reason, string demuxDescriptor = null)
        {
            return BuildFromCache(cachePath, sourcePath, true, out reason, demuxDescriptor);
        }

        /// <summary>
        /// Same, optionally WITHOUT the MS1 section: a consumer that reads only MS2 windows
        /// passes <paramref name="loadMs1"/> false and gets an empty <see cref="Ms1Spectra"/>,
        /// skipping the one part of the index build that decodes peaks. Every other member is
        /// built identically.
        /// </summary>
        public static SpectraWindowIndex BuildFromCache(string cachePath, string sourcePath,
            bool loadMs1, out SpectraCacheRejection reason, string demuxDescriptor = null)
        {
            reason = SpectraCacheRejection.None;
            if (string.IsNullOrEmpty(cachePath) || !File.Exists(cachePath))
            {
                reason = SpectraCacheRejection.Absent;
                return null;
            }

            using (var fs = new FileStream(cachePath, FileMode.Open, FileAccess.Read))
            using (var r = new BinaryReader(fs))
            {
                // Validate + read counts identically to LoadSpectraCache.
                if (!SpectraCache.TryReadHeader(r, sourcePath, out uint nMs2, out uint nMs1, out reason,
                        demuxDescriptor))
                    return null;

                // Read the acquisition-order index in one compact contiguous EOF
                // read -- no record walk. Everything the resident grouping derives is
                // rebuilt from the index's per-record {offset, iso*, rt}, so the maps
                // are byte-identical to the old header walk while touching only
                // ~40 B/record instead of seeking across the whole 6 GB body.
                SpectraCache.SpectraCacheIndex index = SpectraCache.ReadIndex(fs, r, nMs2);

                var windowKeyToOffsets = new Dictionary<int, List<long>>();
                var windowKeyToFirstIso = new Dictionary<int, IsolationWindow>();
                var windowKeysInFileOrder = new List<int>();
                var allMs2Rts = new double[nMs2];

                for (uint i = 0; i < nMs2; i++)
                {
                    double isoCenter = index.IsoCenters[i];
                    double isoLower = index.IsoLowers[i];
                    double isoUpper = index.IsoUppers[i];
                    allMs2Rts[i] = index.Rts[i];

                    int key = SpectraCache.WindowKey(isoCenter);
                    if (!windowKeyToOffsets.TryGetValue(key, out var offsets))
                    {
                        offsets = new List<long>();
                        windowKeyToOffsets[key] = offsets;
                        // First record for this key (file order) -- its isolation window
                        // is what the resident grouping exposes as windowSpectra[0].
                        // Built exactly as SpectraCache.ReadMs2Record does.
                        windowKeyToFirstIso[key] = new IsolationWindow(isoCenter, isoLower, isoUpper);
                        windowKeysInFileOrder.Add(key);
                    }
                    offsets.Add(index.RecordOffsets[i]);
                }

                // Every distinct window, each as its first record's window. This used to be
                // the FIRST CYCLE's windows only (keys up to the first repeat), which is the
                // same set for ordinary DIA but silently drops windows from a demultiplexed
                // run: a parent window's bins appear as soon as it is acquired, so the bin
                // only the offset set covers first appears after other bins have repeated.
                // Searching msconvert-demultiplexed Eclipse data that way left the top bin,
                // [1000.70, 1006.70), unscored. Randomized MSX order breaks it the same way.
                var isolationWindows = SortedIsolationWindows(windowKeysInFileOrder, windowKeyToFirstIso);

                // MS1 in full from the recorded section offset (small in DIA and needed
                // resident for the global precursor RT search) -- so streaming Stages 1-4
                // get MS1 without ever building the full MS2 list. Same decode as
                // LoadSpectraCache (shared ReadMs1Record).
                var ms1Spectra = new List<MS1Spectrum>(loadMs1 ? (int)nMs1 : 0);
                if (loadMs1)
                {
                    fs.Seek(index.Ms1SectionOffset, SeekOrigin.Begin);
                    for (uint i = 0; i < nMs1; i++)
                        ms1Spectra.Add(SpectraCache.ReadMs1Record(r));
                }

                return new SpectraWindowIndex(cachePath, windowKeyToOffsets, allMs2Rts,
                    windowKeyToFirstIso, windowKeysInFileOrder, index.Ms1SectionOffset, ms1Spectra, isolationWindows);
            }
        }

        /// <summary>
        /// An index over spectra already read in full from
        /// their source file, grouped by the same window key and in the same order a cache built
        /// from them would hold, so every caller sees what it would see from that cache, without
        /// reading one. The index keeps the spectra for its lifetime, about the size
        /// of the decoded file.
        /// </summary>
        public static SpectraWindowIndex FromSpectra(IReadOnlyList<Spectrum> ms2Spectra,
            List<MS1Spectrum> ms1Spectra, bool loadMs1 = true)
        {
            var windowKeyToSpectra = new Dictionary<int, List<Spectrum>>();
            var windowKeyToFirstIso = new Dictionary<int, IsolationWindow>();
            var windowKeysInFileOrder = new List<int>();
            var allMs2Rts = new double[ms2Spectra.Count];
            for (int i = 0; i < ms2Spectra.Count; i++)
            {
                var spectrum = ms2Spectra[i];
                allMs2Rts[i] = spectrum.RetentionTime;
                int key = SpectraCache.WindowKey(spectrum.IsolationWindow.Center);
                if (!windowKeyToSpectra.TryGetValue(key, out var spectra))
                {
                    spectra = new List<Spectrum>();
                    windowKeyToSpectra[key] = spectra;
                    windowKeyToFirstIso[key] = spectrum.IsolationWindow;
                    windowKeysInFileOrder.Add(key);
                }
                spectra.Add(spectrum);
            }
            var isolationWindows = SortedIsolationWindows(windowKeysInFileOrder, windowKeyToFirstIso);
            var ms1 = loadMs1 && ms1Spectra != null ? ms1Spectra : new List<MS1Spectrum>();
            return new SpectraWindowIndex(windowKeyToSpectra, allMs2Rts, windowKeyToFirstIso,
                windowKeysInFileOrder, ms1, isolationWindows);
        }

        /// <summary>
        /// From now on each load of a resident window hands
        /// over the window's own spectra, without copying them, and drops the index's hold on
        /// them, passing their peak bytes to <see cref="PeakBytesReleased"/>; loading the same
        /// window again throws. For the one pass that reads every window once and last (per-file
        /// scoring after calibration), so a file's memory falls as it is scored. A no-op on an
        /// index over a cache file, whose loads decode fresh spectra anyway.
        /// </summary>
        public void ReleaseWindowsAsLoaded()
        {
            if (_windowKeyToSpectra == null)
                return;
            lock (_windowKeyToSpectra)
            {
                _releaseOnLoad = true;
            }
        }

        /// <summary>
        /// Told the peak bytes of each resident window
        /// <see cref="ReleaseWindowsAsLoaded"/> hands over.
        /// </summary>
        public Action<long> PeakBytesReleased
        {
            get { return _peakBytesReleased; }
            set { _peakBytesReleased = value; }
        }

        /// <summary>
        /// The isolation window of every MS2 record of a <c>.spectra.bin</c> (not a demultiplexed
        /// cache), in acquisition order, read again from the cache's index: what a caller needs
        /// to tell whether the run is multiplexed without its source file. Not kept by the index,
        /// which would hold three doubles per spectrum for every run it serves.
        /// </summary>
        public void ReadRecordedIsolationWindows(out double[] centers, out double[] lowerOffsets,
            out double[] upperOffsets)
        {
            if (_windowKeyToSpectra != null)
                throw new InvalidOperationException(@"A direct-read index has no recorded cache to read.");
            using (var fs = new FileStream(_cachePath, FileMode.Open, FileAccess.Read))
            using (var r = new BinaryReader(fs))
            {
                if (!SpectraCache.TryReadHeader(r, null, out uint nMs2, out _, out var reason))
                    throw new SpectraCacheException(SpectraCacheException.Describe(reason), reason, _cachePath);
                var index = SpectraCache.ReadIndex(fs, r, nMs2);
                centers = index.IsoCenters;
                lowerOffsets = index.IsoLowers;
                upperOffsets = index.IsoUppers;
            }
        }

        /// <summary>
        /// Decode the raw (uncalibrated) MS2 spectra for one window key, in file
        /// order. Returns an empty list for an absent key -- identical to the
        /// in-memory grouping's dictionary miss. Opens its own <see cref="FileStream"/>
        /// so concurrent window loads never contend on a shared read position.
        /// </summary>
        public List<Spectrum> LoadWindow(int windowKey)
        {
            if (_windowKeyToSpectra != null)
                return CopyResidentWindow(windowKey);
            if (!_windowKeyToOffsets.TryGetValue(windowKey, out var offsets))
                return new List<Spectrum>();

            // Default FileStream buffer is deliberate on this hot per-window path: a
            // larger explicit buffer SLOWS it (the >4 KB peak blobs would be copied
            // through the buffer instead of read direct). See the NOTE in SpectraCache.cs.
            using (var fs = new FileStream(_cachePath, FileMode.Open, FileAccess.Read))
            using (var r = new BinaryReader(fs))
            {
                // The window's records are written contiguously (v4 grouping) and its
                // offsets ascend, so read them as ONE forward sequential pass: seek once,
                // then read straight through. The per-record position check asserts that
                // contiguity -- reads stay in-sequence within the group, and a mis-grouped
                // cache faults instead of silently seeking out of the block.
                fs.Seek(offsets[0], SeekOrigin.Begin);
                return ReadRecords(r, offsets, 0);
            }
        }

        /// <summary>
        /// The same spectra as <see cref="LoadWindow"/>, read as one block while holding a lock
        /// that every call on this index shares, then decoded outside it. Threads that load
        /// windows in parallel this way take turns at the disk and decode concurrently.
        ///
        /// <para>For a consumer that reads every window of a run from a cold spinning disk:
        /// concurrent LoadWindow calls each walk their own window in small reads, so the disk
        /// seeks between as many streams as there are threads. When the spectra are already in
        /// the file cache, LoadWindow is faster. A window too large for one array is read by
        /// LoadWindow. Under OSPREY_SERIAL_READ_SCOPE=process the lock is shared by every index in
        /// the process instead.</para>
        /// </summary>
        public List<Spectrum> LoadWindowSerialRead(int windowKey)
        {
            byte[] readBuffer = null;
            return LoadWindowSerialRead(windowKey, ref readBuffer);
        }

        /// <summary>
        /// <see cref="LoadWindowSerialRead(int)"/> reading into <paramref name="readBuffer"/>, which
        /// the caller keeps for its next window on the same thread. It is replaced with an exact-size
        /// array when null or too small for this window's block. A reused buffer's pages are already
        /// resident; a fresh one's fault in during the read, inside the lock every reader of this
        /// index waits on (about a fifth of the time the lock is held, measured on Astral).
        ///
        /// <para>The caller owns the buffer's lifetime: scoped to its read loop, the memory is
        /// released when the loop ends, which a process-wide pool would not do.</para>
        /// </summary>
        public List<Spectrum> LoadWindowSerialRead(int windowKey, ref byte[] readBuffer)
        {
            if (_windowKeyToSpectra != null)
                return CopyResidentWindow(windowKey);
            if (!_windowKeyToOffsets.TryGetValue(windowKey, out var offsets))
                return new List<Spectrum>();

            long start = offsets[0];
            long end = BlockEnd(start);
            byte[] block;
            int length;
            // Buffer size 1 turns off FileStream's own buffer: one read straight into the block.
            using (var fs = new FileStream(_cachePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1))
            {
                // The last window ends where the footer says the MS1 section starts, which no
                // other check reads when MS1 is not loaded.
                if (end <= start || end > fs.Length)
                {
                    throw new InvalidDataException(string.Format(
                        OspreyIOResources.SpectraWindowIndex_LoadWindowSerialRead_The_spectra_cache_is_damaged__an_isolation_window_would_end_at_byte__0___outside_the_file_, end));
                }
                if (end - start > Array.MaxLength)
                    return LoadWindow(windowKey);
                // Allocated before taking the lock, so no other thread's read waits on it.
                length = (int)(end - start);
                if (readBuffer == null || readBuffer.Length < length)
                    readBuffer = new byte[length];
                block = readBuffer;
                lock (OspreyEnvironment.SerialReadsProcessWide ? PROCESS_BLOCK_READ_LOCK : _blockReadLock)
                {
                    fs.Seek(start, SeekOrigin.Begin);
                    fs.ReadExactly(block, 0, length);
                }
            }
            // ReadRecords copies every value out of the block, so the caller may reuse it at once.
            using (var r = new BinaryReader(new MemoryStream(block, 0, length, false)))
            {
                var result = ReadRecords(r, offsets, start);
                // The records must fill the block exactly: one that ends early or late was cut
                // at the wrong place.
                if (r.BaseStream.Position != length)
                {
                    throw new InvalidDataException(string.Format(
                        OspreyIOResources.SpectraWindowIndex_LoadWindow_The_spectra_cache_is_damaged__a_record_is_not_where_its_index_says__expected_byte__0___, end, start + r.BaseStream.Position));
                }
                return result;
            }
        }

        // A resident window as the cache would decode it: new spectra and new peak arrays,
        // because callers calibrate the m/z values they are handed in place.
        private List<Spectrum> CopyResidentWindow(int windowKey)
        {
            List<Spectrum> spectra;
            bool handOver;
            Action<long> released = null;
            lock (_windowKeyToSpectra)
            {
                if (_releasedKeys.Contains(windowKey))
                    throw new InvalidOperationException(string.Format(@"Isolation window {0} was already released.", windowKey));
                if (!_windowKeyToSpectra.TryGetValue(windowKey, out spectra))
                    return new List<Spectrum>();
                handOver = _releaseOnLoad;
                if (handOver)
                {
                    _windowKeyToSpectra.Remove(windowKey);
                    _releasedKeys.Add(windowKey);
                    released = _peakBytesReleased;
                }
            }
            if (handOver)
            {
                if (released != null)
                {
                    long bytes = 0;
                    foreach (var s in spectra)
                        bytes += SpectrumFileReader.PeakBytes(s.Count);
                    released(bytes);
                }
                return spectra;
            }
            var result = new List<Spectrum>(spectra.Count);
            foreach (var s in spectra)
            {
                result.Add(new Spectrum
                {
                    ScanNumber = s.ScanNumber,
                    RetentionTime = s.RetentionTime,
                    PrecursorMz = s.PrecursorMz,
                    IsolationWindow = s.IsolationWindow,
                    Mzs = (double[])s.Mzs.Clone(),
                    Intensities = (float[])s.Intensities.Clone()
                });
            }
            return result;
        }

        private static List<IsolationWindow> SortedIsolationWindows(List<int> windowKeysInFileOrder,
            Dictionary<int, IsolationWindow> windowKeyToFirstIso)
        {
            var isolationWindows = new List<IsolationWindow>(windowKeysInFileOrder.Count);
            foreach (int key in windowKeysInFileOrder)
                isolationWindows.Add(windowKeyToFirstIso[key]);

            // Sorted by center.
            isolationWindows.Sort((a, b) => a.Center.CompareTo(b.Center)); // Array.Sort OK: dedup on the rounded center key leaves distinct centers, so the comparator never ties
            return isolationWindows;
        }

        // Decode a window's records from a reader positioned at its first record. origin is the
        // file offset of the reader's position 0, so each record's position can be checked
        // against the index: the window's records are contiguous (v4 grouping), and a
        // mis-grouped cache faults instead of silently reading past its window.
        private static List<Spectrum> ReadRecords(BinaryReader r, List<long> offsets, long origin)
        {
            var result = new List<Spectrum>(offsets.Count);
            foreach (long offset in offsets)
            {
                long position = origin + r.BaseStream.Position;
                if (position != offset)
                {
                    throw new InvalidDataException(string.Format(
                        OspreyIOResources.SpectraWindowIndex_LoadWindow_The_spectra_cache_is_damaged__a_record_is_not_where_its_index_says__expected_byte__0___, offset, position));
                }
                result.Add(SpectraCache.ReadMs2Record(r));
            }
            return result;
        }

        // A window's block runs from its first record to the next window's first record, or to
        // the MS1 section, which follows the last window in the body.
        private long BlockEnd(long start)
        {
            long end = _ms1SectionOffset;
            foreach (var offsets in _windowKeyToOffsets.Values)
            {
                long other = offsets[0];
                if (other > start && other < end)
                    end = other;
            }
            return end;
        }
    }
}
