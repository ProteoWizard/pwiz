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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using pwiz.Osprey.Core;
using pwiz.Osprey.FDR;
using pwiz.Osprey.IO;
using pwiz.Osprey.Scoring;
using pwiz.Quasar.Core.Output;
using pwiz.Quasar.IO;
using SearchSettings = pwiz.Quasar.Search.SearchSettings;

namespace pwiz.Quasar.Rescoring
{
    /// <summary>The settings of candidate rescoring (<c>--rescore</c> and its options).</summary>
    public sealed class RescoreSettings
    {
        /// <summary>The default rank cap: a spectrum's candidates enter the selection only to this rank.</summary>
        public const int DEFAULT_TOP_K = 10;

        /// <summary>The Quasar Search configuration (Sage JSON) whose production gate proposes the candidates.</summary>
        public string SearchConfigPath { get; set; }

        /// <summary>The FASTA in place of the configuration's, or null.</summary>
        public string FastaPath { get; set; }

        /// <summary>The prediction model (Osprey's tuned <c>osprey.model.zip</c>).</summary>
        public string ModelPath { get; set; }

        /// <summary>The Osprey executable the prediction runs through.</summary>
        public string OspreyExe { get; set; }

        /// <summary>The prediction cache folder; null puts it beside the output.</summary>
        public string CacheDirectory { get; set; }

        /// <summary>A blib predicted by the same model whose entries seed the cache, or null.</summary>
        public string CacheSeedPath { get; set; }

        /// <summary>An Osprey <c>.calibration.json</c> to score with in place of Quasar's own calibration, or null.</summary>
        public string CalibrationPath { get; set; }

        /// <summary>A spectrum's candidates enter the selection up to this rank by hyperscore; 0 takes all.</summary>
        public int TopK { get; set; } = DEFAULT_TOP_K;

        /// <summary>
        /// Several rank caps rescored in turn in one process (<c>--rescore-top-k 5,10,0</c>), each
        /// writing outputs named by its cap; null rescores <see cref="TopK"/> alone.
        /// </summary>
        public int[] TopKVariants { get; set; }

        /// <summary>Text added to the output names (<c>.top5</c>), empty for one variant.</summary>
        public string OutputSuffix { get; set; } = string.Empty;

        /// <summary>The variants to rescore: each cap of <see cref="TopKVariants"/> named by it, or these settings.</summary>
        public IEnumerable<RescoreSettings> Variants()
        {
            if (TopKVariants == null || TopKVariants.Length <= 1)
            {
                if (TopKVariants != null && TopKVariants.Length == 1)
                    TopK = TopKVariants[0];
                yield return this;
                yield break;
            }
            bool first = true;
            foreach (int topK in TopKVariants)
            {
                var variant = (RescoreSettings)MemberwiseClone();
                variant.TopKVariants = null;
                variant.TopK = topK;
                // The library is seeded once, by the first variant.
                if (!first)
                    variant.CacheSeedPath = null;
                first = false;
                variant.OutputSuffix = topK > 0 ? @".top" + topK.ToString(CultureInfo.InvariantCulture) : @".all";
                yield return variant;
            }
        }

        /// <summary>The q-value of the blib and the reported counts.</summary>
        public double Fdr { get; set; } = 0.01;

        /// <summary>
        /// Raw-scan mode (<c>--search raw</c>): candidates from the raw MS2 scans instead of the
        /// pseudo-spectra, filtered by hyperscore, one run of scans per pair (doc 13).
        /// </summary>
        public bool RawScans { get; set; }

        /// <summary>Raw-scan mode: preliminary hits fully scored per scan.</summary>
        public int MaxPreliminaryHits { get; set; } = RawScanSearch.DEFAULT_MAX_PRELIMINARY_HITS;

        /// <summary>Raw-scan mode: the per-charge hyperscore competition q a candidate must pass.</summary>
        public double FilterQ { get; set; } = HyperscoreFilter.DEFAULT_Q;

        /// <summary>
        /// Raw-scan mode: give each peptide specificity its own preliminary hits per scan and its own
        /// filter competition (<see cref="RawScanSearch.SplitBySpecificity"/>); null for on with a
        /// semi-specific digest only.
        /// </summary>
        public bool? SplitBySpecificity { get; set; }

        /// <summary>
        /// Raw-scan mode: Osprey finds and picks each entry's peak itself (median CWT peak detection
        /// in the calibrated RT window around its predicted RT, then Osprey's peak choice), as a
        /// normal Osprey search does, instead of scoring at the candidate's run of scans. This is
        /// what cross-run RT consensus and reconciliation build on.
        /// </summary>
        public bool OspreyPeaks { get; set; } = true;

        /// <summary>Raw-scan mode: persistent peaks only, kept in this many of <see cref="PersistSpan"/> consecutive scans; 0 is off.</summary>
        public int PersistRequired { get; set; } = DEFAULT_PERSIST_REQUIRED;

        public int PersistSpan { get; set; } = DEFAULT_PERSIST_SPAN;

        /// <summary>Raw-scan default: a peak is indexed when 2 of some 3 consecutive scans of its window have it.</summary>
        public const int DEFAULT_PERSIST_REQUIRED = 2;
        public const int DEFAULT_PERSIST_SPAN = 3;

        /// <summary>
        /// Raw-scan mode: write the selected target-decoy pairs to this TSV and stop before prediction
        /// (the spectrum-centric step of a multi-run search, whose pairs are merged by
        /// <see cref="LibraryFromPairs"/>).
        /// </summary>
        public string PairsOutPath { get; set; }

        /// <summary>
        /// Pair TSVs (<see cref="PairsOutPath"/>) to merge into one predicted library of targets and
        /// paired decoys, written to the pipeline's output path, for an Osprey search of every run.
        /// </summary>
        public IReadOnlyList<string> LibraryFromPairs { get; set; }

        /// <summary>Raw-scan diagnostic: write every scan's preliminary hits with this path prefix and stop.</summary>
        public string DumpPrefix { get; set; }

        /// <summary>
        /// Raw-scan mode: the peak width (minutes) whose half each pair's run is widened to around
        /// its apex; null measures it on the calibration peptides.
        /// </summary>
        public double? PeakWidth { get; set; }

        /// <summary>A predictor in place of Osprey's command line (tests).</summary>
        public IPrecursorPredictor Predictor { get; set; }
    }

    /// <summary>
    /// Candidate rescoring of one run in process (doc 13): Quasar Search's index-step candidates of
    /// every pseudo-spectrum, label-symmetric target-decoy pairs, predicted spectra and RT from a
    /// cache, Osprey's coelution scoring of every entry at its pair's best candidate spectrum
    /// (<see cref="ScoringContext.BoundaryOverrides"/>, one isolation window at a time through
    /// <see cref="CoelutionScorer.ScoreWindow"/>), and Osprey's per-run first-pass Percolator
    /// (<see cref="PercolatorEngine.ScoreRunWithOwnModel"/>) for run-level q-values. Writes
    /// <c>&lt;stem&gt;.rescore.tsv</c> (every scored entry) and <c>&lt;stem&gt;.rescore.blib</c> (targets
    /// passing the run precursor q).
    /// </summary>
    public sealed class CandidateRescoring
    {
        public const string EXT_TSV = @".rescore.tsv";
        public const string EXT_BLIB = @".rescore.blib";
        public const string DECOY_PREFIX = @"decoy_";

        /// <summary>The accession prefix of an entrapment protein, as the entrapment FASTAs name them.</summary>
        public const string ENTRAPMENT_PREFIX = @"ENTRAP_";

        /// <summary>The candidate file's footer key of <see cref="ENTRAPMENT_PREFIX"/>.</summary>
        public const string KEY_ENTRAPMENT_PREFIX = @"quasar.entrapment_prefix";

        /// <summary>The candidate file's footer key of the pair files it merged.</summary>
        public const string KEY_SOURCES = @"quasar.sources";

        /// <summary>The column separator of the TSV.</summary>
        private const char TAB = '\t';
        private const string COLUMN_SPECIFICITY = @"specificity";

        private readonly RescoreSettings _settings;
        private readonly int _threads;
        private readonly Action<string> _log;
        private readonly List<(string Step, double Seconds)> _timings = new List<(string Step, double Seconds)>();
        private StepMemory _memory;

        public CandidateRescoring(RescoreSettings settings, int threads, Action<string> log)
        {
            _settings = settings;
            _threads = Math.Max(1, threads);
            _log = log;
        }

        /// <summary>Each sub-step's wall time, in order.</summary>
        public IReadOnlyList<(string Step, double Seconds)> Timings => _timings;

        /// <summary>The scored entries of the last run, with their q-values.</summary>
        public List<RescoredEntry> Results { get; private set; }

        public int Pairs { get; private set; }

        /// <summary>
        /// Rescores the run: <paramref name="spectra"/> are its pseudo-spectra, <paramref name="run"/>
        /// its raw spectra; the outputs go beside <paramref name="outputPath"/> (the pseudo-spectrum mzML).
        /// </summary>
        public void Run(IReadOnlyList<PseudoSpectrum> spectra, RunData run, string outputPath)
        {
            using (_memory = new StepMemory())
            {
                var total = Stopwatch.StartNew();
                var clock = Stopwatch.StartNew();

                // Step 1: index-step candidates; Step 2: pairs.
                var searchSettings = ReadSearchSettings();
                var selector = new PairSelector { Top = 1 };
                var search = new CandidateSearch(searchSettings, _threads) { TopK = _settings.TopK };
                var targetPeptides = search.Run(spectra, selector);
                Lap(clock, @"candidates");
                _log(string.Format(QuasarResources.Rescore_Candidates, search.DatabasePeptides, search.SearchedSpectra,
                    search.Candidates, search.KeptCandidates, _settings.TopK > 0 ? _settings.TopK.ToString(CultureInfo.InvariantCulture) : @"all"));
                var pairs = selector.Select(i => BoundsOf(spectra[i]), targetPeptides, out var counts);
                targetPeptides = null;
                Lap(clock, @"selection");
                LogSelection(counts);
                RescorePairs(pairs, run, outputPath, false, total, clock);
            }
        }

        /// <summary>
        /// Raw-scan mode (doc 13): the candidates of every raw MS2 scan of <paramref name="run"/>
        /// (<see cref="RawScanSearch"/>), filtered by the per-charge hyperscore competition,
        /// collapsed into runs of consecutive scans (<see cref="ScanRuns"/>), and paired
        /// label-blind by <see cref="PairSelector"/>, each pair at its best run over both members;
        /// then rescored as <see cref="Run"/> rescores, each pair at its run widened to at least
        /// half the run's peak width around its apex. The outputs go beside
        /// <paramref name="outputPath"/>. <paramref name="readSeconds"/> is the time the raw file
        /// took to read, for the timings.
        /// </summary>
        public void RunRawScans(RunData run, string outputPath, double readSeconds)
        {
            using (_memory = new StepMemory())
            {
                var total = Stopwatch.StartNew();
                var clock = Stopwatch.StartNew();
                _timings.Add((@"raw read", readSeconds));
                var pairs = FindRawPairs(run, outputPath, clock);
                if (pairs == null)
                    return;
                if (_settings.PairsOutPath != null)
                {
                    WritePairs(_settings.PairsOutPath, pairs);
                    _log(string.Format(QuasarResources.Rescore_Pairs_written, pairs.Count, _settings.PairsOutPath));
                    return;
                }
                RescorePairs(pairs, run, outputPath, true, total, clock);
            }
        }

        /// <summary>
        /// The raw-scan candidates of <paramref name="run"/> as <see cref="RunRawScans"/> selects
        /// them, unscored, for a candidate file of one run or several (<see cref="WriteCandidates(string, IReadOnlyList{ValueTuple{string, IReadOnlyList{RescorePair}}})"/>);
        /// null when the search only dumped its preliminary hits.
        /// </summary>
        public List<RescorePair> FindRawCandidates(RunData run, string outputPath, double readSeconds)
        {
            using (_memory = new StepMemory())
            {
                _timings.Add((@"raw read", readSeconds));
                return FindRawPairs(run, outputPath, Stopwatch.StartNew());
            }
        }

        /// <summary>
        /// Writes the candidates of <paramref name="runs"/> as one candidate file: each run's
        /// pairs, merged by target as pair files are (<see cref="MergePairs"/>).
        /// </summary>
        public void WriteCandidates(string path, IReadOnlyList<(string Source, IReadOnlyList<RescorePair> Pairs)> runs)
        {
            var merged = MergePairs(runs.SelectMany(r => r.Pairs.Select(p => (p.Target, p.Decoy, p.Proteins))));
            var written = WriteCandidates(path, merged, runs.Select(r => r.Source));
            _log(string.Format(QuasarResources.Rescore_Candidates_written_for_runs, written.Pairs, runs.Count, written.Entrapment,
                written.Unnamed, path));
        }

        private List<RescorePair> FindRawPairs(RunData run, string outputPath, Stopwatch clock)
        {
            {
                var searchSettings = ReadSearchSettings();
                if (RawScanSearch.ApplyTrypticIndexDefaults(searchSettings))
                    _log(QuasarResources.RawScan_Tryptic_index_defaults);
                var search = new RawScanSearch(searchSettings, _threads, _log)
                {
                    MaxPreliminaryHits = _settings.MaxPreliminaryHits,
                    FilterQ = _settings.FilterQ,
                    SplitBySpecificity = _settings.SplitBySpecificity ?? RawScanSearch.IsSemiSpecific(searchSettings),
                    PersistRequired = _settings.PersistRequired,
                    PersistSpan = _settings.PersistSpan,
                    DumpPrefix = _settings.DumpPrefix,
                    StepDone = step => Lap(clock, step)
                };
                if (search.SplitBySpecificity)
                    _log(string.Format(QuasarResources.RawScan_Specificity_split, search.MaxPreliminaryHits));
                string outputDirectory = Path.GetDirectoryName(Path.GetFullPath(outputPath)) ?? string.Empty;
                var candidates = search.Run(run, outputDirectory);
                if (candidates == null)
                {
                    _log(string.Format(QuasarResources.RawScan_Dumped, search.Candidates, search.Scans.Count, _settings.DumpPrefix));
                    return null;
                }
                _log(string.Format(QuasarResources.RawScan_Search, search.Scans.Count, search.Ms2Scans, search.ProcessSeconds,
                    search.Peptides.Length, search.DatabasePeptides, search.PrefilterChunks, search.DatabaseSeconds,
                    search.Candidates, search.MaxPreliminaryHits, search.SearchSeconds));
                foreach (var group in search.Filter.Summary)
                {
                    if (search.SplitBySpecificity)
                    {
                        _log(string.Format(QuasarResources.RawScan_Filter_group, group.Charge, group.Specificity, group.Psms,
                            group.Decoys, group.KeptTargets, group.KeptDecoys, group.Threshold));
                    }
                    else
                    {
                        _log(string.Format(QuasarResources.RawScan_Filter_charge, group.Charge, group.Psms, group.Decoys,
                            group.KeptTargets, group.KeptDecoys, group.Threshold));
                    }
                }
                _log(string.Format(QuasarResources.RawScan_Filter, search.FilterQ, candidates.Count, search.Candidates, search.FilterSeconds));

                // Runs of scans, each form's best; the pairs from the forms' best runs, label-blind.
                var collapser = new ScanRuns();
                var runs = collapser.BestRuns(candidates, search.Scans);
                candidates = null;
                _log(string.Format(QuasarResources.RawScan_Runs, collapser.Runs, collapser.MaxGap, collapser.SingleScanRuns,
                    runs.Count(r => !r.Decoy), runs.Count(r => r.Decoy)));
                var pairs = SelectRawPairs(search, runs, out var counts);
                search = null;
                Lap(clock, @"runs and selection");
                LogSelection(counts);
                return pairs;
            }
        }

        /// <summary>
        /// The pairs of the forms' best runs: each form enters <see cref="PairSelector"/> with its
        /// best run as its one hit (the run's index as the hit's spectrum), its proteins and the
        /// decoy collisions from one pass over the FASTA digest, so nothing of the whole database
        /// is held.
        /// </summary>
        private List<RescorePair> SelectRawPairs(RawScanSearch search, List<ScanRun> runs, out SelectionCounts counts)
        {
            var clock = Stopwatch.StartNew();
            var peptides = search.Peptides;
            var modifications = search.Modifications;
            var forms = new PeptideForm[runs.Count];
            var targetSequences = new HashSet<string>(StringComparer.Ordinal);
            var decoySequences = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < runs.Count; i++)
            {
                forms[i] = CandidateSearch.ToForm(peptides[runs[i].Peptide], modifications, runs[i].Charge);
                var target = runs[i].Decoy ? forms[i].Reverse() : forms[i];
                targetSequences.Add(target.Sequence);
                decoySequences.Add(target.Reverse().FoldedSequence);
            }
            var proteins = FastaDigest.Proteins(search.Fasta, search.Parameters, targetSequences, decoySequences, _threads,
                out var collisions);
            _log(string.Format(QuasarResources.RawScan_Proteins, proteins.Count, targetSequences.Count, collisions.Count,
                clock.Elapsed.TotalSeconds));
            var selector = new PairSelector { Top = 1 };
            for (int i = 0; i < runs.Count; i++)
            {
                var target = runs[i].Decoy ? forms[i].Reverse() : forms[i];
                proteins.TryGetValue(target.Sequence, out var accessions);
                selector.Add(forms[i], runs[i].Decoy, accessions,
                    new[] { new CandidateHit(runs[i].Hyperscore, i, runs[i].Decoy) });
            }
            return selector.Select(i => runs[i].Bounds, collisions, out counts);
        }

        /// <summary>
        /// One pair per line: target sequence, target modification masses, charge, decoy sequence,
        /// decoy modification masses, proteins, and the target's specificity
        /// (<see cref="PeptideSpecificity"/>, which the decoy shares).
        /// </summary>
        internal static void WritePairs(string path, IEnumerable<RescorePair> pairs)
        {
            using (var writer = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 20))
            {
                writer.WriteLine(string.Join(TAB, @"target", @"target_mods", @"charge", @"decoy", @"decoy_mods", @"proteins", COLUMN_SPECIFICITY));
                foreach (var pair in pairs)
                {
                    writer.WriteLine(string.Join(TAB, pair.Target.Sequence, Masses(pair.Target.ModMasses),
                        pair.Target.Charge.ToString(CultureInfo.InvariantCulture), pair.Decoy.Sequence, Masses(pair.Decoy.ModMasses),
                        string.Join(@";", pair.Proteins), pair.Target.Specificity));
                }
            }
        }

        /// <summary>
        /// The pairs of every file, merged by target form: a target found in several runs is one
        /// pair, with the union of its proteins, in first-seen order, and its most specific
        /// specificity. A file before the specificity column reads as fully specific.
        /// </summary>
        /// <summary>
        /// Merges the pair TSVs (<see cref="RescoreSettings.LibraryFromPairs"/>) and writes them,
        /// unpredicted, as Quasar's candidate file (<see cref="QuasarCandidates"/>) for Osprey to
        /// predict a library from and tune on: each target and the decoy it competed against, its
        /// proteins (a decoy's under <see cref="DECOY_PREFIX"/>), specificity, and the entrapment
        /// flag of a target whose every protein is <see cref="ENTRAPMENT_PREFIX"/>. A pair with a
        /// modification the prediction cannot name is left out, as the prediction leaves it out.
        /// </summary>
        public void WriteCandidates(string path)
        {
            var clock = Stopwatch.StartNew();
            var written = WriteCandidates(path, ReadPairs(_settings.LibraryFromPairs), _settings.LibraryFromPairs);
            _log(string.Format(QuasarResources.Rescore_Candidates_written, _settings.LibraryFromPairs.Count, written.Pairs, written.Entrapment,
                written.Unnamed, path, clock.Elapsed.TotalSeconds));
        }

        /// <summary>
        /// Writes <paramref name="pairs"/> as a candidate file (see <see cref="WriteCandidates(string)"/>),
        /// recording <paramref name="sources"/>, the runs or pair files they came from; returns the
        /// pairs written, how many of entrapment proteins, and how many left out unnamed.
        /// </summary>
        private static (int Pairs, int Entrapment, int Unnamed) WriteCandidates(string path,
            IReadOnlyList<(PeptideForm Target, PeptideForm Decoy, string[] Proteins)> pairs, IEnumerable<string> sources)
        {
            var rows = new List<QuasarCandidate>(pairs.Count * 2);
            int unnamed = 0, entrapment = 0;
            foreach (var pair in pairs)
            {
                bool isEntrapment = pair.Proteins.Length > 0 && pair.Proteins.All(p => p.StartsWith(ENTRAPMENT_PREFIX, StringComparison.Ordinal));
                int id = rows.Count / 2 + 1;
                var target = CandidateRow(pair.Target, id, false, isEntrapment, pair.Proteins);
                var decoy = CandidateRow(pair.Decoy, id, true, isEntrapment, pair.Proteins.Select(p => DECOY_PREFIX + p).ToArray());
                if (target == null || decoy == null)
                {
                    unnamed++;
                    continue;
                }
                rows.Add(target);
                rows.Add(decoy);
                if (isEntrapment)
                    entrapment++;
            }
            var metadata = new Dictionary<string, string>
            {
                { QuasarCandidates.KEY_DECOY_PREFIX, DECOY_PREFIX },
                { KEY_ENTRAPMENT_PREFIX, ENTRAPMENT_PREFIX },
                { KEY_SOURCES, string.Join(@";", sources.Select(Path.GetFullPath)) }
            };
            new QuasarCandidates(Array.Empty<string>(), metadata, rows).Write(path);
            return (rows.Count / 2, entrapment, unnamed);
        }

        internal static List<(PeptideForm Target, PeptideForm Decoy, string[] Proteins)> ReadPairs(IEnumerable<string> paths)
        {
            return MergePairs(paths.SelectMany(ReadPairFile));
        }

        /// <summary>
        /// Pairs merged by target, in the order first seen: a target found more than once keeps
        /// every protein, and the most specific class, which its decoy shares.
        /// </summary>
        internal static List<(PeptideForm Target, PeptideForm Decoy, string[] Proteins)> MergePairs(
            IEnumerable<(PeptideForm Target, PeptideForm Decoy, IReadOnlyList<string> Proteins)> pairs)
        {
            var merged = new List<(PeptideForm Target, PeptideForm Decoy, List<string> Proteins)>();
            var byTarget = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var pair in pairs)
            {
                if (byTarget.TryGetValue(pair.Target.Key, out int index))
                {
                    if (pair.Target.Specificity < merged[index].Target.Specificity)
                    {
                        merged[index].Target.Specificity = pair.Target.Specificity;
                        merged[index].Decoy.Specificity = pair.Target.Specificity;
                    }
                    foreach (string protein in pair.Proteins)
                    {
                        if (!merged[index].Proteins.Contains(protein))
                            merged[index].Proteins.Add(protein);
                    }
                    continue;
                }
                byTarget.Add(pair.Target.Key, merged.Count);
                merged.Add((pair.Target, pair.Decoy, pair.Proteins.ToList()));
            }
            return merged.Select(m => (m.Target, m.Decoy, m.Proteins.ToArray())).ToList();
        }

        private static IEnumerable<(PeptideForm Target, PeptideForm Decoy, IReadOnlyList<string> Proteins)> ReadPairFile(string path)
        {
            int specificityColumn = Array.IndexOf(File.ReadLines(path).First().Split(TAB), COLUMN_SPECIFICITY);
            foreach (string line in File.ReadLines(path).Skip(1))
            {
                var f = line.Split(TAB);
                int charge = int.Parse(f[2], CultureInfo.InvariantCulture);
                var specificity = specificityColumn >= 0
                    ? (PeptideSpecificity)Enum.Parse(typeof(PeptideSpecificity), f[specificityColumn])
                    : PeptideSpecificity.full;
                var target = new PeptideForm(f[0], ParseMasses(f[1], f[0].Length), charge) { Specificity = specificity };
                var decoy = new PeptideForm(f[3], ParseMasses(f[4], f[3].Length), charge) { Specificity = specificity };
                yield return (target, decoy, f[5].Length > 0 ? f[5].Split(';') : Array.Empty<string>());
            }
        }

        private static QuasarCandidate CandidateRow(PeptideForm form, int pair, bool decoy, bool entrapment, string[] proteins)
        {
            if (!form.TryGetAlphabaseMods(out string names, out string sites))
                return null;
            return new QuasarCandidate
            {
                Pair = pair,
                Decoy = decoy,
                Entrapment = entrapment,
                Sequence = form.Sequence,
                Mods = names,
                ModSites = sites,
                ModMasses = string.Join(@";", form.ModMasses.Where(m => m != 0).Select(m => m.ToString(@"R", CultureInfo.InvariantCulture))),
                Charge = form.Charge,
                Proteins = string.Join(@";", proteins),
                Specificity = form.Specificity
            };
        }

        private static string Masses(double[] masses)
        {
            return string.Join(@",", masses.Select(m => m.ToString(@"R", CultureInfo.InvariantCulture)));
        }

        private static double[] ParseMasses(string text, int length)
        {
            var masses = text.Split(',').Select(m => double.Parse(m, CultureInfo.InvariantCulture)).ToArray();
            if (masses.Length != length)
                throw new InvalidDataException(string.Format(QuasarResources.Rescore_Pairs_bad_masses, masses.Length, length));
            return masses;
        }

        /// <summary>
        /// Merges the pair TSVs (<see cref="RescoreSettings.LibraryFromPairs"/>), predicts what the
        /// cache does not hold, and writes the targets and their paired decoys as one Osprey library
        /// (<c>DecoyPairs</c> table, decoys under <see cref="DECOY_PREFIX"/>, predicted RTs) to
        /// <paramref name="libraryPath"/>: the library an Osprey search of every run uses, so a
        /// peptide found in any run is searched in all of them.
        /// </summary>
        public void BuildLibrary(string libraryPath)
        {
            var clock = Stopwatch.StartNew();
            var pairs = ReadPairs(_settings.LibraryFromPairs);
            string cacheDirectory = _settings.CacheDirectory ??
                                    Path.Combine(Path.GetDirectoryName(Path.GetFullPath(libraryPath)) ?? string.Empty, @"rescore-cache");
            var predictor = _settings.Predictor ?? new OspreyCliPredictor(_settings.OspreyExe, _settings.ModelPath, _threads, _log);
            var cache = new PredictionCache(cacheDirectory, predictor, _threads);
            var requests = new List<PredictionRequest>(pairs.Count * 2);
            foreach (var pair in pairs)
            {
                requests.Add(new PredictionRequest(pair.Target, string.Join(@";", pair.Proteins)));
                requests.Add(new PredictionRequest(pair.Decoy, string.Join(@";", pair.Proteins.Select(p => DECOY_PREFIX + p))));
            }
            var predicted = cache.Get(requests, false);
            _log(string.Format(QuasarResources.Rescore_Prediction, cache.Reused, cache.Predicted, cache.Missing,
                cache.ReadTime.TotalSeconds, cache.PredictTime.TotalSeconds, cache.WriteTime.TotalSeconds, cache.LibraryPath));
            var library = new List<LibraryEntry>(pairs.Count * 2);
            for (int p = 0; p < pairs.Count; p++)
            {
                if (!predicted.TryGetValue(pairs[p].Target.Key, out var target) || !predicted.TryGetValue(pairs[p].Decoy.Key, out var decoy))
                    continue;
                uint baseId = (uint)(p + 1);
                var specificity = pairs[p].Target.Specificity;
                library.Add(Entry(target.Entry, baseId, false, pairs[p].Proteins, specificity));
                library.Add(Entry(decoy.Entry, baseId | LibraryEntry.DECOY_ID_BIT, true,
                    pairs[p].Proteins.Select(x => DECOY_PREFIX + x).ToArray(), specificity));
            }
            if (File.Exists(libraryPath))
                File.Delete(libraryPath);
            LibraryBlibWriter.Write(libraryPath, library, @"quasar-candidates", _threads, new[] { DECOY_PREFIX });
            _log(string.Format(QuasarResources.Rescore_Library_written, _settings.LibraryFromPairs.Count, pairs.Count, library.Count / 2,
                libraryPath, clock.Elapsed.TotalSeconds));
        }

        private SearchSettings ReadSearchSettings()
        {
            var searchSettings = SearchSettings.Read(_settings.SearchConfigPath);
            if (_settings.FastaPath != null)
                searchSettings.Database.Fasta = _settings.FastaPath;
            return searchSettings;
        }

        private void LogSelection(SelectionCounts counts)
        {
            _log(string.Format(QuasarResources.Rescore_Selection, counts.TargetForms, counts.DecoyForms, counts.Pairs,
                counts.TargetOnly, counts.DecoyOnly, counts.Both, counts.NoProtein, counts.Collisions, counts.Selected));
        }

        /// <summary>
        /// Steps 3 to 6 for the selected pairs: predictions, library, calibration, scoring at each
        /// pair's bounds (with <paramref name="widen"/>, its run widened to half the peak width
        /// around its apex), FDR and the outputs.
        /// </summary>
        private void RescorePairs(List<RescorePair> pairs, RunData run, string outputPath, bool widen, Stopwatch total, Stopwatch clock)
        {
            // Step 3: predictions from the cache, the rest predicted and added.
            string cacheDirectory = _settings.CacheDirectory ??
                                    Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outputPath)) ?? string.Empty, @"rescore-cache");
            var predictor = _settings.Predictor ?? new OspreyCliPredictor(_settings.OspreyExe, _settings.ModelPath, _threads, _log);
            var cache = new PredictionCache(cacheDirectory, predictor, _threads);
            if (_settings.CacheSeedPath != null)
            {
                int seeded = cache.Seed(_settings.CacheSeedPath);
                Lap(clock, @"cache seed");
                _log(string.Format(QuasarResources.Rescore_Seeded__0__predictions_from__1_, seeded, _settings.CacheSeedPath));
            }
            var requests = new List<PredictionRequest>(pairs.Count * 2);
            foreach (var pair in pairs)
            {
                requests.Add(new PredictionRequest(pair.Target, string.Join(@";", pair.Proteins)));
                requests.Add(new PredictionRequest(pair.Decoy, string.Join(@";", pair.Proteins.Select(p => DECOY_PREFIX + p))));
            }
            // CCS only for a run with ion mobility (timsTOF); otherwise the cache keeps entries without it.
            var predicted = cache.Get(requests, run.HasIonMobility);
            requests = null;
            Lap(clock, @"prediction");
            _log(string.Format(QuasarResources.Rescore_Prediction, cache.Reused, cache.Predicted, cache.Missing,
                cache.ReadTime.TotalSeconds, cache.PredictTime.TotalSeconds, cache.WriteTime.TotalSeconds, cache.LibraryPath));

            // Step 4: the library, every pair at its best candidate spectrum.
            var library = new List<LibraryEntry>(pairs.Count * 2);
            var targets = new LibraryEntry[pairs.Count];
            int lost = 0;
            for (int p = 0; p < pairs.Count; p++)
            {
                var pair = pairs[p];
                if (!predicted.TryGetValue(pair.Target.Key, out var targetPrediction) ||
                    !predicted.TryGetValue(pair.Decoy.Key, out var decoyPrediction) || pair.Bounds.Count == 0)
                {
                    lost++;
                    continue;
                }
                uint baseId = (uint)(p + 1);
                var target = targetPrediction.Entry;
                var decoy = decoyPrediction.Entry;
                targets[p] = Entry(target, baseId, false, pair.Proteins, pair.Target.Specificity);
                library.Add(targets[p]);
                library.Add(Entry(decoy, baseId | LibraryEntry.DECOY_ID_BIT, true, pair.Proteins.Select(x => DECOY_PREFIX + x).ToArray(),
                    pair.Target.Specificity));
            }
            predicted = null;
            Pairs = pairs.Count - lost;
            Lap(clock, @"library");

            var config = OspreyConfiguration(_threads);
            var resident = new ResidentSpectra(run);
            Lap(clock, @"raw spectra");
            var calibration = _settings.CalibrationPath != null
                ? RescoreCalibration.FromOspreyFile(_settings.CalibrationPath)
                : RescoreCalibration.FromCandidates(pairs, targets, resident, config);
            resident.Ms2Calibration = calibration.Ms2Calibration;
            Lap(clock, @"calibration");
            _log(string.Format(QuasarResources.Rescore_Calibration, calibration.Source, calibration.Points,
                calibration.RtCalibration != null ? calibration.RtCalibration.Stats().MAD : double.NaN,
                calibration.Ms2Calibration.Mean, calibration.Ms2Calibration.SD, calibration.Ms2Calibration.Count,
                calibration.Ms1Calibration.Mean, calibration.Ms1Calibration.SD, calibration.Ms1Calibration.Count));

            // Each pair's target and decoy at the pair's bounds; in raw-scan mode its run widened to half the peak width.
            // With Osprey's own peaks there are no bounds: Osprey detects and picks each entry's peak.
            bool ospreyPeaks = widen && _settings.OspreyPeaks;
            if (ospreyPeaks)
                _log(QuasarResources.RawScan_Osprey_peaks);
            double halfWidth = widen && !ospreyPeaks ? HalfPeakWidth(pairs, targets, calibration, resident, config) : 0.0;
            var overrides = ospreyPeaks ? null : new Dictionary<uint, (double Apex, double Start, double End)>(pairs.Count * 2);
            for (int p = 0; p < pairs.Count && !ospreyPeaks; p++)
            {
                if (targets[p] == null)
                    continue;
                var bounds = widen ? ScanRuns.Widen(pairs[p].Bounds[0], halfWidth) : pairs[p].Bounds[0];
                uint baseId = (uint)(p + 1);
                overrides[baseId] = (bounds.Apex, bounds.Start, bounds.End);
                overrides[baseId | LibraryEntry.DECOY_ID_BIT] = (bounds.Apex, bounds.Start, bounds.End);
            }
            if (widen && !ospreyPeaks)
                Lap(clock, @"peak width");

            string fileName = Path.GetFileNameWithoutExtension(run.SourcePath);
            var scored = Score(library, overrides, resident, calibration, config, fileName);
            Lap(clock, @"scoring");

            var results = Fdr(scored, library, config, fileName);
            Lap(clock, @"fdr");
            Results = results;

            string stem = OutputStem(outputPath) + _settings.OutputSuffix;
            WriteTsv(stem + EXT_TSV, results, pairs);
            WriteBlib(stem + EXT_BLIB, results, library, run.SourcePath);
            Lap(clock, @"output");

            int passing = results.Count(r => !r.IsDecoy && r.ExperimentQ <= _settings.Fdr);
            int peptides = results.Where(r => !r.IsDecoy && r.ExperimentQ <= _settings.Fdr).Select(r => r.Sequence).Distinct().Count();
            _log(string.Format(QuasarResources.Rescore_Result, passing, peptides, _settings.Fdr, stem + EXT_TSV, stem + EXT_BLIB));
            _log(string.Format(QuasarResources.Rescore_Timings,
                string.Join(@", ", _timings.Select(t => string.Format(CultureInfo.InvariantCulture, @"{0} {1:F1} s", t.Step, t.Seconds))),
                total.Elapsed.TotalSeconds));
        }

        /// <summary>
        /// Half the peak width the raw-scan runs are widened to: half of <see cref="RescoreSettings.PeakWidth"/>
        /// when given, else of the median measured on the calibration peptides (<see cref="PeakWidth"/>);
        /// 0 when it cannot be measured.
        /// </summary>
        private double HalfPeakWidth(List<RescorePair> pairs, LibraryEntry[] targets, RescoreCalibration calibration,
            ResidentSpectra resident, OspreyConfig config)
        {
            if (_settings.PeakWidth.HasValue)
            {
                _log(string.Format(QuasarResources.RawScan_Peak_width_given, _settings.PeakWidth.Value, _settings.PeakWidth.Value / 2));
                return _settings.PeakWidth.Value / 2;
            }
            double width = PeakWidth.Median(pairs, targets, calibration.CalibrationPairs, resident, config,
                RescoreCalibration.MAX_POINTS, _threads, out int measured);
            if (double.IsNaN(width))
            {
                _log(QuasarResources.RawScan_No_peak_width);
                return 0.0;
            }
            _log(string.Format(QuasarResources.RawScan_Peak_width_measured, width, measured, width / 2));
            return width / 2;
        }

        /// <summary>The output stem: the pseudo-spectrum mzML path without its .quasar.mzML (or extension).</summary>
        public static string OutputStem(string outputPath)
        {
            string stem = outputPath;
            if (stem.EndsWith(@".mzML", StringComparison.OrdinalIgnoreCase))
                stem = stem.Substring(0, stem.Length - 5);
            if (stem.EndsWith(@".quasar", StringComparison.OrdinalIgnoreCase))
                stem = stem.Substring(0, stem.Length - 7);
            return stem;
        }

        /// <summary>
        /// Osprey's HRAM search settings as its command line sets them for one file, 20 ppm
        /// fragments; Osprey's OSPREY_FDR_MODEL chooses the classifier as it does for Osprey.
        /// </summary>
        public static OspreyConfig OspreyConfiguration(int threads)
        {
            var config = new OspreyConfig();
            if (OspreyEnvironment.FdrModel.HasValue)
            {
                config.FdrClassifier = OspreyEnvironment.FdrModel.Value;
                config.FdrClassifierGiven = true;
            }
            config.ApplyResolutionMode(ResolutionMode.HRAM);
            config.FragmentTolerance = new FragmentToleranceConfig { Tolerance = 20.0, Unit = ToleranceUnit.Ppm };
            config.NThreads = threads;
            return config;
        }

        /// <summary>A pseudo-spectrum's apex and median-CWT boundaries, in minutes.</summary>
        public static CandidateBounds BoundsOf(PseudoSpectrum spectrum)
        {
            double start = spectrum.RetentionTime, end = spectrum.RetentionTime;
            foreach (var param in spectrum.UserParams)
            {
                if (param.Key == @"start_rt")
                    start = param.Value;
                else if (param.Key == @"end_rt")
                    end = param.Value;
            }
            return new CandidateBounds(spectrum.RetentionTime, start, end);
        }

        /// <summary>
        /// Osprey's coelution scoring of every entry at its bounds, one isolation window at a time
        /// (windows in parallel), each window's double-counting dedup at once and its entries cut to
        /// what the FDR reads; then the target/decoy pair dedup over the run.
        /// </summary>
        internal List<FdrEntry> Score(List<LibraryEntry> library, Dictionary<uint, (double Apex, double Start, double End)> overrides,
            ResidentSpectra spectra, RescoreCalibration calibration, OspreyConfig config, string fileName)
        {
            var clock = Stopwatch.StartNew();
            var mask = PinFeatureMask.For(config);
            int[] fdrIndices = mask.FdrFeatureIndices;
            var pipeline = new ScoringPipeline(OspreyLog.FromDelegate(_log), null, mask.ComputedFeatureFlags());
            var context = new ScoringContext(config, fileName)
            {
                BoundaryOverrides = overrides,
                OriginalRtMad = calibration.OriginalRtMad
            };
            pipeline.ApplySearchSettings(calibration.RtCalibration, calibration.Ms2Calibration, context, string.Empty, true,
                out double rtTolerance, out double rtSigma);
            var scorer = context.Resolution.CreateScorer();
            context.EnsureXcorrScratchPool(scorer.BinConfig.NBins);
            var coelution = new CoelutionScorer(null, mask.ComputedFeatureFlags());
            var windows = spectra.Windows;
            var byWindow = windows.Select(w => library.Where(e => w.Contains(e.PrecursorMz)).ToList()).ToArray();
            double setupSeconds = clock.Elapsed.TotalSeconds;
            var results = new List<FdrEntry>[windows.Count];
            long scoredRows = 0, removed = 0;
            double scoringSeconds = 0, dedupSeconds = 0;
            object timeLock = new object();
            var orderBySize = Enumerable.Range(0, windows.Count).OrderByDescending(w => byWindow[w].Count).ToArray();
            Parallel.ForEach(Partitioner.Create(orderBySize, EnumerablePartitionerOptions.NoBuffering),
                new ParallelOptions { MaxDegreeOfParallelism = _threads }, w =>
                {
                    if (byWindow[w].Count == 0)
                    {
                        results[w] = new List<FdrEntry>();
                        return;
                    }
                    var windowClock = Stopwatch.StartNew();
                    var windowSpectra = spectra.GetCalibratedWindow(ResidentSpectra.WindowKey(windows[w]));
                    var entries = coelution.ScoreWindow(windows[w], byWindow[w], windowSpectra, spectra.Ms1,
                        calibration.RtCalibration, calibration.Ms1Calibration, rtTolerance, rtSigma, scorer, context);
                    double scoreTime = windowClock.Elapsed.TotalSeconds;
                    int before = entries.Count;
                    entries = pipeline.DeduplicateDoubleCounting(entries, byWindow[w], spectra.Ms2RetentionTimes,
                        calibration.Ms2Calibration, new List<IsolationWindow> { windows[w] }, config);
                    foreach (var entry in entries)
                    {
                        var features = new double[fdrIndices.Length];
                        if (entry.Features != null)
                        {
                            for (int i = 0; i < fdrIndices.Length; i++)
                                features[i] = FiniteOrZero(entry.Features[fdrIndices[i]]);
                        }
                        entry.Features = features;
                        entry.ReferenceXicRts = null;
                        entry.ReferenceXicIntensities = null;
                    }
                    results[w] = entries;
                    Interlocked.Add(ref scoredRows, before);
                    Interlocked.Add(ref removed, before - entries.Count);
                    lock (timeLock)
                    {
                        scoringSeconds += scoreTime;
                        dedupSeconds += windowClock.Elapsed.TotalSeconds - scoreTime;
                    }
                });
            var all = new List<FdrEntry>();
            foreach (var windowEntries in results)
                all.AddRange(windowEntries);
            int beforePairs = all.Count;
            all = pipeline.DeduplicatePairs(all);
            _log(string.Format(QuasarResources.Rescore_Scoring, library.Count, scoredRows, removed, beforePairs - all.Count, all.Count,
                windows.Count, setupSeconds, scoringSeconds, dedupSeconds, clock.Elapsed.TotalSeconds));
            return all;
        }

        /// <summary>Osprey's per-run first pass over the scored entries; one run, so its run q is the experiment q.</summary>
        private List<RescoredEntry> Fdr(List<FdrEntry> scored, List<LibraryEntry> library, OspreyConfig config, string fileName)
        {
            var mask = PinFeatureMask.For(config);
            var featureInfos = mask.SelectFdrFeatures(OspreyFeatureCalculators.BuildFeatureInfos(ParquetScoreCache.PIN_FEATURE_NAMES));
            var proteinBest = config.ProteinBest
                ? new ProteinBestRequest(ProteinBestMembership.FromLibrary(library), OspreyEnvironment.PROTEIN_BEST_TOP_N)
                : null;
            scored.Sort(FdrEntry.CANONICAL_ORDER);
            var scores = PercolatorEngine.ScoreRunWithOwnModel(fileName, scored.Select(e => e.EntryId).ToArray(),
                scored.Select(e => e.Charge).ToArray(), scored.Select(e => e.IsDecoy).ToArray(),
                scored.Select(e => e.CoelutionSum).ToArray(), scored.Select(e => e.ModifiedSequence ?? string.Empty).ToArray(),
                scored.Select(e => e.Features).ToArray(), config, featureInfos, proteinBest, 1, OspreyLog.FromDelegate(_log),
                out double[] runPrecursorQ, out double[] runPeptideQ, out _);
            var byId = library.ToDictionary(e => e.Id);
            var results = new List<RescoredEntry>(scored.Count);
            for (int i = 0; i < scored.Count; i++)
            {
                var entry = scored[i];
                var libraryEntry = byId[entry.EntryId];
                results.Add(new RescoredEntry
                {
                    EntryId = entry.EntryId,
                    IsDecoy = entry.IsDecoy,
                    Sequence = libraryEntry.Sequence,
                    ModifiedSequence = libraryEntry.ModifiedSequence,
                    Charge = entry.Charge,
                    PrecursorMz = libraryEntry.PrecursorMz,
                    Proteins = libraryEntry.ProteinIds,
                    ApexRt = entry.ApexRt,
                    StartRt = entry.StartRt,
                    EndRt = entry.EndRt,
                    CoelutionSum = entry.CoelutionSum,
                    Score = scores[i],
                    RunPrecursorQ = runPrecursorQ[i],
                    RunPeptideQ = runPeptideQ[i]
                });
            }
            return results;
        }

        private void WriteTsv(string path, List<RescoredEntry> results, List<RescorePair> pairs)
        {
            using (var writer = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 20))
            {
                writer.Write(string.Join(TAB, @"entry_id", @"label", @"peptide", @"stripped", @"charge", @"precursor_mz",
                    @"proteins", @"apex_rt", @"start_rt", @"end_rt", @"coelution_sum", @"score", @"precursor_q", @"peptide_q",
                    @"experiment_q", @"best_hyperscore", @"target_candidate", @"decoy_candidate"));
                writer.Write('\n');
                foreach (var r in results)
                {
                    var pair = pairs[(int)(r.EntryId & ~LibraryEntry.DECOY_ID_BIT) - 1];
                    writer.Write(string.Join(TAB,
                        r.EntryId.ToString(CultureInfo.InvariantCulture), r.IsDecoy ? @"-1" : @"1", r.ModifiedSequence, r.Sequence,
                        r.Charge.ToString(CultureInfo.InvariantCulture), F(r.PrecursorMz), string.Join(@";", r.Proteins),
                        F(r.ApexRt), F(r.StartRt), F(r.EndRt), F(r.CoelutionSum), F(r.Score), F(r.RunPrecursorQ), F(r.RunPeptideQ),
                        F(r.ExperimentQ), F(pair.BestHyperscore), pair.TargetCandidate ? @"1" : @"0", pair.DecoyCandidate ? @"1" : @"0"));
                    writer.Write('\n');
                }
            }
        }

        /// <summary>
        /// The passing targets as a Skyline-readable blib: each precursor's predicted fragments as
        /// its spectrum (one fixed set, nothing dropped), with its apex and boundaries in the run.
        /// </summary>
        private void WriteBlib(string path, List<RescoredEntry> results, List<LibraryEntry> library, string sourcePath)
        {
            if (File.Exists(path))
                File.Delete(path);
            var byId = library.ToDictionary(e => e.Id);
            using (var writer = new OspreyBlibWriter(path))
            {
                writer.BeginBatch();
                long fileId = writer.AddSourceFile(Path.GetFullPath(sourcePath), Path.GetFileName(path), _settings.Fdr);
                foreach (var r in results.Where(r => !r.IsDecoy && r.ExperimentQ <= _settings.Fdr))
                {
                    var entry = byId[r.EntryId];
                    long refId = writer.AddSpectrum(entry.Sequence, entry.ModifiedSequence, entry.PrecursorMz, entry.Charge,
                        r.ApexRt, r.StartRt, r.EndRt, entry.Fragments.Select(f => f.Mz).ToArray(),
                        entry.Fragments.Select(f => f.RelativeIntensity).ToArray(), r.ExperimentQ, fileId, 1, 0.0,
                        entry.Modifications, entry.ProteinIds);
                    writer.AddRetentionTime(refId, fileId, r.ApexRt, r.StartRt, r.EndRt, r.ExperimentQ, true);
                }
                writer.CommitBatch();
                writer.Complete();
            }
        }

        private static LibraryEntry Entry(LibraryEntry predicted, uint id, bool decoy, IReadOnlyList<string> proteins,
            PeptideSpecificity specificity)
        {
            return new LibraryEntry(id, predicted.Sequence, predicted.ModifiedSequence, predicted.Charge, predicted.PrecursorMz,
                predicted.RetentionTime)
            {
                Modifications = predicted.Modifications,
                Fragments = predicted.Fragments,
                ProteinIds = proteins,
                IsDecoy = decoy,
                PairingId = id & ~LibraryEntry.DECOY_ID_BIT,
                Specificity = specificity
            };
        }

        private void Lap(Stopwatch clock, string step)
        {
            _timings.Add((step, clock.Elapsed.TotalSeconds));
            double stepPeak = _memory != null ? _memory.TakePeak() : 0.0;
            using (var process = Process.GetCurrentProcess())
            {
                _log(string.Format(QuasarResources.Rescore_Step, step, clock.Elapsed.TotalSeconds, process.WorkingSet64 / 1e9,
                    Math.Max(stepPeak, process.WorkingSet64) / 1e9, process.PeakWorkingSet64 / 1e9));
            }
            clock.Restart();
        }

        private static double FiniteOrZero(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? 0.0 : value;
        }

        private static string F(double value)
        {
            return value.ToString(@"R", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// The highest working set of the process since the last <see cref="TakePeak"/>, sampled
    /// every <see cref="SAMPLE_MS"/> ms, so each rescoring step reports its own peak.
    /// </summary>
    internal sealed class StepMemory : IDisposable
    {
        private const int SAMPLE_MS = 200;

        private readonly Timer _timer;
        private readonly Process _process = Process.GetCurrentProcess();
        private readonly object _lock = new object();
        private long _peak;

        public StepMemory()
        {
            _timer = new Timer(_ => Sample(), null, 0, SAMPLE_MS);
        }

        /// <summary>The peak (bytes) since the last call, and starts the next step's.</summary>
        public double TakePeak()
        {
            Sample();
            lock (_lock)
            {
                long peak = _peak;
                _peak = 0;
                return peak;
            }
        }

        public void Dispose()
        {
            _timer.Dispose();
            _process.Dispose();
        }

        private void Sample()
        {
            lock (_lock)
            {
                _process.Refresh();
                _peak = Math.Max(_peak, _process.WorkingSet64);
            }
        }
    }

    /// <summary>One scored library entry with its Percolator score and run q-values.</summary>
    public sealed class RescoredEntry
    {
        public uint EntryId { get; set; }
        public bool IsDecoy { get; set; }
        public string Sequence { get; set; }
        public string ModifiedSequence { get; set; }
        public byte Charge { get; set; }
        public double PrecursorMz { get; set; }
        public IReadOnlyList<string> Proteins { get; set; }
        public double ApexRt { get; set; }
        public double StartRt { get; set; }
        public double EndRt { get; set; }
        public double CoelutionSum { get; set; }
        public double Score { get; set; }
        public double RunPrecursorQ { get; set; }
        public double RunPeptideQ { get; set; }

        /// <summary>
        /// The experiment precursor q of one run: Osprey floors it at the entry's best run
        /// max(precursor q, peptide q) (<c>ClampExperimentQToBestRunFlat</c>), which for a single run
        /// is this max. The blib and the reported counts use it, as Osprey's do.
        /// </summary>
        public double ExperimentQ => Math.Max(RunPrecursorQ, RunPeptideQ);
    }
}
