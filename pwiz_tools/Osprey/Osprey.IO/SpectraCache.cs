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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using pwiz.Common.SystemUtil;
using pwiz.Osprey.Core;

namespace pwiz.Osprey.IO
{
    /// <summary>
    /// Binary spectra cache for fast re-loading of parsed MS2 and MS1 spectra.
    /// After parsing mzML (which can take minutes for large files), this writes a compact
    /// .spectra.bin file that can be reloaded in seconds.
    /// Ported from osprey-io/src/mzml/spectra_cache.rs (VERSION 1-3); VERSION 4
    /// reorganizes the body for window streaming (see below).
    ///
    /// Format (little-endian), VERSION 4:
    /// [magic: 8 bytes "OSPRSPC\0"]
    /// [version: uint32]
    /// [source_size: uint64]   source file length, or 0 when unknown
    /// [source_mtime: int64]   source last-write time, Unix milliseconds UTC, or 0.
    /// [n_ms2: uint32]
    /// [n_ms1: uint32]
    /// [MS2 records -- GROUPED BY ISOLATION WINDOW: all records sharing a rounded
    ///   iso-center key are written contiguously, so SpectraWindowIndex.LoadWindow
    ///   reads a whole window in one sequential run. Each record:
    ///   [scan_number: uint32] [retention_time: float64] [precursor_mz: float64]
    ///   [iso_center: float64] [iso_lower: float64] [iso_upper: float64]
    ///   [n_peaks: uint32] [mzs: float64 x n_peaks] [intensities: float32 x n_peaks]]
    /// [MS1 records, acquisition order. Each record:
    ///   [scan_number: uint32] [retention_time: float64]
    ///   [n_peaks: uint32] [mzs: float64 x n_peaks] [intensities: float32 x n_peaks]]
    /// [index: n_ms2 entries in ACQUISITION order, 40 bytes each:
    ///   [record_offset: int64] [iso_center: float64] [iso_lower: float64]
    ///   [iso_upper: float64] [retention_time: float64]]
    /// [footer: [ms1_section_offset: int64] [index_offset: int64]]  (16 bytes at EOF)
    ///
    /// The acquisition-order index lets a reader rebuild the window map, AllMs2Rts,
    /// and the run's isolation windows from one compact contiguous read (no
    /// record walk), and restores acquisition order for the full LoadSpectraCache
    /// read even though the body is physically window-grouped.
    ///
    /// A DEMULTIPLEXED cache (<c>{stem}.demux-spectra.bin</c>) has the same layout with
    /// two differences: the magic is <c>"OSPRDMX\0"</c>, and the header is followed by
    /// [descriptor_length: uint32][descriptor: UTF-8] naming the demux algorithm and every
    /// setting that changes its output. Everything after the header is addressed by the
    /// absolute offsets in the index and footer, so every reader decodes it unchanged, and
    /// a descriptor that differs from the current settings rejects the cache. It records
    /// the SOURCE file's fingerprint, like the cache it was derived from, so a missing
    /// source is handled identically.
    /// </summary>
    public static class SpectraCache
    {
        public const string EXT = @".spectra.bin";

        /// <summary>
        /// Extension of the demultiplexed spectra cache (<see cref="GetDemuxCachePath"/>). It does not end in
        /// <see cref="EXT"/>, so it is no other input's plain cache: <c>.demux.spectra.bin</c> would be that of
        /// <c>{stem}.demux.mzML</c>, the run demultiplexed to a file.
        /// </summary>
        public const string EXT_DEMUX = @".demux-spectra.bin";

        private static readonly byte[] MAGIC = new byte[] {
            (byte)'O', (byte)'S', (byte)'P', (byte)'R',
            (byte)'S', (byte)'P', (byte)'C', 0
        };
        private static readonly byte[] DEMUX_MAGIC = new byte[] {
            (byte)'O', (byte)'S', (byte)'P', (byte)'R',
            (byte)'D', (byte)'M', (byte)'X', 0
        };

        // A descriptor is a short settings string; anything longer is a corrupt header.
        private const int MAX_DESCRIPTOR_BYTES = 64 * 1024;
        // VERSION 2 (2026-05-09): mzML load now sorts non-monotonic centroids
        // before caching, so caches written by VERSION 1 may contain unsorted
        // peaks that produce undefined-behavior divergence in fragment matching.
        // Old caches are invalidated on this version bump so the fresh load
        // path (which sorts) re-populates them.
        // VERSION 3 (2026-06-09): header now carries the source file's size +
        // last-write-time (Unix ms) so a cache that lives apart from its data
        // file (--cache-dir / --output-dir) is rejected when the source changes.
        // Old caches re-populate on this bump.
        // VERSION 4 (2026-07-16): MS2 records are written GROUPED by isolation
        // window (contiguous per window) followed by a per-record acquisition-order
        // index and an EOF footer, so SpectraWindowIndex streams each window in one
        // sequential read. This fixes a ~3x cold-HDD regression the file-order v3
        // layout caused (scattered per-window reads during streamed scoring). Old
        // v3 caches are invalidated (rejected) on this bump and re-populate on
        // first use.
        private const uint VERSION = 4;

        // Stored in the source-size field when the source exists but could not be
        // measured. No real source is this large, so it is unambiguous in-band and
        // needs no format version bump: a reader that does not know the sentinel
        // simply compares it against the real size, mismatches, and re-parses -
        // which is the intended outcome anyway.
        internal const ulong FINGERPRINT_UNMEASURABLE = ulong.MaxValue;

        // Fixed EOF footer: [ms1_section_offset: int64][index_offset: int64].
        private const int FOOTER_BYTES = 16;

        // NOTE on FileStream buffering -- do NOT give these a larger explicit buffer
        // thinking it reads faster. It measurably does not, and here is why:
        // A record's peak blob (~31 KB avg on Astral) is LARGER than the default 4 KB
        // FileStream buffer, so BinaryReader.ReadBytes reads it DIRECTLY into the
        // caller's array (one copy), bypassing the internal buffer -- already optimal
        // for the bulk data. A buffer bigger than the peak blob is counterproductive:
        // it drags all ~6 GB of peaks THROUGH the buffer (OS cache -> buffer -> array,
        // a double copy). Measured on Astral file 49: an explicit 64 KB or 1 MB buffer
        // added ~5 s to WARM per-window coelution (42 -> 47 s; 40.6 K -> 35.6 K
        // cand/s). COLD is disk-bound, so it HID the cost -- which is exactly the trap.
        // The cold win comes entirely from the physical window GROUPING (contiguous
        // per-window blocks + OS read-ahead = sequential reads), NOT from the app
        // buffer. This applies to every cache FileStream: SaveSpectraCache/
        // LoadSpectraCache here and SpectraWindowIndex.BuildFromCache/LoadWindow.

        /// <summary>
        /// Save spectra to a binary cache file. A non-null <paramref name="demuxDescriptor"/>
        /// writes a demultiplexed cache carrying that descriptor.
        /// </summary>
        public static void SaveSpectraCache(string path, IReadOnlyList<Spectrum> ms2Spectra,
            List<MS1Spectrum> ms1Spectra, string sourcePath = null, string demuxDescriptor = null)
        {
            if (ms2Spectra == null)
                ms2Spectra = new List<Spectrum>();
            if (ms1Spectra == null)
                ms1Spectra = new List<MS1Spectrum>();

            // Record a distinct sentinel when the source is there but unmeasurable, so
            // the reader can tell that apart from "no source was given" (0) and refuse
            // the cache instead of trusting it forever after one I/O error.
            if (!TryComputeSourceFingerprint(sourcePath, out long sourceSize, out long sourceMtimeMs))
            {
                sourceSize = unchecked((long)FINGERPRINT_UNMEASURABLE);
                sourceMtimeMs = 0;
            }

            // A descriptor the reader would refuse would make a cache nothing can reopen.
            byte[] descriptorBytes = demuxDescriptor == null ? null : Encoding.UTF8.GetBytes(demuxDescriptor);
            if (descriptorBytes != null && descriptorBytes.Length > MAX_DESCRIPTOR_BYTES)
                throw new ArgumentOutOfRangeException(nameof(demuxDescriptor));

            int nMs2 = ms2Spectra.Count;

            // Group MS2 record indices by isolation-window key, preserving acquisition
            // order within each window and first-encounter order across windows.
            // Writing each window's records contiguously lets SpectraWindowIndex
            // .LoadWindow read a whole window in one sequential run (the cold-HDD fix);
            // the acquisition-order index written after the body restores file order
            // for AllMs2Rts / the isolation windows and for the full LoadSpectraCache read.
            var windowKeyOrder = new List<int>();
            var windowKeyToIndices = new Dictionary<int, List<int>>();
            for (int i = 0; i < nMs2; i++)
            {
                int key = WindowKey(ms2Spectra[i].IsolationWindow.Center);
                if (!windowKeyToIndices.TryGetValue(key, out var indices))
                {
                    indices = new List<int>();
                    windowKeyToIndices[key] = indices;
                    windowKeyOrder.Add(key);
                }
                indices.Add(i);
            }

            // Byte offset of each MS2 record within the grouped body, keyed by the
            // record's acquisition index -- captured as it is written, then written
            // in acquisition order into the index block.
            var recordOffsets = new long[nMs2];

            using (var saver = new SimpleFileSaver(path))
            {
                using (var fs = new FileStream(saver.SafeName, FileMode.Create, FileAccess.Write))
                using (var w = new BinaryWriter(fs))
                {
                    // Header
                    w.Write(demuxDescriptor == null ? MAGIC : DEMUX_MAGIC);
                    w.Write(VERSION);
                    w.Write((ulong)sourceSize);
                    w.Write(sourceMtimeMs);
                    w.Write((uint)nMs2);
                    w.Write((uint)ms1Spectra.Count);
                    if (descriptorBytes != null)
                    {
                        w.Write((uint)descriptorBytes.Length);
                        w.Write(descriptorBytes);
                    }

                    // MS2 records, grouped by window (contiguous per window).
                    //
                    // Reported for the same reason the derived library's writer reports its own:
                    // this is multi-GB of BinaryWriter output that was previously SILENT. On the 82-file
                    // SEA-AD Astral cohort the cache is ~4.1 GB per file and took ~28 s, which
                    // showed up only as an unexplained gap between the reader's "100%" and the
                    // "Loaded N MS1 and M MS/MS spectra" line - long enough that a run looked
                    // hung, with nothing in the log naming the file being written.
                    ProgressReporter.Run(OspreyIOResources.SpectraCache_SaveSpectraCache_Writing_spectra_cache, nMs2, progress =>
                    {
                        long nWritten = 0;
                        foreach (int key in windowKeyOrder)
                        {
                            foreach (int i in windowKeyToIndices[key])
                            {
                                progress.Report(++nWritten);
                                recordOffsets[i] = fs.Position;
                                WriteMs2Record(w, ms2Spectra[i]);
                            }
                        }
                    }, string.Empty, ProgressReporter.IO_INTERVAL_SECONDS);

                    // MS1 records (acquisition order; every consumer reads them in full)
                    long ms1SectionOffset = fs.Position;
                    foreach (var s in ms1Spectra)
                        WriteMs1Record(w, s);

                    // Per-record index in ACQUISITION order: {offset, iso*, rt}
                    long indexOffset = fs.Position;
                    for (int i = 0; i < nMs2; i++)
                    {
                        var s = ms2Spectra[i];
                        w.Write(recordOffsets[i]);
                        w.Write(s.IsolationWindow.Center);
                        w.Write(s.IsolationWindow.LowerOffset);
                        w.Write(s.IsolationWindow.UpperOffset);
                        w.Write(s.RetentionTime);
                    }

                    // Footer at EOF: the "index at end" locators.
                    w.Write(ms1SectionOffset);
                    w.Write(indexOffset);

                    w.Flush();
                }
                saver.Commit();
            }
        }

        /// <summary>
        /// Load spectra from a binary cache file, returning MS2 in acquisition (file)
        /// order even though the body is physically window-grouped.
        /// Returns null if the file does not exist or has invalid magic/version.
        /// </summary>
        public static SpectraCacheResult LoadSpectraCache(string path, string sourcePath = null,
            string demuxDescriptor = null)
        {
            if (!File.Exists(path))
                return null;

            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read))
            using (var r = new BinaryReader(fs))
            {
                // Validate magic / version / source fingerprint and read the record
                // counts. Shared with SpectraWindowIndex so the two readers
                // accept/reject a cache identically.
                if (!TryReadHeader(r, sourcePath, out uint nMs2, out uint nMs1, out _, demuxDescriptor))
                    return null;

                // Read the acquisition-order index (record offsets into the
                // window-grouped body), then decode the MS2 body as ONE forward
                // sequential pass: seek once to the lowest-offset record and read
                // straight through -- the grouped records are contiguous, so each
                // ReadMs2Record leaves the stream at the next record (identical to the
                // v3 file-order read; no per-record Seek). readOrder maps physical
                // (offset) order back to each record's acquisition slot, so Stage-6
                // rescore still gets a resident load in file order. The per-record
                // position check asserts that contiguity -- a mis-grouped / non-
                // contiguous cache faults here instead of decoding garbage.
                SpectraCacheIndex index = ReadIndex(fs, r, nMs2);

                var ms2 = new Spectrum[nMs2];
                int[] readOrder = BuildOffsetReadOrder(index.RecordOffsets);
                if (readOrder.Length > 0)
                    fs.Seek(index.RecordOffsets[readOrder[0]], SeekOrigin.Begin);
                foreach (int i in readOrder)
                {
                    if (fs.Position != index.RecordOffsets[i])
                        throw new InvalidDataException(string.Format(
                            OspreyIOResources.SpectraCache_LoadSpectraCache_The_spectra_cache_is_damaged__a_record_is_not_where_its_index_says__expected_byte__0___,
                            index.RecordOffsets[i], fs.Position));
                    ms2[i] = ReadMs2Record(r);
                }

                // MS1 section: seek to its recorded start and read in full.
                fs.Seek(index.Ms1SectionOffset, SeekOrigin.Begin);
                var ms1 = new List<MS1Spectrum>((int)nMs1);
                for (uint i = 0; i < nMs1; i++)
                    ms1.Add(ReadMs1Record(r));

                return new SpectraCacheResult(new List<Spectrum>(ms2), ms1);
            }
        }

        /// <summary>
        /// Hands the cache's MS2 spectra to <paramref name="visit"/> in acquisition order, the
        /// order <see cref="LoadSpectraCache"/> returns them, until it returns false. Reads only
        /// the index and the records visited, so a sample from the start of a run costs a few
        /// hundred record reads, not the whole file. False when there is no cache the search
        /// would accept (absent, refused by its header, or a damaged index), in which case
        /// nothing was visited.
        /// </summary>
        public static bool VisitMs2Spectra(string path, string sourcePath, Func<Spectrum, bool> visit)
        {
            if (!File.Exists(path))
                return false;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var r = new BinaryReader(fs))
            {
                SpectraCacheIndex index;
                try
                {
                    if (!TryReadHeader(r, sourcePath, out uint nMs2, out _, out _))
                        return false;
                    index = ReadIndex(fs, r, nMs2);
                }
                catch (Exception ex) when (ex is InvalidDataException || ex is EndOfStreamException)
                {
                    return false;
                }
                for (int i = 0; i < index.RecordOffsets.Length; i++)
                {
                    fs.Seek(index.RecordOffsets[i], SeekOrigin.Begin);
                    if (!visit(ReadMs2Record(r)))
                        break;
                }
                return true;
            }
        }

        /// <summary>
        /// Get the spectra cache path for a given input file.
        /// </summary>
        public static string GetCachePath(string inputFile)
        {
            // Preserve the historical filename ("{stem}.spectra.bin", the same
            // result Path.ChangeExtension produced); only the directory is
            // redirected by ArtifactPaths (beside the data file by default, else
            // the configured cache/output dir), and the processing tag inserted when
            // Osprey centroided the spectra itself.
            string fileName = TaggedStem(inputFile) + EXT;
            return Path.Combine(ArtifactPaths.ResolveCacheDir(inputFile), fileName);
        }

        /// <summary>
        /// Why a cache would be refused, from its header alone, without reading its index or
        /// body: <see cref="SpectraCacheRejection.None"/> when it would be accepted. A null
        /// <paramref name="demuxDescriptor"/> expects a plain cache. Cheap enough to run on
        /// every input at start-up.
        /// </summary>
        public static SpectraCacheRejection CheckHeader(string path, string sourcePath, string demuxDescriptor)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return SpectraCacheRejection.Absent;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var r = new BinaryReader(fs))
                {
                    TryReadHeader(r, sourcePath, out _, out _, out var reason, demuxDescriptor);
                    return reason;
                }
            }
            catch (EndOfStreamException)
            {
                return SpectraCacheRejection.TruncatedHeader;
            }
        }

        /// <summary>
        /// Get the demultiplexed spectra cache path for a given input file: beside the
        /// <c>.spectra.bin</c> it is derived from.
        /// </summary>
        public static string GetDemuxCachePath(string inputFile)
        {
            string fileName = TaggedStem(inputFile) + EXT_DEMUX;
            return Path.Combine(ArtifactPaths.ResolveCacheDir(inputFile), fileName);
        }

        /// <summary>The input's file name stem, with <see cref="ArtifactPaths.SpectraCacheTag"/> appended when set.</summary>
        private static string TaggedStem(string inputFile)
        {
            string stem = Path.GetFileNameWithoutExtension(inputFile);
            string tag = ArtifactPaths.SpectraCacheTag;
            return string.IsNullOrEmpty(tag) ? stem : stem + @"." + tag;
        }

        #region Private helpers

        // The isolation-window grouping key: the rounded iso-center that scoring and
        // calibration use to bucket MS2 records into windows. Centralized so the
        // writer's physical grouping, the index rebuild in SpectraWindowIndex, and
        // the resident grouping all derive the identical key.
        internal static int WindowKey(double isoCenter)
        {
            return (int)Math.Round(isoCenter * 10.0);
        }

        // Read and validate the cache header (magic, version, source
        // fingerprint) and return the record counts. On success the reader is
        // left positioned at the first MS2 record; on any mismatch returns
        // false. Shared by LoadSpectraCache and SpectraWindowIndex so both
        // accept/reject a cache by identical rules.
        internal static bool TryReadHeader(BinaryReader r, string sourcePath, out uint nMs2, out uint nMs1)
        {
            return TryReadHeader(r, sourcePath, out nMs2, out nMs1, out _);
        }

        // Same, reporting WHICH rule rejected the cache. The reason-less overload above
        // exists for LoadSpectraCache, whose caller recovers by re-parsing the mzML and so
        // has nothing to do with the distinction; a caller that must FAIL needs to say why,
        // and the six conditions below are not interchangeable - "absent" and "the source
        // file changed underneath it" have opposite remedies.
        // A null demuxDescriptor expects a plain cache; otherwise a demultiplexed cache
        // written with exactly that descriptor. Either kind is refused where the other is
        // expected.
        internal static bool TryReadHeader(BinaryReader r, string sourcePath, out uint nMs2,
            out uint nMs1, out SpectraCacheRejection reason, string demuxDescriptor = null)
        {
            nMs2 = 0;
            nMs1 = 0;
            reason = SpectraCacheRejection.None;

            byte[] magic = r.ReadBytes(8);
            if (magic.Length != 8)
            {
                reason = SpectraCacheRejection.TruncatedHeader;
                return false;
            }
            bool isPlain = magic.SequenceEqual(MAGIC);
            bool isDemux = magic.SequenceEqual(DEMUX_MAGIC);
            if (!isPlain && !isDemux)
            {
                reason = SpectraCacheRejection.NotASpectraCache;
                return false;
            }
            if (isDemux != (demuxDescriptor != null))
            {
                reason = SpectraCacheRejection.DemuxSettingsChanged;
                return false;
            }

            uint version = r.ReadUInt32();
            if (version != VERSION)
            {
                reason = SpectraCacheRejection.WrongFormatVersion;
                return false;
            }

            // Source fingerprint: reject a cache whose data file changed since it
            // was written. Skipped when the cache recorded no fingerprint
            // (storedSize == 0) or the source is unavailable for comparison
            // (e.g. a resume run whose mzML is not beside the cache).
            ulong storedSize = r.ReadUInt64();
            long storedMtimeMs = r.ReadInt64();
            // Written when the source existed but could not be measured. Distinct from
            // 0, which means "no source was given" and is legitimately trusted; folding
            // the two together would make one I/O error trust the cache forever.
            if (storedSize == FINGERPRINT_UNMEASURABLE)
            {
                reason = SpectraCacheRejection.FingerprintUnmeasurableAtWrite;
                return false;
            }
            if (storedSize != 0 && !string.IsNullOrEmpty(sourcePath))
            {
                // Likewise on the read side: a source that exists but cannot be measured
                // is stale, not "skip the check".
                if (!TryComputeSourceFingerprint(sourcePath, out long actualSize, out long actualMtimeMs))
                {
                    reason = SpectraCacheRejection.SourceUnmeasurable;
                    return false;
                }
                if (actualSize != 0 && ((ulong)actualSize != storedSize || actualMtimeMs != storedMtimeMs))
                {
                    reason = SpectraCacheRejection.SourceChanged;
                    return false;
                }
            }

            nMs2 = r.ReadUInt32();
            nMs1 = r.ReadUInt32();
            if (isDemux)
            {
                uint length = r.ReadUInt32();
                if (length > MAX_DESCRIPTOR_BYTES)
                {
                    reason = SpectraCacheRejection.TruncatedHeader;
                    return false;
                }
                byte[] bytes = r.ReadBytes((int)length);
                if (bytes.Length != length)
                {
                    reason = SpectraCacheRejection.TruncatedHeader;
                    return false;
                }
                if (!string.Equals(Encoding.UTF8.GetString(bytes), demuxDescriptor, StringComparison.Ordinal))
                {
                    reason = SpectraCacheRejection.DemuxSettingsChanged;
                    return false;
                }
            }
            return true;
        }

        // Read the EOF footer (MS1 section + index offsets) and the acquisition-order
        // index block. Shared by LoadSpectraCache (to restore acquisition order) and
        // SpectraWindowIndex (to rebuild the window map without a record walk).
        // Throws InvalidDataException on a truncated/corrupt index; callers that can
        // recover treat that as "re-parse the mzML".
        internal static SpectraCacheIndex ReadIndex(FileStream fs, BinaryReader r, uint nMs2)
        {
            if (fs.Length < FOOTER_BYTES)
                throw new InvalidDataException(OspreyIOResources.SpectraCache_ReadIndex_The_spectra_cache_is_damaged__it_is_too_small_to_hold_its_footer__Delete_the__spectra_bin_);

            fs.Seek(-FOOTER_BYTES, SeekOrigin.End);
            long ms1SectionOffset = r.ReadInt64();
            long indexOffset = r.ReadInt64();

            var index = new SpectraCacheIndex
            {
                RecordOffsets = new long[nMs2],
                IsoCenters = new double[nMs2],
                IsoLowers = new double[nMs2],
                IsoUppers = new double[nMs2],
                Rts = new double[nMs2],
                Ms1SectionOffset = ms1SectionOffset,
            };

            fs.Seek(indexOffset, SeekOrigin.Begin);
            for (uint i = 0; i < nMs2; i++)
            {
                index.RecordOffsets[i] = r.ReadInt64();
                index.IsoCenters[i] = r.ReadDouble();
                index.IsoLowers[i] = r.ReadDouble();
                index.IsoUppers[i] = r.ReadDouble();
                index.Rts[i] = r.ReadDouble();
            }
            return index;
        }

        // Record indices ordered by ascending file offset, so a full load walks the
        // window-grouped body as one forward pass instead of seeking in acquisition
        // order (which, post-grouping, is scattered across the whole body). Stable
        // OrderBy over the index (record offsets are unique, so ties never arise);
        // Array.Sort is banned in production for cross-impl tie-stability
        // (Osprey.Test.CodeInspectionTest.TestNoUnstableSort).
        private static int[] BuildOffsetReadOrder(long[] recordOffsets)
        {
            return Enumerable.Range(0, recordOffsets.Length)
                .OrderBy(i => recordOffsets[i])
                .ToArray();
        }

        // Encode one MS2 record at the writer's current position. The inverse of
        // ReadMs2Record; the two must stay byte-for-byte inverses so a streamed
        // window load decodes identically to a full read.
        private static void WriteMs2Record(BinaryWriter w, Spectrum s)
        {
            w.Write(s.ScanNumber);
            w.Write(s.RetentionTime);
            w.Write(s.PrecursorMz);
            w.Write(s.IsolationWindow.Center);
            w.Write(s.IsolationWindow.LowerOffset);
            w.Write(s.IsolationWindow.UpperOffset);
            w.Write((uint)s.Mzs.Length);
            WriteDoubleArray(w, s.Mzs);
            WriteFloatArray(w, s.Intensities);
        }

        // Encode one MS1 record at the writer's current position. Inverse of ReadMs1Record.
        private static void WriteMs1Record(BinaryWriter w, MS1Spectrum s)
        {
            w.Write(s.ScanNumber);
            w.Write(s.RetentionTime);
            w.Write((uint)s.Mzs.Length);
            WriteDoubleArray(w, s.Mzs);
            WriteFloatArray(w, s.Intensities);
        }

        // Decode one MS2 record from a reader positioned at its start. The
        // inverse of WriteMs2Record; shared with SpectraWindowIndex.LoadWindow so a
        // streamed window decodes byte-for-byte identically to a full
        // LoadSpectraCache read.
        internal static Spectrum ReadMs2Record(BinaryReader r)
        {
            var s = new Spectrum();
            s.ScanNumber = r.ReadUInt32();
            s.RetentionTime = r.ReadDouble();
            s.PrecursorMz = r.ReadDouble();
            double isoCenter = r.ReadDouble();
            double isoLower = r.ReadDouble();
            double isoUpper = r.ReadDouble();
            s.IsolationWindow = new IsolationWindow(isoCenter, isoLower, isoUpper);
            uint nPeaks = r.ReadUInt32();
            s.Mzs = ReadDoubleArray(r, (int)nPeaks);
            s.Intensities = ReadFloatArray(r, (int)nPeaks);
            return s;
        }

        // Decode one MS1 record from a reader positioned at its start.
        internal static MS1Spectrum ReadMs1Record(BinaryReader r)
        {
            var s = new MS1Spectrum();
            s.ScanNumber = r.ReadUInt32();
            s.RetentionTime = r.ReadDouble();
            uint nPeaks = r.ReadUInt32();
            s.Mzs = ReadDoubleArray(r, (int)nPeaks);
            s.Intensities = ReadFloatArray(r, (int)nPeaks);
            return s;
        }

        // Source file fingerprint: length + last-write-time as Unix milliseconds
        // UTC. Unix-ms (not .NET ticks) so Osprey and Rust osprey derive the
        // same value for the same file. Returns (0, 0) when the source is null,
        // missing, or cannot be stat'd, which the load path treats as "no
        // fingerprint -- trust the cache".
        /// <summary>
        /// Measure the source for the staleness check. Returns FALSE when the source
        /// exists but could not be measured - an unreadable subdirectory part-way
        /// through a bundle walk, say. That case must not be reported as (0, 0),
        /// because a zero size is the "no fingerprint" signal and would make a stale
        /// cache un-invalidatable forever. A source that simply is not present still
        /// returns true with (0, 0): there is nothing to compare, which is the
        /// documented resume case.
        /// </summary>
        internal static bool TryComputeSourceFingerprint(string sourcePath, out long size, out long mtimeMs)
        {
            size = 0;
            mtimeMs = 0;
            if (string.IsNullOrEmpty(sourcePath))
                return true;
            try
            {
                var fi = new FileInfo(sourcePath);
                if (fi.Exists)
                {
                    size = fi.Length;
                    mtimeMs = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds();
                    return true;
                }

                // Several vendor formats are DIRECTORIES (Agilent .d, Bruker .d,
                // Waters .raw), and FileInfo.Exists is false for a directory. Leaving
                // the fingerprint at 0 would not be a conservative default: the reader
                // SKIPS the staleness comparison when the stored size is 0, so such a
                // cache would be accepted no matter how the source had changed. Sum the
                // contents instead and take the newest write time, which moves whenever
                // any file in the bundle is rewritten. The walk costs far less than the
                // parse it protects.
                //
                // Trade-off: a vendor SDK that writes a sidecar into the bundle when it
                // reads it would move this fingerprint and cost a re-parse on the next
                // run. That is a performance cost, not a correctness one, and it says so
                // in the log ("Spectra cache stale or invalid"), whereas trusting a stale
                // cache would be silent and wrong. Verified not to happen for Agilent .d:
                // msconvert read one of the tracked test bundles and left no file in it
                // modified.
                var di = new DirectoryInfo(sourcePath);
                if (!di.Exists)
                    return true;
                long totalSize = 0;
                long newestMtimeMs = 0;
                int fileCount = 0;
                foreach (var f in di.EnumerateFiles(@"*", SearchOption.AllDirectories))
                {
                    totalSize += f.Length;
                    fileCount++;
                    long fileMtimeMs = new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds();
                    if (fileMtimeMs > newestMtimeMs)
                        newestMtimeMs = fileMtimeMs;
                }
                // An existing bundle with nothing in it, or one whose files are all
                // empty, would land on the (0, 0) "no fingerprint" signal. No real
                // vendor bundle looks like that, so treat it as unmeasurable rather
                // than as permission to trust the cache.
                if (fileCount == 0 || totalSize == 0)
                    return false;
                size = totalSize;
                mtimeMs = newestMtimeMs;
                return true;
            }
            catch (Exception)
            {
                // Exists (we got past the Exists checks) but could not be measured.
                size = 0;
                mtimeMs = 0;
                return false;
            }
        }

        private static void WriteDoubleArray(BinaryWriter w, double[] values)
        {
            byte[] bytes = new byte[values.Length * 8];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            w.Write(bytes);
        }

        private static void WriteFloatArray(BinaryWriter w, float[] values)
        {
            byte[] bytes = new byte[values.Length * 4];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            w.Write(bytes);
        }

        private static double[] ReadDoubleArray(BinaryReader r, int count)
        {
            int byteCount = count * 8;
            byte[] bytes = r.ReadBytes(byteCount);
            if (bytes.Length != byteCount)
                throw new InvalidDataException(OspreyIOResources.SpectraCache_ReadDoubleArray_The_spectra_cache_is_damaged__it_ends_in_the_middle_of_a_record__Delete_the__spectra_bin_);
            double[] result = new double[count];
            Buffer.BlockCopy(bytes, 0, result, 0, byteCount);
            return result;
        }

        private static float[] ReadFloatArray(BinaryReader r, int count)
        {
            int byteCount = count * 4;
            byte[] bytes = r.ReadBytes(byteCount);
            if (bytes.Length != byteCount)
                throw new InvalidDataException(OspreyIOResources.SpectraCache_ReadFloatArray_The_spectra_cache_is_damaged__it_ends_in_the_middle_of_a_record__Delete_the__spectra_bin_);
            float[] result = new float[count];
            Buffer.BlockCopy(bytes, 0, result, 0, byteCount);
            return result;
        }

        #endregion

        /// <summary>
        /// The per-record index read back from a v4 cache's EOF index block, in
        /// acquisition order. <see cref="RecordOffsets"/>[i] locates MS2 record i's
        /// peak blob within the window-grouped body; the iso/rt fields let a reader
        /// rebuild the window map, AllMs2Rts, and the isolation windows without
        /// touching the body.
        /// </summary>
        internal sealed class SpectraCacheIndex
        {
            public long[] RecordOffsets;
            public double[] IsoCenters;
            public double[] IsoLowers;
            public double[] IsoUppers;
            public double[] Rts;
            public long Ms1SectionOffset;
        }
    }

    /// <summary>
    /// Result of loading a spectra cache file. Contains MS2 and MS1 spectrum lists.
    /// </summary>
    public class SpectraCacheResult
    {
        public List<Spectrum> Ms2Spectra { get; private set; }
        public List<MS1Spectrum> Ms1Spectra { get; private set; }

        public SpectraCacheResult(List<Spectrum> ms2, List<MS1Spectrum> ms1)
        {
            Ms2Spectra = ms2;
            Ms1Spectra = ms1;
        }
    }
}
