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
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using pwiz.Quasar.IO;
using pwiz.Quasar.Search;

namespace pwiz.Quasar.Rescoring
{
    /// <summary>One candidate PSM of a raw scan that passed the hyperscore filter.</summary>
    public readonly struct RawCandidate
    {
        public RawCandidate(int spectrum, uint peptide, byte charge, bool decoy, float hyperscore)
        {
            Spectrum = spectrum;
            Peptide = peptide;
            Charge = charge;
            Decoy = decoy;
            Hyperscore = hyperscore;
        }

        /// <summary>The index of the scan among the searched scans (<see cref="RawScanSearch.Scans"/>).</summary>
        public int Spectrum { get; }

        /// <summary>The peptide's index in the searched database.</summary>
        public uint Peptide { get; }

        public byte Charge { get; }
        public bool Decoy { get; }
        public float Hyperscore { get; }
    }

    /// <summary>A searched raw scan: its isolation window (index), its place among the window's searched scans, and its time.</summary>
    public readonly struct SearchedScan
    {
        public SearchedScan(int window, int position, double retentionTime)
        {
            Window = window;
            Position = position;
            RetentionTime = retentionTime;
        }

        public int Window { get; }
        public int Position { get; }

        /// <summary>Minutes.</summary>
        public double RetentionTime { get; }
    }

    /// <summary>
    /// The raw-scan candidate search (doc 13, raw-scan mode): every MS2 scan of the run, with its
    /// isolation window as the precursor (Sage's wide window), deisotoped as Sage deisotopes, gets
    /// Quasar Search's index-step candidates (<see cref="Scorer.ScoreAllCandidates"/> with
    /// <see cref="MaxPreliminaryHits"/> preliminary hits), targets and decoys. The candidates are
    /// written to a temporary file as they are found and only their hyperscores are held, per
    /// precursor charge, for the <see cref="HyperscoreFilter"/>; the file is then read back once,
    /// keeping the PSMs that pass.
    /// <para>
    /// With the configuration's prefilter on (large search spaces), the database is built and
    /// searched in chunks of proteins and never as a whole: each chunk's candidates are fully
    /// scored, and each scan keeps its best <see cref="MaxPreliminaryHits"/> over all chunks so far,
    /// ranked as the whole-database search ranks its preliminary hits (fragments matched in the
    /// index). A preliminary hit among the top of the whole database is among the top of its own
    /// chunk, so the candidates are those of the whole database, except at ties in the preliminary
    /// rank and where hits below the minimum matched peaks took a whole-database slot. A form found
    /// in several chunks is one form (a target if it is a target anywhere, as the whole database
    /// merges it). No more than one chunk's fragment index is held, and the kept candidates' forms
    /// are the only peptides held across chunks. Merging the per-chunk survivors into one index
    /// instead (Sage's prefilter) keeps nearly every form with a match on raw scans, which overflows
    /// one index on a semi-specific search.
    /// </para>
    /// </summary>
    public sealed class RawScanSearch
    {
        /// <summary>The default number of preliminary hits fully scored per scan.</summary>
        public const int DEFAULT_MAX_PRELIMINARY_HITS = 128;

        /// <summary>Spectra scored per parallel batch, so the candidates are never all in memory.</summary>
        private const int BATCH = 8192;

        /// <summary>The bytes of one candidate record in the temporary file.</summary>
        private const int RECORD_BYTES = 14;

        /// <summary>The y ions a tryptic raw-scan index needs before a candidate is fully scored.</summary>
        public const int TRYPTIC_MIN_PRELIMINARY_MATCHED = 3;

        /// <summary>A peak count no scan reaches: the processor's cut when the persistent-peak filter cuts instead.</summary>
        private const int UNCAPPED_PEAKS = 1000000;

        private readonly SearchSettings _settings;
        private readonly int _threads;
        private readonly Action<string> _log;

        public RawScanSearch(SearchSettings settings, int threads, Action<string> log)
        {
            _settings = settings;
            _threads = Math.Max(1, threads);
            _log = log;
        }

        /// <summary>Preliminary hits given a full hyperscore per scan (and precursor charge, before pooling).</summary>
        public int MaxPreliminaryHits { get; set; } = DEFAULT_MAX_PRELIMINARY_HITS;

        /// <summary>The per-charge target-decoy competition q a candidate must pass.</summary>
        public double FilterQ { get; set; } = HyperscoreFilter.DEFAULT_Q;

        /// <summary>
        /// Give each <see cref="Specificity"/> of peptide its own <see cref="MaxPreliminaryHits"/>
        /// per scan (and charge) and its own filter competition per charge. In a semi-specific
        /// database the fully specific peptides are a few percent of the forms, so pooled they get
        /// few of a scan's slots and a filter threshold the semi-specific ones set, though most
        /// peptides found are fully specific. <see cref="IsSemiSpecific"/> tells when it matters.
        /// </summary>
        public bool SplitBySpecificity { get; set; }

        /// <summary>
        /// Persistent peaks (<see cref="PersistentPeaks"/>): a peak is kept when at least this many
        /// of some <see cref="PersistSpan"/> consecutive scans of its window have it; 0 keeps every peak.
        /// </summary>
        public int PersistRequired { get; set; }

        public int PersistSpan { get; set; }

        /// <summary>
        /// Diagnostic: when set, <see cref="Run"/> writes every scan's preliminary hits (no full
        /// scoring) to files with this path prefix and returns null instead of searching.
        /// </summary>
        public string DumpPrefix { get; set; }

        /// <summary>The run's isolation windows, by the window index of <see cref="SearchedScan.Window"/>.</summary>
        public IReadOnlyList<WindowScans> Windows { get; private set; }

        /// <summary>Called with each sub-step's name as it ends (deisotope, database, index search, filter).</summary>
        public Action<string> StepDone { get; set; }

        /// <summary>The searched scans, by index.</summary>
        public List<SearchedScan> Scans { get; } = new List<SearchedScan>();

        /// <summary>The MS2 scans of the run, searchable or not.</summary>
        public int Ms2Scans { get; private set; }

        /// <summary>
        /// The peptide forms <see cref="RawCandidate.Peptide"/> indexes: the whole database without the
        /// prefilter, the forms of the kept candidates with it.
        /// </summary>
        public Peptide[] Peptides { get; private set; }

        /// <summary>The modification registry of <see cref="Peptides"/>.</summary>
        public Modifications Modifications { get; private set; }

        /// <summary>The database parameters, with the prefilter chunk size worked out when the prefilter is on.</summary>
        public DatabaseParameters Parameters { get; private set; }

        public Fasta Fasta { get; private set; }

        /// <summary>Prefilter chunks searched (0 without the prefilter).</summary>
        public int PrefilterChunks { get; private set; }

        /// <summary>The peptides of the whole database (every chunk's, with the prefilter).</summary>
        public long DatabasePeptides { get; private set; }

        public long Candidates { get; private set; }

        public HyperscoreFilter Filter { get; private set; }

        /// <summary>Each sub-step's wall time: processing, database (and prefilter), search, filter.</summary>
        public double ProcessSeconds { get; private set; }
        public double DatabaseSeconds { get; private set; }
        public double SearchSeconds { get; private set; }
        public double FilterSeconds { get; private set; }

        /// <summary>
        /// Processes every MS2 scan of <paramref name="run"/> (deisotoped), builds the database and
        /// searches; returns the candidates passing the filter. The temporary candidate file goes in
        /// <paramref name="workDirectory"/>.
        /// </summary>
        public List<RawCandidate> Run(RunData run, string workDirectory)
        {
            var clock = Stopwatch.StartNew();
            var spectra = Process(run);
            ProcessSeconds = clock.Elapsed.TotalSeconds;
            StepDone?.Invoke(@"deisotope");

            clock.Restart();
            Parameters = _settings.Database.MakeParameters();
            Fasta = Fasta.Read(Parameters.Fasta, Parameters.DecoyTag, Parameters.GenerateDecoys);
            if (Parameters.Prefilter)
                return RunChunked(spectra, clock);

            var database = BuildWhole();
            Peptides = database.Peptides;
            Modifications = database.Modifications;
            DatabaseSeconds = clock.Elapsed.TotalSeconds;
            StepDone?.Invoke(@"database");
            if (DumpPrefix != null)
            {
                DumpPreliminary(database, spectra, DumpPrefix);
                StepDone?.Invoke(@"preliminary dump");
                return null;
            }

            clock.Restart();
            Directory.CreateDirectory(workDirectory);
            string spill = Path.Combine(workDirectory, @"quasar-candidates-" + Guid.NewGuid().ToString(@"N") + @".tmp");
            try
            {
                Filter = new HyperscoreFilter();
                Search(database, spectra, spill);
                database = null;
                spectra = null;
                SearchSeconds = clock.Elapsed.TotalSeconds;
                StepDone?.Invoke(@"index search");
                clock.Restart();
                Filter.Compute(FilterQ);
                var kept = ReadKept(spill);
                FilterSeconds = clock.Elapsed.TotalSeconds;
                StepDone?.Invoke(@"filter");
                return kept;
            }
            finally
            {
                if (File.Exists(spill))
                    File.Delete(spill);
            }
        }

        /// <summary>
        /// The raw-scan index defaults for a fully tryptic digest (HCD spectra, where the y series
        /// dominates): the index holds y ions only (y3 and up, with min_ion_index 2) and a hit needs
        /// <see cref="TRYPTIC_MIN_PRELIMINARY_MATCHED"/> of them to be fully scored, which still scores b
        /// and y. On run 55 this found 12-15% more peptides at the same entrapment FDP than the b+y
        /// index, from 27% fewer candidate PSMs. Applied only when the configuration sets neither
        /// index_ion_kinds nor (for the minimum) min_preliminary_matched; non-tryptic and semi-specific
        /// digests keep the b+y index unless the configuration asks. Returns true when applied.
        /// </summary>
        public static bool ApplyTrypticIndexDefaults(SearchSettings settings)
        {
            var database = settings.Database;
            var enzyme = database.Enzyme ?? EnzymeBuilder.Default();
            bool tryptic = (enzyme.CleaveAt ?? @"KR") == @"KR" && (enzyme.CTerminal ?? true) && !(enzyme.SemiEnzymatic ?? false);
            if (!tryptic || database.IndexIonKinds != null)
                return false;
            database.IndexIonKinds = new List<Kind> { Kind.y };
            settings.MinPreliminaryMatched ??= TRYPTIC_MIN_PRELIMINARY_MATCHED;
            return true;
        }

        /// <summary>True for a semi-specific digest, whose peptides differ in <see cref="Specificity"/>.</summary>
        public static bool IsSemiSpecific(SearchSettings settings)
        {
            var enzyme = settings.Database.Enzyme ?? EnzymeBuilder.Default();
            string cleave = enzyme.CleaveAt ?? @"KR";
            // No enzyme (non-specific) and an end-only "$" enzyme are never semi-specific.
            return (enzyme.SemiEnzymatic ?? false) && cleave.Length > 0 && cleave != @"$";
        }

        /// <summary>
        /// A raw MS2 scan as Quasar Search reads it from an mzML (<c>SageMzml</c>): float m/z and
        /// intensity, one precursor at the isolation target with the isolation window, no charge.
        /// </summary>
        public static RawSpectrum ToRawSpectrum(WindowScans window, Features.Data.SpectrumData scan)
        {
            var mz = new float[scan.Mz.Length];
            var intensity = new float[scan.Mz.Length];
            for (int i = 0; i < mz.Length; i++)
            {
                mz[i] = (float)scan.Mz[i];
                intensity[i] = (float)scan.Intensity[i];
            }
            var raw = new RawSpectrum
            {
                MsLevel = 2,
                Id = scan.Details?.NativeId,
                Representation = Representation.centroid,
                ScanStartTime = (float)scan.Header.RetentionTime,
                Mz = mz,
                Intensity = intensity
            };
            raw.Precursors.Add(new Precursor
            {
                Mz = (float)window.Target,
                IsolationWindow = Tolerance.Da(-(float)window.LowerOffset, (float)window.UpperOffset)
            });
            return raw;
        }

        /// <summary>
        /// The searchable processed scans (deisotoped, whatever the configuration says), in window
        /// order and time order within a window, recorded in <see cref="Scans"/>.
        /// </summary>
        private List<ProcessedSpectrum> Process(RunData run)
        {
            _settings.Deisotope = true;
            bool persist = PersistRequired > 0;
            // With persistence, every peak is kept until the filter, which then cuts to max_peaks.
            var processor = persist ? new SpectrumProcessor(UNCAPPED_PEAKS, true, 0.0f) : _settings.CreateSpectrumProcessor();
            var windows = run.Windows.OrderBy(w => w.Target).ToList();
            Windows = windows;
            var all = new List<(int Window, Features.Data.SpectrumData Scan)>();
            for (int w = 0; w < windows.Count; w++)
            {
                foreach (var scan in windows[w].Scans.OrderBy(s => s.Header.RetentionTime))
                    all.Add((w, scan));
            }
            Ms2Scans = all.Count;
            var processed = new ProcessedSpectrum[all.Count];
            Parallel.For(0, all.Count, new ParallelOptions { MaxDegreeOfParallelism = _threads },
                i => processed[i] = processor.Process(ToRawSpectrum(windows[all[i].Window], all[i].Scan)));
            if (persist)
            {
                for (int start = 0; start < all.Count;)
                {
                    int end = start;
                    while (end < all.Count && all[end].Window == all[start].Window)
                        end++;
                    var window = new ArraySegment<ProcessedSpectrum>(processed, start, end - start);
                    var filtered = PersistentPeaks.Filter(window, PersistRequired, PersistSpan, _settings.FragmentTol,
                        _settings.MaxPeaks, _threads);
                    Array.Copy(filtered, 0, processed, start, filtered.Length);
                    start = end;
                }
            }
            for (int i = 0; i < processed.Length; i++)
            {
                if (!_settings.IsSearchable(processed[i]))
                    processed[i] = null;
            }
            var searchable = new List<ProcessedSpectrum>();
            int position = 0;
            for (int i = 0; i < all.Count; i++)
            {
                if (i > 0 && all[i].Window != all[i - 1].Window)
                    position = 0;
                if (processed[i] == null)
                    continue;
                Scans.Add(new SearchedScan(all[i].Window, position++, all[i].Scan.Header.RetentionTime));
                searchable.Add(processed[i]);
            }
            return searchable;
        }

        private IndexedDatabase BuildWhole()
        {
            var db = Parameters.BuildFromPeptides(Parameters.Digest(Fasta));
            DatabasePeptides = db.Peptides.Length;
            return db;
        }

        /// <summary>
        /// The chunked search (prefilter on): each chunk of proteins is indexed and searched in turn,
        /// and each scan keeps its best <see cref="MaxPreliminaryHits"/> fully scored candidates over
        /// the chunks so far (see the class summary); then the filter over the kept candidates.
        /// </summary>
        private List<RawCandidate> RunChunked(List<ProcessedSpectrum> spectra, Stopwatch clock)
        {
            Parameters.AutoCalculatePrefilterChunkSize(Fasta);
            Modifications = Parameters.Modifications.Registry;
            var options = new ParallelOptions { MaxDegreeOfParallelism = _threads };
            var held = new HeldHit[spectra.Count][];
            var forms = new FormTable();
            double buildSeconds = 0.0;
            foreach (var chunk in Fasta.IterChunks(Parameters.PrefilterChunkSize))
            {
                var chunkClock = Stopwatch.StartNew();
                var chunkDb = Parameters.Build(chunk);
                buildSeconds += chunkClock.Elapsed.TotalSeconds;
                var scorer = CreateScorer(chunkDb);
                Parallel.For(0, spectra.Count, options, i => held[i] = Append(held[i], scorer.ScoreAllCandidates(spectra[i])));
                forms.Merge(held, chunkDb.Peptides, MaxPreliminaryHits, SplitBySpecificity, options);
                PrefilterChunks++;
                DatabasePeptides += chunkDb.Peptides.Length;
                _log(string.Format(QuasarResources.RawScan_Prefilter_chunk, PrefilterChunks, chunk.Targets.Count,
                    chunkDb.Peptides.Length, forms.Count, chunkClock.Elapsed.TotalSeconds));
            }
            DatabaseSeconds = buildSeconds;
            SearchSeconds = clock.Elapsed.TotalSeconds - buildSeconds;
            StepDone?.Invoke(@"chunked index search");

            clock.Restart();
            Filter = new HyperscoreFilter();
            foreach (var hits in held)
            {
                if (hits == null)
                    continue;
                foreach (var hit in hits)
                {
                    Filter.Add(hit.Charge, GroupOf(forms.Form(hit.Peptide)), hit.Hyperscore, forms.IsDecoy(hit.Peptide));
                    Candidates++;
                }
            }
            Filter.Compute(FilterQ);
            var kept = new List<RawCandidate>();
            for (int s = 0; s < held.Length; s++)
            {
                if (held[s] == null)
                    continue;
                foreach (var hit in held[s])
                {
                    if (Filter.Passes(hit.Charge, GroupOf(forms.Form(hit.Peptide)), hit.Hyperscore))
                        kept.Add(new RawCandidate(s, hit.Peptide, hit.Charge, forms.IsDecoy(hit.Peptide), hit.Hyperscore));
                }
                held[s] = null;
            }
            Peptides = forms.Compact(kept);
            FilterSeconds = clock.Elapsed.TotalSeconds;
            StepDone?.Invoke(@"filter");
            return kept;
        }

        /// <summary>A scan's held candidates with a chunk's candidates added, marked fresh (chunk indices).</summary>
        private static HeldHit[] Append(HeldHit[] held, List<Feature> features)
        {
            int old = held?.Length ?? 0;
            if (features.Count == 0)
                return held;
            var all = new HeldHit[old + features.Count];
            if (held != null)
                Array.Copy(held, all, held.Length);
            for (int i = 0; i < features.Count; i++)
            {
                var feature = features[i];
                all[old + i] = new HeldHit
                {
                    Peptide = feature.PeptideIdx,
                    Hyperscore = (float)feature.Hyperscore,
                    Preliminary = feature.PreliminaryMatched,
                    Charge = (byte)feature.Charge,
                    Fresh = true
                };
            }
            return all;
        }

        private Scorer CreateScorer(IndexedDatabase db)
        {
            var scorer = _settings.CreateScorer(db);
            scorer.MaxPreliminaryHits = MaxPreliminaryHits;
            scorer.PreliminaryHitsPerSpecificity = SplitBySpecificity;
            return scorer;
        }

        /// <summary>The filter group of a form: its specificity when split by it, else every form alike.</summary>
        private Specificity GroupOf(Peptide form)
        {
            return SplitBySpecificity ? form.Specificity : Specificity.full;
        }

        /// <summary>A scan's candidate held across prefilter chunks.</summary>
        private struct HeldHit
        {
            /// <summary>The form's index in the <see cref="FormTable"/>, or in the chunk's database while <see cref="Fresh"/>.</summary>
            public uint Peptide;
            public float Hyperscore;
            public int Preliminary;
            public byte Charge;
            public bool Fresh;
        }

        /// <summary>
        /// The distinct peptide forms the held candidates refer to, across chunks: a form found in
        /// several chunks is one entry, a target if it is a target in any of them.
        /// </summary>
        private sealed class FormTable
        {
            private List<Peptide> _forms = new List<Peptide>();
            private Dictionary<Peptide, uint> _index = new Dictionary<Peptide, uint>(PeptideFormComparer.INSTANCE);

            public int Count => _forms.Count;

            public bool IsDecoy(uint form) => _forms[(int)form].Decoy;

            public Peptide Form(uint form) => _forms[(int)form];

            /// <summary>
            /// Gives each scan's fresh hits (from <paramref name="chunkPeptides"/>) their form index,
            /// keeps one hit per form and charge, then the best <paramref name="cap"/> in the
            /// whole-database order (<see cref="Best"/>; of each specificity with
            /// <paramref name="perSpecificity"/>), and drops the forms no scan holds any more.
            /// </summary>
            public void Merge(HeldHit[][] held, Peptide[] chunkPeptides, int cap, bool perSpecificity, ParallelOptions options)
            {
                var used = new bool[chunkPeptides.Length];
                Parallel.For(0, held.Length, options, s =>
                {
                    var hits = held[s];
                    if (hits == null)
                        return;
                    foreach (var hit in hits)
                    {
                        if (hit.Fresh)
                            used[hit.Peptide] = true;
                    }
                });
                var map = new uint[chunkPeptides.Length];
                for (int i = 0; i < used.Length; i++)
                {
                    if (used[i])
                        map[i] = Add(chunkPeptides[i]);
                }

                Parallel.For(0, held.Length, options, s =>
                {
                    var hits = held[s];
                    if (hits == null)
                        return;
                    for (int i = 0; i < hits.Length; i++)
                    {
                        if (hits[i].Fresh)
                        {
                            hits[i].Peptide = map[hits[i].Peptide];
                            hits[i].Fresh = false;
                        }
                    }
                    held[s] = Best(hits, cap, perSpecificity);
                });

                var referenced = new bool[_forms.Count];
                Parallel.For(0, held.Length, options, s =>
                {
                    var hits = held[s];
                    if (hits == null)
                        return;
                    foreach (var hit in hits)
                        referenced[hit.Peptide] = true;
                });
                int count = referenced.Count(r => r);
                if (count < _forms.Count)
                {
                    var remap = Rebuild(referenced);
                    Parallel.For(0, held.Length, options, s =>
                    {
                        var hits = held[s];
                        if (hits == null)
                            return;
                        for (int i = 0; i < hits.Length; i++)
                            hits[i].Peptide = remap[hits[i].Peptide];
                    });
                }
            }

            /// <summary>The forms <paramref name="kept"/> refers to, as an array they index (re-indexed in place).</summary>
            public Peptide[] Compact(List<RawCandidate> kept)
            {
                var referenced = new bool[_forms.Count];
                foreach (var candidate in kept)
                    referenced[candidate.Peptide] = true;
                var remap = Rebuild(referenced);
                for (int i = 0; i < kept.Count; i++)
                {
                    var c = kept[i];
                    kept[i] = new RawCandidate(c.Spectrum, remap[c.Peptide], c.Charge, c.Decoy, c.Hyperscore);
                }
                var peptides = _forms.ToArray();
                _forms = null;
                _index = null;
                return peptides;
            }

            private uint Add(Peptide peptide)
            {
                if (_index.TryGetValue(peptide, out uint form))
                {
                    // As the whole database merges forms: a target anywhere is a target, and the
                    // most specific occurrence counts.
                    var known = _forms[(int)form];
                    if (!peptide.Decoy)
                        known.Decoy = false;
                    if (peptide.Specificity < known.Specificity)
                        known.Specificity = peptide.Specificity;
                    return form;
                }
                form = (uint)_forms.Count;
                _forms.Add(peptide);
                _index.Add(peptide, form);
                return form;
            }

            /// <summary>Keeps the <paramref name="referenced"/> forms, in order; returns the old index to new index map.</summary>
            private uint[] Rebuild(bool[] referenced)
            {
                var remap = new uint[_forms.Count];
                var forms = new List<Peptide>();
                var index = new Dictionary<Peptide, uint>(PeptideFormComparer.INSTANCE);
                for (int i = 0; i < _forms.Count; i++)
                {
                    if (!referenced[i])
                        continue;
                    remap[i] = (uint)forms.Count;
                    index.Add(_forms[i], (uint)forms.Count);
                    forms.Add(_forms[i]);
                }
                _forms = forms;
                _index = index;
                return remap;
            }

            /// <summary>
            /// One hit per form and charge, the best <paramref name="cap"/> as the whole-database
            /// search ranks its preliminary hits: fragments matched, then at ties the later peptide
            /// in the database's order (mass, then residues and modifications), then the higher
            /// charge. Preliminary counts are small integers, so ties at the cap are common, and
            /// breaking them otherwise changes which charges are kept. With
            /// <paramref name="perSpecificity"/>, the best <paramref name="cap"/> of each specificity.
            /// </summary>
            private HeldHit[] Best(HeldHit[] hits, int cap, bool perSpecificity)
            {
                var seen = new HashSet<(uint, byte)>();
                var order = new List<int>(hits.Length);
                for (int i = 0; i < hits.Length; i++)
                {
                    if (seen.Add((hits[i].Peptide, hits[i].Charge)))
                        order.Add(i);
                }
                order.Sort((a, b) =>
                {
                    int c = hits[b].Preliminary.CompareTo(hits[a].Preliminary);
                    if (c != 0)
                        return c;
                    var x = _forms[(int)hits[a].Peptide];
                    var y = _forms[(int)hits[b].Peptide];
                    c = y.Monoisotopic.CompareTo(x.Monoisotopic);
                    if (c != 0)
                        return c;
                    c = y.InitialSortCompare(x);
                    if (c != 0)
                        return c;
                    c = hits[b].Charge.CompareTo(hits[a].Charge);
                    return c != 0 ? c : a.CompareTo(b);
                });
                if (perSpecificity)
                {
                    var taken = new int[(int)Specificity.nonspecific + 1];
                    var kept = new List<HeldHit>(Math.Min(order.Count, cap * taken.Length));
                    foreach (int i in order)
                    {
                        int specificity = (int)_forms[(int)hits[i].Peptide].Specificity;
                        if (taken[specificity] < cap)
                        {
                            taken[specificity]++;
                            kept.Add(hits[i]);
                        }
                    }
                    return kept.ToArray();
                }
                int count = Math.Min(cap, order.Count);
                var best = new HeldHit[count];
                for (int i = 0; i < count; i++)
                    best[i] = hits[order[i]];
                return best;
            }
        }

        /// <summary>Peptide forms equal by residues and modifications (<see cref="Peptide.SameForm"/>).</summary>
        private sealed class PeptideFormComparer : IEqualityComparer<Peptide>
        {
            public static readonly PeptideFormComparer INSTANCE = new PeptideFormComparer();

            public bool Equals(Peptide x, Peptide y)
            {
                return ReferenceEquals(x, y) || (x != null && y != null && x.SameForm(y));
            }

            public int GetHashCode(Peptide peptide)
            {
                var hash = new HashCode();
                hash.AddBytes(peptide.Sequence);
                foreach (var mod in peptide.Modifications)
                    hash.Add(mod);
                hash.Add(peptide.NTerm);
                hash.Add(peptide.CTerm);
                return hash.ToHashCode();
            }
        }

        /// <summary>
        /// Diagnostic: every searched scan's preliminary hits, without full scoring. Writes
        /// <c>prefix.hits.bin</c> (records of scan index int32, form id int32, charge byte, decoy
        /// byte, fragments matched uint16), <c>prefix.scans.tsv</c> (scan index, window index,
        /// window bounds in m/z, position in the window, time in minutes, peaks) and
        /// <c>prefix.forms.tsv</c> (form id, ProForma, decoy) for the forms hit.
        /// </summary>
        private void DumpPreliminary(IndexedDatabase database, List<ProcessedSpectrum> spectra, string prefix)
        {
            var scorer = CreateScorer(database);
            var batch = new List<PreliminaryHit>[BATCH];
            var hit = new bool[database.Peptides.Length];
            using (var writer = new BinaryWriter(new FileStream(prefix + @".hits.bin", FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20)))
            {
                for (int start = 0; start < spectra.Count; start += BATCH)
                {
                    int count = Math.Min(BATCH, spectra.Count - start);
                    int offset = start;
                    Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = _threads },
                        i => batch[i] = scorer.PreliminaryCandidates(spectra[offset + i]));
                    for (int i = 0; i < count; i++)
                    {
                        foreach (var pre in batch[i])
                        {
                            writer.Write(start + i);
                            writer.Write((int)pre.Peptide);
                            writer.Write((byte)pre.Charge);
                            writer.Write((byte)(database.Peptides[pre.Peptide].Decoy ? 1 : 0));
                            writer.Write((ushort)Math.Min(pre.Matched, ushort.MaxValue));
                            hit[pre.Peptide] = true;
                            Candidates++;
                        }
                        batch[i] = null;
                    }
                }
            }

            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            using (var scans = new StreamWriter(prefix + @".scans.tsv"))
            {
                scans.WriteLine(@"scan	window	window_lo	window_hi	position	rt	peaks");
                for (int s = 0; s < Scans.Count; s++)
                {
                    var window = Windows[Scans[s].Window];
                    scans.WriteLine(string.Join(@"	", s.ToString(invariant), Scans[s].Window.ToString(invariant),
                        (window.Target - window.LowerOffset).ToString(@"F4", invariant),
                        (window.Target + window.UpperOffset).ToString(@"F4", invariant),
                        Scans[s].Position.ToString(invariant), Scans[s].RetentionTime.ToString(@"F5", invariant),
                        spectra[s].Masses.Length.ToString(invariant)));
                }
            }
            using (var forms = new StreamWriter(prefix + @".forms.tsv"))
            {
                forms.WriteLine(@"form	peptide	decoy");
                for (int p = 0; p < hit.Length; p++)
                {
                    if (hit[p])
                    {
                        forms.WriteLine(string.Join(@"	", p.ToString(invariant), database.Peptides[p].ToString(database.Modifications),
                            database.Peptides[p].Decoy ? @"1" : @"0"));
                    }
                }
            }
        }

        /// <summary>Every candidate of every scan to the file, its hyperscore to the filter.</summary>
        private void Search(IndexedDatabase database, List<ProcessedSpectrum> spectra, string spill)
        {
            var scorer = CreateScorer(database);
            var batch = new List<Feature>[BATCH];
            using (var writer = new BinaryWriter(new FileStream(spill, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20)))
            {
                for (int start = 0; start < spectra.Count; start += BATCH)
                {
                    int count = Math.Min(BATCH, spectra.Count - start);
                    int offset = start;
                    Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = _threads },
                        i => batch[i] = scorer.ScoreAllCandidates(spectra[offset + i]));
                    for (int i = 0; i < count; i++)
                    {
                        foreach (var feature in batch[i])
                        {
                            bool decoy = feature.Label != 1;
                            var hyperscore = (float)feature.Hyperscore;
                            writer.Write(start + i);
                            writer.Write(feature.PeptideIdx);
                            writer.Write((byte)feature.Charge);
                            writer.Write(decoy);
                            writer.Write(hyperscore);
                            Filter.Add(feature.Charge, GroupOf(database.Peptides[feature.PeptideIdx]), hyperscore, decoy);
                            Candidates++;
                        }
                        batch[i] = null;
                    }
                }
            }
        }

        /// <summary>The candidates of the file that pass the filter.</summary>
        private List<RawCandidate> ReadKept(string spill)
        {
            var kept = new List<RawCandidate>();
            using (var reader = new BinaryReader(new FileStream(spill, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20)))
            {
                long records = reader.BaseStream.Length / RECORD_BYTES;
                for (long r = 0; r < records; r++)
                {
                    int spectrum = reader.ReadInt32();
                    uint peptide = reader.ReadUInt32();
                    byte charge = reader.ReadByte();
                    bool decoy = reader.ReadBoolean();
                    float hyperscore = reader.ReadSingle();
                    if (Filter.Passes(charge, GroupOf(Peptides[peptide]), hyperscore))
                        kept.Add(new RawCandidate(spectrum, peptide, charge, decoy, hyperscore));
                }
            }
            return kept;
        }
    }
}
