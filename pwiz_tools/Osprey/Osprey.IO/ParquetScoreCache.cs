/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5) <noreply .at. anthropic.com>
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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Parquet;
using Parquet.Schema;
using pwiz.CarafeSharp.Contracts;
using pwiz.Common.Pipeline;
using pwiz.Common.SystemUtil;
using pwiz.Osprey.Core;

namespace pwiz.Osprey.IO
{
    /// <summary>
    /// Parquet-based score cache for persisting coelution search results.
    /// Ported from osprey/src/pipeline.rs (write_scores_parquet, load_fdr_stubs_from_parquet,
    /// load_pin_features_from_parquet).
    ///
    /// Uses Parquet.Net for columnar I/O. The Parquet schema matches the Rust implementation
    /// to enable cross-platform cache compatibility.
    /// </summary>
    public static class ParquetScoreCache
    {
        #region PIN Feature Names

        /// <summary>
        /// The PIN feature column names: the 21 of the Rust get_pin_feature_names(), then the
        /// C#-only runner-up, context, per-fragment-rank and spectrum-across-peak features (masked by default).
        /// </summary>
        public static readonly string[] PIN_FEATURE_NAMES =
        {
            // Pairwise coelution (3)
            @"fragment_coelution_sum",
            @"fragment_coelution_max",
            @"n_coeluting_fragments",
            // Peak shape (3)
            @"peak_apex",
            @"peak_area",
            @"peak_sharpness",
            // Spectral at apex (3)
            @"xcorr",
            @"consecutive_ions",
            @"explained_intensity",
            // Mass accuracy (2)
            @"mass_accuracy_deviation_mean",
            @"abs_mass_accuracy_deviation_mean",
            // RT deviation (2)
            @"rt_deviation",
            @"abs_rt_deviation",
            // MS1 (2)
            @"ms1_precursor_coelution",
            @"ms1_isotope_cosine",
            // Median polish (2)
            @"median_polish_cosine",
            @"median_polish_residual_ratio",
            // SG-weighted multi-scan (4)
            @"sg_weighted_xcorr",
            @"sg_weighted_cosine",
            @"median_polish_min_fragment_r2",
            @"median_polish_residual_correlation",
            // Runner-up: the chosen peak against the other candidates in its window (3)
            @"peak_coelution_margin",
            @"peak_rank_margin",
            @"peak_candidate_count",
            // Context, shared by a target and its decoy (3)
            @"context_peptide_length",
            @"context_precursor_charge",
            @"context_precursor_mz",
            // Per-fragment-rank: the top 6 library fragments matched at the apex (12)
            @"frag_rank1_abs_mass_error",
            @"frag_rank2_abs_mass_error",
            @"frag_rank3_abs_mass_error",
            @"frag_rank4_abs_mass_error",
            @"frag_rank5_abs_mass_error",
            @"frag_rank6_abs_mass_error",
            @"frag_rank1_intensity_share",
            @"frag_rank2_intensity_share",
            @"frag_rank3_intensity_share",
            @"frag_rank4_intensity_share",
            @"frag_rank5_intensity_share",
            @"frag_rank6_intensity_share",
            // Spectrum across the peak: library cosine at every scan (2)
            @"peak_spectrum_cosine_mean",
            @"peak_spectrum_cosine_sd",
            // Median-polish top-k: per-fragment R^2 against the robust elution profile (6)
            @"mp_fragment_r2_rank2",
            @"mp_fragment_r2_rank3",
            @"mp_fragment_r2_rank4",
            @"mp_fragment_r2_top3_mean",
            @"mp_fragment_r2_median",
            @"mp_n_fragments_good_fit",
            // Reference correlation: fragments against the best-correlated fragment (6)
            @"ref_corr_rank2",
            @"ref_corr_rank3",
            @"ref_corr_rank5",
            @"ref_n_corr_good",
            @"ref_minfilt_corr_top3_mean",
            @"apex_log_intensity_excl_top",
            // Peak profile: width, shape, local correlation, library context, shares (18)
            @"peak_width",
            @"shape_bin1",
            @"shape_bin2",
            @"shape_bin3",
            @"shape_bin4",
            @"shape_bin5",
            @"local_corr_top3_mean",
            @"lib_rel_rank2",
            @"lib_rel_rank3",
            @"lib_rel_rank4",
            @"lib_rel_rank5",
            @"lib_rel_rank6",
            @"window_share_rank1",
            @"window_share_rank2",
            @"window_share_rank3",
            @"window_share_rank4",
            @"window_share_rank5",
            @"window_share_rank6",
            // Time correlation: against the smoothed reference over apex +/- 0.15 min (9)
            @"tc_sum6",
            @"tc_corr_rank1",
            @"tc_corr_rank2",
            @"tc_corr_rank3",
            @"tc_corr_rank4",
            @"tc_corr_rank5",
            @"tc_corr_rank6",
            @"tc_res_sum",
            @"tc_res_mean",
            // Re-extracted correlation: M+1 isotopes and tight tolerances against the same reference (5)
            @"heavy_sum6",
            @"heavy_n_good",
            @"tight45_sum6",
            @"tight20_sum6",
            @"tc_best_sum6",
            // Peak dominance: the chosen peak against the other correlated apexes in the XIC range (4)
            @"dom_best_corr_delta",
            @"dom_tot_corr_sum",
            @"dom_apex_count",
            @"dom_corr_margin",
            // Top fragment: the 3 most intense library fragments only (4)
            @"top3_ref_n_corr_good",
            @"top3_mp_min_r2",
            @"top3_mp_r2_median",
            @"top3_coelution_min",
            // Wide-span coelution: over max(bounds, apex +/- 0.08 min) (4)
            @"wide_coelution_sum",
            @"wide_n_coeluting",
            @"wide_coelution_margin",
            @"wide_top3_coelution_min",
            // Shadow isotope: the trace one 13C spacing below each top-6 fragment (2)
            @"shadow_corr_sum6",
            @"shadow_frac6",
            // Cleaned time correlation: interfered scans left out or capped (2)
            @"tc_clean_sum6",
            @"tc_clip_sum6",
            // Library agreement over the co-eluting fragments, HRAM only (3)
            @"lib_cosine_coel",
            @"lib_entropy_sim",
            @"lib_coel_share",
            // Spectrum match: fragment match probability, projected cosine and hyperscore, apex and peak maximum, HRAM only (5)
            @"spec_match_prob",
            @"spec_proj_cosine_xt",
            @"spec_hyperscore",
            @"spec_match_prob_max",
            @"spec_proj_cosine_xt_max",
        };

        public const int NUM_PIN_FEATURES = 109;

        #endregion

        #region Schema Fields

        // Schema column types and names are aligned with the Rust impl's
        // parquet schema (UInt32 for entry_id/scan_number, UInt8 for charge)
        // so a C#-written parquet can be loaded by Rust's `--join-at-pass=1`
        // (which does strict downcasts) and vice versa. Reading is also
        // strict: pre-2026-04-19 C#-written parquets used Int32 for these
        // fields and need to be regenerated via a fresh `--task PerFileScoring` run.
        //
        // Fields are declared in the same order Rust writes them. Order
        // doesn't affect Parquet correctness (columns are name-indexed),
        // but matching makes diffing easier.
        private const string COLUMN_ENTRY_ID = @"entry_id";
        private const string COLUMN_IS_DECOY = @"is_decoy";
        private const string COLUMN_SEQUENCE = @"sequence";
        private const string COLUMN_MODIFIED_SEQUENCE = @"modified_sequence";
        private const string COLUMN_CHARGE = @"charge";
        private const string COLUMN_PRECURSOR_MZ = @"precursor_mz";
        private const string COLUMN_PROTEIN_IDS = @"protein_ids";
        private const string COLUMN_SCAN_NUMBER = @"scan_number";
        private const string COLUMN_APEX_RT = @"apex_rt";
        private const string COLUMN_START_RT = @"start_rt";
        private const string COLUMN_END_RT = @"end_rt";
        private const string COLUMN_BOUNDS_AREA = @"bounds_area";
        private const string COLUMN_BOUNDS_SNR = @"bounds_snr";
        private const string COLUMN_FILE_NAME = @"file_name";
        // No cwt_candidates: Rust writes the top-N CWT peak candidates of every row for its
        // reconciliation planner, which reads them for under 1% of rows. C# recomputes those
        // rows' candidates from the spectra when it plans them (#5024), so it stopped writing
        // the column. An older file's column is ignored, since every read is by name.
        // No fragment_mzs / fragment_intensities: Rust writes both, a verbatim copy of the
        // library spectrum per row that nothing reads back, so C# stopped writing them
        // (#5023). An older file's columns are ignored, since every read is by name.

        // The reference XIC pair is read only by the training export, so it is written only
        // when the export is requested (WritesReferenceXic, #5023).
        private const string COLUMN_REFERENCE_XIC_RTS = @"reference_xic_rts";
        private const string COLUMN_REFERENCE_XIC_INTENSITIES = @"reference_xic_intensities";
        /// <summary>
        /// The row's ordinal in this file's <c>.scores.parquet</c> - the row identity the
        /// format never wrote down, and a foreign key into that file.
        ///
        /// <para>Written ONLY into <c>.scores-reconciled.parquet</c>. In
        /// <c>.scores.parquet</c> the row's own position IS this value, so a column there
        /// would be redundant - and not writing it means no existing Stage 4 parquet has to
        /// be converted, which is the whole point of persisting the ordinal rather than
        /// minting a new surrogate id.</para>
        ///
        /// <para>Its absence used to be the reason the reconciled parquet had to stay
        /// row-for-row identical to its Stage 4 sibling: features are addressed by ordinal
        /// (<c>rows[idx]</c>), so with the correspondence merely IMPLIED by position the two
        /// files had to be parallel arrays for a lookup to land on the right row. Writing it
        /// down frees the reconciled file to be the survivor subset it is (#4486).</para>
        ///
        /// <para>A gap-fill row has no Stage 4 row to point at, so the writer numbers it
        /// past the source row count - which also makes this column the gap-fill
        /// discriminator.</para>
        /// </summary>
        private const string COLUMN_SCORE_INDEX = @"score_index";
        // Reader-only alias for the fragment_coelution_sum PIN feature
        // column (the same column is read both as a stub for FDR loading
        // and as one of the 21 PIN features). Not added to the write
        // schema -- it's already there via the PIN feature fields.
        private const string COLUMN_COELUTION_SUM = @"fragment_coelution_sum";
        // A stub's scores: each row's score and the two run q-values, of
        // the pass the file belongs to - the run's own calibrated first-pass score in .scores.parquet,
        // the second pass's in .scores-reconciled.parquet. The records FdrScoresSidecar otherwise
        // writes per run and per pass.
        private const string COLUMN_SCORE = @"score";
        private const string COLUMN_RUN_PRECURSOR_Q = @"run_precursor_q";
        private const string COLUMN_RUN_PEPTIDE_Q = @"run_peptide_q";
        // A stub's protein-best value per row (--protein-boost best): what the row's siblings
        // scored in round 1 of the run's own model, which the second pass appends when it scores
        // a moved row of the same entry. The run's floor is in its model file.
        private const string COLUMN_PROTEIN_BEST = @"protein_best";
        // A first-pass stub's peak location, coded (see PeakRtTable): each row's apex as an index
        // into the run's table of retention times, and its boundaries as counts of table rows
        // before and after the apex. They take the place of scan_number, apex_rt, start_rt and
        // end_rt, which a reader gets back bit for bit.
        private const string COLUMN_APEX_INDEX = @"apex_index";
        private const string COLUMN_START_SPAN = @"start_span";
        private const string COLUMN_END_SPAN = @"end_span";
        // The table itself, in the file's leading rows: row i holds the table's i-th retention
        // time and the scan number of the spectrum acquired then. The rows after the table hold 0.
        private const string COLUMN_RT_TABLE_RT = @"rt_table_rt";
        private const string COLUMN_RT_TABLE_SCAN = @"rt_table_scan";

        /// <summary>
        /// The <see cref="DataField"/>s of ONE parquet write, attached to that write's schema
        /// and to nothing else.
        ///
        /// <para>They are never shared between writes, and that is a correctness
        /// requirement, not tidiness. Parquet.Net requires the field passed to a column write
        /// to be the instance attached to the schema, and attaching it is a mutation:
        /// <c>new ParquetSchema(...)</c> runs <c>DataField.PropagateLevels</c>, which sets
        /// <c>MaxDefinitionLevel</c> to 0 and then increments it to 1 for a nullable field.
        /// When these were <c>static readonly</c> fields, a write starting on one thread
        /// re-attached the same instances that a write in progress on another thread was
        /// reading per row, so for a moment a present value got definition level 0. That
        /// is null, while the value itself was still appended. Such a file reads back with
        /// null cells and every later value in the row group shifted down by the same number
        /// of rows. The column statistics still say zero nulls, because they are counted
        /// from the values, so nothing in the file reveals it. Found by the 2026-10-13
        /// three-machine acceptance run: with 4 files scored at once, one SEA-AD
        /// <c>.scores.parquet</c> of 82 had 6 null <c>cwt_candidates</c> cells in row group 0,
        /// which moved 596 of that run's reconciliation actions from re-pick to impute.</para>
        /// </summary>
        private sealed class WriteFields
        {
            /// <param name="reconciled">True for the reconciled write: adds <c>score_index</c>.</param>
            /// <param name="referenceXic">Whether to write <c>reference_xic_*</c>; see
            /// <see cref="WritesReferenceXic"/>.</param>
            /// <param name="features">The search's features: a column for each recorded one.</param>
            /// <param name="stub">True for a stub scores parquet, which leaves out the columns the
            /// library holds for every entry_id (sequence, modified sequence, precursor m/z, protein
            /// ids) and the file name, which the file's own name gives.</param>
            /// <param name="proteinBest">True for a stub that carries the run's protein-best column.</param>
            /// <param name="codedPeaks">True for a stub whose peak location is coded against the
            /// run's retention time table (<see cref="PeakRtTable"/>).</param>
            public WriteFields(bool reconciled, bool referenceXic, PinFeatureSelection features, bool stub = false,
                bool proteinBest = false, bool codedPeaks = false)
            {
                EntryId = new DataField<uint>(COLUMN_ENTRY_ID);
                IsDecoy = new DataField<bool>(COLUMN_IS_DECOY);
                if (!stub)
                {
                    Sequence = new DataField<string>(COLUMN_SEQUENCE);
                    ModifiedSequence = new DataField<string>(COLUMN_MODIFIED_SEQUENCE);
                    PrecursorMz = new DataField<double>(COLUMN_PRECURSOR_MZ);
                    ProteinIds = new DataField(COLUMN_PROTEIN_IDS, typeof(string), isNullable: true, isArray: false);
                    FileName = new DataField<string>(COLUMN_FILE_NAME);
                }
                else
                {
                    Score = new DataField<double>(COLUMN_SCORE);
                    RunPrecursorQ = new DataField<double>(COLUMN_RUN_PRECURSOR_Q);
                    // The first-pass stub leaves the run peptide q-value out: a reader computes
                    // it from the file's scores (StubRunPeptideQ). The reconciled stub keeps it,
                    // because a second-pass value is looked up in the first pass's score-to-q
                    // table and is not a competition over the reconciled file's own rows.
                    if (reconciled)
                        RunPeptideQ = new DataField<double>(COLUMN_RUN_PEPTIDE_Q);
                    if (proteinBest)
                        ProteinBest = new DataField<double>(COLUMN_PROTEIN_BEST);
                }
                Charge = new DataField<byte>(COLUMN_CHARGE);
                if (codedPeaks)
                {
                    ApexIndex = new DataField<uint>(COLUMN_APEX_INDEX);
                    StartSpan = new DataField<uint>(COLUMN_START_SPAN);
                    EndSpan = new DataField<uint>(COLUMN_END_SPAN);
                    RtTableRt = new DataField<double>(COLUMN_RT_TABLE_RT);
                    RtTableScan = new DataField<uint>(COLUMN_RT_TABLE_SCAN);
                }
                else
                {
                    ScanNumber = new DataField<uint>(COLUMN_SCAN_NUMBER);
                    ApexRt = new DataField<double>(COLUMN_APEX_RT);
                    StartRt = new DataField<double>(COLUMN_START_RT);
                    EndRt = new DataField<double>(COLUMN_END_RT);
                }
                // The peak's area and signal-to-noise are read by the training export alone, from
                // the features checkpoint, so a stub leaves them out.
                if (!stub)
                {
                    BoundsArea = new DataField<double>(COLUMN_BOUNDS_AREA);
                    BoundsSnr = new DataField<double>(COLUMN_BOUNDS_SNR);
                }
                // Binary blobs: the reference XIC for the training export.
                if (referenceXic)
                {
                    ReferenceXicRts = new DataField(COLUMN_REFERENCE_XIC_RTS, typeof(byte[]), isNullable: true, isArray: false);
                    ReferenceXicIntensities = new DataField(COLUMN_REFERENCE_XIC_INTENSITIES, typeof(byte[]), isNullable: true, isArray: false);
                }
                ScoreIndex = reconciled ? new DataField<uint>(COLUMN_SCORE_INDEX) : null;
                Selection = features;
                // A column for each recorded feature only: a feature scoring did not compute has
                // none, rather than a column of zeros a reader could take for values.
                Features = new DataField[NUM_PIN_FEATURES];
                for (int i = 0; i < NUM_PIN_FEATURES; i++)
                {
                    if (features.IsRecorded(i))
                        Features[i] = new DataField<double>(PIN_FEATURE_NAMES[i]);
                }

                // Order matches Rust's pipeline.rs build of `write_scores_parquet_with_metadata`.
                // Field order is informational only -- Parquet is name-indexed.
                var fields = new List<DataField>
                {
                    EntryId, IsDecoy, Sequence, ModifiedSequence, Charge, PrecursorMz, ProteinIds,
                    ScanNumber, ApexRt, StartRt, EndRt, BoundsArea, BoundsSnr, FileName,
                };
                // A stub's absent columns.
                fields.RemoveAll(field => field == null);
                if (ApexIndex != null)
                    fields.AddRange(new[] { ApexIndex, StartSpan, EndSpan, RtTableRt, RtTableScan });
                if (ReferenceXicRts != null)
                {
                    fields.Add(ReferenceXicRts);
                    fields.Add(ReferenceXicIntensities);
                }
                // Appended, not inserted: the fixed fields above are ordered to match Rust's
                // writer for easy diffing, and Parquet is name-indexed so position is
                // informational. Only the reconciled write asks for it.
                if (ScoreIndex != null)
                    fields.Add(ScoreIndex);
                fields.AddRange(Features.Where(field => field != null));
                // A stub's scores, last, where BuildFdrEntryColumns appends their columns.
                if (Score != null)
                {
                    fields.AddRange(new[] { Score, RunPrecursorQ });
                    if (RunPeptideQ != null)
                        fields.Add(RunPeptideQ);
                }
                if (ProteinBest != null)
                    fields.Add(ProteinBest);
                Schema = new ParquetSchema(fields.ToArray());
            }

            public ParquetSchema Schema { get; }
            public DataField EntryId { get; }
            public DataField IsDecoy { get; }
            public DataField Sequence { get; }
            public DataField ModifiedSequence { get; }
            public DataField Charge { get; }
            public DataField PrecursorMz { get; }
            public DataField ProteinIds { get; }
            /// <summary>Null, with the three retention times, in a stub with coded peaks.</summary>
            public DataField ScanNumber { get; }
            public DataField ApexRt { get; }
            public DataField StartRt { get; }
            public DataField EndRt { get; }
            /// <summary>Null, with the four fields after it, unless the write is a stub with coded peaks.</summary>
            public DataField ApexIndex { get; }
            public DataField StartSpan { get; }
            public DataField EndSpan { get; }
            public DataField RtTableRt { get; }
            public DataField RtTableScan { get; }
            /// <summary>Null, with <see cref="BoundsSnr"/>, in a stub.</summary>
            public DataField BoundsArea { get; }
            public DataField BoundsSnr { get; }
            public DataField FileName { get; }
            /// <summary>Null, with <see cref="ReferenceXicIntensities"/>, unless the write includes the reference XIC.</summary>
            public DataField ReferenceXicRts { get; }
            public DataField ReferenceXicIntensities { get; }
            /// <summary>Null unless the write is a reconciled one; see <see cref="COLUMN_SCORE_INDEX"/>.</summary>
            public DataField ScoreIndex { get; }
            /// <summary>Per PIN feature, its field, or null for a feature that is not recorded (<see cref="PinFeatureSelection.IsRecorded"/>).</summary>
            public DataField[] Features { get; }
            /// <summary>The selection the fields were chosen by, which lays out a row's feature vector.</summary>
            public PinFeatureSelection Selection { get; }
            /// <summary>Null, with the two run q-value fields, unless the write is a stub.</summary>
            public DataField Score { get; }
            public DataField RunPrecursorQ { get; }
            public DataField RunPeptideQ { get; }
            /// <summary>Null unless the write is a stub carrying the run's protein-best column.</summary>
            public DataField ProteinBest { get; }
        }

        #endregion

        #region Write

        // Cap each Parquet row group at this many rows so the writer materializes,
        // compresses, and flushes one chunk's columns at a time instead of the whole
        // file. The rows are emitted in the same global (entry_id, charge, scan_number)
        // order as a single-group write, so the logical rows, their order, and the
        // read-side ParquetIndex (running row position) are unchanged -- only the
        // physical row-group framing differs. No gate compares parquet bytes (the
        // regression + cross-impl gates compare the blib + protein-FDR at 1e-9), and
        // every reader already loops RowGroupCount, so N groups read back identically
        // to one. See ai/todos/active/TODO-20260716_osprey_parquet_bounded_rowgroup_write.md.
        private const int MAX_ROWS_PER_ROW_GROUP = 100_000;

        /// <summary>
        /// The <c>osprey.reconciled</c> footer value written by a build whose Stage 6 parquet
        /// holds only the Stage 5 SURVIVOR rows, rather than the row-for-row twin of the
        /// Stage 4 parquet every build before it wrote. It is a format marker, not a boolean:
        /// the reader compares this key for exact equality, so an older Osprey handed one of
        /// these refuses it instead of reading a subset as though it were the whole file
        /// (issue #4486). Kept distinct from the <c>osprey.version</c> stamp deliberately -
        /// that one is overridable with OSPREY_VERSION_OVERRIDE, which is the sanctioned way
        /// to consume another build's artifacts and therefore no protection here.
        /// </summary>
        public const string RECONCILED_SURVIVORS = @"survivors";

        /// <summary>
        /// The footer metadata key that marks a parquet as reconciled (written by
        /// PerFileRescoring), holding <c>"false"</c>, <c>"true"</c> or <see cref="RECONCILED_SURVIVORS"/>.
        /// </summary>
        public const string META_RECONCILED = @"osprey.reconciled";

        /// <summary>The footer metadata key holding the search settings hash the scores were written under.</summary>
        public const string META_SEARCH_HASH = @"osprey.search_hash";

        /// <summary>
        /// The footer metadata key holding the XIC count (OSPREY_XIC_FRAGMENTS) the scores were
        /// computed with. The search hash leaves the count out, so without this a FDR task pointed
        /// at existing scores could adopt scores from another count and label its output with its own.
        /// </summary>
        public const string META_XIC_FRAGMENTS = @"osprey.xic_fragments";

        /// <summary>
        /// The footer metadata key marking a STUB scores parquet, holding
        /// <see cref="FEATURE_COLUMNS_STUB"/>: the scalar columns and <c>fragment_coelution_sum</c>,
        /// without the other feature columns or the reference XIC. Absent on a full parquet.
        /// </summary>
        public const string META_FEATURE_COLUMNS = @"osprey.feature_columns";

        /// <summary>The <see cref="META_FEATURE_COLUMNS"/> value of a stub scores parquet.</summary>
        public const string FEATURE_COLUMNS_STUB = @"stub";

        /// <summary>
        /// The footer metadata key of a stub whose peak location is coded, holding the number of
        /// leading rows that carry the run's retention time table (<see cref="PeakRtTable"/>).
        /// </summary>
        public const string META_RT_TABLE_ROWS = @"osprey.rt_table_rows";

        /// <summary>
        /// The footer metadata key of a stub whose peak location is coded, holding
        /// <see cref="PEAK_CODING_NOTE"/>: how to read the columns, for whoever opens the file
        /// without this code.
        /// </summary>
        public const string META_PEAK_CODING = @"osprey.peak_coding";

        private const string PEAK_CODING_NOTE =
            @"The first osprey.rt_table_rows rows of rt_table_rt and rt_table_scan are the run's table of " +
            @"retention times (minutes, ascending) and scan numbers; they are 0 in later rows. For each row: " +
            @"apex_rt = rt_table_rt[apex_index]; scan_number = rt_table_scan[apex_index]; " +
            @"start_rt = rt_table_rt[apex_index - start_span]; end_rt = rt_table_rt[apex_index + end_span].";

        /// <summary>
        /// True when the scores parquet at <paramref name="path"/> is a stub
        /// (<see cref="META_FEATURE_COLUMNS"/>), so it cannot supply feature vectors. Reads the
        /// footer only; false for a missing or unreadable file.
        /// </summary>
        public static bool IsStubScoresParquet(string path)
        {
            // See RequireLibraryForStub for a reader already open on the file.
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return false;
            try
            {
                using (var stream = BlockReadStream.OpenRead(path))
                using (var reader = OpenReader(stream))
                {
                    return reader.CustomMetadata.TryGetValue(META_FEATURE_COLUMNS, out string value) &&
                           string.Equals(value, FEATURE_COLUMNS_STUB, StringComparison.Ordinal);
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return false;
            }
        }

        private const string XIC_KEY_TERM = @";xic=";

        /// <summary>
        /// A stub scores parquet has no peptide column: its readers take each row's peptide from
        /// the library, by entry_id. A reader that reaches a stub without one (or with an entry the
        /// library does not hold) would hand every row an empty peptide, so it stops here instead.
        /// </summary>
        private static void RequireLibraryForStub(SyncParquetReader reader, string[] modseqCol, string path)
        {
            if (modseqCol != null)
                return;
            if (reader.CustomMetadata.TryGetValue(META_FEATURE_COLUMNS, out string value) &&
                string.Equals(value, FEATURE_COLUMNS_STUB, StringComparison.Ordinal))
            {
                // Exception text for internal diagnostics, not displayed to user
                throw new InvalidOperationException(string.Format(
                    @"{0} is a stub scores parquet, which has no peptide column; read it with the library's identity.", path));
            }
        }

        /// <summary>The <see cref="META_XIC_FRAGMENTS"/> value for <paramref name="count"/>.</summary>
        public static string XicFragmentsText(int count)
        {
            return count.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// The XIC count a scores file records: its <see cref="META_XIC_FRAGMENTS"/> footer entry,
        /// else the <c>;xic=</c> term of its validity stamp (scores written before the entry), else
        /// <see cref="OspreyEnvironment.DEFAULT_XIC_FRAGMENTS"/> (scores written before the count
        /// could change). Null when a record is present but does not parse.
        /// </summary>
        public static int? RecordedXicFragments(IReadOnlyDictionary<string, string> footer)
        {
            if (footer.TryGetValue(META_XIC_FRAGMENTS, out string text))
                return ParseXicCount(text);
            if (footer.TryGetValue(ArtifactStamp.PARQUET_KEY, out string stampText))
            {
                string key = ArtifactStamp.Parse(stampText)?.Key;
                int termStart = key != null ? key.IndexOf(XIC_KEY_TERM, StringComparison.Ordinal) : -1;
                if (key != null && termStart >= 0)
                {
                    int valueStart = termStart + XIC_KEY_TERM.Length;
                    int valueEnd = key.IndexOf(';', valueStart);
                    return ParseXicCount(valueEnd < 0 ? key.Substring(valueStart) : key.Substring(valueStart, valueEnd - valueStart));
                }
            }
            return OspreyEnvironment.DEFAULT_XIC_FRAGMENTS;
        }

        private static int? ParseXicCount(string text)
        {
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int count) ? count : null;
        }

        // Score parquets whose charge column a library-identity walk has already checked
        // (RequireFileCharges) in this process. The check costs a seek per row group on a
        // spinning disk, and first-pass FDR walks each file six or more times, so each file is
        // checked on its first walk only. A file never changes under a running task. Keys are
        // the paths as given, compared as the file system compares names, so two Linux files
        // differing only in case are each checked.
        private static readonly ConcurrentDictionary<string, bool> _chargesChecked =
            new ConcurrentDictionary<string, bool>(PathComparison.Comparer);

        /// <summary>
        /// True when <paramref name="path"/> is a reconciled parquet holding the survivor
        /// SUBSET but carrying no <c>score_index</c> column - the one shape whose rows cannot
        /// be traced back to <c>.scores.parquet</c> at all.
        ///
        /// <para>Three generations exist. A pre-#4486 reconciled parquet is full-shape and
        /// row-parallel with its sibling, so its row POSITION is the Stage 4 ordinal and the
        /// absence of the column is a correct fallback. One written by this build is a subset
        /// AND carries the column. The combination below is the interim shape written by an
        /// early build of #4486: subset rows with the correspondence recorded nowhere. Reading
        /// it by position silently maps every row to the wrong Stage 4 features, which is why
        /// this is a refusal rather than a fallback - it is well-formed, so nothing else would
        /// catch it.</para>
        ///
        /// <para>Re-run the analysis from Stage 5 over such a directory. Osprey once rewrote
        /// these in place, which was worth its surface area while the reconciled parquet was
        /// the only artifact whose shape had changed; the FDR sidecars beside it have since
        /// changed too, so there is no self-consistent generation to convert toward and the
        /// conversion bought nothing it did not also have to redo (#4486).</para>
        /// </summary>
        public static bool IsSubsetWithoutScoreIndex(string path)
        {
            return ProbeReconciledSurvivorShape(path, out bool hasScoreIndex) && !hasScoreIndex;
        }

        /// <summary>
        /// True when <paramref name="path"/> is a reconciled parquet THIS build can read in the
        /// survivor-subset shape: it exists, carries the current
        /// <see cref="RECONCILED_SURVIVORS"/> marker, and carries the <c>score_index</c> column
        /// that ties each survivor row back to its Stage 4 ordinal.
        ///
        /// <para>The positive form of <see cref="IsSubsetWithoutScoreIndex"/> plus the marker
        /// test, in one open, because two callers ask the same question about the same file and
        /// asking it twice is what let them drift. One is the Stage 7 refusal that names the
        /// stale files; the other is the admission a per-run fold consults BEFORE it commits to
        /// rebuilding each run from these parquets - and that admission has to be the SAME
        /// question the refusal asks, or a run is admitted to a fold it then aborts.</para>
        ///
        /// <para>Says nothing about whether Stage 6 did any rescore WORK on the file - that is
        /// the <c>osprey.rescored</c> footer key, a different question. This one asks only
        /// whether the rows are readable in the shape a survivor rebuild needs.</para>
        /// </summary>
        public static bool IsCurrentReconciledSurvivorSubset(string path)
        {
            return ProbeReconciledSurvivorShape(path, out bool hasScoreIndex) && hasScoreIndex;
        }

        /// <summary>
        /// The one open behind <see cref="IsCurrentReconciledSurvivorSubset"/> and
        /// <see cref="IsSubsetWithoutScoreIndex"/>: does <paramref name="path"/> carry the
        /// current <see cref="RECONCILED_SURVIVORS"/> marker, and does it have the
        /// <c>score_index</c> column? Returns false for anything this build cannot read as a
        /// reconciled survivor parquet, including a file that is absent, empty, half-written
        /// or foreign.
        ///
        /// <para><b>Answers, never throws.</b> Both callers are boolean predicates whose
        /// documented false covers "not readable in that shape", and five call sites branch on
        /// them - so ONE zero-length or partially-written parquet turning a predicate into an
        /// unhandled stack trace pre-empts <c>SecondPassFdrTask</c>'s named, file-listing
        /// refusal, which is the message the operator is supposed to get.
        /// <see cref="ValidateScoresParquetGroup(IEnumerable{string},OspreyConfig,string,string)"/>
        /// already wrapped the identical call, so the convention existed before this did.</para>
        ///
        /// <para><b>One open, not two.</b> The footer and the schema come off the same reader.
        /// Read separately they were two opens per file per call, uncached across five call
        /// sites - order 4,460 parquet opens on a 446-run cohort before any work begins, and
        /// typically on a network artifact directory.</para>
        /// </summary>
        private static bool ProbeReconciledSurvivorShape(string path, out bool hasScoreIndex)
        {
            hasScoreIndex = false;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return false;
            try
            {
                using (var stream = BlockReadStream.OpenRead(path))
                using (var reader = OpenReader(stream))
                {
                    return HasSurvivorMarker(reader, out hasScoreIndex);
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                // Unreadable IS "not a current reconciled survivor parquet". The caller that
                // cares which file it was names it; see SecondPassFdrTask.UnusableReconciledParquets.
                return false;
            }
        }

        /// <summary>
        /// The test behind <see cref="ProbeReconciledSurvivorShape"/> and <see cref="ReadStamp"/>,
        /// over a reader the caller already opened: the current marker, and whether the
        /// <c>score_index</c> column is present.
        /// </summary>
        private static bool HasSurvivorMarker(SyncParquetReader reader, out bool hasScoreIndex)
        {
            hasScoreIndex = false;
            reader.CustomMetadata.TryGetValue(META_RECONCILED, out string marker);
            if (!string.Equals(marker, RECONCILED_SURVIVORS, StringComparison.Ordinal))
                return false;
            foreach (var f in reader.Schema.GetDataFields())
            {
                if (!string.Equals(f.Name, COLUMN_SCORE_INDEX, StringComparison.Ordinal))
                    continue;
                hasScoreIndex = true;
                break;
            }
            return true;
        }

        /// <summary>Whether a parquet's schema carries a column by this name.</summary>
        public static bool HasColumn(string path, string columnName)
        {
            using (var stream = BlockReadStream.OpenRead(path))
            using (var reader = OpenReader(stream))
            {
                foreach (var f in reader.Schema.GetDataFields())
                {
                    if (string.Equals(f.Name, columnName, StringComparison.Ordinal))
                        return true;
                }
            }
            return false;
        }

        // Test seam: when non-null, overrides MAX_ROWS_PER_ROW_GROUP so a unit test can
        // force several row groups from a handful of rows and assert the multi-group
        // round-trip is logically identical. Always null in production.
        internal static int? RowGroupRowCapForTest;

        // Columns of a row group to compress concurrently. Output is identical at any value -
        // only the append is ordered - so this is purely a speed/memory trade. Defaults to the
        // core count; 1 prepares the columns one at a time through the same code, which is how
        // an A/B against the golden is taken.
        private static readonly EnvVar ENV_PARQUET_WRITE_THREADS = new EnvVar(@"OSPREY_PARQUET_WRITE_THREADS", EnvVarGroup.performance,
            @"Columns of a score parquet row group to compress at once. Output is identical at any value; " +
            @"1 is the serial A/B arm.")
            { ValueExample = @"<N>", DefaultValue = @"processors" };
        private static readonly int ParquetWriteThreads = ResolveParquetWriteThreads();

        /// <summary>
        /// Whether a run writes <c>reference_xic_*</c> into its scores parquets: only when the
        /// training export is requested, its only reader. They were ~9% of a SEA-AD scoring
        /// parquet (#5023). The cost is that an export added to a finished analysis that did not
        /// ask for it re-scores Stages 4 and 6, rather than reading files that lack the XIC;
        /// <see cref="ReferenceXicValidityKeySuffix"/> is what makes it re-score.
        /// </summary>
        public static bool WritesReferenceXic(OspreyConfig config)
        {
            return config.TrainingExport.Enabled;
        }

        /// <summary>
        /// The validity-key term of <see cref="WritesReferenceXic"/>, for every task that writes
        /// a scores parquet: empty without the export, so every existing key is unchanged.
        /// </summary>
        public static string ReferenceXicValidityKeySuffix(OspreyConfig config)
        {
            return WritesReferenceXic(config) ? @";refxic" : string.Empty;
        }

        /// <summary>
        /// Write scored entries to a Parquet file.
        /// Schema columns: entry_id, is_decoy, charge, scan_number, modified_sequence,
        /// apex_rt, start_rt, end_rt, then 21 PIN feature columns.
        /// Metadata key-value pairs are written to the Parquet footer.
        /// </summary>
        public static void WriteScoresParquet(string path, List<CoelutionScoredEntry> entries,
            Dictionary<string, string> metadata, PinFeatureSelection features)
        {
            if (path == null)
                throw new ArgumentNullException(nameof(path));
            if (entries == null || entries.Count == 0)
                return;

            int n = entries.Count;
            var fields = new WriteFields(reconciled: false, referenceXic: true, features);

            // Iterate in canonical sorted order (entry_id, charge, scan_number)
            // so per-side parquets have identical physical row order across the
            // Rust and C# impls. Order-sensitive consumers downstream (Stage 5
            // standardizer, SVM training) then see the same row sequence
            // regardless of which side wrote the parquet. Mirrors Rust
            // pipeline.rs::write_scores_parquet_with_metadata. The row groups
            // written below preserve this order across chunk boundaries.
            var sortedIndices = Enumerable.Range(0, n)
                .OrderBy(idx => entries[idx].EntryId)
                .ThenBy(idx => entries[idx].Charge)
                .ThenBy(idx => entries[idx].ScanNumber)
                .ToArray();

            // Build and write one bounded row group at a time. Each chunk
            // materializes only its own column arrays for rows [start, start+count)
            // in the sorted order above; they are released once the group is
            // flushed, so peak residency is one row group rather than all n rows.
            WriteChunkedParquet(path, fields.Schema, metadata, n, (start, count) =>
            {
                var entryIds = new uint[count];
                var isDecoys = new bool[count];
                var sequences = new string[count];
                var modifiedSequences = new string[count];
                var charges = new byte[count];
                var precursorMzs = new double[count];
                var proteinIds = new string[count];
                var scanNumbers = new uint[count];
                var apexRts = new double[count];
                var startRts = new double[count];
                var endRts = new double[count];
                var boundsAreas = new double[count];
                var boundsSnrs = new double[count];
                var fileNames = new string[count];
                var refXicRts = new byte[count][];
                var refXicIntensities = new byte[count][];
                var featureArrays = NewFeatureArrays(fields, count);

                for (int j = 0; j < count; j++)
                {
                    var entry = entries[sortedIndices[start + j]];
                    entryIds[j] = entry.EntryId;
                    isDecoys[j] = entry.IsDecoy;
                    sequences[j] = entry.Sequence ?? string.Empty;
                    modifiedSequences[j] = entry.ModifiedSequence ?? string.Empty;
                    charges[j] = entry.Charge;
                    precursorMzs[j] = entry.PrecursorMz;
                    proteinIds[j] = entry.ProteinIds != null
                        ? string.Join(@";", entry.ProteinIds)
                        : null;
                    scanNumbers[j] = entry.ScanNumber;
                    apexRts[j] = entry.ApexRt;
                    startRts[j] = entry.PeakBounds != null ? entry.PeakBounds.StartRt : 0.0;
                    endRts[j] = entry.PeakBounds != null ? entry.PeakBounds.EndRt : 0.0;
                    boundsAreas[j] = entry.PeakBounds != null ? entry.PeakBounds.Area : 0.0;
                    boundsSnrs[j] = entry.PeakBounds != null ? entry.PeakBounds.SignalToNoise : 0.0;
                    fileNames[j] = entry.FileName ?? string.Empty;

                    ExtractPinFeatures(entry.Features, featureArrays, j);
                }

                return BuildRowGroupColumns(
                    entryIds, isDecoys, sequences, modifiedSequences, charges,
                    precursorMzs, proteinIds, scanNumbers, apexRts, startRts, endRts,
                    boundsAreas, boundsSnrs, fileNames, refXicRts, refXicIntensities,
                    fields, featureArrays);
            });
        }

        /// <summary>
        /// Write FdrEntry results to a Parquet file. Same schema as the
        /// CoelutionScoredEntry overload - used by --task PerFileScoring HPC mode where
        /// the pipeline keeps full features on the FdrEntry directly
        /// (FdrEntry.Features is the already-extracted 21-feature vector).
        /// Library lookup (by entry_id) supplies the sequence / precursor_mz
        /// / protein_ids columns that Rust expects in the schema.
        /// </summary>
        /// <param name="path">The file to write.</param>
        /// <param name="entries">The rows, in any order.</param>
        /// <param name="metadata">The footer metadata.</param>
        /// <param name="libraryById">The library, for the columns a full parquet copies from it.</param>
        /// <param name="fileName">The run.</param>
        /// <param name="writeReferenceXic">Whether to write the reference XIC (never into a stub).</param>
        /// <param name="features">The feature columns to write.</param>
        /// <param name="stub">True for a stub scores parquet.</param>
        /// <param name="proteinBestOf">A stub's protein-best value of each entry_id, or null for none.</param>
        public static void WriteScoresParquet(string path, List<FdrEntry> entries,
            Dictionary<string, string> metadata,
            IReadOnlyDictionary<uint, LibraryEntry> libraryById,
            string fileName, bool writeReferenceXic, PinFeatureSelection features, bool stub = false,
            Func<uint, double> proteinBestOf = null)
        {
            if (path == null)
                throw new ArgumentNullException(nameof(path));
            if (entries == null || entries.Count == 0)
                return;

            int n = entries.Count;
            // A stub (see WriteFields) is marked in its footer, so a reader can tell it from a
            // full parquet without opening a column. It never carries the reference XIC.
            if (stub)
            {
                metadata = new Dictionary<string, string>(metadata ?? new Dictionary<string, string>())
                {
                    [META_FEATURE_COLUMNS] = FEATURE_COLUMNS_STUB
                };
            }
            // A stub codes each row's peak location against the run's retention time table, which
            // is most of what its three retention times cost; null where the rows cannot be coded.
            var rtTable = stub ? PeakRtTable.TryBuild(entries) : null;
            if (rtTable != null)
            {
                metadata[META_RT_TABLE_ROWS] = rtTable.Count.ToString(CultureInfo.InvariantCulture);
                metadata[META_PEAK_CODING] = PEAK_CODING_NOTE;
            }
            var fields = new WriteFields(reconciled: false, referenceXic: writeReferenceXic && !stub, features, stub,
                stub && proteinBestOf != null, rtTable != null);

            // Iterate in canonical sorted order (entry_id, charge, scan_number)
            // so per-side parquets have identical physical row order across
            // Rust and C# impls. Order-sensitive consumers downstream (Stage 5
            // standardizer, SVM training) then see the same row sequence
            // regardless of which side wrote the parquet. Mirrors Rust
            // pipeline.rs::write_scores_parquet_with_metadata. ParquetIndex is
            // assigned to the post-sort destination row below (the global row
            // position, preserved across the bounded row-group boundaries).
            int[] sortedIndices = RowOrder(entries);

            // Build and write one bounded row group at a time. Each chunk
            // materializes only its own column arrays (including the heavy blob
            // columns) for rows [start, start+count) in the sorted order above,
            // then releases them once the group is flushed -- so peak residency
            // is one row group's columns + native compression buffers rather
            // than the whole file's. BuildFdrEntryColumns holds the per-row column
            // build so the Stage-6 streaming reconciled transfer reuses the exact
            // same layout per row group.
            WriteChunkedParquet(path, fields.Schema, metadata, n, (start, count) =>
            {
                var chunk = new FdrEntry[count];
                for (int j = 0; j < count; j++)
                    chunk[j] = entries[sortedIndices[start + j]];
                return BuildFdrEntryColumns(chunk, start, libraryById, fileName, fields, proteinBestOf: proteinBestOf,
                    rtTable: rtTable);
            });
        }

        /// <summary>
        /// Assemble one row group's columns from a chunk of
        /// <see cref="FdrEntry"/> rows already in their final output order. Each
        /// entry's <see cref="FdrEntry.ParquetIndex"/> is (re)assigned to its global
        /// row position <paramref name="startIndex"/> + j, matching
        /// <see cref="LoadFdrStubsFromParquet(string)"/>'s read-side "ParquetIndex = row"
        /// convention. Shared by the chunked <see cref="WriteScoresParquet(string,List{FdrEntry},Dictionary{string,string},IReadOnlyDictionary{uint,LibraryEntry},string,bool,PinFeatureSelection,bool,Func{uint,double})"/>
        /// write and the Stage-6 streaming reconciled transfer
        /// (<see cref="StreamReconciledScoresParquet"/>) so both emit byte-identical
        /// row groups.
        /// </summary>
        private static List<ColumnWriter> BuildFdrEntryColumns(IReadOnlyList<FdrEntry> entries,
            int startIndex, IReadOnlyDictionary<uint, LibraryEntry> libraryById, string fileName,
            WriteFields fields, bool writeScoreIndex = false, Func<uint, double> proteinBestOf = null,
            PeakRtTable rtTable = null)
        {
            // When the score_index column is written, each row carries the Stage 4 ordinal it
            // ALREADY has and is not renumbered - the whole point is that the reconciled file
            // stops being positionally tied to its sibling. The renumber below is for the
            // Stage 4 write, where the output position is what the row's index means.
            uint[] scoreIndices = writeScoreIndex ? new uint[entries.Count] : null;
            int count = entries.Count;
            var entryIds = new uint[count];
            var isDecoys = new bool[count];
            var sequences = new string[count];
            var modifiedSequences = new string[count];
            var charges = new byte[count];
            var precursorMzs = new double[count];
            var proteinIds = new string[count];
            var scanNumbers = new uint[count];
            var apexRts = new double[count];
            var startRts = new double[count];
            var endRts = new double[count];
            var boundsAreas = new double[count];
            var boundsSnrs = new double[count];
            var fileNames = new string[count];
            // The blob columns below carry per-entry binary payloads
            // matching Rust pipeline.rs:1620-1645's encoding:
            //   reference_xic_rts          = K×f64 LE   (no count prefix)
            //   reference_xic_intensities  = K×f64 LE
            // Length is recovered on read as bytes / sizeof(element).
            var refXicRts = fields.ReferenceXicRts != null ? new byte[count][] : null;
            var refXicIntensities = fields.ReferenceXicRts != null ? new byte[count][] : null;
            var featureArrays = NewFeatureArrays(fields, count);

            for (int j = 0; j < count; j++)
            {
                var entry = entries[j];
                // Assign ParquetIndex to match the global row position we are
                // about to write. Mirrors LoadFdrStubsFromParquet, which
                // assigns ParquetIndex = row on read. Without this
                // assignment, in-memory entries reach Stage 5
                // ReconciliationPlanner with ParquetIndex = 0 (FdrEntry
                // default), and every entry's per-file CWT lookup (then
                // fileCwt[entry.ParquetIndex], when the candidates were
                // stored here) grabbed the first row's list instead of its
                // own -- the planner then force-integrated almost every entry
                // because the wrong CWT list had no candidate near the
                // expected RT.
                // The HPC chain path was unaffected because its entries
                // are reloaded via LoadFdrStubsFromParquet, which sets
                // ParquetIndex correctly. Found by C# in-memory vs
                // C# HPC-chain strict-rehydration bisection on Stellar
                // (Stage 5 boundary check: .1st-pass.fdr_scores.bin
                // byte-identical but reconciliation.json action shape
                // diverged -- 35K use_cwt actions on HPC side, 814 on
                // in-memory side, total identical).
                if (writeScoreIndex)
                {
                    // Loud, not absorbed. Every row reaching the writer has been numbered -
                    // originals carry their Stage 4 ordinal, gap-fill is assigned past the
                    // source row count as it is emitted. A null here means that numbering was
                    // skipped, and writing any stand-in would persist a score_index pointing at
                    // another row's features: well-formed, undetectable, and wrong.
                    if (!entry.ParquetIndex.HasValue)
                    {
                        throw new InvalidOperationException(string.Format(
                            @"Reconciled parquet write for {0}: row {1} (entry_id {2}) reached the " +
                            @"writer with no score_index assigned.", fileName, j, entry.EntryId));
                    }
                    scoreIndices[j] = entry.ParquetIndex.Value;
                }
                else
                    entry.ParquetIndex = (uint)(startIndex + j);
                entryIds[j] = entry.EntryId;
                isDecoys[j] = entry.IsDecoy;
                charges[j] = entry.Charge;
                scanNumbers[j] = entry.ScanNumber;
                modifiedSequences[j] = entry.ModifiedSequence ?? string.Empty;
                apexRts[j] = entry.ApexRt;
                startRts[j] = entry.StartRt;
                endRts[j] = entry.EndRt;
                boundsAreas[j] = entry.BoundsArea;
                boundsSnrs[j] = entry.BoundsSnr;
                fileNames[j] = fileName ?? string.Empty;
                if (refXicRts != null)
                    refXicRts[j] = ParquetBlobCodec.EncodeF64Blob(entry.ReferenceXicRts);
                if (refXicIntensities != null)
                    refXicIntensities[j] = ParquetBlobCodec.EncodeF64Blob(entry.ReferenceXicIntensities);

                LibraryEntry libEntry = null;
                if (libraryById != null)
                    libraryById.TryGetValue(entry.EntryId, out libEntry);
                if (libEntry != null)
                {
                    sequences[j] = libEntry.Sequence ?? string.Empty;
                    precursorMzs[j] = libEntry.PrecursorMz;
                    proteinIds[j] = libEntry.ProteinIds != null
                        ? string.Join(@";", libEntry.ProteinIds)
                        : null;
                }
                else
                {
                    sequences[j] = string.Empty;
                    precursorMzs[j] = 0.0;
                    proteinIds[j] = null;
                }

                var featureVec = entry.Features;
                int[] slots = fields.Selection.SlotsOf(featureVec);
                if (slots != null)
                {
                    for (int f = 0; f < NUM_PIN_FEATURES; f++)
                    {
                        if (featureArrays[f] != null && slots[f] >= 0)
                            featureArrays[f][j] = Finite(featureVec[slots[f]]);
                    }
                }
                else if (featureVec == null && fields.Score != null && scoreIndices == null &&
                         featureArrays[0] != null)
                {
                    // A stub records the coelution sum alone, and the entry carries it: its
                    // features went to the run's model before the stub was written.
                    featureArrays[0][j] = Finite(entry.CoelutionSum);
                }
                // else: leave zeros (entries without features can't drive Stage 5+).
            }

            var columns = BuildRowGroupColumns(
                entryIds, isDecoys, sequences, modifiedSequences, charges,
                precursorMzs, proteinIds, scanNumbers, apexRts, startRts, endRts,
                boundsAreas, boundsSnrs, fileNames, refXicRts, refXicIntensities,
                fields, featureArrays, scoreIndices, rtTable?.EncodeColumns(entries, startIndex, fields));
            // A stub's scores, last, matching the WriteFields schema order.
            if (fields.Score != null)
            {
                var scores = new double[count];
                var runPrecursorQs = new double[count];
                var runPeptideQs = fields.RunPeptideQ != null ? new double[count] : null;
                for (int j = 0; j < count; j++)
                {
                    scores[j] = entries[j].Score;
                    runPrecursorQs[j] = entries[j].RunPrecursorQvalue;
                    if (runPeptideQs != null)
                        runPeptideQs[j] = entries[j].RunPeptideQvalue;
                }
                columns.Add(Column(fields.Score, scores));
                columns.Add(Column(fields.RunPrecursorQ, runPrecursorQs));
                if (runPeptideQs != null)
                    columns.Add(Column(fields.RunPeptideQ, runPeptideQs));
            }
            if (fields.ProteinBest != null)
            {
                if (proteinBestOf == null)
                    throw new ArgumentNullException(nameof(proteinBestOf));
                var proteinBest = new double[count];
                for (int j = 0; j < count; j++)
                    proteinBest[j] = proteinBestOf(entries[j].EntryId);
                columns.Add(Column(fields.ProteinBest, proteinBest));
            }
            return columns;
        }

        /// <summary>
        /// The order the FdrEntry writer puts <paramref name="entries"/> in, as indices into the
        /// list: ascending (entry_id, charge, scan_number), ties in list order. Row <c>i</c> of
        /// the parquet is <c>entries[RowOrder(entries)[i]]</c>, so a caller that must know each
        /// entry's row BEFORE the write - the stub's own first-pass model, whose scores the
        /// write carries - gets the rows the write will produce.
        /// </summary>
        public static int[] RowOrder(IReadOnlyList<FdrEntry> entries)
        {
            return Enumerable.Range(0, entries.Count)
                .OrderBy(idx => entries[idx].EntryId)
                .ThenBy(idx => entries[idx].Charge)
                .ThenBy(idx => entries[idx].ScanNumber)
                .ToArray();
        }

        /// <summary>
        /// Streams a stub layout parquet's score records - entry_id, the run's own score, the
        /// two run q-values and apex RT - in row order, the records <c>FdrScoresSidecar</c> holds
        /// for a run whose scores live in its stub. False, with nothing handed over, when the file
        /// is missing or carries no scores.
        /// </summary>
        /// <param name="path">The stub scores parquet.</param>
        /// <param name="runPeptideQ">Computes the run peptide q-values of a file that does not
        /// store them, which a first-pass stub does not. No default on purpose: every reader says
        /// where the value comes from, or says it does not read it
        /// (<see cref="StubRunPeptideQ.NOT_READ"/>).</param>
        /// <param name="onRecord">Receives each record.</param>
        public static bool ReadScoreRecords(string path, StubRunPeptideQ runPeptideQ, Action<FdrScoreRecord> onRecord)
        {
            if (onRecord == null)
                throw new ArgumentNullException(nameof(onRecord));
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return false;
            using (var stream = BlockReadStream.OpenRead(path))
            using (var reader = OpenReader(stream))
            {
                var fieldsByName = BuildFieldLookup(reader);
                if (!fieldsByName.ContainsKey(COLUMN_SCORE))
                    return false;
                var rtTable = PeakRtTable.TryLoad(reader, fieldsByName, path);
                var computedRunPeptideQs = ComputeAbsentRunPeptideQs(reader, fieldsByName, path, runPeptideQ);
                int position = 0;
                for (int g = 0; g < reader.RowGroupCount; g++)
                {
                    using (var groupReader = reader.OpenRowGroupReader(g))
                    {
                        var entryIds = ReadColumnByName<uint>(groupReader, fieldsByName, COLUMN_ENTRY_ID);
                        var scores = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_SCORE);
                        var runPrecursorQs = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_RUN_PRECURSOR_Q);
                        var runPeptideQs = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_RUN_PEPTIDE_Q);
                        var apexRts = ReadPeakColumns(groupReader, fieldsByName, rtTable, false, true, false).ApexRts;
                        for (int row = 0; row < entryIds.Length; row++)
                        {
                            double runPeptideQvalue = runPeptideQs != null ? runPeptideQs[row] : RunPeptideQAt(computedRunPeptideQs, position + row);
                            onRecord(new FdrScoreRecord(entryIds[row], scores[row], runPrecursorQs[row], runPeptideQvalue, apexRts[row]));
                        }
                        position += entryIds.Length;
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// The run peptide q-value of every row of a stub that does not store them, in file order;
        /// null for a file that does. One read of the three columns the competition takes, ahead
        /// of the caller's own pass over the file, because a row's value depends on every row.
        /// </summary>
        private static double[] ComputeAbsentRunPeptideQs(SyncParquetReader reader,
            IReadOnlyDictionary<string, DataField> fieldsByName, string path, StubRunPeptideQ runPeptideQ)
        {
            if (fieldsByName.ContainsKey(COLUMN_RUN_PEPTIDE_Q))
                return null;
            if (runPeptideQ == null)
                throw new ArgumentNullException(nameof(runPeptideQ));
            // A reader that does not use the value pays for no second read of the columns.
            if (runPeptideQ.IsNotRead)
                return NO_RUN_PEPTIDE_QS;
            var entryIds = new List<uint>();
            var isDecoys = new List<bool>();
            var scores = new List<double>();
            for (int g = 0; g < reader.RowGroupCount; g++)
            {
                using (var groupReader = reader.OpenRowGroupReader(g))
                {
                    entryIds.AddRange(ReadColumnByName<uint>(groupReader, fieldsByName, COLUMN_ENTRY_ID));
                    isDecoys.AddRange(ReadColumnByName<bool>(groupReader, fieldsByName, COLUMN_IS_DECOY));
                    scores.AddRange(ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_SCORE));
                }
            }
            return runPeptideQ.Compute(path, entryIds.ToArray(), isDecoys.ToArray(), scores.ToArray());
        }

        private static readonly double[] NO_RUN_PEPTIDE_QS = new double[0];

        // NaN for a reader that does not use the value (StubRunPeptideQ.NOT_READ).
        private static double RunPeptideQAt(double[] computed, int row)
        {
            return ReferenceEquals(computed, NO_RUN_PEPTIDE_QS) ? double.NaN : computed[row];
        }

        /// <summary>
        /// Streams a stub scores parquet's protein-best column - each row's entry_id and value - in
        /// row order. False, with nothing handed over, when the file is missing or has no such column.
        /// </summary>
        public static bool ReadProteinBestRows(string path, Action<uint, double> onRow)
        {
            if (onRow == null)
                throw new ArgumentNullException(nameof(onRow));
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return false;
            using (var stream = BlockReadStream.OpenRead(path))
            using (var reader = OpenReader(stream))
            {
                var fieldsByName = BuildFieldLookup(reader);
                if (!fieldsByName.ContainsKey(COLUMN_PROTEIN_BEST))
                    return false;
                for (int g = 0; g < reader.RowGroupCount; g++)
                {
                    using (var groupReader = reader.OpenRowGroupReader(g))
                    {
                        var entryIds = ReadColumnByName<uint>(groupReader, fieldsByName, COLUMN_ENTRY_ID);
                        var values = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_PROTEIN_BEST);
                        for (int row = 0; row < entryIds.Length; row++)
                            onRow(entryIds[row], values[row]);
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// Each row's score of a scores parquet that carries them (a stub, or a reconciled parquet
        /// in the stub layout), by the row's score_index: the stored ordinal where the file has the
        /// column, the row's position where it does not. Null when the file has no scores.
        /// </summary>
        public static Dictionary<uint, double> LoadScoresByScoreIndex(string path)
        {
            return LoadScoresByScoreIndex(path, null);
        }

        /// <summary>
        /// <see cref="LoadScoresByScoreIndex(string)"/>, keeping only the rows whose score_index
        /// <paramref name="keepScoreIndex"/> accepts; null keeps every row.
        /// </summary>
        public static Dictionary<uint, double> LoadScoresByScoreIndex(string path, Func<uint, bool> keepScoreIndex)
        {
            using (var stream = BlockReadStream.OpenRead(path))
            using (var reader = OpenReader(stream))
            {
                var fieldsByName = BuildFieldLookup(reader);
                if (!fieldsByName.ContainsKey(COLUMN_SCORE))
                    return null;
                var scores = keepScoreIndex == null
                    ? new Dictionary<uint, double>(checked((int)(reader.Metadata?.NumRows ?? 0L)))
                    : new Dictionary<uint, double>();
                int position = 0;
                for (int g = 0; g < reader.RowGroupCount; g++)
                {
                    using (var groupReader = reader.OpenRowGroupReader(g))
                    {
                        var scoreIndexCol = ReadColumnByName<uint>(groupReader, fieldsByName, COLUMN_SCORE_INDEX);
                        var scoreCol = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_SCORE);
                        for (int row = 0; row < scoreCol.Length; row++)
                        {
                            uint scoreIndex = scoreIndexCol != null ? scoreIndexCol[row] : (uint)(position + row);
                            if (keepScoreIndex == null || keepScoreIndex(scoreIndex))
                                scores[scoreIndex] = scoreCol[row];
                        }
                        position += scoreCol.Length;
                    }
                }
                return scores;
            }
        }

        /// <summary>True when the scores parquet at <paramref name="path"/> carries scores (a stub layout file).</summary>
        public static bool HasScores(string path)
        {
            return File.Exists(path) && HasColumn(path, COLUMN_SCORE);
        }

        /// <summary>
        /// One row of a stub layout scores parquet (a run's stub, or its reconciled stub): the row's
        /// identity, its score and run q-values, and the scalars that place its peak.
        /// </summary>
        public readonly struct StubScoreRow
        {
            public StubScoreRow(uint entryId, uint scoreIndex, double score, double runPrecursorQvalue,
                double runPeptideQvalue, uint scanNumber, double apexRt, double startRt, double endRt,
                double coelutionSum)
            {
                EntryId = entryId;
                ScoreIndex = scoreIndex;
                Score = score;
                RunPrecursorQvalue = runPrecursorQvalue;
                RunPeptideQvalue = runPeptideQvalue;
                ScanNumber = scanNumber;
                ApexRt = apexRt;
                StartRt = startRt;
                EndRt = endRt;
                CoelutionSum = coelutionSum;
            }

            public uint EntryId { get; }
            /// <summary>The stored ordinal where the file has the column, the row's position where it does not.</summary>
            public uint ScoreIndex { get; }
            public double Score { get; }
            public double RunPrecursorQvalue { get; }
            public double RunPeptideQvalue { get; }
            public uint ScanNumber { get; }
            public double ApexRt { get; }
            public double StartRt { get; }
            public double EndRt { get; }
            public double CoelutionSum { get; }

            /// <summary>
            /// Whether <paramref name="other"/> places the same peak, bit for bit: the scan, the
            /// three retention times and the coelution sum, which are what a stub holds of a
            /// peak. A row the second pass did not re-score is copied from its stub row verbatim.
            /// </summary>
            public bool SamePeakAs(StubScoreRow other)
            {
                return ScanNumber == other.ScanNumber && SameBits(ApexRt, other.ApexRt) &&
                       SameBits(StartRt, other.StartRt) && SameBits(EndRt, other.EndRt) &&
                       SameBits(CoelutionSum, other.CoelutionSum);
            }

            private static bool SameBits(double a, double b)
            {
                return BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);
            }
        }

        /// <summary>
        /// Streams a stub layout scores parquet's rows (<see cref="StubScoreRow"/>) in row order,
        /// keeping only those whose score_index <paramref name="keepScoreIndex"/> accepts (null keeps
        /// every row). <paramref name="rowCount"/> receives the number of rows in the file. False,
        /// with nothing handed over, when the file is missing or carries no scores.
        /// </summary>
        /// <param name="path">The stub scores parquet.</param>
        /// <param name="keepScoreIndex">Accepts the rows to hand over, or null for every row.</param>
        /// <param name="runPeptideQ">Computes the run peptide q-values of a file that does not
        /// store them, as for <see cref="ReadScoreRecords"/>.</param>
        /// <param name="onRow">Receives each kept row.</param>
        /// <param name="rowCount">The number of rows in the file.</param>
        public static bool ReadStubScoreRows(string path, Func<uint, bool> keepScoreIndex,
            StubRunPeptideQ runPeptideQ, Action<StubScoreRow> onRow, out int rowCount)
        {
            if (onRow == null)
                throw new ArgumentNullException(nameof(onRow));
            rowCount = 0;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return false;
            using (var stream = BlockReadStream.OpenRead(path))
            using (var reader = OpenReader(stream))
            {
                var fieldsByName = BuildFieldLookup(reader);
                if (!fieldsByName.ContainsKey(COLUMN_SCORE))
                    return false;
                var rtTable = PeakRtTable.TryLoad(reader, fieldsByName, path);
                var computedRunPeptideQs = ComputeAbsentRunPeptideQs(reader, fieldsByName, path, runPeptideQ);
                int position = 0;
                for (int g = 0; g < reader.RowGroupCount; g++)
                {
                    using (var groupReader = reader.OpenRowGroupReader(g))
                    {
                        var entryIds = ReadColumnByName<uint>(groupReader, fieldsByName, COLUMN_ENTRY_ID);
                        var scoreIndexCol = ReadColumnByName<uint>(groupReader, fieldsByName, COLUMN_SCORE_INDEX);
                        var scores = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_SCORE);
                        var runPrecursorQs = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_RUN_PRECURSOR_Q);
                        var runPeptideQs = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_RUN_PEPTIDE_Q);
                        var peaks = ReadPeakColumns(groupReader, fieldsByName, rtTable, true, true, true);
                        var scans = peaks.Scans;
                        var apexRts = peaks.ApexRts;
                        var startRts = peaks.StartRts;
                        var endRts = peaks.EndRts;
                        var coelutions = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_COELUTION_SUM);
                        for (int row = 0; row < scores.Length; row++)
                        {
                            uint scoreIndex = scoreIndexCol != null ? scoreIndexCol[row] : (uint)(position + row);
                            if (keepScoreIndex != null && !keepScoreIndex(scoreIndex))
                                continue;
                            double runPeptideQvalue = runPeptideQs != null ? runPeptideQs[row] : RunPeptideQAt(computedRunPeptideQs, position + row);
                            onRow(new StubScoreRow(entryIds[row], scoreIndex, scores[row], runPrecursorQs[row],
                                runPeptideQvalue, scans?[row] ?? 0u, apexRts?[row] ?? 0.0, startRts?[row] ?? 0.0,
                                endRts?[row] ?? 0.0, coelutions?[row] ?? 0.0));
                        }
                        position += scores.Length;
                    }
                }
                rowCount = position;
            }
            return true;
        }

        /// <summary>
        /// Assemble one row group's columns in the exact physical order
        /// both <see cref="WriteScoresParquet(string,List{CoelutionScoredEntry},Dictionary{string,string},PinFeatureSelection)"/>
        /// overloads write -- the fixed columns followed by the 21 PIN feature columns. The 14
        /// scalars are always written; the reference XIC pair is null for a run without the
        /// training export, and a null array's column is left out.
        /// Centralizing the order keeps the two overloads identical. Parquet is name-indexed,
        /// so the order is informational for correctness, but it is kept identical to the
        /// prior explicit-call sequence so the within-group column layout is unchanged.
        /// </summary>
        private static List<ColumnWriter> BuildRowGroupColumns(
            uint[] entryIds, bool[] isDecoys, string[] sequences, string[] modifiedSequences,
            byte[] charges, double[] precursorMzs, string[] proteinIds, uint[] scanNumbers,
            double[] apexRts, double[] startRts, double[] endRts, double[] boundsAreas,
            double[] boundsSnrs, string[] fileNames,
            byte[][] refXicRts, byte[][] refXicIntensities,
            WriteFields fields, double[][] featureArrays, uint[] scoreIndices = null,
            List<ColumnWriter> codedPeakColumns = null)
        {
            var columns = new List<ColumnWriter>(18 + NUM_PIN_FEATURES)
            {
                Column(fields.EntryId, entryIds),
                Column(fields.IsDecoy, isDecoys),
                Column(fields.Sequence, sequences),
                Column(fields.ModifiedSequence, modifiedSequences),
                Column(fields.Charge, charges),
                Column(fields.PrecursorMz, precursorMzs),
                Column(fields.ProteinIds, proteinIds),
                Column(fields.ScanNumber, scanNumbers),
                Column(fields.ApexRt, apexRts),
                Column(fields.StartRt, startRts),
                Column(fields.EndRt, endRts),
                Column(fields.BoundsArea, boundsAreas),
                Column(fields.BoundsSnr, boundsSnrs),
                Column(fields.FileName, fileNames),
            };
            // A stub's absent columns, in the order the schema left them out.
            columns.RemoveAll(column => column == null);
            // A coded stub's peak location and table, where the WriteFields schema puts them.
            if (codedPeakColumns != null)
                columns.AddRange(codedPeakColumns);
            if (fields.ReferenceXicRts != null)
            {
                columns.Add(Column(fields.ReferenceXicRts, refXicRts));
                columns.Add(Column(fields.ReferenceXicIntensities, refXicIntensities));
            }
            // Appended before the feature columns, matching the WriteFields schema order.
            if (scoreIndices != null)
                columns.Add(Column(fields.ScoreIndex, scoreIndices));
            for (int f = 0; f < NUM_PIN_FEATURES; f++)
            {
                if (fields.Features[f] != null)
                    columns.Add(Column(fields.Features[f], featureArrays[f]));
            }
            return columns;
        }

        /// <summary>One row group's value array for each recorded feature column, null for the rest.</summary>
        private static double[][] NewFeatureArrays(WriteFields fields, int count)
        {
            var featureArrays = new double[NUM_PIN_FEATURES][];
            for (int f = 0; f < NUM_PIN_FEATURES; f++)
            {
                if (fields.Features[f] != null)
                    featureArrays[f] = new double[count];
            }
            return featureArrays;
        }

        /// <summary>
        /// One column of a row group: encodes and compresses the column into memory, ready to
        /// be appended to the group in schema order. Parquet.Net 6 writes typed memory rather
        /// than a DataColumn it inspects, so a column is the preparation itself.
        /// </summary>
        private delegate Task<PreparedColumn> ColumnWriter(ParquetRowGroupWriter group);

        // Each Column helper returns null for a field the schema left out (a stub's absent columns).
        private static ColumnWriter Column<T>(DataField field, T[] values) where T : struct
        {
            if (field == null)
                return null;
            return group => group.PrepareColumnAsync(field, new ReadOnlyMemory<T>(values), null, null, CancellationToken.None);
        }

        private static ColumnWriter Column(DataField field, string[] values)
        {
            if (field == null)
                return null;
            return group => PrepareNullableColumn(group, field, values, s => s.AsMemory());
        }

        private static ColumnWriter Column(DataField field, byte[][] values)
        {
            return group => PrepareNullableColumn(group, field, values, b => new ReadOnlyMemory<byte>(b));
        }

        /// <summary>
        /// Prepares a column of reference values. PrepareColumnAsync takes the values which are not
        /// null packed together, with a definition level per row saying which rows were null.
        /// </summary>
        private static Task<PreparedColumn> PrepareNullableColumn<TValue, TStorage>(ParquetRowGroupWriter group,
            DataField field, TValue[] values, Func<TValue, TStorage> toStorage)
            where TValue : class where TStorage : struct
        {
            var storageValues = new List<TStorage>(values.Length);
            int[] definitionLevels = null;
            if (field.IsNullable)
            {
                definitionLevels = new int[values.Length];
                for (int i = 0; i < values.Length; i++)
                {
                    if (values[i] == null)
                    {
                        definitionLevels[i] = field.MaxDefinitionLevel - 1;
                    }
                    else
                    {
                        definitionLevels[i] = field.MaxDefinitionLevel;
                        storageValues.Add(toStorage(values[i]));
                    }
                }
            }
            else
            {
                foreach (var value in values)
                    storageValues.Add(toStorage(value));
            }
            return group.PrepareColumnAsync(field, new ReadOnlyMemory<TStorage>(storageValues.ToArray()),
                definitionLevels, null, CancellationToken.None);
        }

        /// <summary>
        /// Write <paramref name="totalRows"/> rows to <paramref name="path"/> as a sequence
        /// of bounded row groups (at most <see cref="MAX_ROWS_PER_ROW_GROUP"/> rows each),
        /// invoking <paramref name="buildChunkColumns"/> to materialize each chunk's
        /// columns just before that group is written and releasing them
        /// after -- so peak residency is one row group's column arrays plus its
        /// Zstd compression buffers, not the whole file's. The chunks are
        /// written in order, so the physical row sequence (and therefore the read-side
        /// ParquetIndex, a running row count) equals a single-group write of the same rows.
        /// Writes to a sibling temp file, then atomically renames into <paramref name="path"/>
        /// (safe NAS writes): the temp lives in the SAME directory as the destination, so the
        /// promote is an in-volume rename rather than a cross-volume copy that could truncate.
        /// The metadata footer is written once. A throttled row-level
        /// <see cref="ProgressReporter"/> covers the whole file so an Astral-scale write
        /// (~2.9M rows) reports percent instead of stalling silently.
        /// </summary>
        private static void WriteChunkedParquet(string path, ParquetSchema schema,
            Dictionary<string, string> metadata, int totalRows,
            Func<int, int, List<ColumnWriter>> buildChunkColumns)
        {
            using (var saver = new SimpleFileSaver(path))
            {
                ProgressReporter.Run(
                    string.Format(OspreyIOResources.ParquetScoreCache_WriteChunkedParquet_Writing__0__precursor_candidate_peaks, totalRows), totalRows, progress =>
                {
                    using var stream = new FileStream(saver.SafeName, FileMode.Create, FileAccess.Write);
                    var writer = RunSync(ParquetWriter.CreateAsync(schema, stream, WriteOptions(schema)));

                    // Set custom metadata if provided
                    if (metadata != null && metadata.Count > 0)
                        writer.CustomMetadata = metadata;

                    // Guard the (test-only) cap to at least 1 so a nonsensical
                    // RowGroupRowCapForTest (0 or negative) can never make the loop
                    // spin forever; production always uses MAX_ROWS_PER_ROW_GROUP.
                    int rowsPerGroup = Math.Max(1, RowGroupRowCapForTest ?? MAX_ROWS_PER_ROW_GROUP);
                    for (int start = 0; start < totalRows; start += rowsPerGroup)
                    {
                        int count = Math.Min(rowsPerGroup, totalRows - start);
                        var columns = buildChunkColumns(start, count);
                        using (var group = writer.CreateRowGroup())
                        {
                            WriteRowGroupColumns(group, columns);
                        }
                        progress.Report(start + count);
                    }
                    // Writes the footer
                    RunSync(writer.DisposeAsync());
                }, string.Empty, ProgressReporter.IO_INTERVAL_SECONDS);
                saver.Commit();
            }
        }

        private static ParquetOptions WriteOptions(ParquetSchema schema)
        {
            var options = new ParquetOptions
            {
                CompressionMethod = CompressionMethod.Zstd,
                // Parquet.Net's default is SmallestSize, Zstd level 19, which is many times
                // slower than the level 3 that Optimal maps to for a few percent smaller file.
                CompressionLevel = CompressionLevel.Optimal,
                // Parquet.Net 6 only dictionary-encodes a column when asked to, and decides by
                // scanning its values; a sample of this many rows rejects a mostly unique column
                // without the full scan
                DictionaryEncodingSampleSize = 10000
            };
            // file_name is one value per file and protein_ids and the sequences repeat across a
            // precursor's candidate peaks, which Parquet.Net 4 dictionary-encoded without being asked
            foreach (var field in schema.GetDataFields().Where(f => f.ClrType == typeof(string)))
                options.ColumnEncodingHints[field.Path.ToString()] = EncodingHint.Dictionary;
            // A stub is most of what a run leaves on disk, and a score's bytes compress better
            // split into streams, which changes no value; a run's reconciled stub has the column
            // and takes the encoding too. Its rows ascend by entry_id, so the ids pack as small
            // deltas, about a sixth of their plain size. That needs the patched Parquet.Net from
            // 6.1.0-osprey4: before it a decoy's id (high bit set) was written as a delta header
            // other Parquet readers refuse.
            if (schema.GetDataFields().Any(f => f.Name == COLUMN_SCORE))
            {
                options.ColumnEncodingHints[COLUMN_SCORE] = EncodingHint.ByteSplitStream;
                options.ColumnEncodingHints[COLUMN_ENTRY_ID] = EncodingHint.DeltaBinaryPacked;
            }
            return options;
        }

        /// <summary>
        /// Write the assembled <paramref name="columns"/> to <paramref name="group"/> in the
        /// <see cref="BuildRowGroupColumns"/> order. Encoding and compressing a column is most
        /// of the cost and touches nothing shared, so the columns are prepared concurrently on
        /// <see cref="ParquetWriteThreads"/> threads and then appended one after another. The
        /// parquet bytes within the group are exactly that order, at any thread count.
        /// </summary>
        private static void WriteRowGroupColumns(ParquetRowGroupWriter group, List<ColumnWriter> columns)
        {
            var prepared = new PreparedColumn[columns.Count];
            try
            {
                ParallelEx.For(0, columns.Count, i => prepared[i] = RunSync(columns[i](group)),
                    maxThreads: ParquetWriteThreads, threadName: @"Parquet column");
                for (int i = 0; i < prepared.Length; i++)
                {
                    // Writing it disposes it
                    var column = prepared[i];
                    prepared[i] = null;
                    RunSync(group.WritePreparedColumnAsync(column, CancellationToken.None));
                }
            }
            finally
            {
                foreach (var column in prepared)
                    column?.Dispose();
            }
        }

        private static int ResolveParquetWriteThreads()
        {
            string raw = ENV_PARQUET_WRITE_THREADS.Value;
            if (!string.IsNullOrEmpty(raw) && int.TryParse(raw, out int n) && n > 0)
                return n;
            return Environment.ProcessorCount;
        }

        /// <summary>
        /// Extract PIN feature values from a CoelutionFeatureSet into the column arrays.
        /// Matches the Rust pin_feature_value() ordering.
        /// </summary>
        private static void ExtractPinFeatures(CoelutionFeatureSet f, double[][] arrays, int row)
        {
            if (f == null)
            {
                for (int i = 0; i < NUM_PIN_FEATURES; i++)
                {
                    if (arrays[i] != null)
                        arrays[i][row] = 0.0;
                }
                return;
            }

            arrays[0][row] = Finite(f.CoelutionSum);
            arrays[1][row] = Finite(f.CoelutionMax);
            arrays[2][row] = Finite(f.NCoelutingFragments);
            arrays[3][row] = Finite(f.PeakApex);
            arrays[4][row] = Finite(f.PeakArea);
            arrays[5][row] = Finite(f.PeakSharpness);
            arrays[6][row] = Finite(f.Xcorr);
            arrays[7][row] = Finite(f.ConsecutiveIons);
            arrays[8][row] = Finite(f.ExplainedIntensity);
            arrays[9][row] = Finite(f.MassAccuracyMean);
            arrays[10][row] = Finite(f.AbsMassAccuracyMean);
            arrays[11][row] = Finite(f.RtDeviation);
            arrays[12][row] = Finite(f.AbsRtDeviation);
            arrays[13][row] = Finite(f.Ms1PrecursorCoelution);
            arrays[14][row] = Finite(f.Ms1IsotopeCosine);
            arrays[15][row] = Finite(f.MedianPolishCosine);
            arrays[16][row] = Finite(f.MedianPolishResidualRatio);
            arrays[17][row] = Finite(f.SgWeightedXcorr);
            arrays[18][row] = Finite(f.SgWeightedCosine);
            arrays[19][row] = Finite(f.MedianPolishMinFragmentR2);
            arrays[20][row] = Finite(f.MedianPolishResidualCorrelation);
        }

        private static double Finite(double v)
        {
            return double.IsNaN(v) || double.IsInfinity(v) ? 0.0 : v;
        }

        // Synchronously bridge an async Parquet.Net call. GetAwaiter().GetResult()
        // rethrows the original exception instead of wrapping it in an
        // AggregateException. This is only safe because these calls run without a
        // captured SynchronizationContext to deadlock on.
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
        /// ParquetReader is only IAsyncDisposable. This holds one so the synchronous readers
        /// here can keep it in a using block, and disposes it the way <see cref="RunSync(ValueTask)"/>
        /// waits on everything else.
        /// </summary>
        private sealed class SyncParquetReader : IDisposable
        {
            private readonly ParquetReader _reader;
            private readonly BlockReadStream _blockStream;

            public SyncParquetReader(ParquetReader reader, Stream stream)
            {
                _reader = reader;
                _blockStream = stream as BlockReadStream;
            }

            public ParquetSchema Schema => _reader.Schema;
            public int RowGroupCount => _reader.RowGroupCount;
            public Dictionary<string, string> CustomMetadata => _reader.CustomMetadata;
            public Parquet.Meta.FileMetaData Metadata => _reader.Metadata;

            public ParquetRowGroupReader OpenRowGroupReader(int index)
            {
                // A block-read stream plans its disk reads from the row group's chunk extents.
                // Without a footer it has none to plan from and reads fixed blocks.
                var metadata = _reader.Metadata;
                if (metadata != null)
                    _blockStream?.BeginRowGroup(metadata.RowGroups[index].Columns);
                return _reader.OpenRowGroupReader(index);
            }

            public void Dispose()
            {
                RunSync(_reader.DisposeAsync());
            }
        }

        private static SyncParquetReader OpenReader(Stream stream)
        {
            return new SyncParquetReader(RunSync(ParquetReader.CreateAsync(stream)), stream);
        }

        // Build a name -> DataField lookup from the reader's actual schema.
        // Parquet.Net requires DataField instances passed to a read to be
        // attached to the schema being read, so we can't reuse the fields
        // of a write schema (see WriteFields).
        private static Dictionary<string, DataField> BuildFieldLookup(SyncParquetReader reader)
        {
            return reader.Schema.GetDataFields().ToDictionary(f => f.Name);
        }

        // Find a column by name, returning null if the column is absent or
        // holds another type, so callers can tolerate partial schemas and
        // columns written at another width the same way the old `as T[]`
        // casts did. Parquet.Net stores strings and blobs as ReadOnlyMemory.
        private static DataField FindColumn(IReadOnlyDictionary<string, DataField> fieldsByName,
            string name, Type clrType)
        {
            if (!fieldsByName.TryGetValue(name, out var field))
                return null;
            bool sameType = field.ClrType == clrType
                || clrType == typeof(ReadOnlyMemory<char>) && field.ClrType == typeof(string)
                || clrType == typeof(ReadOnlyMemory<byte>) && field.ClrType == typeof(byte[]);
            return sameType ? field : null;
        }

        private static int RowCount(ParquetRowGroupReader groupReader)
        {
            return checked((int) groupReader.RowCount);
        }

        // Read a scalar column by name, or null if it is absent, holds another
        // type, or was written nullable: Parquet.Net 4 handed a nullable column
        // back as T?[], which the old T[] cast also turned into null.
        private static T[] ReadColumnByName<T>(ParquetRowGroupReader groupReader,
            IReadOnlyDictionary<string, DataField> fieldsByName, string name)
            where T : struct
        {
            var field = FindColumn(fieldsByName, name, typeof(T));
            if (field == null || field.IsNullable)
                return null;
            var values = new T[RowCount(groupReader)];
            RunSync(groupReader.ReadAsync(field, values.AsMemory()));
            return values;
        }

        /// <summary>
        /// One row group's peak location, whichever way the file holds it: the scan number and
        /// the three retention times of each row. An array is null when it was not asked for, or
        /// when the file has no such column.
        /// </summary>
        private readonly struct PeakColumns
        {
            public PeakColumns(uint[] scans, double[] apexRts, double[] startRts, double[] endRts)
            {
                Scans = scans;
                ApexRts = apexRts;
                StartRts = startRts;
                EndRts = endRts;
            }

            public uint[] Scans { get; }
            public double[] ApexRts { get; }
            public double[] StartRts { get; }
            public double[] EndRts { get; }
        }

        /// <summary>
        /// Reads one row group's peak location: decoded through <paramref name="rtTable"/> for a
        /// stub with coded peaks, from the scan number and retention time columns otherwise.
        /// </summary>
        /// <param name="groupReader">The row group.</param>
        /// <param name="fieldsByName">The file's fields.</param>
        /// <param name="rtTable">The file's retention time table (<see cref="PeakRtTable.TryLoad"/>), null for a file without one.</param>
        /// <param name="scans">Whether the scan numbers are wanted.</param>
        /// <param name="apexRts">Whether the apex retention times are wanted.</param>
        /// <param name="boundaries">Whether the start and end retention times are wanted.</param>
        private static PeakColumns ReadPeakColumns(ParquetRowGroupReader groupReader,
            IReadOnlyDictionary<string, DataField> fieldsByName, PeakRtTable rtTable,
            bool scans, bool apexRts, bool boundaries)
        {
            if (rtTable != null)
                return rtTable.DecodeColumns(groupReader, fieldsByName, scans, apexRts, boundaries);
            // Without the table a coded file's rows would read as scan 0 at time 0.
            if ((scans || apexRts || boundaries) && fieldsByName.ContainsKey(COLUMN_APEX_INDEX))
                throw new InvalidOperationException(@"A stub with coded peak columns was read without its retention time table.");
            return new PeakColumns(
                scans ? ReadColumnByName<uint>(groupReader, fieldsByName, COLUMN_SCAN_NUMBER) : null,
                apexRts ? ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_APEX_RT) : null,
                boundaries ? ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_START_RT) : null,
                boundaries ? ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_END_RT) : null);
        }

        /// <summary>
        /// A run's retention time table, which a first-pass stub codes its peak locations against.
        ///
        /// <para>A scored row's apex, start and end are the retention times of three spectra of
        /// the run, so across a run's millions of rows they take only as many distinct values as
        /// the run has spectra. Stored as doubles they were 17 of a stub row's 58 bytes. The
        /// table lists each distinct retention time once, ascending, with the scan number of the
        /// spectrum where a row has its apex there. A row then holds its apex as an index into the
        /// table, and its boundaries as counts of table rows before and after the apex. Every
        /// value reads back bit for bit.</para>
        ///
        /// <para>The table is written into the stub's own leading rows (two columns that hold 0
        /// after it, <see cref="META_RT_TABLE_ROWS"/> giving its length), so it is committed with
        /// the rows it decodes and no reader that opens only the footer pays for it.</para>
        /// </summary>
        private sealed class PeakRtTable
        {
            private readonly double[] _rts;
            private readonly uint[] _scans;

            private PeakRtTable(double[] rts, uint[] scans)
            {
                _rts = rts;
                _scans = scans;
            }

            /// <summary>The number of distinct retention times.</summary>
            public int Count => _rts.Length;

            /// <summary>
            /// The table of <paramref name="entries"/>, or null when they cannot be coded and the
            /// stub keeps its retention time columns: a peak whose times are not finite and in
            /// order, two scan numbers at one apex time, or more distinct times than rows to hold
            /// the table.
            /// </summary>
            public static PeakRtTable TryBuild(IReadOnlyList<FdrEntry> entries)
            {
                int n = entries.Count;
                if (n > int.MaxValue / 3)
                    return null;
                var all = new double[3 * n];
                for (int i = 0; i < n; i++)
                {
                    var entry = entries[i];
                    // False for a NaN, too.
                    if (!(entry.StartRt <= entry.ApexRt && entry.ApexRt <= entry.EndRt) ||
                        double.IsInfinity(entry.StartRt) || double.IsInfinity(entry.EndRt))
                    {
                        return null;
                    }
                    all[3 * i] = entry.ApexRt;
                    all[3 * i + 1] = entry.StartRt;
                    all[3 * i + 2] = entry.EndRt;
                }
                Array.Sort(all); // Array.Sort OK: doubles alone, where equal values are interchangeable
                int count = 0;
                for (int i = 0; i < all.Length; i++)
                {
                    if (count == 0 || all[i] != all[count - 1])
                        all[count++] = all[i];
                }
                if (count > n)
                    return null;
                var rts = new double[count];
                Array.Copy(all, rts, count);
                var table = new PeakRtTable(rts, new uint[count]);
                var apexSeen = new bool[count];
                foreach (var entry in entries)
                {
                    // Equal values with different bits (a zero of either sign) would not read back.
                    if (!table.Holds(entry.ApexRt, out int apex) || !table.Holds(entry.StartRt, out _) ||
                        !table.Holds(entry.EndRt, out _))
                    {
                        return null;
                    }
                    if (apexSeen[apex] && table._scans[apex] != entry.ScanNumber)
                        return null;
                    apexSeen[apex] = true;
                    table._scans[apex] = entry.ScanNumber;
                }
                return table;
            }

            /// <summary>
            /// The table of a stub with coded peaks, read from its leading rows; null for a file
            /// that holds its scan numbers and retention times as columns.
            /// </summary>
            public static PeakRtTable TryLoad(SyncParquetReader reader,
                IReadOnlyDictionary<string, DataField> fieldsByName, string path)
            {
                if (!fieldsByName.ContainsKey(COLUMN_APEX_INDEX))
                    return null;
                if (!reader.CustomMetadata.TryGetValue(META_RT_TABLE_ROWS, out string text) ||
                    !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int count))
                {
                    // Exception text for internal diagnostics, not displayed to user
                    throw new InvalidOperationException(string.Format(
                        @"{0} has coded peak columns and no retention time table size ({1}).", path, META_RT_TABLE_ROWS));
                }
                var rts = new double[count];
                var scans = new uint[count];
                int filled = 0;
                for (int g = 0; g < reader.RowGroupCount && filled < count; g++)
                {
                    using (var groupReader = reader.OpenRowGroupReader(g))
                    {
                        var rtCol = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_RT_TABLE_RT);
                        var scanCol = ReadColumnByName<uint>(groupReader, fieldsByName, COLUMN_RT_TABLE_SCAN);
                        if (rtCol == null || scanCol == null)
                            break;
                        int take = Math.Min(rtCol.Length, count - filled);
                        Array.Copy(rtCol, 0, rts, filled, take);
                        Array.Copy(scanCol, 0, scans, filled, take);
                        filled += take;
                    }
                }
                if (filled < count)
                {
                    // Exception text for internal diagnostics, not displayed to user
                    throw new InvalidOperationException(string.Format(
                        @"{0} holds {1} of the {2} rows of its retention time table.", path, filled, count));
                }
                return new PeakRtTable(rts, scans);
            }

            /// <summary>
            /// One row group's coded columns for <paramref name="entries"/>, whose first row is the
            /// file's row <paramref name="startIndex"/>, in the <see cref="WriteFields"/> order:
            /// the three peak columns, then the share of the table that falls in these rows.
            /// </summary>
            public List<ColumnWriter> EncodeColumns(IReadOnlyList<FdrEntry> entries, int startIndex, WriteFields fields)
            {
                int count = entries.Count;
                var apexIndices = new uint[count];
                var startSpans = new uint[count];
                var endSpans = new uint[count];
                var tableRts = new double[count];
                var tableScans = new uint[count];
                for (int j = 0; j < count; j++)
                {
                    var entry = entries[j];
                    Holds(entry.ApexRt, out int apex);
                    Holds(entry.StartRt, out int start);
                    Holds(entry.EndRt, out int end);
                    apexIndices[j] = (uint)apex;
                    startSpans[j] = (uint)(apex - start);
                    endSpans[j] = (uint)(end - apex);
                    int tableRow = startIndex + j;
                    if (tableRow < _rts.Length)
                    {
                        tableRts[j] = _rts[tableRow];
                        tableScans[j] = _scans[tableRow];
                    }
                }
                return new List<ColumnWriter>
                {
                    Column(fields.ApexIndex, apexIndices),
                    Column(fields.StartSpan, startSpans),
                    Column(fields.EndSpan, endSpans),
                    Column(fields.RtTableRt, tableRts),
                    Column(fields.RtTableScan, tableScans),
                };
            }

            /// <summary>One row group's peak location, decoded; see <see cref="ReadPeakColumns"/>.</summary>
            public PeakColumns DecodeColumns(ParquetRowGroupReader groupReader,
                IReadOnlyDictionary<string, DataField> fieldsByName, bool scans, bool apexRts, bool boundaries)
            {
                if (!scans && !apexRts && !boundaries)
                    return default;
                var apexIndices = ReadColumnByName<uint>(groupReader, fieldsByName, COLUMN_APEX_INDEX);
                if (apexIndices == null)
                    throw new InvalidOperationException(@"A stub with coded peak columns has no readable apex_index column.");
                int count = apexIndices.Length;
                var scanCol = scans ? new uint[count] : null;
                var apexCol = apexRts ? new double[count] : null;
                double[] startCol = null;
                double[] endCol = null;
                uint[] startSpans = null;
                uint[] endSpans = null;
                if (boundaries)
                {
                    startSpans = ReadColumnByName<uint>(groupReader, fieldsByName, COLUMN_START_SPAN);
                    endSpans = ReadColumnByName<uint>(groupReader, fieldsByName, COLUMN_END_SPAN);
                    if (startSpans == null || endSpans == null)
                        throw new InvalidOperationException(@"A stub with coded peak columns has no readable start_span and end_span columns.");
                    startCol = new double[count];
                    endCol = new double[count];
                }
                for (int row = 0; row < count; row++)
                {
                    uint apex = apexIndices[row];
                    if (apex >= _rts.Length || boundaries && (startSpans[row] > apex || endSpans[row] >= _rts.Length - apex))
                    {
                        throw new InvalidOperationException(string.Format(
                            @"A stub's coded peak at row {0} of a row group points outside its retention time table of {1} rows.",
                            row, _rts.Length));
                    }
                    if (scanCol != null)
                        scanCol[row] = _scans[apex];
                    if (apexCol != null)
                        apexCol[row] = _rts[apex];
                    if (boundaries)
                    {
                        startCol[row] = _rts[apex - startSpans[row]];
                        endCol[row] = _rts[apex + endSpans[row]];
                    }
                }
                return new PeakColumns(scanCol, apexCol, startCol, endCol);
            }

            /// <summary>Whether the table holds <paramref name="rt"/>, bit for bit, and where.</summary>
            private bool Holds(double rt, out int index)
            {
                index = Array.BinarySearch(_rts, rt);
                return index >= 0 && BitConverter.DoubleToInt64Bits(_rts[index]) == BitConverter.DoubleToInt64Bits(rt);
            }
        }

        private static string[] ReadStringColumnByName(ParquetRowGroupReader groupReader,
            IReadOnlyDictionary<string, DataField> fieldsByName, string name)
        {
            var field = FindColumn(fieldsByName, name, typeof(ReadOnlyMemory<char>));
            if (field == null)
                return null;
            var values = new string[RowCount(groupReader)];
            RunSync(groupReader.ReadAsync(field, values.AsMemory()));
            return values;
        }

        private static byte[][] ReadBlobColumnByName(ParquetRowGroupReader groupReader,
            IReadOnlyDictionary<string, DataField> fieldsByName, string name)
        {
            var field = FindColumn(fieldsByName, name, typeof(ReadOnlyMemory<byte>));
            if (field == null)
                return null;
            var values = new byte[RowCount(groupReader)][];
            RunSync(groupReader.ReadAsync(field, values.AsMemory()));
            return values;
        }

        /// <summary>
        /// One row's charge, REFUSING a zero. A precursor charge is always at least 1, so a zero
        /// here is never a real value - it is either a <c>charge</c> column that could not be
        /// read (<see cref="ReadColumnByName"/> answers null for a field it cannot find, which is
        /// indistinguishable from an absent one) or a column that was written corrupt.
        ///
        /// <para>Both used to be swallowed: the call sites substituted <c>(byte)0</c> and carried
        /// on. That is the worst available outcome, because charge is part of the
        /// <c>(entry_id, charge, scan_number)</c> identity - a zeroed charge does not merely lose
        /// a field, it makes the row fail identity matching downstream, so it is silently DROPPED
        /// from the reported pool. No error, no warning, just fewer precursors.</para>
        ///
        /// <para>A concrete instance: until 2026-09-17 the parallel parquet writer returned its
        /// widening buffer to the ArrayPool before encoding from it, so roughly one write in a
        /// thousand emitted a zeroed <c>charge</c>. It was found only because it happened to trip
        /// an equality assertion in a unit test, and it had been dismissed as an intermittent
        /// failure before that. A guard here would have named it the first time a file was read.
        /// Files written in that window can still be on disk; failing them loudly is the point.</para>
        /// </summary>
        private static byte RequireCharge(byte[] chargeCol, int rowGroup, int row, uint entryId, string path)
        {
            byte charge = chargeCol == null ? (byte)0 : chargeCol[row];
            if (charge != 0)
                return charge;
            // Charge is part of the row's identity, so reading on would silently drop precursors
            // rather than report a wrong number. Parquet written before 2026-09-17 can carry a zero
            // charge from a write race in the parallel column writer, fixed in that release.
            string rewriteTask = RewriteTaskText(path);
            throw new InvalidDataException(string.Format(
                OspreyIOResources.ParquetScoreCache_RequireCharge__0__is_corrupt__row__1___entry_id__2___has_a_charge_of_0__which_is_not_a_possible_,
                path, row, entryId, COLUMN_ENTRY_ID, rewriteTask, rowGroup));
        }

        /// <summary>
        /// <see cref="RequireCharge"/> over a row group whose charges are taken from the library
        /// (OSPREY_STUB_IDENTITY=1). The library's charge is the right one, but a zero in the
        /// file still marks a file from the write race, and the walks that take charges from
        /// the library are the first to read it - left unchecked, the file would pass Stages 5
        /// and 6 and fail hours later with a remedy that cannot work. One byte column, but not
        /// inside the span the identity walk otherwise reads, so it costs a seek per row group
        /// on a spinning disk: callers check a file once per process (<see cref="_chargesChecked"/>).
        /// </summary>
        private static void RequireFileCharges(ParquetRowGroupReader groupReader,
            IReadOnlyDictionary<string, DataField> fieldsByName, uint[] entryIdCol, int rowGroup, string path)
        {
            var chargeCol = ReadColumnByName<byte>(groupReader, fieldsByName, COLUMN_CHARGE);
            for (int row = 0; row < entryIdCol.Length; row++)
                RequireCharge(chargeCol, rowGroup, row, entryIdCol[row], path);
        }

        #endregion

        #region Load FDR Stubs

        /// <summary>
        /// Load only the columns needed for FDR stubs from a Parquet cache.
        /// Reads: entry_id, is_decoy, charge, scan_number, apex_rt, start_rt, end_rt,
        /// fragment_coelution_sum, bounds_area, modified_sequence.
        /// Sets parquet_index = row index. <c>bounds_area</c> feeds the training export
        /// (<c>TrainingEvidence</c>), which reads the features checkpoint; a stub has no such
        /// column and its rows read 0. The blib no longer carries it, since the <c>Osprey*</c>
        /// tables were dropped (2026-10-15).
        /// </summary>
        public static List<FdrEntry> LoadFdrStubsFromParquet(string path)
        {
            return LoadFdrStubsFromParquet(path, null);
        }

        /// <summary>
        /// As <see cref="LoadFdrStubsFromParquet(string)"/>, but keeping only the rows
        /// <paramref name="keepEntry"/> accepts, tested against each row's <c>entry_id</c>
        /// as it is decoded.
        ///
        /// <para>The gate belongs HERE rather than in a caller's post-load filter because
        /// the discarded rows are the majority: a Stage 7 survivor load keeps ~533 K of
        /// ~2.99 M stubs per file at 257 CHS files, so building the full list first
        /// allocates 5.6x what survives it (issue #4486).</para>
        ///
        /// <para><see cref="FdrEntry.ParquetIndex"/> stays the row's index in the FILE, not
        /// its index in the returned list. It addresses that file's feature rows
        /// (<c>PercolatorScorer.ResolveFeatureRow</c> indexes them directly) and is the
        /// terminal tie-break of <see cref="FdrEntry.CANONICAL_ORDER"/>, so renumbering it
        /// densely would both mis-resolve features and reorder the sort.</para>
        /// </summary>
        public static List<FdrEntry> LoadFdrStubsFromParquet(string path, Func<uint, bool> keepEntry)
        {
            return LoadFdrStubsFromParquet(path, keepEntry, null);
        }

        /// <summary>
        /// <see cref="LoadFdrStubsFromParquet(string,Func{uint,bool})"/>, canonicalizing each
        /// stub's <c>ModifiedSequence</c> through <paramref name="sequencePool"/>.
        ///
        /// <para>The parquet reader hands out a FRESH string per row, so a buffer spanning many
        /// files holds one string object per observation where there are orders of magnitude
        /// fewer distinct sequences. At 137 M survivors that is ~72 B each - about 9.9 GB of the
        /// Stage 7 pool's 274 B/entry, for values that are already shared (#4486).</para>
        ///
        /// <para>The pool must be the one SEEDED FROM THE LIBRARY, not a fresh one. Every
        /// value in this column was written from a <c>LibraryEntry.ModifiedSequence</c>
        /// (<c>CoelutionScorer</c> copies it onto the entry it scores), so a seeded pool
        /// returns the library's own instance and the rows cost no strings at all. A pool of
        /// its own would instead elect the first parquet instance as canonical and leave the
        /// run holding TWO sets - the library's and the sidecars' - which is more memory than
        /// interning saves, not less.</para>
        ///
        /// <para>Null pool leaves the values exactly as read. A pool passed here must be
        /// FROZEN (<see cref="LibraryStringInterner.Freeze"/>) if any caller loads files
        /// concurrently, which Stage 6 does.</para>
        /// </summary>
        public static List<FdrEntry> LoadFdrStubsFromParquet(string path, Func<uint, bool> keepEntry,
            LibraryStringInterner sequencePool)
        {
            return LoadFdrStubsFromParquet(path, keepEntry, sequencePool, null);
        }

        /// <summary>
        /// <see cref="LoadFdrStubsFromParquet(string, Func{uint, bool}, LibraryStringInterner)"/>,
        /// optionally taking each row's charge, decoy flag and peptide from the library entry its
        /// entry_id names instead of decoding them (OSPREY_STUB_IDENTITY=1). A row group with any
        /// row the library does not hold reads them from the file as before.
        /// </summary>
        public static List<FdrEntry> LoadFdrStubsFromParquet(string path, Func<uint, bool> keepEntry,
            LibraryStringInterner sequencePool, LibraryIdentity identity)
        {
            int identityMode = identity != null ? OspreyEnvironment.StubIdentity : 0;
            bool fromLibrary = identityMode == 1;
            bool verifyIdentity = identityMode == 2;
            bool checkCharges = fromLibrary && !_chargesChecked.ContainsKey(path);
            var stubs = new List<FdrEntry>();
            // Counted separately from stubs.Count, which no longer tracks it once rows are
            // dropped. Advanced only for rows actually decoded, so a row group skipped below
            // for missing columns contributes nothing - the same indices the unfiltered load
            // produced.
            uint rowIndex = 0;

            using (var stream = BlockReadStream.OpenRead(path))
            using (var reader = OpenReader(stream))
            {
                var fieldsByName = BuildFieldLookup(reader);
                // A file with no is_decoy column skips every row group below; read it the
                // ordinary way so it skips them the same way.
                if (!fieldsByName.ContainsKey(COLUMN_IS_DECOY))
                    fromLibrary = false;
                var rtTable = PeakRtTable.TryLoad(reader, fieldsByName, path);
                for (int g = 0; g < reader.RowGroupCount; g++)
                {
                    using (var groupReader = reader.OpenRowGroupReader(g))
                    {
                        var entryIdCol = ReadColumnByName<uint>(groupReader, fieldsByName, COLUMN_ENTRY_ID);
                        bool groupFromLibrary = fromLibrary && entryIdCol != null && AllInLibrary(entryIdCol, identity);
                        bool[] isDecoyCol;
                        byte[] chargeCol;
                        string[] modseqCol;
                        if (groupFromLibrary)
                        {
                            // Charge, decoy flag and peptide come from the library entry each
                            // entry_id names, exactly as the file would give them.
                            if (checkCharges)
                                RequireFileCharges(groupReader, fieldsByName, entryIdCol, g, path);
                            isDecoyCol = new bool[entryIdCol.Length];
                            chargeCol = new byte[entryIdCol.Length];
                            modseqCol = new string[entryIdCol.Length];
                            for (int row = 0; row < entryIdCol.Length; row++)
                            {
                                var entry = identity.Find(entryIdCol[row]);
                                isDecoyCol[row] = (entryIdCol[row] & LibraryEntry.DECOY_ID_BIT) != 0;
                                chargeCol[row] = entry.Charge;
                                modseqCol[row] = entry.ModifiedSequence ?? string.Empty;
                            }
                        }
                        else
                        {
                            isDecoyCol = ReadColumnByName<bool>(groupReader, fieldsByName, COLUMN_IS_DECOY);
                            chargeCol = ReadColumnByName<byte>(groupReader, fieldsByName, COLUMN_CHARGE);
                            modseqCol = ReadStringColumnByName(groupReader, fieldsByName, COLUMN_MODIFIED_SEQUENCE);
                            RequireLibraryForStub(reader, modseqCol, path);
                            if (verifyIdentity && entryIdCol != null && isDecoyCol != null)
                                VerifyLibraryIdentity(path, g, entryIdCol, isDecoyCol, chargeCol, modseqCol, identity);
                        }
                        var peaks = ReadPeakColumns(groupReader, fieldsByName, rtTable, true, true, true);
                        var scanCol = peaks.Scans;
                        var apexCol = peaks.ApexRts;
                        var startCol = peaks.StartRts;
                        var endCol = peaks.EndRts;
                        var coelutionCol = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_COELUTION_SUM);
                        var boundsAreaCol = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_BOUNDS_AREA);
                        // Null on a .scores.parquet and on any pre-#4486 reconciled parquet,
                        // where the row's own position IS its Stage 4 ordinal because the file
                        // is row-parallel with its sibling by construction. Non-null on a
                        // subsetted reconciled parquet, where position means nothing and only
                        // this column can say which Stage 4 row each row came from.
                        var scoreIndexCol = ReadColumnByName<uint>(groupReader, fieldsByName, COLUMN_SCORE_INDEX);

                        if (entryIdCol == null || isDecoyCol == null)
                            continue;

                        int rowCount = entryIdCol.Length;
                        for (int row = 0; row < rowCount; row++)
                        {
                            uint parquetIndex = scoreIndexCol != null ? scoreIndexCol[row] : rowIndex;
                            rowIndex++;
                            if (keepEntry != null && !keepEntry(entryIdCol[row]))
                                continue;
                            stubs.Add(new FdrEntry
                            {
                                EntryId = entryIdCol[row],
                                ParquetIndex = parquetIndex,
                                IsDecoy = isDecoyCol[row],
                                Charge = RequireCharge(chargeCol, g, row, entryIdCol[row], path),
                                ScanNumber = scanCol != null ? scanCol[row] : 0u,
                                ApexRt = apexCol != null ? apexCol[row] : 0.0,
                                StartRt = startCol != null ? startCol[row] : 0.0,
                                EndRt = endCol != null ? endCol[row] : 0.0,
                                CoelutionSum = coelutionCol != null ? coelutionCol[row] : 0.0,
                                BoundsArea = boundsAreaCol != null ? boundsAreaCol[row] : 0.0,
                                ModifiedSequence = LibraryStringInterner.Canonicalize(sequencePool,
                                    modseqCol != null ? modseqCol[row] : string.Empty),
                            });
                        }
                    }
                }
            }
            // Only after a walk that reached the end: a file that threw was not checked.
            if (checkCharges)
                _chargesChecked.TryAdd(path, true);

            return stubs;
        }

        /// <summary>
        /// Streams the scalar stub columns of a <c>.scores.parquet</c> without allocating a
        /// single <see cref="FdrEntry"/>. Reads exactly the six columns the first-pass score
        /// pass needs -- entry_id, charge, is_decoy, coelution_sum, modified_sequence and
        /// apex_rt -- and invokes <paramref name="onRow"/> once per row in the
        /// same order as <see cref="LoadFdrStubsFromParquet(string)"/>, applying the identical
        /// "skip this row group when entry_id/is_decoy are absent" rule. The caller's
        /// running row count therefore equals that method's <c>ParquetIndex</c>.
        ///
        /// <para><c>apex_rt</c> is the sixth column and the only OPTIONAL one: it is read so the
        /// per-file <c>.1st-pass.fdr_scores.bin</c> can carry it (format v7, issue #4522), and it
        /// rides this read rather than getting one of its own - the model-diagnostics
        /// co-assignment panel used to open every <c>.scores.parquet</c> a second time for
        /// exactly this column. <paramref name="columns"/> has no default ON PURPOSE: every call
        /// site states whether it consumes the value, so a caller that wants it and forgets to
        /// ask fails to COMPILE rather than receiving NaN for every row. A file whose parquet
        /// genuinely predates the column also yields <c>double.NaN</c> - the two cases are
        /// indistinguishable here, which is precisely why asking is mandatory.</para>
        ///
        /// Exists because rematerializing the whole 191M-row stub buffer just to convert it
        /// into 32 B projection rows cost ~53 GB on an 82-file Astral run. Osprey.IO must
        /// not depend on Osprey.FDR, so the projection row is assembled by the caller from
        /// these scalars rather than returned from here.
        /// </summary>
        public static void ReadFdrStubScalars(string path,
            Action<uint, byte, bool, double, string, double> onRow, StubColumns columns)
        {
            ReadFdrStubScalars(path, onRow, columns, null);
        }

        /// <summary>
        /// <see cref="ReadFdrStubScalars(string, Action{uint, byte, bool, double, string, double}, StubColumns)"/>,
        /// optionally taking each row's charge, decoy flag and peptide from the library entry its
        /// entry_id names instead of decoding them from the file (OSPREY_STUB_IDENTITY). A row
        /// group with any row the library does not hold reads them from the file as before.
        /// </summary>
        public static void ReadFdrStubScalars(string path,
            Action<uint, byte, bool, double, string, double> onRow, StubColumns columns,
            LibraryIdentity identity)
        {
            if (onRow == null)
                throw new ArgumentNullException(nameof(onRow));
            bool wantApexRt = (columns & StubColumns.ApexRt) != 0;
            bool wantCoelution = (columns & StubColumns.SkipCoelutionSum) == 0;
            int identityMode = identity != null ? OspreyEnvironment.StubIdentity : 0;

            using (var stream = BlockReadStream.OpenRead(path))
            using (var reader = OpenReader(stream))
            {
                var fieldsByName = BuildFieldLookup(reader);
                // A file with no is_decoy column skips every row group below, so it is read the
                // ordinary way and skips them the same way.
                if (!fieldsByName.ContainsKey(COLUMN_IS_DECOY))
                    identityMode = 0;
                bool checkCharges = identityMode == 1 && !_chargesChecked.ContainsKey(path);
                var rtTable = wantApexRt ? PeakRtTable.TryLoad(reader, fieldsByName, path) : null;
                for (int g = 0; g < reader.RowGroupCount; g++)
                {
                    using (var groupReader = reader.OpenRowGroupReader(g))
                    {
                        var entryIdCol = ReadColumnByName<uint>(groupReader, fieldsByName, COLUMN_ENTRY_ID);
                        if (identityMode == 1 && identity != null && entryIdCol != null &&
                            AllInLibrary(entryIdCol, identity))
                        {
                            if (checkCharges)
                                RequireFileCharges(groupReader, fieldsByName, entryIdCol, g, path);
                            var coelution = wantCoelution
                                ? ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_COELUTION_SUM)
                                : null;
                            var apexRt = ReadPeakColumns(groupReader, fieldsByName, rtTable, false, wantApexRt, false).ApexRts;
                            for (int row = 0; row < entryIdCol.Length; row++)
                            {
                                uint entryId = entryIdCol[row];
                                var entry = identity.Find(entryId);
                                onRow(entryId, entry.Charge, (entryId & LibraryEntry.DECOY_ID_BIT) != 0,
                                    coelution != null ? coelution[row] : 0.0,
                                    entry.ModifiedSequence ?? string.Empty,
                                    apexRt != null ? apexRt[row] : double.NaN);
                            }
                            // One count per row group, as below: see RowProgress.
                            RowProgress.Report(entryIdCol.Length);
                            continue;
                        }
                        var isDecoyCol = ReadColumnByName<bool>(groupReader, fieldsByName, COLUMN_IS_DECOY);
                        var chargeCol = ReadColumnByName<byte>(groupReader, fieldsByName, COLUMN_CHARGE);
                        var modseqCol = ReadStringColumnByName(groupReader, fieldsByName, COLUMN_MODIFIED_SEQUENCE);
                        RequireLibraryForStub(reader, modseqCol, path);
                        var coelutionCol = wantCoelution
                            ? ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_COELUTION_SUM)
                            : null;
                        // Decoded only when the caller says it consumes the value. The parquet is
                        // Zstd-compressed, so a column is not 8 bytes per row of IO - it is a
                        // decompress, a page decode and a fresh large-object array per row group.
                        // Measured on the 446-run cohort: one column is ~7% of the whole pass, and
                        // three of the four passes that walk these scalars never look at apex RT.
                        var apexRtCol = ReadPeakColumns(groupReader, fieldsByName, rtTable, false, wantApexRt, false).ApexRts;

                        if (entryIdCol == null || isDecoyCol == null)
                            continue;

                        int rowCount = entryIdCol.Length;
                        if (identityMode == 2)
                            VerifyLibraryIdentity(path, g, entryIdCol, isDecoyCol, chargeCol, modseqCol, identity);
                        for (int row = 0; row < rowCount; row++)
                        {
                            onRow(
                                entryIdCol[row],
                                RequireCharge(chargeCol, g, row, entryIdCol[row], path),
                                isDecoyCol[row],
                                coelutionCol != null ? coelutionCol[row] : 0.0,
                                modseqCol != null ? modseqCol[row] : string.Empty,
                                // NaN, not 0.0, for a parquet with no apex_rt column: 0.0 is a
                                // retention time a reader cannot tell from a measured one, and
                                // this value's only consumer computes RT DIFFERENCES between
                                // precursors. A pair of fabricated zeros would read as a perfect
                                // co-elution rather than as missing data.
                                apexRtCol != null ? apexRtCol[row] : double.NaN);
                        }
                        RowProgress.Report(rowCount);
                    }
                }
                // Only after a walk that reached the end: a file that threw was not checked.
                if (checkCharges)
                    _chargesChecked.TryAdd(path, true);
            }
        }

        private static bool AllInLibrary(uint[] entryIds, LibraryIdentity identity)
        {
            foreach (uint entryId in entryIds)
            {
                if (identity.Find(entryId) == null)
                    return false;
            }
            return true;
        }

        // OSPREY_STUB_IDENTITY=2: proves the library and the file agree, row by row, before the
        // library is trusted in their place. Diagnostic text, not user-facing.
        private static void VerifyLibraryIdentity(string path, int g, uint[] entryIds, bool[] isDecoys,
            byte[] charges, string[] modseqs, LibraryIdentity identity)
        {
            for (int row = 0; row < entryIds.Length; row++)
            {
                uint entryId = entryIds[row];
                var entry = identity.Find(entryId);
                if (entry == null)
                    continue;
                bool decoy = (entryId & LibraryEntry.DECOY_ID_BIT) != 0;
                string fileModseq = modseqs != null ? modseqs[row] ?? string.Empty : string.Empty;
                byte fileCharge = charges != null ? charges[row] : (byte)0;
                // A zero charge is a damaged file, not a disagreement: RequireCharge reports it
                // with the remedy, so leave it to that.
                if (fileCharge == 0)
                    continue;
                if (decoy != isDecoys[row] || entry.Charge != fileCharge ||
                    !string.Equals(entry.ModifiedSequence ?? string.Empty, fileModseq, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                        @"OSPREY_STUB_IDENTITY=2: {0} row group {1} row {2} entry_id {3}: file (decoy {4}, charge {5}, [{6}]) differs from library (decoy {7}, charge {8}, [{9}])",
                        path, g, row, entryId, isDecoys[row], fileCharge, fileModseq, decoy, entry.Charge,
                        entry.ModifiedSequence));
                }
            }
        }

        /// <summary>
        /// The two things a resume rehydrate needs from a scores parquet, in ONE open: does it
        /// carry the PIN feature schema, and how many rows does it declare.
        ///
        /// <para>Both come from the footer - no column is read and no value is decoded - and
        /// they are returned together because the caller needs both and opening the file twice
        /// to answer them separately is the whole cost at cohort scale. 446 files is 446 opens,
        /// not 892.</para>
        ///
        /// <para>The row count is a DECLARED count, not a scan. It exists so a caller can log
        /// the cohort size and answer "are there any rows at all" without paying the
        /// 1,342,686,095-row scalar scan that used to produce the same number.</para>
        ///
        /// <para><b>The schema test covers the columns that make the declared count TRUSTWORTHY,
        /// not just the feature schema.</b> <see cref="ReadFdrStubScalars(string, Action{uint, byte, bool, double, string, double}, StubColumns, LibraryIdentity)"/> skips a row group
        /// whose <c>entry_id</c> or <c>is_decoy</c> comes back null, and because the lookup is
        /// over the file-level schema that is all-or-nothing per file: such a parquet declares N
        /// rows in its footer and yields 0 on a read. While the count came from a scan the two
        /// could not disagree; taking it from the footer makes them independent, so this probe
        /// has to reject the shape that separates them. Otherwise the mismatch surfaces at the
        /// END of the Stage 5 score pass as an inconsistent-row-count fault, hours later and
        /// naming the count rather than the missing column.</para>
        /// </summary>
        public static (bool HasPinFeatures, long RowCount) ProbeResumeSchemaAndRows(string path)
        {
            if (!File.Exists(path))
                return (false, 0L);
            using (var stream = BlockReadStream.OpenRead(path))
            using (var reader = OpenReader(stream))
            {
                var fieldsByName = BuildFieldLookup(reader);
                bool readable = fieldsByName.ContainsKey(PIN_FEATURE_NAMES[0]) &&
                                fieldsByName.ContainsKey(COLUMN_ENTRY_ID) &&
                                fieldsByName.ContainsKey(COLUMN_IS_DECOY);
                return (readable, reader.Metadata?.NumRows ?? 0L);
            }
        }

        /// <summary>
        /// Footer-only check that a scores parquet carries the PIN feature columns,
        /// reading the schema WITHOUT decoding any column data. The lean resume /
        /// HPC-merge paths stream only the scalar stub columns
        /// (<see cref="ReadFdrStubScalars(string, Action{uint, byte, bool, double, string, double}, StubColumns, LibraryIdentity)"/>) and never materialize the 21-float
        /// feature vectors, so they lose the fat path's implicit
        /// <c>features.Count == stubs.Count</c> corruption guard (which throws when
        /// <see cref="LoadPinFeaturesFromParquet"/> yields zero rows because the
        /// feature schema is absent). This restores an equivalent fail-fast up front
        /// without paying the feature-load memory the lean path exists to avoid.
        /// Presence of the first PIN feature column is decisive: parquet keeps every
        /// column in a row group the same length, so a present column has the stub
        /// row count, and an absent one is exactly the desync the fat path rejected.
        /// </summary>
        public static bool HasPinFeatureColumns(string path)
        {
            return HasColumn(path, PIN_FEATURE_NAMES[0]);
        }

        #endregion

        #region Load PIN Features

        /// <summary>
        /// Load FdrEntry stubs + 21-feature PIN vectors from a Parquet cache, joined per
        /// row. Returns <see cref="FdrEntry"/> objects with <see cref="FdrEntry.Features"/>
        /// populated, ready to feed into the Phase 3 reconciled parquet write-back step.
        ///
        /// Equivalent to calling <see cref="LoadFdrStubsFromParquet(string)"/> and
        /// <see cref="LoadPinFeaturesFromParquet"/> separately and
        /// zipping them by row index - but does it in a single parquet
        /// open. Decodes the reference XIC blob columns (<c>reference_xic_rts</c>,
        /// <c>reference_xic_intensities</c>) and the <c>bounds_area</c> /
        /// <c>bounds_snr</c> scalars onto the matching <see cref="FdrEntry"/>
        /// fields. An older file's <c>cwt_candidates</c> column is not read.
        /// </summary>
        /// <param name="path">The <c>.scores.parquet</c> / <c>.scores-reconciled.parquet</c> to read.</param>
        /// <param name="features">The search's features: the recorded columns are read.</param>
        /// <param name="scalarsOnly">Skip the 21 PIN feature columns and the binary blob
        /// columns (<c>reference_xic_*</c>), leaving <see cref="FdrEntry.Features"/> and the two
        /// reference XIC arrays null. Every SCALAR field is set exactly as the full read sets it.
        ///
        /// <para>For callers that overlay reconciled values onto an existing buffer and then
        /// immediately drop the heavy payload again: decoding ~25 columns per row to null them
        /// a few lines later is the dominant cost of the Stage 6 rebuild, and it buys
        /// nothing.</para></param>
        public static List<FdrEntry> LoadFullFdrEntries(string path, PinFeatureSelection features, bool scalarsOnly = false)
        {
            var entries = new List<FdrEntry>();

            using (var stream = BlockReadStream.OpenRead(path))
            using (var reader = OpenReader(stream))
            {
                var fieldsByName = BuildFieldLookup(reader);
                var columns = scalarsOnly ? FdrRowColumns.ScalarsOnly : FdrRowColumns.Full;
                var rtTable = PeakRtTable.TryLoad(reader, fieldsByName, path);
                for (int g = 0; g < reader.RowGroupCount; g++)
                {
                    entries.AddRange(ReadFdrEntryGroup(reader, g, fieldsByName, entries.Count, path, columns, features,
                        rtTable, out _));
                }
            }

            return entries;
        }

        /// <summary>
        /// The rows the training export reads from a reconciled parquet: the TARGET rows only,
        /// each with every scalar, the 21 PIN features and the reference XIC. Decoy rows are skipped as they are read, so they are never built. Every
        /// field that is read is set exactly as <see cref="LoadFullFdrEntries"/> sets it,
        /// <see cref="FdrEntry.ParquetIndex"/> included.
        /// </summary>
        public static List<FdrEntry> LoadTrainingExportRows(string path, PinFeatureSelection features)
        {
            var entries = new List<FdrEntry>();

            using (var stream = BlockReadStream.OpenRead(path))
            using (var reader = OpenReader(stream))
            {
                var fieldsByName = BuildFieldLookup(reader);
                // A missing column would read as an empty XIC on every row and export rows with
                // no reference, well-formed and wrong. The validity key keeps such a file from
                // reaching here (ReferenceXicValidityKeySuffix); this makes a gap in that loud.
                if (!fieldsByName.ContainsKey(COLUMN_REFERENCE_XIC_RTS) ||
                    !fieldsByName.ContainsKey(COLUMN_REFERENCE_XIC_INTENSITIES))
                {
                    throw new InvalidDataException(string.Format(
                        OspreyIOResources.ParquetScoreCache_LoadTrainingExportRows__0__has_no_reference_XIC__which_the_training_export_reads__It_was_written_by_a_run_that_did_not_request_the_export__Run_the_analysis_again_with_the_export_requested_,
                        path));
                }
                var rtTable = PeakRtTable.TryLoad(reader, fieldsByName, path);
                int rowsRead = 0;
                for (int g = 0; g < reader.RowGroupCount; g++)
                {
                    entries.AddRange(ReadFdrEntryGroup(reader, g, fieldsByName, rowsRead, path,
                        FdrRowColumns.TrainingExport, features, rtTable, out int groupRows));
                    rowsRead += groupRows;
                }
            }

            return entries;
        }

        /// <summary>
        /// Stream the Stage-6 reconciled transfer: read <paramref name="originalPath"/>
        /// one row group at a time, overlay the re-scored rows from
        /// <paramref name="overlayByIndex"/> (keyed by the original row's
        /// <see cref="FdrEntry.ParquetIndex"/>), MERGE the <paramref name="gapFill"/> rows
        /// into their canonical (entry_id, charge, scan_number) sorted position, and write
        /// the result to <paramref name="reconciledPath"/> as bounded row groups. Peak
        /// residency is one original row group being read + one output group being filled +
        /// the small resident overlay map / gap-fill list -- it never materializes the whole
        /// file's <see cref="FdrEntry"/> list the way LoadFullFdrEntries +
        /// <see cref="WriteScoresParquet(string,List{FdrEntry},Dictionary{string,string},IReadOnlyDictionary{uint,LibraryEntry},string,bool,PinFeatureSelection,bool,Func{uint,double})"/>
        /// did (the ~4.4 GB reload this replaces).
        ///
        /// The reconciled physical row order must equal the former load-all + re-sort write:
        /// Pass 2's projection sort recovers scan order from the reconciled row index (see
        /// Pass2FdrSidecar / TestScanOmittedProjectionSortMatchesLegacyOrder), so gap-fill
        /// CANNOT simply be appended at the end -- it must interleave by scan. The original
        /// rows are already in canonical order (Stage 4 wrote them sorted, and an overlay
        /// preserves the row's key), so a single-pass 2-way merge of the streamed original
        /// rows with the sorted gap-fill list reproduces the exact stable-sorted sequence
        /// WriteScoresParquet produced, without ever holding the whole file. No gate compares
        /// .scores.parquet bytes directly (regression + cross-impl compare the blib +
        /// protein-FDR at 1e-9); this physical equivalence is what keeps them green.
        /// See ai/todos/active/TODO-20260717_osprey_stage6_chunked_reconciled_transfer.md.
        ///
        /// <paramref name="keepIdentities"/> subsets the output to the Stage 5 survivors: an
        /// original row whose (entry_id, charge, scan_number) is absent is not emitted - the
        /// identity of a row, and NOT
        /// entry_id alone, because compaction drops an entry_id's extra SCANS rather than the
        /// entry_id itself. Null keeps every row,
        /// which is the old whole-file shape and what the unit tests exercise. Subsetting is
        /// the point of the artifact - Stage 6 exists to hand Stage 7 the rows it will
        /// actually use, and emitting the rest made this file a row-for-row twin of the
        /// Stage 4 parquet, which is how Stage 4 became a required Stage 7 input (#4486).
        /// Gap-fill rows are always emitted; they are survivors by construction.
        ///
        /// <paramref name="taskName"/> is the <c>--task</c> name of the step doing the write,
        /// for the message of the canonical-order guard.
        ///
        /// <paramref name="progressIndent"/> is the leading whitespace for the write's own
        /// progress heading, or null to run the write SILENTLY. Silence is what a caller that
        /// already reports per file wants: two reporters at one indent emit bare "N%" lines
        /// that cannot be attributed to the level that produced them, and the inner one's
        /// heading lands above the outer's first line because a reporter announces itself on
        /// its first Report. A caller that owns the surrounding block passes its own indent,
        /// so the percent lines sit one level under it.
        ///
        /// Returns the replaced-row, appended-row (gap-fill), and original-row counts. The
        /// original-row count is rows READ, not emitted, so it still describes the input.
        /// Overlay indices that fall past the original's rows are dropped with a warning
        /// (never written), matching the whole-file overlay's out-of-range handling.
        /// </summary>
        public static (int NReplaced, int NAppended, int OrigRowCount, int NWritten) StreamReconciledScoresParquet(
            string originalPath, string reconciledPath,
            IReadOnlyDictionary<uint, FdrEntry> overlayByIndex,
            IReadOnlyList<FdrEntry> gapFill,
            Dictionary<string, string> metadata,
            IReadOnlyDictionary<uint, LibraryEntry> libraryById, string fileName,
            ISet<(uint, byte, uint)> keepIdentities, string taskName, string progressIndent,
            Action<string> logWarning, bool writeReferenceXic, PinFeatureSelection features,
            Func<uint, double> stubProteinBestOf = null, bool stub = false,
            IReadOnlyDictionary<(uint, byte, uint), FdrEntry> stubValuesByIdentity = null)
        {
            if (originalPath == null)
                throw new ArgumentNullException(nameof(originalPath));
            if (reconciledPath == null)
                throw new ArgumentNullException(nameof(reconciledPath));
            if (overlayByIndex == null)
                overlayByIndex = new Dictionary<uint, FdrEntry>();

            // Sort gap-fill into canonical (entry_id, charge, scan_number) order with a
            // STABLE sort (LINQ OrderBy), mirroring the former WriteScoresParquet OrderBy.
            // The 2-way merge below emits each original row before an equal-key gap-fill
            // row, exactly as that stable sort placed the (earlier-in-list) original rows
            // ahead of an appended equal-key gap-fill row.
            var sortedGapFill = (gapFill ?? Array.Empty<FdrEntry>())
                .OrderBy(e => e.EntryId).ThenBy(e => e.Charge).ThenBy(e => e.ScanNumber)
                .ToList();
            int gapFillCount = sortedGapFill.Count;

            // A stub source makes a stub reconciled file, the same layout: the scalars, each row's
            // score and run q-values, and the protein-best column, with no feature beyond the
            // coelution sum. A moved row's score is the one its caller computed in memory.
            if (stub)
            {
                writeReferenceXic = false;
                features = features.StubColumnsOnly();
                metadata = new Dictionary<string, string>(metadata ?? new Dictionary<string, string>())
                {
                    [META_FEATURE_COLUMNS] = FEATURE_COLUMNS_STUB
                };
            }
            var fields = new WriteFields(reconciled: true, referenceXic: writeReferenceXic, features, stub,
                stub && stubProteinBestOf != null);
            int rowsPerGroup = Math.Max(1, RowGroupRowCapForTest ?? MAX_ROWS_PER_ROW_GROUP);

            int nReplaced = 0;
            int origRowCount = 0;
            int nWritten = 0;

            using (var readStream = BlockReadStream.OpenRead(originalPath))
            using (var reader = OpenReader(readStream))
            using (var saver = new SimpleFileSaver(reconciledPath))
            {
                var fieldsByName = BuildFieldLookup(reader);
                // Asked for the reference XIC of a Stage 4 file written without it - an HPC
                // chain whose PerFileScoring nodes did not get --training-export. Copying would
                // give every unchanged row an empty XIC that the export's own check cannot see,
                // since the column would be present. An InvalidOperationException, so the
                // writer's caller stops the run rather than skipping the file and retrying it.
                if (writeReferenceXic && !fieldsByName.ContainsKey(COLUMN_REFERENCE_XIC_RTS))
                {
                    throw new InvalidOperationException(string.Format(
                        OspreyIOResources.ParquetScoreCache_StreamReconciledScoresParquet__0__has_no_reference_XIC__which_the_training_export_needs__Score_the_runs_again_with_the_export_requested_,
                        originalPath));
                }
                int sourceRowCount = checked((int)(reader.Metadata?.NumRows ?? 0L));
                int totalRows = sourceRowCount + gapFillCount;
                // Gap-fill rows have no .scores.parquet row, so their score_index cannot BE a
                // Stage 4 ordinal - and it cannot be a shared sentinel either, because then it
                // stops identifying the row. Numbering them past the source row count keeps
                // score_index a genuine per-file row identity for every row, equal to the
                // Stage 4 ordinal where one exists. The count goes in the footer so a reader
                // can still answer "is this gap-fill?" (score_index >= it) without opening the
                // other file.
                uint nextGapFillScoreIndex = (uint)sourceRowCount;
                if (metadata != null)
                {
                    metadata[@"osprey.scores_row_count"] =
                        sourceRowCount.ToString(CultureInfo.InvariantCulture);
                }

                // No count in the heading: totalRows is every source row plus the added missing
                // peaks, and keepIdentities drops most of them, so a count here reads as the
                // number written and contradicts the "Wrote N" line that follows.
                if (progressIndent == null)
                {
                    WriteRows(null);
                }
                else
                {
                    ProgressReporter.Run(OspreyIOResources.ParquetScoreCache_static_Writing_precursor_candidate_peaks, totalRows,
                        WriteRows, progressIndent, ProgressReporter.IO_INTERVAL_SECONDS);
                }
                saver.Commit();

                // The write itself, reporting through progress, or silent when it is null.
                void WriteRows(ProgressReporter progress)
                {
                    using var writeStream = new FileStream(saver.SafeName, FileMode.Create, FileAccess.Write);
                    var writer = RunSync(ParquetWriter.CreateAsync(fields.Schema, writeStream, WriteOptions(fields.Schema)));
                    if (metadata != null && metadata.Count > 0)
                        writer.CustomMetadata = metadata;

                    // Output accumulator: fill to rowsPerGroup, flush as one bounded row
                    // group, release. `written` is the running output row position;
                    // `origRead` is the running ORIGINAL row count the overlay is keyed on.
                    var buffer = new List<FdrEntry>(rowsPerGroup);
                    int written = 0;
                    int origRead = 0;
                    int gapIdx = 0;

                    void FlushGroup()
                    {
                        if (buffer.Count == 0)
                            return;
                        using (var group = writer.CreateRowGroup())
                            WriteRowGroupColumns(group, BuildFdrEntryColumns(
                                buffer, written, libraryById, fileName, fields,
                                writeScoreIndex: true, proteinBestOf: stubProteinBestOf));
                        written += buffer.Count;
                        // Report rows CONSUMED, not written. With the compacted-away rows
                        // dropped the two differ by ~5.6x, and a bar driven by the written
                        // count would stall short of its total for the whole write.
                        progress?.Report(origRead + gapIdx);
                        buffer.Clear();
                    }

                    // Emit one row in output order, GUARDING canonical monotonicity. The
                    // merge preserves (entry_id, charge, scan_number) order only if the
                    // original parquet is already sorted AND each overlay keeps the key of the
                    // row it replaces -- but a reconciliation rescore can move the apex scan,
                    // so an overlay CAN change scan_number. If that (or a mis-sorted original)
                    // makes an emitted row's key fall below the previous, the output would be
                    // non-canonical and silently corrupt Pass 2's scan recovery. Hard-fail
                    // instead (ReconciledParquetWriter.Write re-throws this to abort the run,
                    // rather than skipping the file). No-op on valid, already-sorted input.
                    FdrEntry lastEmitted = null;
                    void Emit(FdrEntry e)
                    {
                        if (lastEmitted != null && KeyLess(e, lastEmitted))
                            throw new InvalidOperationException(string.Format(
                                @"{0} reconciled transfer for {1}: rows out of canonical " +
                                @"(entry_id, charge, scan_number) order at output row {2} - the " +
                                @"original parquet is not sorted, or a re-scored overlay changed its " +
                                @"scan across a same-(entry_id,charge) sibling. Refusing to write a " +
                                @"mis-ordered reconciled parquet.", taskName, fileName, written + buffer.Count));
                        lastEmitted = e;
                        buffer.Add(e);
                        if (buffer.Count == rowsPerGroup)
                            FlushGroup();
                    }

                    var rtTable = PeakRtTable.TryLoad(reader, fieldsByName, originalPath);
                    for (int g = 0; g < reader.RowGroupCount; g++)
                    {
                        // Everything the reconciled file carries.
                        var groupEntries = ReadFdrEntryGroup(reader, g, fieldsByName, origRead, originalPath,
                            FdrRowColumns.Full, features, rtTable, out _);
                        for (int j = 0; j < groupEntries.Count; j++)
                        {
                            var row = groupEntries[j];
                            bool replaced = false;
                            if (overlayByIndex.Count > 0 &&
                                overlayByIndex.TryGetValue((uint)(origRead + j), out FdrEntry rescored))
                            {
                                row = rescored;
                                replaced = true;
                            }
                            // Drop the rows Stage 5 already compacted away. Emitting them made
                            // this file a row-for-row twin of the Stage 4 parquet, which is
                            // what forced Stage 7 to read far more rows than it uses (#4486).
                            //
                            // Keyed on the FULL canonical identity, not entry_id alone.
                            // Compaction removes duplicate rows OF an entry_id (its other
                            // scans), not whole entry_ids - measured on Stellar, 482,891 rows
                            // compact to 332,138, which is ~166,724 passing base_ids x 2 for
                            // target and decoy, i.e. about one surviving row per entry_id. So
                            // an entry_id-keyed set matches every row and drops nothing.
                            // Tested AFTER the overlay because a rescore can move a row's apex
                            // scan, and the buffer entry carries the post-rescore identity.
                            if (keepIdentities != null &&
                                !keepIdentities.Contains((row.EntryId, row.Charge, row.ScanNumber)))
                            {
                                continue;
                            }
                            if (replaced)
                                nReplaced++;
                            // A stub reconciled file carries every row's second-pass score and run
                            // q-values, which the caller computed in memory for the rows it did not
                            // re-score as well.
                            else if (stubValuesByIdentity != null &&
                                     stubValuesByIdentity.TryGetValue((row.EntryId, row.Charge, row.ScanNumber), out FdrEntry values))
                            {
                                row.Score = values.Score;
                                row.RunPrecursorQvalue = values.RunPrecursorQvalue;
                                row.RunPeptideQvalue = values.RunPeptideQvalue;
                            }
                            // Emit gap-fill rows that sort strictly before this original
                            // row; a key tie keeps the original first (stable-sort order).
                            // Still correct when rows are skipped above: a skipped row only
                            // defers this test to the next emitted row, whose key is greater
                            // or equal, so the gap-fill row still precedes everything it
                            // sorts before.
                            while (gapIdx < gapFillCount && KeyLess(sortedGapFill[gapIdx], row))
                            {
                                sortedGapFill[gapIdx].ParquetIndex = nextGapFillScoreIndex++;
                                Emit(sortedGapFill[gapIdx++]);
                            }
                            Emit(row);
                        }
                        origRead += groupEntries.Count;
                    }
                    origRowCount = origRead;

                    // Trailing gap-fill (keys at or beyond the last original row).
                    while (gapIdx < gapFillCount)
                    {
                        sortedGapFill[gapIdx].ParquetIndex = nextGapFillScoreIndex++;
                        Emit(sortedGapFill[gapIdx++]);
                    }
                    FlushGroup();
                    nWritten = written;
                    // Writes the footer
                    RunSync(writer.DisposeAsync());
                }
            }

            // Overlay indices that never matched a streamed row lie past the original's
            // rows; report them exactly as the whole-file overlay did -- dropped, never
            // written -- so a corrupt ParquetIndex still surfaces a warning.
            if (nReplaced < overlayByIndex.Count && logWarning != null)
            {
                foreach (var kv in overlayByIndex)
                {
                    if (kv.Key >= (uint)origRowCount)
                        logWarning(string.Format(
                            OspreyIOResources.ParquetScoreCache_StreamReconciledScoresParquet__0___a_re_scored_precursor_candidate_peak_refers_to_row__1__past_the_end_of_the_scores_file___2__rows___and_was_not_written_,
                            fileName, kv.Key, origRowCount));
                }
            }

            return (nReplaced, gapFillCount, origRowCount, nWritten);
        }

        // Strict (entry_id, charge, scan_number) less-than, the canonical scores-parquet
        // sort key. Used by the Stage-6 streaming merge to interleave gap-fill rows into
        // the already-sorted original stream. A key tie returns false so the original row
        // is emitted first, matching the stable WriteScoresParquet re-sort.
        private static bool KeyLess(FdrEntry a, FdrEntry b)
        {
            if (a.EntryId != b.EntryId)
                return a.EntryId < b.EntryId;
            if (a.Charge != b.Charge)
                return a.Charge < b.Charge;
            return a.ScanNumber < b.ScanNumber;
        }

        /// <summary>Which columns <see cref="ReadFdrEntryGroup"/> decodes, and which rows it keeps.</summary>
        private enum FdrRowColumns
        {
            /// <summary>Every column, every row.</summary>
            Full,

            /// <summary>The scalars only, every row (<c>scalarsOnly</c>).</summary>
            ScalarsOnly,

            /// <summary>Scalars, PIN features and reference XIC, target rows only.</summary>
            TrainingExport,
        }

        /// <summary>
        /// Read one row group's full <see cref="FdrEntry"/> rows -- the per-group body of
        /// <see cref="LoadFullFdrEntries"/>, extracted so the Stage-6 streaming reconciled
        /// transfer (<see cref="StreamReconciledScoresParquet"/>) can read the original
        /// parquet one group at a time instead of materializing every row. Each row's
        /// <see cref="FdrEntry.ParquetIndex"/> is the running global position
        /// <paramref name="startParquetIndex"/> + row, matching the whole-file loader.
        /// Returns an empty list when the group lacks the entry_id / is_decoy columns
        /// (the same "skip this group" rule the whole-file loader applies).
        /// <paramref name="columns"/> says which heavy columns to decode and whether decoy rows
        /// are wanted; <paramref name="groupRowCount"/> is the group's row count, kept or not.
        /// </summary>
        private static List<FdrEntry> ReadFdrEntryGroup(SyncParquetReader reader, int g,
            IReadOnlyDictionary<string, DataField> fieldsByName, int startParquetIndex,
            string path, FdrRowColumns columns, PinFeatureSelection selection, PeakRtTable rtTable,
            out int groupRowCount)
        {
            bool scalarsOnly = columns == FdrRowColumns.ScalarsOnly;
            bool targetsOnly = columns == FdrRowColumns.TrainingExport;
            groupRowCount = 0;
            var entries = new List<FdrEntry>();
            using (var groupReader = reader.OpenRowGroupReader(g))
            {
                var entryIdCol = ReadColumnByName<uint>(groupReader, fieldsByName, COLUMN_ENTRY_ID);
                // Same source of truth as LoadFdrStubsFromParquet: the STORED ordinal when the
                // file carries the column, the row's position only when it does not. Reading it
                // here is what stops two readers of one file disagreeing about what ParquetIndex
                // means - position is the Stage 4 ordinal only while the two files are
                // row-parallel, which a survivor subset is not (#4486).
                var scoreIndexCol = ReadColumnByName<uint>(groupReader, fieldsByName, COLUMN_SCORE_INDEX);
                var isDecoyCol = ReadColumnByName<bool>(groupReader, fieldsByName, COLUMN_IS_DECOY);
                var chargeCol = ReadColumnByName<byte>(groupReader, fieldsByName, COLUMN_CHARGE);
                var peaks = ReadPeakColumns(groupReader, fieldsByName, rtTable, true, true, true);
                var scanCol = peaks.Scans;
                var modseqCol = ReadStringColumnByName(groupReader, fieldsByName, COLUMN_MODIFIED_SEQUENCE);
                var apexCol = peaks.ApexRts;
                var startCol = peaks.StartRts;
                var endCol = peaks.EndRts;
                var coelutionCol = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_COELUTION_SUM);
                var boundsAreaCol = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_BOUNDS_AREA);
                var boundsSnrCol = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_BOUNDS_SNR);
                // A stub's scores: the row's score and run q-values, which a stub reconciled write
                // carries across for a row it does not replace.
                var scoreCol = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_SCORE);
                var runPrecursorQCol = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_RUN_PRECURSOR_Q);
                // A first-pass stub does not store the run peptide q-value, and a row read from one
                // here keeps the 1.0 a row with no score has. Nothing reads it from these rows:
                // the reconciled write takes every stub row's score and q-values from its caller.
                var runPeptideQCol = ReadColumnByName<double>(groupReader, fieldsByName, COLUMN_RUN_PEPTIDE_Q);
                // The heavy columns: read only when the caller wants the payload.
                var refXicRtsCol = scalarsOnly
                    ? null
                    : ReadBlobColumnByName(groupReader, fieldsByName, COLUMN_REFERENCE_XIC_RTS);
                var refXicIntsCol = scalarsOnly
                    ? null
                    : ReadBlobColumnByName(groupReader, fieldsByName, COLUMN_REFERENCE_XIC_INTENSITIES);

                if (entryIdCol == null || isDecoyCol == null)
                    return entries;

                // The recorded features, which this process would write back; a feature it does
                // not record stays 0 and is dropped on a rewrite. A file with no feature columns
                // at all reads as zeros, as it always has.
                var featureCols = new double[NUM_PIN_FEATURES][];
                if (!scalarsOnly && fieldsByName.ContainsKey(PIN_FEATURE_NAMES[0]))
                {
                    for (int f = 0; f < NUM_PIN_FEATURES; f++)
                    {
                        if (selection.IsRecorded(f))
                            featureCols[f] = RequireFeatureColumn(groupReader, fieldsByName, f, path);
                    }
                }

                int rowCount = entryIdCol.Length;
                groupRowCount = rowCount;
                for (int row = 0; row < rowCount; row++)
                {
                    if (targetsOnly && isDecoyCol[row])
                        continue;
                    double[] features = null;
                    if (!scalarsOnly)
                    {
                        features = new double[selection.VectorLength];
                        int[] slots = selection.SlotsOf(features);
                        for (int f = 0; f < NUM_PIN_FEATURES; f++)
                        {
                            if (featureCols[f] == null || slots[f] < 0)
                                continue;
                            double v = featureCols[f][row];
                            features[slots[f]] = double.IsNaN(v) || double.IsInfinity(v) ? 0.0 : v;
                        }
                    }

                    var entry = new FdrEntry
                    {
                        EntryId = entryIdCol[row],
                        ParquetIndex = scoreIndexCol != null
                            ? scoreIndexCol[row]
                            : (uint)(startParquetIndex + row),
                        IsDecoy = isDecoyCol[row],
                        Charge = RequireCharge(chargeCol, g, row, entryIdCol[row], path),
                        ScanNumber = scanCol != null ? scanCol[row] : 0u,
                        ApexRt = apexCol != null ? apexCol[row] : 0.0,
                        StartRt = startCol != null ? startCol[row] : 0.0,
                        EndRt = endCol != null ? endCol[row] : 0.0,
                        CoelutionSum = coelutionCol != null ? coelutionCol[row] : 0.0,
                        ModifiedSequence = modseqCol != null ? modseqCol[row] : string.Empty,
                        Features = features,
                        BoundsArea = boundsAreaCol != null ? boundsAreaCol[row] : 0.0,
                        BoundsSnr = boundsSnrCol != null ? boundsSnrCol[row] : 0.0,
                        ReferenceXicRts = ParquetBlobCodec.DecodeF64Blob(refXicRtsCol != null ? refXicRtsCol[row] : null),
                        ReferenceXicIntensities = ParquetBlobCodec.DecodeF64Blob(refXicIntsCol != null ? refXicIntsCol[row] : null),
                    };
                    if (scoreCol != null)
                    {
                        entry.Score = scoreCol[row];
                        entry.RunPrecursorQvalue = runPrecursorQCol != null ? runPrecursorQCol[row] : 1.0;
                        entry.RunPeptideQvalue = runPeptideQCol != null ? runPeptideQCol[row] : 1.0;
                    }
                    entries.Add(entry);
                }
            }
            return entries;
        }

        /// <summary>
        /// Load the FDR classifier's feature vectors from a Parquet cache, one double[] per row.
        /// Each holds only the features <see cref="PinFeatureMask"/> leaves unmasked, in PIN order
        /// (<see cref="PinFeatureSelection.FdrFeatureNames"/> names its positions): this is where the
        /// mask is applied. A masked column is not read at all, and a file lacking an unmasked one
        /// (scored under a narrower recorded set, <see cref="PinFeatureSelection.IsRecorded"/>) is refused.
        /// </summary>
        public static List<double[]> LoadPinFeaturesFromParquet(string path, PinFeatureSelection selection)
        {
            var allFeatures = new List<double[]>();
            int[] featureIndices = selection.FdrFeatureIndices;
            int nFeatures = featureIndices.Length;

            using (var stream = BlockReadStream.OpenRead(path))
            using (var reader = OpenReader(stream))
            {
                var fieldsByName = BuildFieldLookup(reader);
                for (int g = 0; g < reader.RowGroupCount; g++)
                {
                    using (var groupReader = reader.OpenRowGroupReader(g))
                    {
                        // A file without the first PIN column has no features at all, whatever the
                        // mask: the readability test the per-file stages use (HasPinFeatures).
                        var firstCol = ReadColumnByName<double>(groupReader, fieldsByName, PIN_FEATURE_NAMES[0]);
                        if (firstCol == null)
                            continue;

                        var featureCols = new double[nFeatures][];
                        for (int i = 0; i < nFeatures; i++)
                        {
                            int f = featureIndices[i];
                            featureCols[i] = f == 0
                                ? firstCol
                                : RequireFeatureColumn(groupReader, fieldsByName, f, path);
                        }

                        int rowCount = firstCol.Length;
                        for (int row = 0; row < rowCount; row++)
                        {
                            var features = new double[nFeatures];
                            for (int i = 0; i < nFeatures; i++)
                            {
                                double v = featureCols[i][row];
                                features[i] = double.IsNaN(v) || double.IsInfinity(v) ? 0.0 : v;
                            }
                            allFeatures.Add(features);
                        }
                        // One count per row group, so a multi-file step reading on lanes can
                        // show this file's progress while the file is still loading.
                        RowProgress.Report(rowCount);
                    }
                }
            }

            return allFeatures;
        }

        /// <summary>
        /// Read PIN feature <paramref name="featureIndex"/>'s column, which the caller needs, from a
        /// file that holds features. A missing column means the run that scored the file did not
        /// record that feature (<see cref="PinFeatureSelection.IsRecorded"/>), so reading it as zeros
        /// would hand the classifier or a rewrite values nothing computed: refused, naming the switch
        /// that records it.
        /// </summary>
        private static double[] RequireFeatureColumn(ParquetRowGroupReader groupReader,
            IReadOnlyDictionary<string, DataField> fieldsByName, int featureIndex, string path)
        {
            string name = PIN_FEATURE_NAMES[featureIndex];
            var column = ReadColumnByName<double>(groupReader, fieldsByName, name);
            if (column == null)
            {
                throw new InvalidDataException(string.Format(
                    OspreyIOResources.ParquetScoreCache_RequireFeatureColumn__0__has_no__1__column,
                    path, name, OspreyArgNames.Text(OspreyArgNames.FEATURE_SET) + @" / OSPREY_FEATURE_MASK",
                    @"OSPREY_RECORD_ALL_FEATURES"));
            }
            return column;
        }

        #endregion

        #region Path and Metadata Helpers

        /// <summary>
        /// Returns the scores Parquet path for a given mzML path: {stem}.scores.parquet
        /// in the same directory.
        /// </summary>
        public static string GetScoresPath(string mzmlPath)
        {
            string dir = ArtifactPaths.ResolveOutputDir(mzmlPath);
            string stem = Path.GetFileNameWithoutExtension(mzmlPath);
            return Path.Combine(dir, stem + EXT_SCORES);
        }

        // The reconciled-output marker is appended AFTER the ".scores" token
        // (".scores-reconciled.parquet"), NOT inserted before it. Stage 4 always
        // writes exactly "<stem>.scores.parquet" (GetScoresPath appends that
        // literal), so a Stage 4 path can never end in ".scores-reconciled.parquet"
        // even when the input stem itself ends in ".reconciled". That makes the
        // suffix an UNAMBIGUOUS "this is a Stage 6 reconciled output" signal --
        // no parquet-metadata read needed to tell the two apart.
        public const string EXT_SCORES = @".scores.parquet";
        public const string EXT_SCORES_RECONCILED = @".scores-reconciled.parquet";

        /// <summary>
        /// The extension of a run's features checkpoint (<c>--keep-scores-parquet</c>, or
        /// <c>--training-export</c>): the full scores layout, every scalar and
        /// feature column, written by PerFileScoring before the run's own model is trained, so a
        /// later run can train the model again without scoring the run again.
        /// </summary>
        public const string EXT_FEATURES = @".features.parquet";

        /// <summary>The features checkpoint path for <paramref name="mzmlPath"/>, beside its scores parquet.</summary>
        public static string GetFeaturesPath(string mzmlPath)
        {
            string dir = ArtifactPaths.ResolveOutputDir(mzmlPath);
            string stem = Path.GetFileNameWithoutExtension(mzmlPath);
            return Path.Combine(dir, stem + EXT_FEATURES);
        }

        /// <summary>
        /// The extension of a run's second-pass features (with feature writing on): the reconciled counterpart of <see cref="EXT_FEATURES"/>, in the
        /// full layout, written by PerFileRescoring from the run's features checkpoint with the
        /// moved rows' features replaced. The <see cref="EXT_SCORES_RECONCILED"/> file beside it
        /// is a stub.
        /// </summary>
        public const string EXT_FEATURES_RECONCILED = @".features-reconciled.parquet";

        /// <summary>The second-pass features path for <paramref name="mzmlPath"/>, beside its reconciled scores parquet.</summary>
        public static string GetReconciledFeaturesPath(string mzmlPath)
        {
            string dir = ArtifactPaths.ResolveOutputDir(mzmlPath);
            string stem = Path.GetFileNameWithoutExtension(mzmlPath);
            return Path.Combine(dir, stem + EXT_FEATURES_RECONCILED);
        }

        /// <summary>
        /// Returns the reconciled scores Parquet path for a given mzML path:
        /// {stem}.scores-reconciled.parquet in the same directory. Stage 6
        /// (<c>PerFileRescoreTask</c>) writes this file instead of overwriting
        /// the Stage 4 <see cref="GetScoresPath"/> output, so the original
        /// per-file scores survive a reconciliation pass (and a partial Stage 6
        /// crash can no longer leave the Stage 4 parquet in an indeterminate
        /// half-rewritten state).
        /// </summary>
        public static string GetReconciledScoresPath(string mzmlPath)
        {
            string dir = ArtifactPaths.ResolveOutputDir(mzmlPath);
            string stem = Path.GetFileNameWithoutExtension(mzmlPath);
            return Path.Combine(dir, stem + EXT_SCORES_RECONCILED);
        }

        /// <summary>
        /// True if <paramref name="path"/> is a Stage 6 reconciled-scores parquet
        /// (ends in <c>.scores-reconciled.parquet</c>). Unambiguous: see the note
        /// on <see cref="EXT_SCORES_RECONCILED"/>.
        /// </summary>
        public static bool IsReconciledScoresPath(string path)
        {
            return !string.IsNullOrEmpty(path)
                && path.EndsWith(EXT_SCORES_RECONCILED, StringComparison.Ordinal);
        }

        /// <summary>
        /// The command line that rewrites a scores file: <c>--task PerFileRescoring</c> for a
        /// reconciled one, which only that task writes, otherwise <c>--task PerFileScoring</c>.
        /// </summary>
        public static string RewriteTaskText(string path)
        {
            return OspreyArgNames.TaskText(IsReconciledScoresPath(path)
                ? OspreyTaskNames.PER_FILE_RESCORING
                : OspreyTaskNames.PER_FILE_SCORING);
        }

        /// <summary>
        /// Map an original <c>.scores.parquet</c> path to its reconciled sibling
        /// <c>.scores-reconciled.parquet</c> by swapping the trailing suffix. A
        /// path that is already a reconciled output is returned unchanged (safe
        /// and unambiguous, since the two suffixes never collide).
        /// </summary>
        public static string ReconciledPathFromScoresPath(string scoresPath)
        {
            if (string.IsNullOrEmpty(scoresPath))
                return scoresPath;
            if (scoresPath.EndsWith(EXT_SCORES_RECONCILED, StringComparison.Ordinal))
                return scoresPath;
            if (scoresPath.EndsWith(EXT_SCORES, StringComparison.Ordinal))
                return scoresPath.Substring(0, scoresPath.Length - EXT_SCORES.Length)
                    + EXT_SCORES_RECONCILED;
            return scoresPath;
        }

        /// <summary>
        /// Check if an existing Parquet file's custom metadata matches the expected values.
        /// Returns true if all expected keys exist with matching values.
        /// </summary>
        public static bool ValidateMetadata(string path, Dictionary<string, string> expected)
        {
            if (!File.Exists(path))
                return false;

            try
            {
                using (var stream = BlockReadStream.OpenRead(path))
                using (var reader = OpenReader(stream))
                {
                    // Parquet.Net types CustomMetadata as a non-null
                    // dictionary; an empty file simply yields an
                    // empty dictionary, so no null guard is needed.
                    var metaDict = reader.CustomMetadata;
                    foreach (var kvp in expected)
                    {
                        string value;
                        if (!metaDict.TryGetValue(kvp.Key, out value))
                            return false;
                        if (value != kvp.Value)
                            return false;
                    }

                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        #endregion

        #region Phase 3: --task FirstPassFDR group validation

        /// <summary>
        /// Read all key-value pairs from a parquet footer. Returns an empty
        /// dictionary if the file has no metadata. Throws on IO/parse errors.
        /// </summary>
        public static Dictionary<string, string> LoadFooterMetadata(string path)
        {
            using (var stream = BlockReadStream.OpenRead(path))
            using (var reader = OpenReader(stream))
            {
                // Parquet.Net's CustomMetadata is non-null
                // (empty dictionary when no metadata is present).
                return new Dictionary<string, string>(reader.CustomMetadata);
            }
        }

        /// <summary>
        /// The validity stamp in a parquet artifact's footer (<see cref="ArtifactStamp.PARQUET_KEY"/>),
        /// read from the footer alone. Null when the file is missing, unreadable or unstamped -
        /// never throws, because "I cannot tell" resolves to recomputing the artifact.
        ///
        /// <para>Also null for a reconciled parquet this build cannot read in the survivor-subset
        /// shape (<see cref="IsCurrentReconciledSurvivorSubset"/>), whatever its stamp says. The
        /// stamp names the task, version and key that wrote the file, and
        /// OSPREY_VERSION_OVERRIDE - the sanctioned way to consume another build's artifacts -
        /// makes an older build's file carry a current one, so only the shape can say the rows
        /// are unreadable. Answering it here, from the same open, puts every currency question
        /// on the same side: a resume re-scores that run, and <c>--task SecondPassFDR</c> refuses
        /// it before loading any run. Accepted as current, it once took the run past every check
        /// and failed in Stage 7, after an all-runs load and with a stack trace.</para>
        /// </summary>
        public static ArtifactStamp ReadStamp(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return null;
            try
            {
                using (var stream = BlockReadStream.OpenRead(path))
                using (var reader = OpenReader(stream))
                {
                    if (!reader.CustomMetadata.TryGetValue(ArtifactStamp.PARQUET_KEY, out string text))
                        return null;
                    if (IsReconciledScoresPath(path) &&
                        !(HasSurvivorMarker(reader, out bool hasScoreIndex) && hasScoreIndex))
                    {
                        return null;
                    }
                    return ArtifactStamp.Parse(text);
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return null;
            }
        }

        /// <summary>
        /// Footer metadata extended with <paramref name="stamp"/> under
        /// <see cref="ArtifactStamp.PARQUET_KEY"/> - what a parquet writer passes so the file
        /// carries its own validity record.
        /// </summary>
        public static Dictionary<string, string> WithStamp(Dictionary<string, string> metadata, ArtifactStamp stamp)
        {
            if (stamp == null)
                throw new ArgumentNullException(nameof(stamp));
            var result = metadata != null
                ? new Dictionary<string, string>(metadata)
                : new Dictionary<string, string>();
            result[ArtifactStamp.PARQUET_KEY] = stamp.ToString();
            return result;
        }

        /// <summary>
        /// Parse a Skyline-scheme "YEAR.ORDINAL.BRANCH.DOY" version string into
        /// its four integer components. Returns false if any component is missing
        /// or non-numeric. Used by <see cref="CheckParquetMetadata"/>.
        /// </summary>
        public static bool TryParseVersion(string s, out int year, out int ordinal, out int branch, out int doy)
        {
            year = ordinal = branch = doy = 0;
            if (string.IsNullOrEmpty(s))
                return false;
            string[] parts = s.Split('.');
            if (parts.Length != 4)
                return false;
            return int.TryParse(parts[0], out year)
                && int.TryParse(parts[1], out ordinal)
                && int.TryParse(parts[2], out branch)
                && int.TryParse(parts[3], out doy);
        }

        /// <summary>
        /// Pure helper that checks one parquet's footer metadata against the
        /// expected hashes. Separated from the IO so it's unit-testable
        /// without constructing real parquet files. Mirror of the Rust
        /// `check_parquet_metadata` helper. Returns null on success or an error
        /// message naming the file + offending field.
        /// </summary>
        public static string CheckParquetMetadata(
            string fileLabel,
            string cachedVersion,
            string cachedSearch,
            string cachedLibrary,
            string expectedSearch,
            string expectedLibrary,
            string currentVersion)
        {
            // Every remedy below is the same command line: run again the task that wrote the file.
            string scoreAgain = RewriteTaskText(fileLabel);
            if (cachedVersion == null)
                return string.Format(OspreyIOResources.ParquetScoreCache_CheckParquetMetadata__0__does_not_record_which_Osprey_build_wrote_it__so_it_cannot_be_reused__Score_the_file_, fileLabel, scoreAgain);
            int cY, cO, cB, cD, rY, rO, rB, rD;
            bool cachedOk = TryParseVersion(cachedVersion, out cY, out cO, out cB, out cD);
            bool currentOk = TryParseVersion(currentVersion, out rY, out rO, out rB, out rD);
            // Hard-fail on ANY osprey.version mismatch rather than warn-and-
            // proceed: a cache produced by a different build may carry
            // incompatible scoring, and a logged warning is easily missed while
            // the run still completes and looks fully valid. Reuse requires an
            // exact version match. The component breakdown is only for a clearer
            // error message (release line vs daily build vs unrecognized).
            if (!cachedOk || !currentOk)
            {
                return string.Format(
                    OspreyIOResources.ParquetScoreCache_CheckParquetMetadata__0__was_written_by_an_Osprey_build_this_one_does_not_recognize___1___this_is__2____so_it_,
                    fileLabel, cachedVersion, currentVersion, scoreAgain);
            }
            if (cY != rY || cO != rO || cB != rB)
            {
                return string.Format(
                    OspreyIOResources.ParquetScoreCache_CheckParquetMetadata__0__was_scored_by_Osprey__1___which_is_not_compatible_with_this_build___2____Score_the_,
                    fileLabel, cachedVersion, currentVersion, scoreAgain);
            }
            if (cD != rD)
            {
                return string.Format(
                    OspreyIOResources.ParquetScoreCache_CheckParquetMetadata__0__was_scored_by_a_different_daily_build_of_Osprey___1___this_is__2____Score_the_file_,
                    fileLabel, cachedVersion, currentVersion, scoreAgain);
            }

            if (cachedSearch == null)
                return string.Format(OspreyIOResources.ParquetScoreCache_CheckParquetMetadata__0__does_not_record_the_search_settings_it_was_scored_with__so_it_cannot_be_reused__Score_, fileLabel, scoreAgain);
            if (cachedSearch != expectedSearch)
            {
                return string.Format(
                    OspreyIOResources.ParquetScoreCache_CheckParquetMetadata__0__was_scored_with_different_search_settings_than_this_run_uses__Score_the_file_again_,
                    fileLabel, cachedSearch, expectedSearch, scoreAgain);
            }

            if (cachedLibrary == null)
                return string.Format(OspreyIOResources.ParquetScoreCache_CheckParquetMetadata__0__does_not_record_which_spectral_library_it_was_scored_against__so_it_cannot_be_reused__, fileLabel, scoreAgain);
            if (cachedLibrary != expectedLibrary)
            {
                return string.Format(
                    OspreyIOResources.ParquetScoreCache_CheckParquetMetadata__0__was_scored_against_a_different_spectral_library_than___library_names__Score_the_file_,
                    fileLabel, cachedLibrary, expectedLibrary, OspreyArgNames.Text(OspreyArgNames.LIBRARY), scoreAgain);
            }

            return null;
        }

        /// <summary>
        /// Open each `.scores.parquet` in <paramref name="paths"/> and assert
        /// its footer metadata matches <paramref name="config"/>'s search and
        /// library hashes. Returns null on success or an error message naming
        /// the offending file. Used at the start of --task FirstPassFDR mode.
        /// </summary>
        public static string ValidateScoresParquetGroup(
            IEnumerable<string> paths,
            OspreyConfig config,
            string currentVersion)
        {
            return ValidateScoresParquetGroup(paths, config, currentVersion,
                config.ExpectReconciledInput ? OspreyArgNames.TaskText(OspreyTaskNames.SECOND_PASS_FDR) : null);
        }

        /// <summary>
        /// As <see cref="ValidateScoresParquetGroup(IEnumerable{string},OspreyConfig,string)"/>,
        /// requiring a reconciled (post-Stage-6) parquet whenever
        /// <paramref name="reconciledConsumer"/> is non-null and naming it in the refusal - for
        /// a consumer that reads only reconciled parquets under every selection, which
        /// <see cref="OspreyConfig.ExpectReconciledInput"/> (a <c>--task SecondPassFDR</c> flag)
        /// does not describe.
        /// </summary>
        public static string ValidateScoresParquetGroup(
            IEnumerable<string> paths,
            OspreyConfig config,
            string currentVersion,
            string reconciledConsumer)
        {
            string expectedSearch = config.Identity.SearchParameterHash();
            string expectedLibrary = config.Identity.LibraryIdentityHash();

            foreach (string path in paths)
            {
                Dictionary<string, string> kv;
                try
                {
                    kv = LoadFooterMetadata(path);
                }
                catch (Exception ex)
                {
                    return string.Format(OspreyIOResources.ParquetScoreCache_ValidateScoresParquetGroup_Could_not_read_the_scores_file__0____1_, path, ex.Message);
                }
                string cachedV; kv.TryGetValue(@"osprey.version", out cachedV);
                string cachedS; kv.TryGetValue(@"osprey.search_hash", out cachedS);
                string cachedL; kv.TryGetValue(@"osprey.library_hash", out cachedL);

                string err = CheckParquetMetadata(
                    path, cachedV, cachedS, cachedL,
                    expectedSearch, expectedLibrary, currentVersion);
                if (err != null)
                    return err;

                int? recordedXic = RecordedXicFragments(kv);
                if (recordedXic != config.Scoring.XicFragments)
                {
                    return string.Format(
                        OspreyIOResources.ParquetScoreCache_ValidateScoresParquetGroup__0__was_scored_with__1__XIC_fragments__but_this_run_uses__2____3__,
                        path, recordedXic?.ToString(CultureInfo.InvariantCulture) ?? @"?",
                        config.Scoring.XicFragments.ToString(CultureInfo.InvariantCulture), @"OSPREY_XIC_FRAGMENTS");
                }

                // --task SecondPassFDR strict reconciled-input gate. Mirrors
                // Rust pipeline.rs:3313-3344: every input parquet must
                // carry osprey.reconciled = "true" so the operator
                // cannot mix raw Stage 4 parquets into a Stages 7-8-only
                // run. Failing fast here is the contract that lets the
                // post-Stage-6 entry point be a useful HPC boundary
                // (sidecar fanout across compute nodes).
                if (reconciledConsumer != null)
                {
                    string cachedReconciled;
                    kv.TryGetValue(META_RECONCILED, out cachedReconciled);
                    // Two accepted values, one meaning: this is a post-Stage-6 parquet.
                    // "survivors" additionally says it holds ONLY the Stage 5 survivor rows,
                    // which is what this build writes; "true" is the older row-for-row shape,
                    // still readable because the loader filters to survivors either way.
                    if (!string.Equals(cachedReconciled, @"true", StringComparison.Ordinal) &&
                        !string.Equals(cachedReconciled, RECONCILED_SURVIVORS, StringComparison.Ordinal))
                    {
                        return string.Format(
                            OspreyIOResources.ParquetScoreCache_ValidateScoresParquetGroup__2__needs_the_reconciled_scores_files_that___task_PerFileRescoring_writes,
                            path, cachedReconciled ?? @"<unset>", reconciledConsumer,
                            OspreyArgNames.TaskText(OspreyTaskNames.PER_FILE_RESCORING), META_RECONCILED);
                    }
                }
            }
            return null;
        }

        #endregion
    }
}
