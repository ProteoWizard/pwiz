/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.1) <noreply .at. anthropic.com>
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
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Parquet;
using Parquet.Schema;
using pwiz.Common.SystemUtil;

namespace pwiz.CarafeSharp.Contracts
{
    /// <summary>
    /// <c>&lt;stem&gt;.training.parquet</c>: one row per exported precursor
    /// (<see cref="TrainingRecord"/>), scalar columns for the precursor and little-endian typed
    /// blobs (<see cref="ParquetBlobCodec"/>, the scores parquet's convention) for the per-ion
    /// arrays, ZSTD, written through <see cref="SimpleFileSaver"/>. A run with nothing to export
    /// still gets the file - schema and footer, zero rows - so absence always means the task
    /// did not run. The column list below IS the schema; Osprey's docs/22-training-export.md
    /// documents every column and must change with it. Osprey writes through
    /// <see cref="Write"/> and CarafeSharp reads through <see cref="Read"/>, so the two tools
    /// cannot disagree on a column's name, type or slot layout.
    /// </summary>
    public static class TrainingExportParquet
    {
        /// <summary>The file extension of a run's training export: <c>&lt;stem&gt;.training.parquet</c>.</summary>
        public const string EXT = @".training.parquet";

        /// <summary>Written to the footer as <see cref="TrainingExportKeys.FORMAT_VERSION"/>.</summary>
        public const int FORMAT_VERSION = 4;

        /// <summary><see cref="FORMAT_VERSION"/> as the footer carries it.</summary>
        public static readonly string FORMAT_VERSION_TEXT = FORMAT_VERSION.ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// The formats <see cref="Read"/> accepts. Format 1 also carried each precursor's
        /// experiment q-value and PEP, which Osprey dropped in format 2 because a per-run file
        /// cannot know them; format 2 also carried <c>ddc_neighbor_n</c>, dropped in format 3
        /// because it was ~0 by construction and nothing read it (issue #4709). CarafeSharp never
        /// trained on any of these, and a column the schema no longer names is skipped, so all
        /// three formats read the same.
        /// </summary>
        private static readonly int[] READABLE_FORMAT_VERSIONS = { 1, 2, 3, FORMAT_VERSION };

        /// <summary>Rows per parquet row group by default; the per-ion blobs make rows wide.</summary>
        public const int ROWS_PER_GROUP = 20_000;

        /// <summary>True when <paramref name="path"/> names a training export by its extension.</summary>
        public static bool IsExport(string path)
        {
            return path.EndsWith(EXT, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The column names in schema order, with or without the XIC matrix - the list
        /// docs/22 documents.
        /// </summary>
        public static IEnumerable<string> ColumnNames(bool withXics)
        {
            return Columns(withXics).Select(c => c.Field.Name);
        }

        /// <summary>
        /// Write <paramref name="records"/> (already in their final order) with
        /// <paramref name="metadata"/> in the footer, which gets the format version. Zero
        /// records write a valid zero-row file.
        /// </summary>
        public static void Write(string path, IReadOnlyList<TrainingRecord> records,
            IReadOnlyDictionary<string, string> metadata, bool withXics, int rowsPerGroup = ROWS_PER_GROUP)
        {
            if (path == null)
                throw new ArgumentNullException(nameof(path));
            var columns = Columns(withXics).ToArray();
            var schema = new ParquetSchema(columns.Select(c => (Field)c.Field).ToArray());
            var footer = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in metadata ?? new Dictionary<string, string>())
                footer[pair.Key] = pair.Value;
            footer[TrainingExportKeys.FORMAT_VERSION] = FORMAT_VERSION_TEXT;
            using (var saver = new SimpleFileSaver(path))
            {
                using (var stream = new FileStream(saver.SafeName, FileMode.Create, FileAccess.Write))
                {
                    var options = new ParquetOptions
                    {
                        CompressionMethod = CompressionMethod.Zstd,
                        // Parquet.Net's default is Zstd level 19, many times slower than Optimal
                        CompressionLevel = CompressionLevel.Optimal,
                    };
                    var writer = RunSync(ParquetWriter.CreateAsync(schema, stream, options));
                    writer.CustomMetadata = footer;
                    for (int start = 0; start < records.Count; start += rowsPerGroup)
                    {
                        int count = Math.Min(rowsPerGroup, records.Count - start);
                        var chunk = new TrainingRecord[count];
                        for (int i = 0; i < count; i++)
                            chunk[i] = records[start + i];
                        using (var group = writer.CreateRowGroup())
                        {
                            foreach (var column in columns)
                                RunSync(column.Write(group, chunk));
                        }
                    }
                    // Writes the footer
                    RunSync(writer.DisposeAsync());
                }
                saver.Commit();
            }
        }

        /// <summary>
        /// Read a training export back into records, with its footer. Refused: a format
        /// version this build does not read, a missing column of the schema, and a record whose
        /// per-ion arrays hold neither <c>4 * (L - 1)</c> nor <c>8 * (L - 1)</c> slots (a
        /// phosphopeptide measured with its loss ions). The optional XIC matrix is left
        /// null when the file does not carry it.
        /// </summary>
        public static List<TrainingRecord> Read(string path, out Dictionary<string, string> metadata)
        {
            var records = new List<TrainingRecord>();
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var reader = RunSync(ParquetReader.CreateAsync(stream));
                try
                {
                    // Parquet.Net's CustomMetadata is non-null (empty when the file has none).
                    metadata = new Dictionary<string, string>(reader.CustomMetadata, StringComparer.Ordinal);
                    RequireReadableFormat(path, metadata);
                    var fieldsByName = reader.Schema.GetDataFields().ToDictionary(f => f.Name, StringComparer.Ordinal);
                    var required = MainColumns();
                    foreach (var spec in required)
                    {
                        if (!fieldsByName.ContainsKey(spec.Field.Name))
                        {
                            throw new InvalidDataException(string.Format(
                                ContractsResources.TrainingExportParquet_Read__0__has_no__1__column_, path, spec.Field.Name));
                        }
                    }
                    var specs = required.Concat(XicColumns()).ToArray();
                    for (int g = 0; g < reader.RowGroupCount; g++)
                    {
                        using (var group = reader.OpenRowGroupReader(g))
                        {
                            var chunk = new TrainingRecord[checked((int)group.RowCount)];
                            for (int i = 0; i < chunk.Length; i++)
                                chunk[i] = new TrainingRecord();
                            foreach (var spec in specs)
                            {
                                if (!fieldsByName.TryGetValue(spec.Field.Name, out var field))
                                    continue;
                                spec.Read(group, field, chunk);
                            }
                            foreach (var record in chunk)
                                RequireLadder(path, record);
                            records.AddRange(chunk);
                        }
                    }
                }
                finally
                {
                    RunSync(reader.DisposeAsync());
                }
            }
            return records;
        }

        /// <summary>An export's key-value footer, read without its rows.</summary>
        public static Dictionary<string, string> ReadFooter(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var reader = RunSync(ParquetReader.CreateAsync(stream));
                try
                {
                    return new Dictionary<string, string>(reader.CustomMetadata, StringComparer.Ordinal);
                }
                finally
                {
                    RunSync(reader.DisposeAsync());
                }
            }
        }

        private static void RequireReadableFormat(string path, IReadOnlyDictionary<string, string> metadata)
        {
            metadata.TryGetValue(TrainingExportKeys.FORMAT_VERSION, out string text);
            if (text == null || !int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int version) ||
                Array.IndexOf(READABLE_FORMAT_VERSIONS, version) < 0)
            {
                throw new InvalidDataException(string.Format(
                    ContractsResources.TrainingExportParquet_Read__0__is_training_export_format__1___this_build_reads_formats__2__,
                    path, text ?? ContractsResources.TrainingExportParquet_Read_none,
                    string.Join(@", ", READABLE_FORMAT_VERSIONS.Select(v => v.ToString(CultureInfo.InvariantCulture)))));
            }
        }

        /// <summary>
        /// Every per-ion array holds one value per slot of the ladder: <c>4 * (L - 1)</c>, or
        /// <c>8 * (L - 1)</c> where the record carries the neutral-loss ions of a phosphopeptide.
        /// </summary>
        private static void RequireLadder(string path, TrainingRecord record)
        {
            int positions = record.Sequence == null ? 0 : Math.Max(0, record.Sequence.Length - 1);
            int expected = record.NSlots == TrainingRecord.TYPES_PER_POSITION_WITH_LOSS * positions
                ? record.NSlots
                : TrainingRecord.TYPES_PER_POSITION * positions;
            if (record.NSlots != expected || record.IonFlags.Length != expected || record.ApexIntensity.Length != expected)
            {
                throw new InvalidDataException(string.Format(
                    ContractsResources.TrainingExportParquet_Read__0____1__has__2__ion_slots__expected__3__,
                    path, record.ModifiedSequence, record.IonFlags.Length, expected));
            }
        }

        private static IEnumerable<ColumnSpec> Columns(bool withXics)
        {
            return withXics ? MainColumns().Concat(XicColumns()) : MainColumns();
        }

        /// <summary>
        /// The scalar and per-ion columns, built fresh for each file: a ParquetSchema writes
        /// levels onto the fields it is given, so two exports written at once must not share
        /// them.
        /// </summary>
        private static ColumnSpec[] MainColumns()
        {
            return new[]
            {
                Scalar(@"entry_id", r => r.EntryId, (r, v) => r.EntryId = v),
                Scalar(@"base_id", r => r.EntryId & 0x7FFFFFFFu, (r, v) => { }),
                Scalar(@"is_decoy", r => r.IsDecoy, (r, v) => r.IsDecoy = v),
                Scalar(@"is_entrapment", r => r.IsEntrapment, (r, v) => r.IsEntrapment = v),
                Text(@"peptide_kind", r => r.PeptideKind, (r, v) => r.PeptideKind = v),
                Text(@"sequence", r => r.Sequence, (r, v) => r.Sequence = v),
                Text(@"modified_sequence", r => r.ModifiedSequence, (r, v) => r.ModifiedSequence = v),
                Blob(@"mod_positions", r => ParquetBlobCodec.EncodeI32Blob(r.ModPositions), (r, b) => r.ModPositions = ParquetBlobCodec.DecodeI32Blob(b)),
                Blob(@"mod_masses", r => ParquetBlobCodec.EncodeF64Blob(r.ModMasses), (r, b) => r.ModMasses = ParquetBlobCodec.DecodeF64Blob(b)),
                Blob(@"mod_unimod_ids", r => ParquetBlobCodec.EncodeI32Blob(r.ModUnimodIds), (r, b) => r.ModUnimodIds = ParquetBlobCodec.DecodeI32Blob(b)),
                Scalar(@"charge", r => r.Charge, (r, v) => r.Charge = v),
                Scalar(@"precursor_mz", r => r.PrecursorMz, (r, v) => r.PrecursorMz = v),
                Scalar(@"library_rt", r => r.LibraryRt, (r, v) => r.LibraryRt = v),
                Text(@"protein_ids", r => r.ProteinIds, (r, v) => r.ProteinIds = v),
                Text(@"file_name", r => r.FileName, (r, v) => r.FileName = v),
                Scalar(@"scan_number", r => r.ScanNumber, (r, v) => r.ScanNumber = v),
                Scalar(@"apex_rt", r => r.ApexRt, (r, v) => r.ApexRt = v),
                Scalar(@"start_rt", r => r.StartRt, (r, v) => r.StartRt = v),
                Scalar(@"end_rt", r => r.EndRt, (r, v) => r.EndRt = v),
                Scalar(@"n_peak_scans", r => r.NPeakScans, (r, v) => r.NPeakScans = v),
                Scalar(@"isolation_lower", r => r.IsolationLower, (r, v) => r.IsolationLower = v),
                Scalar(@"isolation_upper", r => r.IsolationUpper, (r, v) => r.IsolationUpper = v),
                Scalar(@"bounds_area", r => r.BoundsArea, (r, v) => r.BoundsArea = v),
                Scalar(@"coelution_sum", r => r.CoelutionSum, (r, v) => r.CoelutionSum = v),
                Scalar(@"score", r => r.Score, (r, v) => r.Score = v),
                Scalar(@"run_precursor_q", r => r.RunPrecursorQ, (r, v) => r.RunPrecursorQ = v),
                Scalar(@"run_peptide_q", r => r.RunPeptideQ, (r, v) => r.RunPeptideQ = v),
                Scalar(@"apex_tic", r => r.ApexTic, (r, v) => r.ApexTic = v),
                Scalar(@"explained_intensity", r => r.ExplainedIntensity, (r, v) => r.ExplainedIntensity = v),
                Scalar(@"n_slots", r => r.NSlots, (r, v) => r.NSlots = v),
                Scalar(@"n_ions_applicable", r => r.NIonsApplicable, (r, v) => r.NIonsApplicable = v),
                Scalar(@"n_ions_observed", r => r.NIonsObserved, (r, v) => r.NIonsObserved = v),
                Scalar(@"mp_fitted", r => r.MpFitted, (r, v) => r.MpFitted = v),
                Scalar(@"mp_converged", r => r.MpConverged, (r, v) => r.MpConverged = v),
                Scalar(@"mp_iterations", r => r.MpIterations, (r, v) => r.MpIterations = v),
                Scalar(@"mp_overall", r => r.MpOverall, (r, v) => r.MpOverall = v),
                Scalar(@"mp_cosine", r => r.MpCosine, (r, v) => r.MpCosine = v),
                Scalar(@"mp_cosine_parity", r => r.MpCosineParity, (r, v) => r.MpCosineParity = v),
                Scalar(@"mp_residual_mad", r => r.MpResidualMad, (r, v) => r.MpResidualMad = v),
                Scalar(@"mp_n_core", r => r.MpNCore, (r, v) => r.MpNCore = v),
                Scalar(@"mp_n_fragments_used", r => r.MpNFragmentsUsed, (r, v) => r.MpNFragmentsUsed = v),
                Scalar(@"boundary_start_ratio_median", r => r.BoundaryStartRatioMedian, (r, v) => r.BoundaryStartRatioMedian = v),
                Scalar(@"boundary_end_ratio_median", r => r.BoundaryEndRatioMedian, (r, v) => r.BoundaryEndRatioMedian = v),
                Scalar(@"n_coeluting_claimants", r => r.NCoelutingClaimants, (r, v) => r.NCoelutingClaimants = v),
                Scalar(@"n_same_apex_claimants", r => r.NSameApexClaimants, (r, v) => r.NSameApexClaimants = v),
                Blob(@"ion_mz", r => ParquetBlobCodec.EncodeF64Blob(r.IonMz), (r, b) => r.IonMz = ParquetBlobCodec.DecodeF64Blob(b)),
                Blob(@"ion_flags", r => ParquetBlobCodec.EncodeU8Blob(r.IonFlags), (r, b) => r.IonFlags = ParquetBlobCodec.DecodeU8Blob(b)),
                F32(@"apex_intensity", r => r.ApexIntensity, (r, v) => r.ApexIntensity = v),
                F32(@"apex_mz_error", r => r.ApexMzError, (r, v) => r.ApexMzError = v),
                F32(@"library_rel_intensity", r => r.LibraryRelIntensity, (r, v) => r.LibraryRelIntensity = v),
                Blob(@"n_finite_scans", r => ParquetBlobCodec.EncodeU16Blob(r.NFiniteScans), (r, b) => r.NFiniteScans = ParquetBlobCodec.DecodeU16Blob(b)),
                F32(@"xic_start", r => r.XicStart, (r, v) => r.XicStart = v),
                F32(@"xic_end", r => r.XicEnd, (r, v) => r.XicEnd = v),
                F32(@"xic_max", r => r.XicMax, (r, v) => r.XicMax = v),
                F32(@"corr_polish", r => r.CorrPolish, (r, v) => r.CorrPolish = v),
                F32(@"corr_reference", r => r.CorrReference, (r, v) => r.CorrReference = v),
                F32(@"polish_row_effect", r => r.PolishRowEffect, (r, v) => r.PolishRowEffect = v),
                F32(@"polish_r2", r => r.PolishR2, (r, v) => r.PolishR2 = v),
                F32(@"polish_pos_resid_max", r => r.PolishPosResidMax, (r, v) => r.PolishPosResidMax = v),
                F32(@"polish_apex_residual", r => r.PolishApexResidual, (r, v) => r.PolishApexResidual = v),
                F32(@"polish_outlier_z", r => r.PolishOutlierZ, (r, v) => r.PolishOutlierZ = v),
                F32(@"polish_apex_ratio", r => r.PolishApexRatio, (r, v) => r.PolishApexRatio = v),
                F32(@"polish_rel_intensity", r => r.PolishRelIntensity, (r, v) => r.PolishRelIntensity = v),
                Blob(@"shared_apex_n", r => ParquetBlobCodec.EncodeU8Blob(r.SharedApexN), (r, b) => r.SharedApexN = ParquetBlobCodec.DecodeU8Blob(b)),
                Blob(@"shared_coelute_n", r => ParquetBlobCodec.EncodeU8Blob(r.SharedCoeluteN), (r, b) => r.SharedCoeluteN = ParquetBlobCodec.DecodeU8Blob(b)),
                F32(@"min_claimant_q", r => r.MinClaimantQ, (r, v) => r.MinClaimantQ = v),
            };
        }

        /// <summary>The optional XIC matrix columns (<c>--training-export-xics</c>), built fresh as above.</summary>
        private static ColumnSpec[] XicColumns()
        {
            return new[]
            {
                Blob(@"xic_rts", r => ParquetBlobCodec.EncodeF64Blob(r.XicRts), (r, b) => r.XicRts = ParquetBlobCodec.DecodeF64Blob(b)),
                F32(@"xic_intensities", r => r.XicIntensities, (r, v) => r.XicIntensities = v),
            };
        }

        private static ColumnSpec Scalar<T>(string name, Func<TrainingRecord, T> get, Action<TrainingRecord, T> set)
            where T : struct
        {
            return new ColumnSpec(new DataField<T>(name),
                (group, field, rows) =>
                {
                    var values = new T[rows.Length];
                    for (int i = 0; i < rows.Length; i++)
                        values[i] = get(rows[i]);
                    return group.WriteAsync(field, new ReadOnlyMemory<T>(values));
                },
                (group, field, rows) =>
                {
                    var values = new T[rows.Length];
                    RunSync(group.ReadAsync(field, values.AsMemory()));
                    for (int i = 0; i < rows.Length; i++)
                        set(rows[i], values[i]);
                });
        }

        private static ColumnSpec Text(string name, Func<TrainingRecord, string> get, Action<TrainingRecord, string> set)
        {
            return new ColumnSpec(new DataField(name, typeof(string), isNullable: true, isArray: false),
                (group, field, rows) => group.WriteAsync(field, rows.Select(get).ToArray()),
                (group, field, rows) =>
                {
                    var values = new string[rows.Length];
                    RunSync(group.ReadAsync(field, values.AsMemory()));
                    for (int i = 0; i < rows.Length; i++)
                        set(rows[i], values[i]);
                });
        }

        private static ColumnSpec Blob(string name, Func<TrainingRecord, byte[]> get, Action<TrainingRecord, byte[]> set)
        {
            return new ColumnSpec(new DataField(name, typeof(byte[]), isNullable: true, isArray: false),
                (group, field, rows) => group.WriteAsync(field, rows.Select(get).ToArray()),
                (group, field, rows) =>
                {
                    var values = new byte[rows.Length][];
                    RunSync(group.ReadAsync(field, values.AsMemory()));
                    for (int i = 0; i < rows.Length; i++)
                        set(rows[i], values[i]);
                });
        }

        private static ColumnSpec F32(string name, Func<TrainingRecord, float[]> get, Action<TrainingRecord, float[]> set)
        {
            return Blob(name, r => ParquetBlobCodec.EncodeF32Blob(get(r)), (r, b) => set(r, ParquetBlobCodec.DecodeF32Blob(b)));
        }

        // Synchronously bridge an async Parquet.Net call, as Osprey's ParquetScoreCache does:
        // these run with no captured SynchronizationContext, so GetResult cannot deadlock, and
        // it rethrows the original exception rather than an AggregateException.
        private static T RunSync<T>(Task<T> task)
        {
            return task.GetAwaiter().GetResult();
        }

        private static void RunSync(Task task)
        {
            task.GetAwaiter().GetResult();
        }

        private static void RunSync(ValueTask task)
        {
            task.GetAwaiter().GetResult();
        }

        /// <summary>
        /// One column: its field (the instance attached to the schema, which Parquet.Net
        /// requires a written column to share), how to write it from a chunk of records, and
        /// how to read it back into them through the field of the schema being read.
        /// </summary>
        private sealed class ColumnSpec
        {
            private readonly Func<ParquetRowGroupWriter, DataField, TrainingRecord[], Task> _write;
            private readonly Action<ParquetRowGroupReader, DataField, TrainingRecord[]> _read;

            public ColumnSpec(DataField field, Func<ParquetRowGroupWriter, DataField, TrainingRecord[], Task> write,
                Action<ParquetRowGroupReader, DataField, TrainingRecord[]> read)
            {
                Field = field;
                _write = write;
                _read = read;
            }

            public DataField Field { get; }

            public Task Write(ParquetRowGroupWriter group, TrainingRecord[] rows)
            {
                return _write(group, Field, rows);
            }

            public void Read(ParquetRowGroupReader group, DataField field, TrainingRecord[] rows)
            {
                _read(group, field, rows);
            }
        }
    }
}
