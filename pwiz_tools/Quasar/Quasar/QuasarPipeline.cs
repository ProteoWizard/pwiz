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
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using pwiz.Osprey.Chromatography;
using pwiz.Osprey.IO;
using pwiz.Quasar.Core.Clustering;
using pwiz.Quasar.Core.Elution;
using pwiz.Quasar.Core.Output;
using pwiz.Quasar.Core.Traces;
using pwiz.Quasar.Features;
using pwiz.Quasar.Features.Data;
using pwiz.Quasar.Features.Hardklor;
using pwiz.Quasar.IO;
using pwiz.Quasar.Rescoring;

namespace pwiz.Quasar
{
    /// <summary>How the MS2 spectra resolve isotopes: decided from the analyzer (auto), or given.</summary>
    public enum InstrumentResolution
    {
        auto,
        hram,
        unit
    }

    /// <summary>What one run of the pipeline reads, writes and processes.</summary>
    public sealed class PipelineSettings
    {
        /// <summary>The unit-resolution linking tolerance: the scan-to-scan m/z precision measured on Stellar HeLa (spec).</summary>
        public const double DEFAULT_UNIT_MZ_TOLERANCE = 0.2;

        /// <summary>The run, the first of <see cref="InputPaths"/>; setting it makes it the only one.</summary>
        public string InputPath
        {
            get { return InputPaths.FirstOrDefault(); }
            set
            {
                InputPaths.Clear();
                if (value != null)
                    InputPaths.Add(value);
            }
        }

        /// <summary>
        /// The runs: one, or several (a GPF set) whose raw-scan candidates go into one candidate
        /// file (<c>--search raw --rescore-pairs-out x.qsr</c>).
        /// </summary>
        public List<string> InputPaths { get; } = new List<string>();

        public string OutputPath { get; set; }

        /// <summary>First and last window index to process (inclusive); null for all windows.</summary>
        public int? FirstWindow { get; set; }
        public int? LastWindow { get; set; }

        public int Threads { get; set; } = Environment.ProcessorCount;

        /// <summary>Windows sampled, evenly across the run, to measure the run's peak shape (spec 2a).</summary>
        public int PriorWindowCount { get; set; } = 6;

        /// <summary>The command line, recorded in the output.</summary>
        public string CommandLine { get; set; }

        /// <summary>When set, each window's Stage 1 traces are written here (<see cref="TraceFile"/>).</summary>
        public string SaveTracesDirectory { get; set; }

        /// <summary>Stop after Stage 1: build (and save) the traces, cluster nothing.</summary>
        public bool TracesOnly { get; set; }

        /// <summary>
        /// Osprey's blib for the experiment: this run's passing precursors become known templates,
        /// so only the signal they leave unexplained forms new clusters (<c>--features
        /// unassigned</c>). Null clusters all of it (<c>--features all</c>).
        /// </summary>
        public string OspreyBlibPath { get; set; }

        /// <summary>
        /// Unit resolution links centroids within <see cref="UnitMzTolerance"/> and anchors templates
        /// on elution peaks instead of isotope envelopes; auto chooses it when Hardklor cannot search
        /// the MS2 analyzer (an ion trap).
        /// </summary>
        public InstrumentResolution Resolution { get; set; } = InstrumentResolution.auto;

        /// <summary>The m/z (Th) within which unit-resolution centroids are linked across scans.</summary>
        public double UnitMzTolerance { get; set; } = DEFAULT_UNIT_MZ_TOLERANCE;

        /// <summary>
        /// Hardklor's correlation threshold for an isotope envelope (an MS2 anchor). Null keeps
        /// Hardklor's default, Skyline's idotp 0.9 as a cosine (0.98769).
        /// </summary>
        public double? HardklorCorrelation { get; set; }

        /// <summary>
        /// Each template gets a pooled EMG fit to its anchors (<see cref="WindowClusterSettings.RefitTemplates"/>)
        /// instead of the run's measured shape placed at their apex between scans. Off by default: slower, and
        /// fewer identifications.
        /// </summary>
        public bool RefitTemplates { get; set; }

        /// <summary>The first pass's templates are grouped by their whole elution (<see cref="WindowClusterSettings.GroupTemplates"/>).</summary>
        public bool TemplateGroups { get; set; }

        /// <summary>
        /// The share of template pairs moved a peak width apart that grouping may still join
        /// (<see cref="WindowClusterSettings.GroupNullQuantile"/>); 1 sets no threshold from them.
        /// </summary>
        public double TemplateGroupQuantile { get; set; } = WindowClusterSettings.DEFAULT_GROUP_NULL_QUANTILE;

        /// <summary>
        /// The most a pair's statistic may be for grouping to join it, as a multiple of the membership threshold
        /// (<see cref="WindowClusterSettings.GroupThresholdFactor"/>).
        /// </summary>
        public double TemplateGroupCap { get; set; } = WindowClusterSettings.DEFAULT_GROUP_THRESHOLD_FACTOR;

        /// <summary>How grouping forms groups from the joinable pairs (<see cref="WindowClusterSettings.GroupLinkage"/>).</summary>
        public TemplateLinkage TemplateGroupLinkage { get; set; } = TemplateLinkage.complete;

        /// <summary>
        /// Groups of a window's accepted clusters pooled, after the window fit, into extra pseudo-spectra beside the
        /// clusters' own (<see cref="ClusterGrouper"/>); by default the clusters whose apexes are within 1 FWHM
        /// (<see cref="PostGroupSettings.DEFAULT_RULE"/>).
        /// </summary>
        public PostGroupSettings PostGroups { get; } = new PostGroupSettings();

        /// <summary>
        /// Write each precursor candidate as its own copy of the cluster's spectrum to a second mzML
        /// (<see cref="QuasarPipeline.PrecursorPath"/>), for searches that read only a spectrum's first
        /// precursor. Off by default: every candidate is listed in the cluster's own spectrum after a
        /// precursor with only the isolation window, for Quasar Search's all_precursors, and no copies are written.
        /// </summary>
        public bool PrecursorCopies { get; set; }

        /// <summary>
        /// Candidate rescoring after the pseudo-spectra are written (doc 13), or null for none
        /// (<c>--rescore</c>, off by default).
        /// </summary>
        public RescoreSettings Rescore { get; set; }
    }

    /// <summary>
    /// Stages 1 to 4 for one run: read it, measure its peak shape, then for each isolation window
    /// find isotope envelopes (Hardklor), build traces, cluster them template first, and write one
    /// pseudo-spectrum per accepted cluster to mzML, searched with the isolation window as the
    /// precursor tolerance, and a group spectrum per cluster with co-eluting partners
    /// (<see cref="PipelineSettings.PostGroups"/>). A spectrum lists its precursor candidates (tiers
    /// 1 and 2) after the isolation window, for Quasar Search to search every precursor in one pass.
    /// With <see cref="PipelineSettings.PrecursorCopies"/> on, the candidates are written instead as
    /// one copy per candidate to a second mzML (<see cref="PrecursorPath"/>) for a search with a
    /// narrow precursor tolerance: Sage reads only a spectrum's first precursor.
    /// </summary>
    public sealed class QuasarPipeline
    {
        /// <summary>tau / sigma assumed for the run's prior until it is measured from pooled fits.</summary>
        private const double PRIOR_TAU_OVER_SIGMA = 0.5;

        /// <summary>Gaussian FWHM / sigma.</summary>
        private const double FWHM_PER_SIGMA = 2.3548;

        /// <summary>Anchor traces with fewer non-zero scans do not measure the peak width.</summary>
        private const int MIN_WIDTH_SCANS = 5;

        /// <summary>Isolation targets closer than this (m/z) are the same window.</summary>
        private const double SCHEME_TOLERANCE = 0.01;

        /// <summary>On unit-resolution data, the peak width is measured on this many of each sampled window's most intense traces.</summary>
        private const int UNIT_WIDTH_TRACES = 1000;

        /// <summary>Kronik's 2 of 3: a unit-resolution peak 1.6 scans wide may be seen in only 2 scans.</summary>
        internal const int UNIT_MIN_TRACE_SCANS = 2;

        /// <summary>The run's FWHM, in scans of a window, when no peak in the sampled windows could be measured.</summary>
        internal const double FALLBACK_FWHM_SCANS = 4.0;

        private readonly PipelineSettings _settings;
        private readonly TextWriter _log;
        private readonly object _logLock = new object();

        /// <summary>The file indices of the spectra read without an injection time; a scan is built more than once when its window is sampled for the run's shape.</summary>
        private readonly ConcurrentDictionary<int, bool> _scansWithoutInjectionTime = new ConcurrentDictionary<int, bool>();

        public QuasarPipeline(PipelineSettings settings, TextWriter log)
        {
            _settings = settings;
            _log = log;
        }

        public void Run()
        {
            if (_settings.Rescore?.LibraryFromPairs != null)
            {
                var rescoring = new CandidateRescoring(_settings.Rescore, _settings.Threads, message => Log(@"{0}", message));
                if (QuasarCandidates.IsCandidateFile(_settings.OutputPath))
                    rescoring.WriteCandidates(_settings.OutputPath);
                else
                    rescoring.BuildLibrary(_settings.OutputPath);
                return;
            }
            if (_settings.Rescore != null && _settings.Rescore.RawScans)
            {
                RunRawScans();
                return;
            }

            var total = Stopwatch.StartNew();
            Log(QuasarResources.Pipeline_Reading__0_, _settings.InputPath);
            var read = Stopwatch.StartNew();

            // Learn the isolation scheme first, so only the windows being processed are held. MS1
            // is read for the precursor tiers.
            var scheme = RunReader.ReadWindowTargets(_settings.InputPath);
            var selectedTargets = scheme
                .Where((_, i) => i >= (_settings.FirstWindow ?? 0) && i <= (_settings.LastWindow ?? int.MaxValue))
                .ToArray();
            var run = RunReader.Read(_settings.InputPath,
                target => selectedTargets.Any(t => Math.Abs(t - target) < SCHEME_TOLERANCE), !_settings.TracesOnly);
            run = WithSchemeIndices(run, scheme);
            Log(QuasarResources.Pipeline_Read__0__MS1_and__1__MS2_spectra_in__2__isolation_windows___3_F0__s_,
                run.Ms1.Count, run.Windows.Sum(w => w.Scans.Count), run.Windows.Count, read.Elapsed.TotalSeconds);
            if (run.Windows.Count == 0)
            {
                throw new InvalidDataException(string.Format(QuasarResources.Pipeline_No_MS2_isolation_windows_to_process_in__0___it_has__1___,
                    _settings.InputPath, scheme.Count));
            }

            var windows = run.Windows.ToList();
            var search = _settings.HardklorCorrelation.HasValue
                ? HardklorSettings.Default with { Correlation = _settings.HardklorCorrelation.Value }
                : HardklorSettings.Default;
            var finder = new AnalyzerEnvelopeFinder(new PwizEnvelopeModel(), search);
            var traceSettings = new TraceBuilderSettings();
            var analyzer = run.Windows.SelectMany(w => w.Scans).Select(s => s.Header.Analyzer)
                .FirstOrDefault(a => a != MassAnalyzer.unknown);
            if (analyzer == MassAnalyzer.unknown)
                analyzer = MassAnalyzer.orbitrap;
            bool unit = _settings.Resolution == InstrumentResolution.unit ||
                        (_settings.Resolution == InstrumentResolution.auto && !finder.CanSearch(analyzer));
            if (unit)
            {
                traceSettings.MzTolerance = _settings.UnitMzTolerance;
                traceSettings.MinScans = UNIT_MIN_TRACE_SCANS;
            }

            var (prior, cycle, fwhm) = MeasureRunShape(run, finder, traceSettings, unit);
            Log(QuasarResources.Pipeline_Run_shape__FWHM__0_F2__s__sigma__1_F4__min__tau__2_F4__min___3_F2__s_between_scans_of_a_window,
                fwhm * 60.0, prior.Sigma, prior.Tau, cycle * 60.0);
            var clusterSettings = new WindowClusterSettings(prior, new NoiseModel(1.0, 1.0), cycle)
            {
                RefitTemplates = _settings.RefitTemplates,
                GroupTemplates = _settings.TemplateGroups,
                GroupNullQuantile = _settings.TemplateGroupQuantile,
                GroupThresholdFactor = _settings.TemplateGroupCap,
                GroupLinkage = _settings.TemplateGroupLinkage
            };
            if (unit)
            {
                traceSettings.ElutionPeaks = new ElutionPeakSettings(fwhm / cycle);
                clusterSettings.MinMembers = WindowClusterSettings.DEFAULT_MIN_MEMBERS_UNIT_RESOLUTION;
                clusterSettings.MinSupportPoints = WindowClusterSettings.DEFAULT_MIN_SUPPORT_POINTS_UNIT_RESOLUTION;
                clusterSettings.MinMemberPoints = WindowClusterSettings.DEFAULT_MIN_MEMBER_POINTS_UNIT_RESOLUTION;
                Log(QuasarResources.Pipeline_Unit_resolution__MS2_analyzer__0____centroids_linked_within__1__m_z__anchors_are_elution_peaks__width__2_F1__scans___clusters_need__3__members__no_precursor_tiers_,
                    analyzer, traceSettings.MzTolerance, traceSettings.ElutionPeaks.WidthScans, clusterSettings.MinMembers);
            }
            string stem = Path.GetFileNameWithoutExtension(_settings.InputPath);
            var known = ReadKnownPrecursors(stem);

            // Unit-resolution MS1 has no isotope envelopes for the precursor tiers. The MS1 tests
            // weight the MS1 traces by the MS1 scans' own exposures.
            var ms1 = _settings.TracesOnly || unit ? new List<WindowScan>() : BuildMs1Scans(run);
            var ms1Rt = ms1.Select(s => s.RetentionTime).ToArray();
            var ms1Noise = clusterSettings.Noise.WithExposure(ms1.Select(s => s.Exposure).ToArray());
            // Group spectra (kind 1) follow a window's cluster spectra (kind 0).
            var precursorSpectra = new ConcurrentBag<(int Window, int Kind, int Template, int Order, PseudoSpectrum Spectrum)>();
            int clustersWithCandidate = 0, tier1Count = 0, tier2Count = 0;

            var spectra = new ConcurrentBag<(int Window, int Kind, int Template, PseudoSpectrum Spectrum)>();
            var groupStats = new ConcurrentBag<(int Parts, int Peaks)>();
            var groupThresholds = new ConcurrentBag<double>();
            int groupPrecursorCount = 0;
            string sidecarPath = SidecarPath(_settings.OutputPath);
            var sidecar = _settings.TracesOnly ? null : new ClustersSidecarWriter(sidecarPath, new Dictionary<string, string>
            {
                [@"tool"] = @"Quasar",
                [@"version"] = Program.Version,
                [@"command_line"] = _settings.CommandLine ?? string.Empty
            });
            Parallel.ForEach(windows, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, _settings.Threads) },
                window =>
                {
                    var watch = Stopwatch.StartNew();
                    var scans = BuildScans(run, window, finder);
                    double hardklorSeconds = watch.Elapsed.TotalSeconds;
                    var traces = TraceBuilder.Build(scans, traceSettings);
                    double traceSeconds = watch.Elapsed.TotalSeconds - hardklorSeconds;
                    var rt = scans.Select(s => s.RetentionTime).ToArray();
                    if (_settings.SaveTracesDirectory != null)
                    {
                        string name = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            @"{0}.w{1:D3}.traces.bin", stem, window.Index);
                        TraceFile.Write(Path.Combine(_settings.SaveTracesDirectory, name), window.Target,
                            window.LowerOffset, window.UpperOffset, rt, scans.Select(s => s.Exposure).ToArray(), traces);
                    }

                    if (_settings.TracesOnly)
                    {
                        Log(QuasarResources.Pipeline_Window__0__time__Hardklor__1_F1__s__traces__2_F1__s__clustering___3_,
                            window.Index, hardklorSeconds, traceSeconds, string.Empty);
                        return;
                    }
                    double low = window.Target - window.LowerOffset;
                    double high = window.Target + window.UpperOffset;
                    var clusterer = new WindowClusterer(clusterSettings, scans.Select(s => s.Exposure).ToArray());
                    var knownShapes = KnownTemplates.Fit(rt, traces, known.Where(p => low <= p.Mz && p.Mz < high),
                        clusterer, clusterSettings);
                    var result = clusterer.Run(rt, traces, knownShapes);
                    Log(QuasarResources.Pipeline_Window__0__time__Hardklor__1_F1__s__traces__2_F1__s__clustering___3_,
                        window.Index, hardklorSeconds, traceSeconds, result.Profile);
                    var ms1Traces = unit ? null : Ms1Traces(ms1, low, high, traceSettings);
                    int kept = 0;
                    var rows = new List<ClusterMemberRow>();
                    var accepted = new List<Cluster>();
                    var acceptedBounds = new List<(double Start, double End)>();
                    var candidates = new Dictionary<Cluster, List<(PrecursorCandidate Candidate, ClusterMember Member)>>();
                    foreach (var cluster in result.Clusters.Where(c => c.IsAccepted))
                    {
                        var bounds = Boundaries(rt, cluster);
                        var tier1 = unit
                            ? null
                            : PrecursorFinder.FromMs1(cluster, ms1Rt, ms1Noise, ms1Traces, low, high, clusterer, clusterSettings);
                        var tier2 = unit ? null : PrecursorFinder.UnfragmentedInMs2(cluster, low, high);
                        // Without the copies, the cluster's own spectrum lists its candidates after the window.
                        var listed = unit || _settings.PrecursorCopies
                            ? null
                            : tier1.Concat(tier2.Select(t => t.Candidate)).ToList();
                        var spectrum = ToPseudoSpectrum(stem, window, bounds, cluster, null, null, listed);
                        spectra.Add((window.Index, 0, cluster.Template.Id, spectrum));
                        rows.AddRange(MemberRows(window.Index, cluster, spectrum.NativeId, bounds));
                        accepted.Add(cluster);
                        acceptedBounds.Add(bounds);
                        kept++;
                        if (unit)
                            continue;

                        // Sage reads only a spectrum's first precursor, so each candidate gets its own
                        // copy of the cluster (spec, Phase 1), unless the cluster's spectrum lists them.
                        int order = 0;
                        if (_settings.PrecursorCopies)
                        {
                            foreach (var candidate in tier1)
                            {
                                precursorSpectra.Add((window.Index, 0, cluster.Template.Id, order++,
                                    ToPseudoSpectrum(stem, window, bounds, cluster, candidate, null)));
                            }
                            foreach (var (member, candidate) in tier2)
                            {
                                precursorSpectra.Add((window.Index, 0, cluster.Template.Id, order++,
                                    ToPseudoSpectrum(stem, window, bounds, cluster, candidate, member)));
                            }
                        }
                        if (tier1.Count + tier2.Count > 0)
                            Interlocked.Increment(ref clustersWithCandidate);
                        Interlocked.Add(ref tier1Count, tier1.Count);
                        Interlocked.Add(ref tier2Count, tier2.Count);
                        if (_settings.PostGroups.IsOn)
                        {
                            candidates[cluster] = tier1.Select(c => (c, (ClusterMember)null))
                                .Concat(tier2.Select(t => (t.Candidate, t.Member))).ToList();
                        }
                    }

                    // After the window fit, groups of its accepted clusters as extra spectra beside their parts'.
                    if (_settings.PostGroups.IsOn)
                    {
                        var grouper = new ClusterGrouper(_settings.PostGroups, fwhm, cycle);
                        var boundsOf = new Dictionary<Cluster, (double Start, double End)>();
                        for (int k = 0; k < accepted.Count; k++)
                            boundsOf[accepted[k]] = acceptedBounds[k];
                        foreach (var group in grouper.Group(rt, accepted, acceptedBounds))
                        {
                            var groupBounds = GroupBoundaries(group, boundsOf);
                            var groupCandidates = GroupCandidates(group, candidates);
                            var listed = _settings.PrecursorCopies ? null : groupCandidates.Select(c => c.Candidate).ToList();
                            var spectrum = ToGroupSpectrum(stem, window, groupBounds, group, null, null, listed);
                            spectra.Add((window.Index, 1, group.Lead.Template.Id, spectrum));
                            groupStats.Add((group.Parts.Count, spectrum.Mzs.Length));
                            foreach (var part in group.Parts)
                                rows.AddRange(MemberRows(window.Index, part, spectrum.NativeId, boundsOf[part]));
                            if (_settings.PrecursorCopies)
                            {
                                int order = 0;
                                foreach (var (candidate, member) in groupCandidates)
                                {
                                    precursorSpectra.Add((window.Index, 1, group.Lead.Template.Id, order++,
                                        ToGroupSpectrum(stem, window, groupBounds, group, candidate, member)));
                                }
                            }

                            Interlocked.Add(ref groupPrecursorCount, groupCandidates.Count);
                        }

                        if (!double.IsNaN(grouper.Threshold))
                            groupThresholds.Add(grouper.Threshold);
                    }

                    sidecar?.Write(rows);

                    Log(QuasarResources.Pipeline_Window__0____1_F2__m_z___2__scans____3__anchor_and__4__centroid_traces___5__templates___6__clusters_kept___7_F1__s_,
                        window.Index, window.Target, scans.Count, traces.Count(t => t.IsAnchor),
                        traces.Count(t => !t.IsAnchor), result.Templates.Count, kept, watch.Elapsed.TotalSeconds);
                });

            if (!_scansWithoutInjectionTime.IsEmpty)
                Log(QuasarResources.Pipeline_Scans_without_injection_time__0_, _scansWithoutInjectionTime.Count);

            sidecar?.Dispose();
            var ordered = spectra.OrderBy(s => s.Window).ThenBy(s => s.Kind).ThenBy(s => s.Template).Select(s => s.Spectrum).ToList();
            if (_settings.PostGroups.IsOn && !_settings.TracesOnly)
                LogGroups(groupStats.ToList(), groupThresholds.ToList(), groupPrecursorCount, ordered.Count);
            PseudoSpectrumMzmlWriter.Write(_settings.OutputPath, ordered, _settings.InputPath, Program.Version,
                _settings.CommandLine ?? string.Empty);
            if (!_settings.TracesOnly && !_settings.PrecursorCopies)
            {
                Log(QuasarResources.Pipeline_Listed__0__precursor_candidates_in__1__pseudo_spectra___2__of__3__clusters_have_a_candidate___4__tier_1___5__tier_2__,
                    ordered.Sum(s => s.Precursors.Count), ordered.Count(s => s.Precursors.Count > 0), clustersWithCandidate,
                    spectra.Count(s => s.Kind == 0), tier1Count, tier2Count);
            }
            else if (!_settings.TracesOnly)
            {
                var withPrecursors = precursorSpectra.OrderBy(s => s.Window).ThenBy(s => s.Kind).ThenBy(s => s.Template).ThenBy(s => s.Order)
                    .Select(s => s.Spectrum).ToList();
                string precursorPath = PrecursorPath(_settings.OutputPath);
                PseudoSpectrumMzmlWriter.Write(precursorPath, withPrecursors, _settings.InputPath, Program.Version,
                    _settings.CommandLine ?? string.Empty);
                Log(QuasarResources.Pipeline_Wrote__0__precursor_spectra_to__1____2__of__3__clusters_have_a_candidate___4__tier_1___5__tier_2__,
                    withPrecursors.Count, precursorPath, clustersWithCandidate, spectra.Count(s => s.Kind == 0), tier1Count, tier2Count);
            }
            Log(QuasarResources.Pipeline_Wrote__0__pseudo_spectra_to__1____2_F0__s_in_all_, ordered.Count,
                _settings.OutputPath, total.Elapsed.TotalSeconds);

            // Candidate rescoring reads the pseudo-spectra and the raw spectra still held.
            if (_settings.Rescore != null && !_settings.TracesOnly)
            {
                if (unit)
                {
                    Log(QuasarResources.Rescore_Unit_resolution_data_is_not_rescored);
                    return;
                }
                foreach (var variant in _settings.Rescore.Variants())
                {
                    new CandidateRescoring(variant, _settings.Threads, message => Log(@"{0}", message))
                        .Run(ordered, run, _settings.OutputPath);
                }
                Log(QuasarResources.Rescore_Done__0_F0__s_in_all_, total.Elapsed.TotalSeconds);
            }
        }

        /// <summary>
        /// The raw-scan mode (doc 13): the run's MS2 scans (all windows, or those of
        /// <see cref="PipelineSettings.FirstWindow"/> to <see cref="PipelineSettings.LastWindow"/>)
        /// and MS1 scans are read and rescored from their own candidates; no isotope envelopes,
        /// traces, clusters or pseudo-spectrum mzML. The outputs are named after
        /// <see cref="PipelineSettings.OutputPath"/> as the pseudo-spectrum rescoring names them.
        /// </summary>
        private void RunRawScans()
        {
            var total = Stopwatch.StartNew();
            var rescoring = new CandidateRescoring(_settings.Rescore, _settings.Threads, message => Log(@"{0}", message));
            if (QuasarCandidates.IsCandidateFile(_settings.Rescore.PairsOutPath))
            {
                // Each run's candidates in turn, then one candidate file of them all
                var runs = new List<(string Source, IReadOnlyList<RescorePair> Pairs)>();
                foreach (string input in _settings.InputPaths)
                {
                    var run = ReadRawRun(input, out double runReadSeconds);
                    var pairs = rescoring.FindRawCandidates(run, _settings.OutputPath, runReadSeconds);
                    if (pairs == null)
                        return;
                    runs.Add((input, pairs));
                }
                rescoring.WriteCandidates(_settings.Rescore.PairsOutPath, runs);
            }
            else
            {
                var run = ReadRawRun(_settings.InputPath, out double readSeconds);
                rescoring.RunRawScans(run, _settings.OutputPath, readSeconds);
            }
            Log(QuasarResources.Rescore_Done__0_F0__s_in_all_, total.Elapsed.TotalSeconds);
        }

        /// <summary>Reads <paramref name="inputPath"/>'s MS1 and MS2 scans, only the selected windows when the settings select some.</summary>
        private RunData ReadRawRun(string inputPath, out double readSeconds)
        {
            Log(QuasarResources.Pipeline_Reading__0_, inputPath);
            var read = Stopwatch.StartNew();
            RunData run;
            if (_settings.FirstWindow.HasValue)
            {
                var scheme = RunReader.ReadWindowTargets(inputPath);
                var selectedTargets = scheme
                    .Where((_, i) => i >= _settings.FirstWindow.Value && i <= (_settings.LastWindow ?? int.MaxValue))
                    .ToArray();
                run = RunReader.Read(inputPath, target => selectedTargets.Any(t => Math.Abs(t - target) < SCHEME_TOLERANCE));
            }
            else
            {
                run = RunReader.Read(inputPath);
            }
            readSeconds = read.Elapsed.TotalSeconds;
            Log(QuasarResources.RawScan_Read, run.Ms1.Count, run.Windows.Sum(w => w.Scans.Count), run.Windows.Count, readSeconds);
            if (run.Windows.Count == 0)
            {
                throw new InvalidDataException(string.Format(QuasarResources.Pipeline_No_MS2_isolation_windows_to_process_in__0___it_has__1___,
                    inputPath, 0));
            }
            return run;
        }

        /// <summary>
        /// Spec 2a: the run's typical peak, from the anchor traces of a few windows spread over the
        /// run: the median FWHM of the anchors' apex peaks, and the median scan spacing. Unit
        /// resolution has no anchors yet (they need the width), so there the most intense traces of
        /// each sampled window measure it. With no peak to measure, the FWHM is
        /// <see cref="FALLBACK_FWHM_SCANS"/> scans; with no scan spacing (fewer than two scans in
        /// every sampled window) the run cannot be processed.
        /// </summary>
        internal (EmgShapePrior Prior, double Cycle, double Fwhm) MeasureRunShape(RunData run, AnalyzerEnvelopeFinder finder,
            TraceBuilderSettings traceSettings, bool unit)
        {
            var sample = Enumerable.Range(0, run.Windows.Count > 0 ? _settings.PriorWindowCount : 0)
                .Select(i => run.Windows[(int)((i + 0.5) * run.Windows.Count / _settings.PriorWindowCount)])
                .Distinct()
                .ToList();
            var widths = new ConcurrentBag<double>();
            var cycles = new ConcurrentBag<double>();
            Parallel.ForEach(sample, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, _settings.Threads) },
                window =>
                {
                    var scans = BuildScans(run, window, finder);
                    var rt = scans.Select(s => s.RetentionTime).ToArray();
                    for (int i = 1; i < rt.Length; i++)
                        cycles.Add(rt[i] - rt[i - 1]);
                    var built = TraceBuilder.Build(scans, traceSettings);
                    var measured = unit
                        ? built.OrderByDescending(MaxValue).Take(UNIT_WIDTH_TRACES)
                        : built.Where(t => t.IsAnchor);
                    foreach (var trace in measured)
                    {
                        double width = HalfHeightWidth(rt, trace.Dense());
                        if (!double.IsNaN(width))
                            widths.Add(width);
                    }
                });

            double cycle = Median(cycles.ToList());
            if (!(cycle > 0.0))
            {
                throw new InvalidDataException(string.Format(
                    QuasarResources.Pipeline_Cannot_measure_the_peak_shape_of__0___its_isolation_windows_need_at_least_2_MS2_scans_at_different_times_,
                    _settings.InputPath));
            }

            double fwhm;
            if (widths.Count > 0)
            {
                fwhm = Median(widths.ToList());
            }
            else
            {
                fwhm = FALLBACK_FWHM_SCANS * cycle;
                Log(QuasarResources.Pipeline_No_peak_to_measure_the_peak_width__the_FWHM_is_taken_as__0__times_the_time_between_scans_,
                    FALLBACK_FWHM_SCANS);
            }

            double sigma = fwhm / FWHM_PER_SIGMA;
            return (new EmgShapePrior(sigma, PRIOR_TAU_OVER_SIGMA * sigma), cycle, fwhm);
        }

        /// <summary>
        /// The run with each window numbered by its place in the full isolation scheme, so window
        /// numbers in logs and spectrum ids do not depend on which windows were processed.
        /// </summary>
        private static RunData WithSchemeIndices(RunData run, IReadOnlyList<double> scheme)
        {
            var windows = run.Windows.Select(w =>
            {
                int index = Enumerable.Range(0, scheme.Count).OrderBy(i => Math.Abs(scheme[i] - w.Target)).FirstOrDefault();
                return new WindowScans(index, w.Target, w.LowerOffset, w.UpperOffset, w.Scans);
            }).ToList();
            return new RunData(run.SourcePath, run.InstrumentModel, run.Ms1, windows, run.HasIonMobility);
        }

        /// <summary>Hardklor on each scan of a window, and the ion-rate conversion of its intensities.</summary>
        private List<WindowScan> BuildScans(RunData run, WindowScans window, AnalyzerEnvelopeFinder finder)
        {
            return window.Scans.Select(spectrum => ToWindowScan(run, spectrum, finder)).ToList();
        }

        /// <summary>This run's precursors from <see cref="PipelineSettings.OspreyBlibPath"/>; none in <c>--features all</c>.</summary>
        private List<KnownPrecursor> ReadKnownPrecursors(string runName)
        {
            if (_settings.OspreyBlibPath == null)
                return new List<KnownPrecursor>();
            var known = OspreyRunReader.Read(_settings.OspreyBlibPath, runName);
            if (known == null)
                throw new InvalidDataException(string.Format(QuasarResources.Pipeline__0__has_no_run__1__, _settings.OspreyBlibPath, runName));
            Log(QuasarResources.Pipeline_Known_templates___0__Osprey_precursors_at_1__in_this_run__from__1__, known.Count,
                _settings.OspreyBlibPath);
            return known;
        }

        /// <summary>The MS1 scans with their ion-rate conversion, for the precursor tiers; no envelopes are searched (see <see cref="PrecursorFinder.FromMs1"/>).</summary>
        private List<WindowScan> BuildMs1Scans(RunData run)
        {
            var watch = Stopwatch.StartNew();
            var scans = run.Ms1.Select(spectrum => ToWindowScan(run, spectrum, null)).ToList();
            Log(QuasarResources.Pipeline_MS1___0__scans_for_the_precursor_tiers___1_F0__s__, scans.Count, watch.Elapsed.TotalSeconds);
            return scans;
        }

        /// <summary>The MS1 centroid traces of the peaks that can belong to a precursor candidate for the isolation window [<paramref name="low"/>, <paramref name="high"/>].</summary>
        internal static List<Core.Clustering.Trace> Ms1Traces(IReadOnlyList<WindowScan> ms1, double low, double high,
            TraceBuilderSettings traceSettings)
        {
            var (from, to) = PrecursorFinder.Ms1Range(low, high);
            var scans = ms1.Select(s =>
            {
                int first = LowerBound(s.Mzs, from);
                int count = LowerBound(s.Mzs, to) - first;
                var mzs = new double[count];
                var intensities = new double[count];
                Array.Copy(s.Mzs, first, mzs, 0, count);
                Array.Copy(s.Intensities, first, intensities, 0, count);
                return new WindowScan(s.RetentionTime, s.RatePerIntensity, s.Exposure, mzs, intensities,
                    Array.Empty<IsotopeEnvelope>());
            }).ToList();
            return TraceBuilder.Build(scans, traceSettings);
        }

        /// <summary>
        /// A scan with its ion-rate conversion (<see cref="IonCalibration.Conversion"/>), with
        /// Hardklor's envelopes, found on its raw intensities, when <paramref name="finder"/> is given.
        /// </summary>
        private WindowScan ToWindowScan(RunData run, SpectrumData spectrum, AnalyzerEnvelopeFinder finder)
        {
            var header = spectrum.Header;
            var analyzer = header.Analyzer == MassAnalyzer.unknown ? MassAnalyzer.orbitrap : header.Analyzer;
            var envelopes = finder != null && finder.CanSearch(analyzer)
                ? finder.Find(spectrum.Mz, spectrum.Intensity, analyzer)
                : Array.Empty<IsotopeEnvelope>();
            var (ratePerIntensity, exposure) = IonCalibration.Conversion(header.InjectionTimeMs,
                IonCalibration.Alpha(run.InstrumentModel, analyzer));
            if (!header.HasInjectionTime)
                _scansWithoutInjectionTime.TryAdd(header.Index, true);

            return new WindowScan(header.RetentionTime, ratePerIntensity, exposure, spectrum.Mz, spectrum.Intensity, envelopes);
        }

        /// <summary>The clusters sidecar beside <paramref name="outputPath"/>: X.quasar.mzML gives X.quasar.clusters.parquet.</summary>
        public static string SidecarPath(string outputPath)
        {
            return Path.ChangeExtension(outputPath, @".clusters.parquet");
        }

        /// <summary>The precursor-candidate mzML beside <paramref name="outputPath"/>: X.quasar.mzML gives X.quasar.precursors.mzML.</summary>
        public static string PrecursorPath(string outputPath)
        {
            return Path.ChangeExtension(outputPath, @".precursors.mzML");
        }

        /// <summary>
        /// One accepted cluster as a pseudo-spectrum (spec Stages 3e and 4): its members' apex rates in
        /// ions per second (<see cref="ClusterMember.ApexRate"/>) at their m/z, with boundaries from the median CWT
        /// of the members near the template's apex. A copy for one <paramref name="candidate"/> has it as its
        /// precursor; with <paramref name="listed"/> instead, the spectrum lists those candidates after a precursor
        /// with only the isolation window (<see cref="PipelineSettings.PrecursorCopies"/> off).
        /// </summary>
        internal static PseudoSpectrum ToPseudoSpectrum(string stem, WindowScans window, (double Start, double End) bounds,
            Cluster cluster, PrecursorCandidate candidate, ClusterMember precursorMember,
            IReadOnlyList<PrecursorCandidate> listed = null)
        {
            var shape = cluster.Template.Shape;
            var (start, end) = bounds;

            // A tier 2 precursor is a member, not a fragment.
            var members = cluster.Members.Where(m => !ReferenceEquals(m, precursorMember)).ToList();
            var userParams = new List<KeyValuePair<string, double>>
            {
                new KeyValuePair<string, double>(@"start_rt", start),
                new KeyValuePair<string, double>(@"end_rt", end),
                new KeyValuePair<string, double>(@"emg_mu", shape.Mu),
                new KeyValuePair<string, double>(@"emg_sigma", shape.Sigma),
                new KeyValuePair<string, double>(@"emg_tau", shape.Tau),
                new KeyValuePair<string, double>(@"n_members", members.Count),
                new KeyValuePair<string, double>(@"n_anchors", cluster.AnchorCount),
                new KeyValuePair<string, double>(@"n_shared", cluster.SharedCount)
            };
            string id = string.Format(System.Globalization.CultureInfo.InvariantCulture, @"run={0} window={1} cluster={2}",
                stem, window.Index, cluster.Template.Id);
            var precursors = new List<PrecursorCandidate>(listed ?? Array.Empty<PrecursorCandidate>());
            if (candidate != null)
            {
                id = CandidateId(id, candidate);
                precursors.Add(candidate);
            }

            return new PseudoSpectrum(id, shape.Mode, window.Target, window.LowerOffset, window.UpperOffset,
                precursors, members.Select(m => m.Trace.Mz).ToArray(),
                members.Select(m => m.ApexRate(shape)).ToArray(), userParams, listed != null);
        }

        /// <summary>
        /// A group of accepted clusters as a pseudo-spectrum (<see cref="ClusterGrouper"/>): the union of its parts'
        /// members (<see cref="ClusterGroup.Union"/>, a trace in several parts once, its apex rates summed), at the
        /// lead's apex, with the parts' cluster ids as userParams <c>part_1</c> (the lead), <c>part_2</c>, ... and their
        /// number as <c>n_parts</c>. Its id names the window and
        /// the lead: <c>run=&lt;stem&gt; window=&lt;n&gt; group=&lt;lead cluster&gt;</c>. With a tier 2
        /// <paramref name="candidate"/>, its <paramref name="precursorMember"/>'s trace is left out. With
        /// <paramref name="listed"/>, the candidates follow the isolation window as in <see cref="ToPseudoSpectrum"/>.
        /// </summary>
        internal static PseudoSpectrum ToGroupSpectrum(string stem, WindowScans window, (double Start, double End) bounds,
            ClusterGroup group, PrecursorCandidate candidate, ClusterMember precursorMember,
            IReadOnlyList<PrecursorCandidate> listed = null)
        {
            var shape = group.Lead.Template.Shape;
            var (mzs, rates, partCounts) = group.Union(precursorMember?.Trace.Id);
            var anchors = new HashSet<int>(group.Parts.SelectMany(p => p.Members)
                .Where(m => m.Trace.IsAnchor && m.Trace.Id != precursorMember?.Trace.Id).Select(m => m.Trace.Id));
            var userParams = new List<KeyValuePair<string, double>>
            {
                new KeyValuePair<string, double>(@"start_rt", bounds.Start),
                new KeyValuePair<string, double>(@"end_rt", bounds.End),
                new KeyValuePair<string, double>(@"emg_mu", shape.Mu),
                new KeyValuePair<string, double>(@"emg_sigma", shape.Sigma),
                new KeyValuePair<string, double>(@"emg_tau", shape.Tau),
                new KeyValuePair<string, double>(@"n_members", mzs.Length),
                new KeyValuePair<string, double>(@"n_anchors", anchors.Count),
                new KeyValuePair<string, double>(@"n_shared", partCounts.Count(n => n > 1)),
                new KeyValuePair<string, double>(@"n_parts", group.Parts.Count)
            };
            userParams.AddRange(group.Parts.Select((p, k) => new KeyValuePair<string, double>(PartParam(k), p.Template.Id)));
            string id = GroupId(stem, window.Index, group.Lead.Template.Id);
            var precursors = new List<PrecursorCandidate>(listed ?? Array.Empty<PrecursorCandidate>());
            if (candidate != null)
            {
                id = CandidateId(id, candidate);
                precursors.Add(candidate);
            }

            return new PseudoSpectrum(id, shape.Mode, window.Target, window.LowerOffset, window.UpperOffset,
                precursors, mzs, rates, userParams, listed != null);
        }

        /// <summary>The userParam naming the cluster id of a group spectrum's part <paramref name="index"/> (0 for the lead): part_1, part_2, ...</summary>
        internal static string PartParam(int index)
        {
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, @"part_{0}", index + 1);
        }

        /// <summary>The native id of the group spectrum of window <paramref name="window"/> led by the cluster <paramref name="leadId"/>.</summary>
        internal static string GroupId(string stem, int window, int leadId)
        {
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, @"run={0} window={1} group={2}",
                stem, window, leadId);
        }

        /// <summary>
        /// A group's precursor candidates: its parts' (tier 1 and 2), each m/z (to 4 decimals), charge and tier
        /// once so the copies' ids are unique, the lead's first, then tier 1 before tier 2.
        /// </summary>
        internal static List<(PrecursorCandidate Candidate, ClusterMember Member)> GroupCandidates(ClusterGroup group,
            IReadOnlyDictionary<Cluster, List<(PrecursorCandidate Candidate, ClusterMember Member)>> candidates)
        {
            var seen = new HashSet<string>();
            var list = new List<(PrecursorCandidate Candidate, ClusterMember Member)>();
            foreach (var part in group.Parts)
            {
                if (!candidates.TryGetValue(part, out var partCandidates))
                    continue;
                foreach (var (candidate, member) in partCandidates)
                {
                    if (seen.Add(CandidateId(string.Empty, candidate)))
                        list.Add((candidate, member));
                }
            }

            return list.OrderBy(c => c.Candidate.Tier).ToList();
        }

        /// <summary>A group's boundaries: the earliest start and the latest end of its parts'.</summary>
        internal static (double Start, double End) GroupBoundaries(ClusterGroup group,
            IReadOnlyDictionary<Cluster, (double Start, double End)> boundsOf)
        {
            return (group.Parts.Min(p => boundsOf[p].Start), group.Parts.Max(p => boundsOf[p].End));
        }

        /// <summary>
        /// The clusters sidecar's rows of one cluster in the spectrum <paramref name="spectrumId"/>: its own, or a
        /// group's it is a part of, so a group spectrum's rows name its parts and each member's rate in them.
        /// </summary>
        internal static IEnumerable<ClusterMemberRow> MemberRows(int window, Cluster cluster, string spectrumId,
            (double Start, double End) bounds)
        {
            var shape = cluster.Template.Shape;
            return cluster.Members.Select(m => new ClusterMemberRow(window, cluster.Template.Id, spectrumId, m.Trace.Id,
                m.Trace.Mz, m.Trace.Charge, m.Trace.IsAnchor, m.ApexRate(shape), m.SharedFraction, m.DeltaChiSquare,
                shape.Mode, bounds.Start, bounds.End));
        }

        /// <summary>
        /// The native id of the copy of the cluster <paramref name="clusterId"/> that carries
        /// <paramref name="candidate"/>. The tier keeps it unique: an unfragmented precursor in MS2
        /// (tier 2) is usually also an MS1 envelope (tier 1), at the same m/z and charge.
        /// </summary>
        internal static string CandidateId(string clusterId, PrecursorCandidate candidate)
        {
            return clusterId + string.Format(System.Globalization.CultureInfo.InvariantCulture, @" precursor={0:F4}/{1} tier={2}",
                candidate.Mz, candidate.Charge, candidate.Tier);
        }

        /// <summary>
        /// The median CWT boundaries of the cluster's members (Osprey's consensus detector), keeping
        /// the consensus peak whose apex is within half a peak width of the template's apex; the
        /// template's own 5% height crossings when there is none.
        /// </summary>
        internal static (double Start, double End) Boundaries(double[] rt, Cluster cluster)
        {
            var shape = cluster.Template.Shape;
            var (left, right) = shape.HeightCrossings(TemplateFit.SUPPORT_FRACTION);
            var (halfLeft, halfRight) = shape.HeightCrossings(0.5);
            double fwhm = halfRight - halfLeft;
            double span = right - left;
            int from = Math.Max(0, LowerBound(rt, left - span));
            int to = Math.Min(rt.Length - 1, LowerBound(rt, right + span));
            int n = to - from + 1;
            if (n >= 5 && cluster.Members.Count >= 2)
            {
                var times = new double[n];
                Array.Copy(rt, from, times, 0, n);
                var xics = cluster.Members.Select((m, i) =>
                {
                    var values = new double[n];
                    m.Trace.CopyTo(from, values, n);
                    return new XicData(i, times, values);
                }).ToList();
                double mode = shape.Mode;
                var peak = CwtPeakDetector.DetectConsensusPeaks(xics, 0.0)
                    .Where(p => Math.Abs(p.ApexRt - mode) <= 0.5 * fwhm)
                    .OrderBy(p => Math.Abs(p.ApexRt - mode))
                    .FirstOrDefault();
                if (peak != null)
                    return (peak.StartRt, peak.EndRt);
            }

            return (left, right);
        }

        /// <summary>The group spectra written: how many, their parts and peaks, and the co-elution thresholds.</summary>
        private void LogGroups(List<(int Parts, int Peaks)> groups, List<double> thresholds, int precursorCount, int spectrumCount)
        {
            var settings = _settings.PostGroups;
            Log(QuasarResources.Pipeline_Post_fit_groups,
                settings.Rule, settings.Form, settings.Width, groups.Count, spectrumCount,
                groups.Count > 0 ? groups.Average(g => g.Parts) : 0.0,
                Median(groups.Select(g => (double)g.Parts).ToList()), groups.Count > 0 ? groups.Max(g => g.Parts) : 0,
                Median(groups.Select(g => (double)g.Peaks).ToList()), precursorCount, Median(thresholds));
        }

        private void Log(string format, params object[] args)
        {
            lock (_logLock)
            {
                _log.WriteLine(format, args);
                _log.Flush();
            }
        }

        /// <summary>Width at half height of the highest peak of a trace, interpolated; NaN when not measurable.</summary>
        internal static double HalfHeightWidth(double[] rt, double[] values)
        {
            if (values.Count(v => v > 0.0) < MIN_WIDTH_SCANS)
                return double.NaN;
            int apex = 0;
            for (int i = 1; i < values.Length; i++)
            {
                if (values[i] > values[apex])
                    apex = i;
            }

            double half = values[apex] / 2.0;
            int l = apex;
            while (l > 0 && values[l - 1] >= half)
                l--;
            int r = apex;
            while (r < values.Length - 1 && values[r + 1] >= half)
                r++;
            if (l == 0 || r == values.Length - 1)
                return double.NaN;
            double left = rt[l - 1] + (half - values[l - 1]) / (values[l] - values[l - 1]) * (rt[l] - rt[l - 1]);
            double right = rt[r] + (values[r] - half) / (values[r] - values[r + 1]) * (rt[r + 1] - rt[r]);
            return right - left;
        }

        /// <summary>The highest intensity of a trace.</summary>
        internal static double MaxValue(Core.Clustering.Trace trace)
        {
            double max = 0.0;
            for (int scan = trace.First; scan <= trace.Last; scan++)
                max = Math.Max(max, trace[scan]);
            return max;
        }

        /// <summary>The median of <paramref name="values"/>, which it sorts; NaN for none.</summary>
        internal static double Median(List<double> values)
        {
            if (values.Count == 0)
                return double.NaN;
            values.Sort();
            int mid = values.Count / 2;
            return values.Count % 2 == 1 ? values[mid] : 0.5 * (values[mid - 1] + values[mid]);
        }

        private static int LowerBound(double[] values, double x)
        {
            int lo = 0, hi = values.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (values[mid] < x)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            return lo;
        }
    }
}
