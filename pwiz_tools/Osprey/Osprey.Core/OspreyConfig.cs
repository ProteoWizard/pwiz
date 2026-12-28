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
using System.Linq;

namespace pwiz.Osprey.Core
{
    /// <summary>
    /// Configuration settings for an Osprey analysis run.
    /// Maps to osprey-core/src/config.rs OspreyConfig.
    /// </summary>
    public class OspreyConfig
    {
        /// <summary>Input mzML file paths.</summary>
        public List<string> InputFiles { get; set; } = new List<string>();

        /// <summary>At least one input was named on the command line.</summary>
        public bool HasInputFiles => InputFiles != null && InputFiles.Count > 0;

        /// <summary>Spectral library source.</summary>
        public LibrarySource LibrarySource { get; set; }

        /// <summary>Primary output: blib for Skyline.</summary>
        public string OutputBlib { get; set; }

        /// <summary>
        /// Optional: write the loaded spectral library to this path as a .blib, with fragment ion
        /// annotations, and exit without searching. No input files are needed.
        /// </summary>
        public string ExportLibraryBlib { get; set; }

        /// <summary>
        /// Optional: write an FDRBench-compatible input TSV to this path. Includes every reported
        /// (compaction-surviving) target, i.e. the peptides actually written to the output, regardless
        /// of q-value, with the raw SVM discriminant as <c>score</c>. The level
        /// is taken from <see cref="FdrLevel"/> (peptide, or precursor for precursor/both).
        /// </summary>
        public string OutputFdrBench { get; set; }

        /// <summary>
        /// With <see cref="OutputFdrBench"/>: emit one row per (precursor, run) using run-level
        /// q-values (adds a <c>run</c> column). Default is one row per precursor using
        /// experiment-level q-values.
        /// </summary>
        public bool FdrBenchPerRun { get; set; }

        /// <summary>Bit for the pre-compaction first-pass pool in <see cref="FdrBenchPass"/>.</summary>
        public const int FDRBENCH_PASS_1 = 1;
        /// <summary>Bit for the post-compaction reported set in <see cref="FdrBenchPass"/>.</summary>
        public const int FDRBENCH_PASS_2 = 2;

        /// <summary>
        /// With <see cref="OutputFdrBench"/>: which FDR pass(es) the emitted rows and q-values
        /// come from, as a bitmask of <see cref="FDRBENCH_PASS_1"/> and
        /// <see cref="FDRBENCH_PASS_2"/>. <c>2</c> (default) is the post-compaction, second-pass
        /// survivors written to the blib output -- the FDR of what Osprey actually reports.
        /// <c>1</c> is the full pre-compaction first-pass pool (every scored target, regardless
        /// of q-value) with its first-pass q-values, mirroring Rust osprey's
        /// <c>write_fdrbench_peptide_input</c> -- the assumption the second-pass output rests on.
        /// <c>3</c> (both) emits both in one run; because a single <see cref="OutputFdrBench"/>
        /// path is given, each pass is written with a <c>.pass1</c> / <c>.pass2</c> stem suffix so
        /// they do not overwrite each other (see <c>FdrBenchInputWriter.PathForPass</c>). Pass 1
        /// is emitted from the FirstPassFDR stage before compaction; pass 2 from SecondPassFDR
        /// after rescoring.
        /// </summary>
        public int FdrBenchPass { get; set; } = FDRBENCH_PASS_2;

        /// <summary>
        /// Optional base directory for all per-file <em>derived</em> artifacts
        /// (<c>.scores.parquet</c>, <c>.calibration.json</c>,
        /// <c>.scores-reconciled.parquet</c>, the FDR sidecars, and
        /// <c>.reconciliation.json</c>). Null = write each artifact in its input
        /// file's own directory (the historical behavior). Set by
        /// <c>--output-dir</c> (or <c>--work-dir</c>), it lets an analysis read
        /// read-only input data while writing only derived output elsewhere.
        /// Maps to Rust <c>OspreyConfig::output_dir</c> (Track B).
        /// </summary>
        public string OutputDir { get; set; }

        /// <summary>
        /// Optional directory for the <c>.spectra.bin</c> cache only. Null =
        /// resolve at write time: beside the data file if that directory is
        /// writable, else <see cref="OutputDir"/> (or the input file's own
        /// directory when <see cref="OutputDir"/> is also null). Set by
        /// <c>--cache-dir</c> (or <c>--work-dir</c>). The cache is
        /// settings-independent, so a shared CacheDir lets many analyses reuse
        /// a single parse of the spectra.
        /// Maps to Rust <c>OspreyConfig::cache_dir</c> (Track B).
        /// </summary>
        public string CacheDir { get; set; }

        /// <summary>
        /// Resolution mode for binning. Set through <see cref="ApplyResolutionMode"/>, from an
        /// explicit <c>--resolution</c> or, when <see cref="DetectResolution"/> is set, from the
        /// data before the analysis starts. HRAM until then.
        /// </summary>
        public ResolutionMode ResolutionMode { get; set; } = ResolutionMode.HRAM;

        /// <summary>
        /// True when the command line did not choose the resolution (<c>--resolution auto</c>,
        /// the default): the host measures it from the data and passes the result to
        /// <see cref="ApplyResolutionMode"/> before anything reads <see cref="ResolutionMode"/>.
        /// </summary>
        public bool DetectResolution { get; set; }

        /// <summary>True when the command line gave <c>--fragment-tolerance</c>, which the resolution's default does not replace.</summary>
        public bool FragmentToleranceGiven { get; set; }

        /// <summary>True when the command line gave <c>--fragment-unit</c>, which the resolution's default does not replace.</summary>
        public bool FragmentUnitGiven { get; set; }

        /// <summary>Fragment tolerance for LibCosine scoring.</summary>
        public FragmentToleranceConfig FragmentTolerance { get; set; } = FragmentToleranceConfig.Default();

        /// <summary>Precursor tolerance for MS1 matching.</summary>
        public FragmentToleranceConfig PrecursorTolerance { get; set; } = FragmentToleranceConfig.Default();

        /// <summary>RT calibration configuration.</summary>
        public RTCalibrationConfig RtCalibration { get; set; } = new RTCalibrationConfig();

        /// <summary>Run-level FDR threshold.</summary>
        public double RunFdr { get; set; } = 0.01;

        /// <summary>Experiment-level FDR threshold.</summary>
        public double ExperimentFdr { get; set; } = 0.01;

        /// <summary>
        /// Peptide q-value threshold for first-pass compaction. Peptides whose
        /// first-pass peptide q-value is at or below this threshold survive
        /// compaction and remain available for reconciliation and second-pass FDR.
        /// Default 0.01 matches <see cref="RunFdr"/>; loosening it (e.g. to 0.05)
        /// broadens the reconciliation pool but risks second-pass FDR inflation
        /// (Percolator re-trains on an enriched set). Mirrors Rust
        /// config.reconciliation_compaction_fdr. Peptides whose protein group passes
        /// first-pass protein FDR are additionally rescued regardless of this threshold.
        /// </summary>
        public double ReconciliationCompactionFdr { get; set; } = 0.01;

        /// <summary>
        /// The method for the decoys <c>DecoyGenerator</c> makes in memory when none is set. A
        /// generated decoy keeps its target's fragment intensities, which stay close to a
        /// prediction for the decoy's own sequence only while most residues stay in place: a
        /// swap leaves them nearer than a reversal does.
        /// </summary>
        public const DecoyMethod DEFAULT_DECOY_METHOD = DecoyMethod.Swap;

        /// <summary>
        /// The method for the decoys a <c>--fasta</c> library build predicts when none is set.
        /// Their spectra are predicted like the targets', so the reversal needs no help.
        /// </summary>
        public const DecoyMethod DEFAULT_LIBRARY_BUILD_DECOY_METHOD = DecoyMethod.Reverse;

        /// <summary>
        /// Decoy generation method for the decoys <c>DecoyGenerator</c> makes in memory from a
        /// library's targets. A <c>--fasta</c> library build reads <see cref="LibraryBuildDecoyMethod"/>.
        /// </summary>
        public DecoyMethod DecoyMethod { get; set; } = DEFAULT_DECOY_METHOD;

        /// <summary>
        /// Decoy generation method for the decoys a <c>--fasta</c> library build predicts:
        /// <see cref="DecoyMethod"/> when <c>--decoy-method</c> was given, otherwise the build's
        /// own default.
        /// </summary>
        public DecoyMethod LibraryBuildDecoyMethod => DecoyMethodGiven ? DecoyMethod : DEFAULT_LIBRARY_BUILD_DECOY_METHOD;

        /// <summary>
        /// True when <c>--decoy-method</c> was given, which a library that supplies its own
        /// decoys refuses.
        /// </summary>
        public bool DecoyMethodGiven { get; set; }

        /// <summary>
        /// Whether library already contains decoys. When true (or when
        /// <see cref="DecoyMethod"/> = <see cref="DecoyMethod.FromLibrary"/>),
        /// <c>DecoyGenerator</c> is skipped and existing entries are
        /// scanned for <see cref="DecoyPrefixes"/> matches on their
        /// protein accessions; matching entries get
        /// <see cref="LibraryEntry.IsDecoy"/> = true and the high bit of
        /// their <see cref="LibraryEntry.Id"/> set.
        /// </summary>
        public bool DecoysInLibrary { get; set; }

        /// <summary>
        /// Whether the library supplies its own decoys, so the load must mark and pair them and
        /// Osprey generates none: <see cref="DecoysInLibrary"/>, or its synonym
        /// <see cref="DecoyMethod.FromLibrary"/>. Treating the two as one is what fixed
        /// library-decoy mode silently falling through to Reverse generation. The one
        /// definition: the load, scoring and the argument checks all ask it here, so they
        /// cannot disagree about which searches generate.
        /// </summary>
        public bool LibrarySuppliesDecoys => DecoysInLibrary || DecoyMethod == DecoyMethod.FromLibrary;

        /// <summary>
        /// Protein-accession prefixes that identify decoys when the
        /// library already contains them (case-insensitive). Default
        /// covers the three common conventions: Osprey's own
        /// <c>DECOY_</c>, plus <c>rev_</c> / <c>decoy_</c> used by tools
        /// like DIA-NN, EncyclopeDIA, and Carafe.
        /// Maps to Rust <c>OspreyConfig::decoy_prefixes</c>.
        /// </summary>
        public List<string> DecoyPrefixes { get; set; } = new List<string>
        {
            @"DECOY_",
            @"rev_",
            @"decoy_",
        };

        /// <summary>
        /// Minimum fraction of decoys that must pair successfully with a
        /// target when <see cref="DecoysInLibrary"/> is set. Below this,
        /// Osprey bails with a clear error rather than running with
        /// broken target-decoy competition (FDR would be optimistic).
        /// Maps to Rust <c>OspreyConfig::decoy_pair_min_fraction</c>.
        /// </summary>
        public double DecoyPairMinFraction { get; set; } = 0.80;

        /// <summary>
        /// Optional path to a FDRBench-style pairing manifest (5-column
        /// TSV: <c>sequence, decoy, proteins, peptide_type,
        /// peptide_pair_index</c>). When set together with
        /// <see cref="DecoysInLibrary"/>, the pipeline runs manifest-based
        /// pairing first and then falls back to composition-based pairing
        /// for decoys the manifest didn't cover. Recommended for
        /// FDRBench-generated entrapment libraries.
        /// Maps to Rust <c>OspreyConfig::decoy_pairing_manifest</c>.
        /// </summary>
        public string DecoyPairingManifestPath { get; set; }

        /// <summary>The classifier first-pass Percolator trains: the linear SVM or gradient-boosted
        /// trees. Set from <see cref="OspreyEnvironment.FdrModel"/> when the command line is parsed,
        /// and otherwise by <see cref="ApplyResolutionMode"/> from the resolution's
        /// <see cref="ResolutionDefaults"/>; nothing else reads OSPREY_FDR_MODEL.</summary>
        public FdrClassifier FdrClassifier { get; set; } = FdrClassifier.LinearSvm;

        /// <summary>True when OSPREY_FDR_MODEL chose <see cref="FdrClassifier"/>, which the resolution's default does not replace.</summary>
        public bool FdrClassifierGiven { get; set; }

        /// <summary>
        /// How a precursor's detection is boosted by the other detections of its protein
        /// (<c>--protein-boost</c>). Unless the command line gives it, <see cref="ApplyResolutionMode"/>
        /// sets it from the resolution's <see cref="ResolutionDefaults"/>; a configuration that never
        /// learns its resolution keeps the legacy <see cref="ProteinBoost.off"/>: no protein-best column,
        /// as before the choice.
        /// </summary>
        public ProteinBoost ProteinBoost { get; set; } = ResolutionDefaults.LEGACY.ProteinBoost;

        /// <summary>
        /// True under <see cref="ProteinBoost.best"/>: the first pass trains with the protein-best column
        /// (issue #4580). Round 2 of the two-round first-pass training and every score pass after it read,
        /// for each candidate, the best round-1 score among the other peptides of its protein in that run
        /// (a paired decoy reads its target's value; the floor is the run's decoy median). It needs the
        /// two-round training, so with <c>OSPREY_GBT_PREFILTER_SIZE</c> unset the first pass trains two
        /// rounds at <see cref="OspreyEnvironment.PROTEIN_BEST_PREFILTER_SIZE"/> rows. Without it the first
        /// pass is the one-round training that preceded it, bit for bit. Keyed in every FDR validity key
        /// when true.
        /// </summary>
        public bool ProteinBest => ProteinBoost == ProteinBoost.best;

        /// <summary>
        /// True under <see cref="ProteinBoost.bonus"/>: each run's first-pass model trains without the
        /// protein-best column, and its calibrated scores then gain the post-classifier protein bonus
        /// (<see cref="ProteinBonusLevel"/>; OSPREY_PROTEIN_BONUS_WEIGHT, OSPREY_PROTEIN_BONUS_SET_Q) before
        /// the run's q-values are computed. Keyed in every FDR validity key when true.
        /// </summary>
        public bool ProteinBonus => ProteinBoost == ProteinBoost.bonus;

        /// <summary>True when the command line gave <c>--protein-boost</c>, which the resolution's default does not replace.</summary>
        public bool ProteinBoostGiven { get; set; }

        /// <summary>The lowest <see cref="ProteinBonusLevel"/>.</summary>
        public const int PROTEIN_BONUS_MIN_LEVEL = 1;

        /// <summary>The highest <see cref="ProteinBonusLevel"/>.</summary>
        public const int PROTEIN_BONUS_MAX_LEVEL = 10;

        /// <summary>The default <see cref="ProteinBonusLevel"/>: weight 0.03.</summary>
        public const int PROTEIN_BONUS_DEFAULT_LEVEL = 6;

        /// <summary>The bonus weight each <see cref="ProteinBonusLevel"/> step adds: level 1 is 0.005, level 10 is 0.05.</summary>
        public const double PROTEIN_BONUS_WEIGHT_PER_LEVEL = 0.005;

        /// <summary>
        /// How strongly <see cref="ProteinBoost.bonus"/> boosts (<c>--protein-bonus</c>), a level from
        /// <see cref="PROTEIN_BONUS_MIN_LEVEL"/> to <see cref="PROTEIN_BONUS_MAX_LEVEL"/> mapped linearly onto
        /// the bonus weight (<see cref="PROTEIN_BONUS_WEIGHT_PER_LEVEL"/> per step), so the command line
        /// stays inside the measured range while the weight remains an implementation detail.
        /// OSPREY_PROTEIN_BONUS_WEIGHT overrides the weight it maps to.
        /// </summary>
        public int ProteinBonusLevel { get; set; } = PROTEIN_BONUS_DEFAULT_LEVEL;

        /// <summary>
        /// True when the command line gave <c>--protein-bonus</c>, which implies <see cref="ProteinBoost.bonus"/>
        /// unless <c>--protein-boost</c> was also given; the resolution's default does not replace it.
        /// </summary>
        public bool ProteinBonusLevelGiven { get; set; }

        /// <summary>
        /// How the second pass assigns reported q-values: <see cref="OspreyEnvironment.PASS2_QVALUE_TRANSFER"/>,
        /// for every <see cref="ProteinBoost"/> and resolution. The only mode left; the name stays in the
        /// validity keys and the log, and the developer variable OSPREY_PASS2_QVALUE accepts no other value.
        /// </summary>
        public string Pass2QValue => OspreyEnvironment.Pass2QValueOverride ?? OspreyEnvironment.PASS2_QVALUE_TRANSFER;

        /// <summary>
        /// The scoring settings that default by resolution and have no command-line option: the XIC
        /// count, the correlation re-extraction tolerance, the reference XIC, the local RT tolerance,
        /// the tc_* window and out-of-fold gbdt scoring. <see cref="ApplyResolutionMode"/> sets them
        /// from the resolution's <see cref="ResolutionDefaults"/>; until then they are the legacy
        /// ones. Either way a developer variable that sets one replaces its default
        /// (<see cref="OspreyEnvironment.OverrideScoringSettings"/>).
        /// </summary>
        public ScoringSettings Scoring { get; set; } =
            OspreyEnvironment.OverrideScoringSettings(ResolutionDefaults.LEGACY.Scoring);

        /// <summary>
        /// The PIN features the FDR classifier trains on (<c>--feature-set</c>): the 21 core features,
        /// the chosen default set, or every feature. Null when the command line did not say, which means
        /// <see cref="OspreyFeatureSet.@default"/> at either resolution (<c>PinFeatureMask.FeatureSetFor</c>).
        /// OSPREY_FEATURE_MASK, when set, overrides it.
        /// </summary>
        public OspreyFeatureSet? FeatureSet { get; set; }

        /// <summary>
        /// Write the protein-group report (<c>&lt;output&gt;.protein_groups.tsv</c>) at the
        /// end of the run: one row per target protein group with its member accessions
        /// (how the proteins were grouped), the unique (representative) and shared
        /// peptides supporting it, the group q-value, and whether it passes protein FDR.
        /// ON by default -- it is the user-facing answer to "which proteins did you
        /// detect, and on what evidence"; the former <c>cs_stage7_protein_fdr.tsv</c> is a
        /// counts-only cross-impl diagnostic, not this. There is no CLI switch to turn it
        /// off (only <c>--diagnostics-only</c> or an absent <c>-o</c> skips it). Additive
        /// (a new file), so byte-parity gates that compare the blib + Stage-7 dump are
        /// unaffected.
        /// </summary>
        public bool WriteProteinReport { get; set; } = true;

        /// <summary>
        /// Write the summary report (<c>&lt;output&gt;.stats.tsv</c>): one row per replicate
        /// with its precursors, peptides, and protein groups passing FDR, plus a final
        /// experiment-level row. Modeled on DIA-NN's per-run <c>stats.tsv</c>, with the
        /// per-replicate protein count computed by an INDEPENDENT run-level protein FDR
        /// (its own parsimony + picked-protein FDR on that replicate) so it is a true
        /// per-run number, not a slice of the experiment set. ON by default, with no CLI
        /// switch to turn it off. Additive, so byte-parity gates are unaffected.
        /// </summary>
        public bool WriteSummaryReport { get; set; } = true;


        /// <summary>
        /// --model-diagnostics: emit a single self-contained interactive HTML
        /// report of the trained scoring model + FDR calibration (feature
        /// contributions, target/decoy/entrapment score densities, q-value to
        /// FDP calibration, paired decoy-win fraction) when first-pass FDR
        /// completes. A user-facing deliverable, distinct from the OSPREY_DIAGNOSTICS bisection
        /// dumps; opt-in and off the default output path (writes only its own
        /// HTML file), so it does not affect any other output. Runtime toggle
        /// only -- intentionally NOT part of any identity hash.
        /// </summary>
        public bool ModelDiagnostics { get; set; }

        /// <summary>
        /// --check-for-updates, --update or --update-notice: a command of its own about a newer
        /// published version of Osprey, which runs and exits with no search. Null for a run.
        /// </summary>
        public OspreyUpdateCommand? UpdateCommand { get; set; }
        /// <summary>
        /// The argument of <see cref="UpdateCommand"/> as typed, when other arguments came
        /// with it, which it refuses. Null when it is alone, as it must be.
        /// </summary>
        public string UpdateCommandNotAlone { get; set; }
        /// <summary>
        /// What else was on the command line when <see cref="UpdateCommandNotAlone"/> is set,
        /// for the message that refuses it.
        /// </summary>
        public IList<string> UpdateCommandOtherArguments { get; set; }

        /// <summary>
        /// --keep-scores-parquet: also write each run's features - every scalar and feature
        /// column - beside its stub scores parquet, <c>&lt;stem&gt;.features.parquet</c> from the
        /// first pass and <c>&lt;stem&gt;.features-reconciled.parquet</c> from the second, so a
        /// later run can train the run's model again without scoring it again. Not part of any
        /// identity hash: it adds files and changes none.
        /// </summary>
        public bool KeepScoresParquet { get; set; }

        /// <summary>
        /// Leave the entrapment peptides, and the protein groups made only of entrapment
        /// proteins, out of the result (<c>--strip-entrapment</c>): the .blib and the reports.
        /// They still run through every stage as targets and are read by the FDRBench input and
        /// the model diagnostics, so the audited run is the reported run. Output-only, so not
        /// part of any identity hash.
        /// </summary>
        public bool StripEntrapment { get; set; }

        /// <summary>
        /// --timestamp: prefix each output line with [yyyy/MM/dd HH:mm:ss]. Runtime
        /// output decoration only -- not part of any identity hash.
        /// </summary>
        public bool IsTimeStamped { get; set; }

        /// <summary>
        /// --memstamp: prefix each output line with managed and private memory (MB).
        /// Pairs with <see cref="IsTimeStamped"/> for perfviz. Runtime-only.
        /// </summary>
        public bool IsMemStamped { get; set; }

        /// <summary>
        /// --diskstamp: write a [DISK] line with the used-space change on the volume holding the
        /// run's artifact directory since the run started, at start, every minute, at each task boundary and at the
        /// end (<see cref="DiskStamper"/>). Runtime-only.
        /// </summary>
        public bool IsDiskStamped { get; set; }

        /// <summary>
        /// --log-file: redirect all output to this file instead of stderr. Null leaves
        /// output on stderr. Runtime-only.
        /// </summary>
        public string LogFilePath { get; set; }

        /// <summary>
        /// The command line this run was given, as one line of text, recorded in the library it
        /// writes (<c>LibMetadata</c>, key <c>osprey.command</c>) so the library carries how it
        /// was made. Null (a config built in code) records nothing. Runtime-only.
        /// </summary>
        public string CommandLine { get; set; }

        /// <summary>
        /// --perf-stats: emit the gated machine-channel lines (every LogTag gated by
        /// IsPerfStats: [COUNT], [TIMING], [BENCH], [STAGE-WALL], [PATH], [TRAIN]) that the perf
        /// tools and regression.ps1 read. Off by default so the human log stays clean.
        /// Runtime-only.
        /// </summary>
        public bool PerfStats { get; set; }

        /// <summary>
        /// --task-files: print the files the selected task reads and writes for this command line,
        /// as the task declares them, and exit without running it. Runtime-only.
        /// </summary>
        public bool PrintTaskFiles { get; set; }

        /// <summary>
        /// --verbose: show implementer-grade detail that is hidden by default (e.g. the
        /// per-fold Percolator training iterations, which the default log collapses to one
        /// line per round). Runtime-only.
        /// </summary>
        public bool Verbose { get; set; }

        /// <summary>Inter-replicate peak reconciliation settings.</summary>
        public ReconciliationConfig Reconciliation { get; set; } = new ReconciliationConfig();

        /// <summary>
        /// The optional training export (<c>--training-export</c>), a PerFileRescoring output.
        /// Off by default, and in no identity hash: off, it is not declared at all.
        /// </summary>
        public TrainingExportConfig TrainingExport { get; set; } = new TrainingExportConfig();

        /// <summary>
        /// The one-command library build (<c>--fasta</c>): the library is predicted before the
        /// search and <see cref="LibrarySource"/> is set to it when it has been. Off by default,
        /// and in no identity hash of the search: the search keys on the library file it reads,
        /// whichever way the file came to exist.
        /// </summary>
        public LibraryBuildConfig LibraryBuild { get; set; } = new LibraryBuildConfig();

        /// <summary>Enable the coelution signal pre-filter.</summary>
        public bool PrefilterEnabled { get; set; } = !OspreyEnvironment.NoPrefilter;

        /// <summary>
        /// Demultiplex overlapping-window DIA into its narrow bins before searching
        /// (<c>--demux</c>). Enters the search hash only when enabled, so existing
        /// caches and goldens are unaffected while it is off.
        /// </summary>
        public DemuxMode DemuxMode { get; set; } = DemuxMode.off;

        /// <summary>
        /// Write each input's <c>.spectra.bin</c> the first time it is read, for the second-pass
        /// re-score and later searches to read (<c>--spectra-cache on</c>). Off, the default, no cache
        /// is written: per-file scoring and the re-score each read the input itself, which with one
        /// reader ahead of the lanes (<c>SpectraPrefetcher</c>) measured as fast as reading the caches
        /// on one file lane, and faster than a first run that writes them. A cache that already
        /// exists is read either way. Not in the search hash: the output is the same.
        /// </summary>
        public bool SpectraCache { get; set; }

        /// <summary>
        /// Protein-level FDR threshold. Optional on the command line
        /// (<c>--protein-fdr</c>); when unset, <see cref="EffectiveProteinFdr"/>
        /// falls back to <see cref="DefaultProteinFdr"/>. To match Rust osprey
        /// (where <c>config.protein_fdr</c> is a plain f64, default 0.01, and the
        /// protein-FDR machinery runs unconditionally), the presence of this value
        /// no longer gates whether protein parsimony / picked-protein FDR / the
        /// second Percolator pass run -- those always run. It only sets the
        /// threshold used for the passing-group count and <c>--fdr-level protein</c>
        /// output filtering.
        /// </summary>
        public double? ProteinFdr { get; set; }

        /// <summary>Default protein-FDR threshold applied when <c>--protein-fdr</c>
        /// is not supplied, matching Rust <c>config.protein_fdr</c> (default 0.01).</summary>
        public const double DefaultProteinFdr = 0.01;

        /// <summary>Protein-FDR threshold actually applied: <see cref="ProteinFdr"/>
        /// when supplied, else <see cref="DefaultProteinFdr"/>. Always defined so the
        /// protein-FDR machinery can run without a null check, matching Rust's
        /// always-present <c>config.protein_fdr</c>.</summary>
        public double EffectiveProteinFdr => ProteinFdr ?? DefaultProteinFdr;

        /// <summary>How to handle shared peptides for protein inference.</summary>
        public SharedPeptideMode SharedPeptides { get; set; } = SharedPeptideMode.All;

        /// <summary>
        /// FDR filtering level. Default <see cref="FdrLevel.Precursor"/> matches
        /// Rust osprey-core/src/config.rs (FdrLevel::default() = Precursor).
        /// Cross-impl bisection requires identical defaults; the previous
        /// <c>Both</c> default silently shifted every downstream q-value-gated
        /// step (compaction, Stage 7 detected-peptides filter, blib output)
        /// toward a stricter pool than Rust uses.
        /// </summary>
        public FdrLevel FdrLevel { get; set; } = FdrLevel.Precursor;

        /// <summary>
        /// INNER per-file main-search thread budget. Set by <c>--threads</c>.
        /// Divided across concurrent files (see <see cref="FileParallelism"/>)
        /// so total thread demand stays near the core count.
        /// </summary>
        public int NThreads { get; set; } = Environment.ProcessorCount;

        /// <summary>
        /// OUTER across-files parallelism request, set by <c>--parallel-files</c>.
        /// Default <see cref="Core.FileParallelism.Sequential"/> (one file at a
        /// time) is safe on any machine; <c>--parallel-files</c> opts into
        /// RAM/CPU-aware auto or an explicit count. Resolved to a concrete
        /// concurrent-file count at run time by <see cref="FileParallelismResolver"/>;
        /// not part of any identity / cache hash (a per-run scheduling decision).
        /// </summary>
        public FileParallelism FileParallelism { get; set; } = FileParallelism.Sequential;

        /// <summary>
        /// One stage's own across-files request, set by <c>--parallel-files-caching</c>,
        /// <c>--parallel-files-scoring</c> or <c>--parallel-files-rescoring</c>; null when that
        /// flag is absent and the stage shares <see cref="FileParallelism"/>. Like it, never part
        /// of any identity / cache hash.
        /// </summary>
        public FileParallelism? CachingFileParallelism { get; set; }

        /// <inheritdoc cref="CachingFileParallelism"/>
        public FileParallelism? ScoringFileParallelism { get; set; }

        /// <inheritdoc cref="CachingFileParallelism"/>
        public FileParallelism? RescoringFileParallelism { get; set; }

        /// <summary>
        /// The across-files request one stage runs under: its own flag when given, otherwise
        /// the shared <c>--parallel-files</c> (which is the sequential default when absent).
        /// <paramref name="argName"/> names the argument that decided, for the log line that
        /// reports the stage's count.
        /// </summary>
        public FileParallelism GetFileParallelism(FileStage stage, out string argName)
        {
            FileParallelism? stageRequest;
            switch (stage)
            {
                case FileStage.Caching:
                    stageRequest = CachingFileParallelism;
                    argName = OspreyArgNames.PARALLEL_FILES_CACHING;
                    break;
                case FileStage.Scoring:
                    stageRequest = ScoringFileParallelism;
                    argName = OspreyArgNames.PARALLEL_FILES_SCORING;
                    break;
                case FileStage.Rescoring:
                    stageRequest = RescoringFileParallelism;
                    argName = OspreyArgNames.PARALLEL_FILES_RESCORING;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(stage), stage, null);
            }
            if (stageRequest.HasValue)
                return stageRequest.Value;
            argName = OspreyArgNames.PARALLEL_FILES;
            return FileParallelism;
        }

        /// <summary>
        /// HPC: when true, exit after Stage 5 + reconciliation planning,
        /// having written the boundary files
        /// (<c>&lt;stem&gt;.&lt;phase&gt;-pass.fdr_scores.bin</c> and
        /// <c>&lt;stem&gt;.reconciliation.json</c>) for each input file.
        /// Skips Stage 6 + 7 + 8. Set by <c>--task FirstPassFDR</c>. A behavior flag the
        /// first-pass task's own arms read (planning ends the run; no survivor loader is
        /// built) - not a membership flag: which stages run is <see cref="Includes"/>.
        /// </summary>
        public bool StopAfterStage5 { get; set; }

        /// <summary>
        /// HPC: when true, every run's reconciled parquet must carry
        /// <c>osprey.reconciled = "true"</c> in its footer metadata. Set
        /// by <c>--task SecondPassFDR</c>; the post-Stage-6 (reconciled)
        /// entry point. Stages 1-6 are skipped: the pipeline loads
        /// reconciled scores + the <c>.{1st,2nd}-pass.fdr_scores.bin</c>
        /// sidecars, then runs Stages 7-8 (second-pass FDR overlay,
        /// protein parsimony + picked-protein FDR, blib output). Mirrors
        /// Rust's <c>config.expect_reconciled_input</c>. A behavior flag (the strict
        /// reconciled-footer gate lives below the task library and reads it here) - not a
        /// membership flag: which stages run is <see cref="Includes"/>.
        /// </summary>
        public bool ExpectReconciledInput { get; set; }

        /// <summary>
        /// The single task selected by <c>--task &lt;Name&gt;</c> on the CLI, or null for
        /// the full pipeline (no <c>--task</c>). Set only through <see cref="SelectTask"/>,
        /// together with the <see cref="Pipeline"/> it runs and the flags it implies, so the
        /// CLI path cannot set one without the others or leave a previous selection's behind.
        /// The instance is the task itself - the same one the pipeline runs - so a task can
        /// ask whether it IS the selection by reference, and what it is is answered by the
        /// task through <see cref="ISelectableTask"/> rather than by a switch over its name.
        /// It has no input-KIND contract to enforce: every task takes the same data files,
        /// and the second seam that said "you handed me parquets, so Stage 1-4 is done" has
        /// retired.
        /// </summary>
        public ISelectableTask SelectedTask { get; private set; }

        /// <summary>
        /// The stages this run walks, in execution order: the pipeline the selection was
        /// resolved against, or the canonical pipeline when nothing is selected. Null until
        /// <see cref="SelectTask"/> is called, which a bare config in a unit test never does;
        /// every reader treats that as "no selection, the full pipeline". Position questions -
        /// does this run start after per-file scoring, does it run the final join - are
        /// answered from this list and the selection, never by a task describing where it
        /// sits.
        /// </summary>
        public IReadOnlyList<ISelectableTask> Pipeline { get; private set; }

        /// <summary>
        /// Select the task a run executes - or null for the full pipeline - together with the
        /// stages it runs, and let it set the flags it implies. The one place the selection,
        /// its pipeline and its flags are written together: the flags a selection derives are
        /// cleared first, so they hold exactly what this task sets and nothing a previous
        /// selection left. <see cref="ModelDiagnostics"/> is not among them -
        /// <c>--model-diagnostics</c> sets it on its own.
        /// </summary>
        public void SelectTask(ISelectableTask task, IReadOnlyList<ISelectableTask> pipeline)
        {
            if (task != null && pipeline == null)
                throw new ArgumentNullException(nameof(pipeline), @"A selected task must come with the pipeline it runs.");
            StopAfterStage5 = false;
            ExpectReconciledInput = false;
            DiagnosticsOnly = false;
            SelectedTask = task;
            Pipeline = pipeline;
            task?.ApplySelection(this);
        }

        /// <summary>
        /// Whether <paramref name="stage"/> is included in this run's driver loop - the one
        /// membership rule. Every stage is when nothing is selected. A selected task that is a
        /// stage of the pipeline it runs (an HPC node: one node = one task) is included alone,
        /// and the stages before it materialize on demand from their artifacts on disk. A
        /// selected task that is NOT a stage of the pipeline it runs is a selector that runs
        /// all of it - the diagnostics render - and every stage is included. Replaces the
        /// three membership flags (<c>NoJoin</c>, and the two above read as membership) that
        /// each stage's own predicate used to combine, which encoded one fan-out and one
        /// join over a pipeline that has two of each.
        /// </summary>
        public bool Includes(ISelectableTask stage)
        {
            if (SelectedTask == null || ReferenceEquals(SelectedTask, stage))
                return true;
            return !Pipeline.Contains(SelectedTask);
        }

        /// <summary>
        /// True under <c>--task ModelDiagnostics</c>: recompute the pass-2 view and write ONLY
        /// the report, suppressing the .blib, the protein/summary reports and the 2nd-pass FDR
        /// sidecars. The point is to be able to re-judge a diagnostics change on a completed
        /// large cohort without disturbing - or waiting for - the results it already produced.
        /// Every suppressed artifact is one this run would otherwise REWRITE with the same
        /// content it already holds, so skipping them costs nothing but the write. Set by
        /// that task's <see cref="ISelectableTask.ApplySelection"/>, like its two siblings.
        /// </summary>
        public bool DiagnosticsOnly { get; set; }

        /// <summary>
        /// Shallow clone for per-file ProcessFile() calls. The pipeline
        /// mutates a few fields (notably <see cref="FragmentTolerance"/>
        /// after MS2 calibration); cloning at the top of ProcessFile
        /// isolates each parallel file from the others. References to
        /// inner config objects (RtCalibration, Reconciliation, etc.)
        /// are shared because nothing mutates them per-file.
        /// </summary>
        public OspreyConfig ShallowClone()
        {
            return (OspreyConfig)this.MemberwiseClone();
        }

        /// <summary>
        /// Sets the resolution mode and the settings it implies. The one route by which both an
        /// explicit <c>--resolution</c> and a detected one reach the configuration, so the two
        /// produce the same search settings and the same <see cref="SearchIdentity"/>. The
        /// classifier and <c>--protein-boost</c> take the resolution's <see cref="ResolutionDefaults"/>
        /// unless OSPREY_FDR_MODEL or the command line chose them, and <see cref="Scoring"/> takes
        /// its defaults under the developer variables that set any of them. Unit
        /// resolution matches fragments within 0.5 m/z unless <c>--fragment-unit</c> or
        /// <c>--fragment-tolerance</c> said otherwise, and precursors within 1.0 m/z. The
        /// tolerances are replaced, never changed in place, because a shallow clone shares them.
        /// </summary>
        public void ApplyResolutionMode(ResolutionMode mode)
        {
            ResolutionMode = mode;
            DetectResolution = false;
            var defaults = ResolutionDefaults.For(mode);
            if (!FdrClassifierGiven)
                FdrClassifier = defaults.FdrClassifier;
            if (!ProteinBoostGiven && !ProteinBonusLevelGiven)
                ProteinBoost = defaults.ProteinBoost;
            Scoring = OspreyEnvironment.OverrideScoringSettings(defaults.Scoring);
            RtCalibration.MinRtTolerance = OspreyEnvironment.MinRtTolerance ?? defaults.MinRtTolerance;
            RtCalibration.LoessBandwidth = OspreyEnvironment.LoessBandwidth ?? defaults.LoessBandwidth;
            if (mode != ResolutionMode.UnitResolution)
                return;
            if (!FragmentUnitGiven)
            {
                FragmentTolerance = new FragmentToleranceConfig
                {
                    Tolerance = FragmentToleranceGiven ? FragmentTolerance.Tolerance : 0.5,
                    Unit = ToleranceUnit.Mz
                };
            }
            PrecursorTolerance = FragmentToleranceConfig.UnitResolution(1.0);
        }

        /// <summary>
        /// The bit-parity-critical identity hashing for this run. Split out
        /// of <see cref="OspreyConfig"/> into <see cref="SearchIdentity"/>
        /// so this type is only the configuration bag and the SHA hashing is
        /// its own single-responsibility unit. A fresh instance is returned
        /// per access; it reads this config's hash-affecting fields at call
        /// time, preserving the historical behavior of the former instance
        /// methods. The hash recipes live on <see cref="SearchIdentity"/>
        /// and MUST stay byte-identical with Rust for the settings Rust has. Generated decoys
        /// default to <see cref="DecoyMethod.Swap"/>, which Rust lacks, so a comparison with
        /// Rust passes <c>--decoy-method reverse</c>.
        /// </summary>
        public SearchIdentity Identity => new SearchIdentity(this);
    }

    /// <summary>
    /// Method used to generate decoy sequences. Derived from osprey-core/src/types.rs
    /// DecoyMethod; Rust's Shuffle, never implemented here, is gone, and Swap is Osprey's own.
    /// </summary>
    public enum DecoyMethod
    {
        Reverse,
        FromLibrary,
        /// <summary>
        /// Exchange the 2nd and penultimate residues (the positions DIA-NN mutates), keeping
        /// the composition and so the precursor m/z. An option (<c>--decoy-method swap</c>) while
        /// it is tested more widely: on SEA-AD, 82 files, it read 1.38% entrapment FDP at q 1%
        /// against 2.34% for <see cref="Reverse"/>.
        /// </summary>
        Swap
    }

    /// <summary>
    /// The user-facing name of a <see cref="DecoyMethod"/>, as it reads in "Generating {0}
    /// decoys". Skyline's <c>GetLocalizedString</c> pattern.
    /// </summary>
    public static class DecoyMethodExtension
    {
        private static string[] LOCALIZED_VALUES
        {
            get
            {
                return new[]
                {
                    OspreyCoreResources.DecoyMethodExtension_LOCALIZED_VALUES_reverse_sequence,
                    OspreyCoreResources.DecoyMethodExtension_LOCALIZED_VALUES_library_supplied,
                    OspreyCoreResources.DecoyMethodExtension_LOCALIZED_VALUES_swapped_sequence
                };
            }
        }

        public static string GetLocalizedString(this DecoyMethod val)
        {
            return LOCALIZED_VALUES[(int)val];
        }
    }

    /// <summary>
    /// Level at which FDR is controlled.
    /// Maps to osprey-core/src/types.rs FdrLevel.
    /// </summary>
    public enum FdrLevel
    {
        Precursor,
        Peptide,
        Both
    }

    /// <summary>
    /// The user-facing name of an <see cref="FdrLevel"/>, as it reads in "at 1.0% experiment-level
    /// {0} FDR". Skyline's <c>GetLocalizedString</c> pattern.
    /// </summary>
    public static class FdrLevelExtension
    {
        private static string[] LOCALIZED_VALUES
        {
            get
            {
                return new[]
                {
                    OspreyCoreResources.FdrLevelExtension_LOCALIZED_VALUES_precursor,
                    OspreyCoreResources.FdrLevelExtension_LOCALIZED_VALUES_peptide,
                    OspreyCoreResources.FdrLevelExtension_LOCALIZED_VALUES_precursor_and_peptide
                };
            }
        }

        public static string GetLocalizedString(this FdrLevel val)
        {
            return LOCALIZED_VALUES[(int)val];
        }
    }

    /// <summary>
    /// The classifier the semi-supervised Percolator framework trains for FDR estimation.
    /// Both values run the same framework - best-per-precursor dedup, peptide-grouped CV
    /// folds, positive-set iteration, target-decoy competition, q-values, PEP, and the
    /// projection / streaming plumbing around all of it - and differ ONLY in the model
    /// trained per fold. Selected by the OSPREY_FDR_MODEL environment variable
    /// (<see cref="OspreyEnvironment.FdrModel"/>), not by a command-line argument.
    ///
    /// <para>"Percolator" names that framework, not a classifier, so no value here is called
    /// Percolator. The framework is also not the original Percolator tool: it cross-validates
    /// during the SVM training iterations and assigns q-values by target-decoy competition
    /// rather than Storey-Tibshirani. The linear SVM is the classifier the original tool used,
    /// and it is the default and the production path.</para>
    ///
    /// <para>Rust's FdrMethod (osprey-core/src/config.rs) is Percolator, Mokapot and Simple,
    /// and has no trees. Osprey dropped the other two: Mokapot was never reachable here, and
    /// the simple target-decoy competition was removed (#4543).</para>
    /// </summary>
    public enum FdrClassifier
    {
        /// <summary>The linear SVM, the default and the production classifier.</summary>
        LinearSvm,
        /// <summary>Gradient-boosted decision trees in place of the linear SVM; implemented by
        /// Osprey.ML GradientBoostedTrees. EXPERIMENTAL, selected by
        /// <c>OSPREY_FDR_MODEL=gbdt</c>.</summary>
        Gbdt
    }

    /// <summary>
    /// Mass spectrometer resolution mode.
    /// Maps to osprey-core/src/types.rs ResolutionMode.
    /// </summary>
    public enum ResolutionMode
    {
        UnitResolution,
        HRAM
    }

    /// <summary>
    /// How a precursor's detection is boosted by the other detections of its protein
    /// (<c>--protein-boost</c>). The member names are the command-line values.
    /// </summary>
    public enum ProteinBoost
    {
        /// <summary>The protein-best training column in the first pass, with the transfer second pass. The default at both resolutions.</summary>
        best,
        /// <summary>No protein-best column: after each run's protein-blind model scores it, a bonus for the
        /// run's other confident detections on the candidate's protein, and the run's q-values computed
        /// again (<c>ProteinBonus</c>), with the transfer second pass.</summary>
        bonus,
        /// <summary>No protein boost: the transfer second pass alone. The legacy value, kept by a configuration that never learns its resolution.</summary>
        off
    }

    /// <summary>
    /// The named PIN feature sets the FDR classifier can train on (<c>--feature-set</c>), nested:
    /// <see cref="core"/> within <see cref="efficient"/> within <see cref="@default"/> within <see cref="all"/>.
    /// The member names are
    /// the command-line values. Osprey-only; there is no Rust counterpart.
    /// </summary>
    public enum OspreyFeatureSet
    {
        /// <summary>The 21 core features, PIN 0 to 20: the features Osprey had before the families.</summary>
        core,
        /// <summary>The core features and fewer family features than the default's, for fewer columns at a small detection cost (<c>PinFeatureMask.EFFICIENT_FEATURES</c>).</summary>
        efficient,
        /// <summary>The core features and the family features chosen for the default search (<c>PinFeatureMask.DEFAULT_FEATURES</c>).</summary>
        @default,
        /// <summary>Every PIN feature the resolution can use.</summary>
        all
    }

    /// <summary>
    /// The user-facing name of a <see cref="ResolutionMode"/>, echoing the <c>--resolution</c>
    /// values rather than the enum identifier. Skyline's <c>GetLocalizedString</c> pattern, so the
    /// move to resource strings replaces only the array contents.
    /// </summary>
    public static class ResolutionModeExtension
    {
        private static string[] LOCALIZED_VALUES
        {
            get
            {
                return new[]
                {
                    OspreyCoreResources.ResolutionModeExtension_LOCALIZED_VALUES_unit,
                    OspreyCoreResources.ResolutionModeExtension_LOCALIZED_VALUES_HRAM
                };
            }
        }

        public static string GetLocalizedString(this ResolutionMode val)
        {
            return LOCALIZED_VALUES[(int)val];
        }
    }

    /// <summary>
    /// How shared peptides are handled during protein inference.
    /// Maps to osprey-core/src/types.rs SharedPeptideMode.
    /// </summary>
    public enum SharedPeptideMode
    {
        All,
        Razor,
        Unique
    }

    /// <summary>
    /// Whether overlapping-window (staggered) DIA is demultiplexed before searching.
    /// Osprey-only; there is no Rust counterpart.
    /// </summary>
    public enum DemuxMode
    {
        /// <summary>Search spectra as acquired. The default while demux is validated.</summary>
        off,

        /// <summary>
        /// Detect the isolation scheme and demultiplex it when it overlaps; a
        /// non-overlapping run is searched as acquired.
        /// </summary>
        auto,
    }

    /// <summary>
    /// What a command line asks about a newer published version of Osprey.
    /// </summary>
    public enum OspreyUpdateCommand
    {
        /// <summary>--check-for-updates: ask now and say.</summary>
        check,
        /// <summary>--update: install the newer version.</summary>
        install,
        /// <summary>--update-notice=on</summary>
        notice_on,
        /// <summary>--update-notice=off</summary>
        notice_off,
    }
}
