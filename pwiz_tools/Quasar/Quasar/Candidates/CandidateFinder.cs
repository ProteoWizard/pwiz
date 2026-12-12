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
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using pwiz.Osprey.IO;
using pwiz.Quasar.IO;
using SearchSettings = pwiz.Quasar.Search.SearchSettings;

namespace pwiz.Quasar.Candidates
{
    /// <summary>The settings of a candidate search: the search configuration and the filter.</summary>
    public sealed class CandidateSettings
    {
        /// <summary>A peak is indexed when 2 of some 3 consecutive scans of its window have it.</summary>
        public const int DEFAULT_PERSIST_REQUIRED = 2;
        public const int DEFAULT_PERSIST_SPAN = 3;

        /// <summary>The Quasar Search configuration (Sage JSON): FASTA, enzyme, modifications, tolerances.</summary>
        public string SearchConfigPath { get; set; }

        /// <summary>The FASTA in place of the configuration's, or null.</summary>
        public string FastaPath { get; set; }

        /// <summary>Preliminary hits fully scored per scan.</summary>
        public int MaxPreliminaryHits { get; set; } = RawScanSearch.DEFAULT_MAX_PRELIMINARY_HITS;

        /// <summary>The per-charge hyperscore target-decoy q a candidate must pass.</summary>
        public double FilterQ { get; set; } = HyperscoreFilter.DEFAULT_Q;

        /// <summary>
        /// Give each peptide specificity its own preliminary hits per scan and its own filter
        /// competition (<see cref="RawScanSearch.SplitBySpecificity"/>); null for on with a
        /// semi-specific digest only.
        /// </summary>
        public bool? SplitBySpecificity { get; set; }

        /// <summary>Persistent peaks only, kept in this many of <see cref="PersistSpan"/> consecutive scans; 0 is off.</summary>
        public int PersistRequired { get; set; } = DEFAULT_PERSIST_REQUIRED;

        public int PersistSpan { get; set; } = DEFAULT_PERSIST_SPAN;
    }

    /// <summary>
    /// Quasar's one job: shrink a FASTA, with its enzyme and variable modifications, to the peptide
    /// forms with any chance of detection in a set of runs, and write them with their decoys as a
    /// candidate file (<c>.qsr</c>, <see cref="QuasarCandidates"/>) that Osprey predicts a library
    /// from, fine-tunes on and searches. Each run's MS2 scans are searched against the fragment
    /// index (<see cref="RawScanSearch"/>), the candidates filtered by a per-charge hyperscore
    /// competition, collapsed into runs of consecutive scans (<see cref="ScanRuns"/>) and paired
    /// label-blind (<see cref="PairSelector"/>); the runs' pairs are merged by target.
    /// </summary>
    public sealed class CandidateFinder
    {
        /// <summary>The protein prefix of a decoy, as the candidate file records it.</summary>
        public const string DECOY_PREFIX = @"decoy_";

        /// <summary>The accession prefix of an entrapment protein, as the entrapment FASTAs name them.</summary>
        public const string ENTRAPMENT_PREFIX = @"ENTRAP_";

        /// <summary>The candidate file's footer key of <see cref="ENTRAPMENT_PREFIX"/>.</summary>
        public const string KEY_ENTRAPMENT_PREFIX = @"quasar.entrapment_prefix";

        /// <summary>The candidate file's footer key of the runs it was found in.</summary>
        public const string KEY_SOURCES = @"quasar.sources";

        private readonly CandidateSettings _settings;
        private readonly int _threads;
        private readonly Action<string> _log;
        private readonly List<(string Step, double Seconds)> _timings = new List<(string Step, double Seconds)>();
        private StepMemory _memory;

        public CandidateFinder(CandidateSettings settings, int threads, Action<string> log)
        {
            _settings = settings;
            _threads = Math.Max(1, threads);
            _log = log;
        }

        /// <summary>Each sub-step's wall time, in order.</summary>
        public IReadOnlyList<(string Step, double Seconds)> Timings => _timings;

        /// <summary>
        /// Reads and searches each of <paramref name="inputPaths"/> in turn, then writes the
        /// candidates of them all to <paramref name="outputPath"/>.
        /// </summary>
        public void Run(IReadOnlyList<string> inputPaths, string outputPath)
        {
            var total = Stopwatch.StartNew();
            string workDirectory = Path.GetDirectoryName(Path.GetFullPath(outputPath)) ?? string.Empty;
            var runs = new List<(string Source, IReadOnlyList<CandidatePair> Pairs)>();
            foreach (string input in inputPaths)
            {
                var run = ReadRun(input, out double readSeconds);
                runs.Add((input, Find(run, workDirectory, readSeconds)));
            }
            Write(outputPath, runs);
            _log(string.Format(QuasarResources.Candidates_Done__0_F0__s_in_all_, total.Elapsed.TotalSeconds));
        }

        /// <summary>
        /// The candidate pairs of <paramref name="run"/>: its scans searched, the candidates
        /// filtered, collapsed into runs of scans and paired. <paramref name="workDirectory"/>
        /// holds the search's temporary file; <paramref name="readSeconds"/> is the time the run
        /// took to read, for the timings.
        /// </summary>
        public List<CandidatePair> Find(RunData run, string workDirectory, double readSeconds)
        {
            using (_memory = new StepMemory())
            {
                _timings.Add((@"read", readSeconds));
                var clock = Stopwatch.StartNew();
                var searchSettings = ReadSearchSettings();
                if (RawScanSearch.ApplyTrypticIndexDefaults(searchSettings))
                    _log(string.Format(QuasarResources.RawScan_Tryptic_index_defaults, searchSettings.MinPreliminaryMatched));
                var search = new RawScanSearch(searchSettings, _threads, _log)
                {
                    MaxPreliminaryHits = _settings.MaxPreliminaryHits,
                    FilterQ = _settings.FilterQ,
                    SplitBySpecificity = _settings.SplitBySpecificity ?? RawScanSearch.IsSemiSpecific(searchSettings),
                    PersistRequired = _settings.PersistRequired,
                    PersistSpan = _settings.PersistSpan,
                    StepDone = step => Lap(clock, step)
                };
                if (search.SplitBySpecificity)
                    _log(string.Format(QuasarResources.RawScan_Specificity_split, search.MaxPreliminaryHits));
                var candidates = search.Run(run, workDirectory);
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
                var pairs = SelectPairs(search, runs, out var counts);
                Lap(clock, @"runs and selection");
                LogSelection(counts);
                return pairs;
            }
        }

        /// <summary>
        /// Writes the candidates of <paramref name="runs"/> as one candidate file: each run's
        /// pairs, merged by target (<see cref="MergePairs"/>).
        /// </summary>
        public void Write(string path, IReadOnlyList<(string Source, IReadOnlyList<CandidatePair> Pairs)> runs)
        {
            var merged = MergePairs(runs.SelectMany(r => r.Pairs.Select(p => (p.Target, p.Decoy, p.Proteins))));
            var written = WriteCandidates(path, merged, runs.Select(r => r.Source));
            _log(string.Format(QuasarResources.Candidates_Written, written.Pairs, runs.Count, written.Entrapment,
                written.Unnamed, path));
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

        /// <summary>
        /// Reads <paramref name="inputPath"/>'s MS1 and MS2 scans; an input without MS2 isolation
        /// windows is an error.
        /// </summary>
        private RunData ReadRun(string inputPath, out double readSeconds)
        {
            _log(string.Format(QuasarResources.Candidates_Reading__0_, inputPath));
            var read = Stopwatch.StartNew();
            var run = RunReader.Read(inputPath);
            readSeconds = read.Elapsed.TotalSeconds;
            _log(string.Format(QuasarResources.RawScan_Read, run.Ms1.Count, run.Windows.Sum(w => w.Scans.Count), run.Windows.Count,
                readSeconds));
            if (run.Windows.Count == 0)
            {
                throw new InvalidDataException(string.Format(QuasarResources.Candidates_No_MS2_isolation_windows_in__0_, inputPath));
            }
            return run;
        }

        /// <summary>
        /// The pairs of the forms' best runs: each form enters <see cref="PairSelector"/> with its
        /// best run as its one hit (the run's index as the hit's spectrum), its proteins and the
        /// decoy collisions from one pass over the FASTA digest, so nothing of the whole database
        /// is held.
        /// </summary>
        private List<CandidatePair> SelectPairs(RawScanSearch search, List<ScanRun> runs, out SelectionCounts counts)
        {
            var clock = Stopwatch.StartNew();
            var peptides = search.Peptides;
            var modifications = search.Modifications;
            var forms = new PeptideForm[runs.Count];
            var targetSequences = new HashSet<string>(StringComparer.Ordinal);
            var decoySequences = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < runs.Count; i++)
            {
                forms[i] = PeptideForm.FromPeptide(peptides[runs[i].Peptide], modifications, runs[i].Charge);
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
        /// Writes <paramref name="pairs"/> as a candidate file: each target and the decoy it
        /// competed against, its proteins (a decoy's under <see cref="DECOY_PREFIX"/>), specificity,
        /// and the entrapment flag of a target whose every protein is <see cref="ENTRAPMENT_PREFIX"/>;
        /// <paramref name="sources"/> are the runs they came from. A pair with a modification the
        /// prediction cannot name is left out, as the prediction would leave it out. Returns the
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

        private SearchSettings ReadSearchSettings()
        {
            var searchSettings = SearchSettings.Read(_settings.SearchConfigPath);
            if (_settings.FastaPath != null)
                searchSettings.Database.Fasta = _settings.FastaPath;
            return searchSettings;
        }

        private void LogSelection(SelectionCounts counts)
        {
            _log(string.Format(QuasarResources.Candidates_Selection, counts.TargetForms, counts.DecoyForms, counts.Pairs,
                counts.TargetOnly, counts.DecoyOnly, counts.Both, counts.NoProtein, counts.Collisions, counts.Selected));
        }

        private void Lap(Stopwatch clock, string step)
        {
            _timings.Add((step, clock.Elapsed.TotalSeconds));
            double stepPeak = _memory != null ? _memory.TakePeak() : 0.0;
            using (var process = Process.GetCurrentProcess())
            {
                _log(string.Format(QuasarResources.Candidates_Step, step, clock.Elapsed.TotalSeconds, process.WorkingSet64 / 1e9,
                    Math.Max(stepPeak, process.WorkingSet64) / 1e9, process.PeakWorkingSet64 / 1e9));
            }
            clock.Restart();
        }
    }

    /// <summary>
    /// The highest working set of the process since the last <see cref="TakePeak"/>, sampled
    /// every <see cref="SAMPLE_MS"/> ms, so each step reports its own peak.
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
}
