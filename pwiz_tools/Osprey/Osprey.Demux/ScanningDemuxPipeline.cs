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
using System.Threading.Tasks;
using pwiz.Osprey.Centroid;
using pwiz.Osprey.Core;

namespace pwiz.Osprey.Demux
{
    /// <summary>Settings for <see cref="ScanningDemuxPipeline"/>.</summary>
    public sealed class ScanningDemuxOptions
    {
        public ScanningLayout Layout { get; set; } = new ScanningLayout(ScanningLayoutKind.centered, 5);
        public ScanningDemuxParams Parameters { get; set; } = new ScanningDemuxParams();
        public int Threads { get; set; } = Environment.ProcessorCount;
        public int FirstCycle { get; set; }
        public int LastCycle { get; set; } = int.MaxValue;
        public double MinMz { get; set; }
        public double MaxMz { get; set; } = double.MaxValue;

        /// <summary>The acquired spectra of the selected bins, zeros dropped: the control arm.</summary>
        public bool Raw { get; set; }

        /// <summary>Detector counts per ion (about 100 on a ZenoTOF 8600).</summary>
        public double CountsPerIon { get; set; } = 100;

        /// <summary>
        /// Staggered data whose ions follow each spectrum's fill time (Thermo: an ion trap, an Astral, an Orbitrap):
        /// a spectrum's ions are its intensity x its injection (fill) time in seconds over its analyzer's ion response
        /// (<see cref="Demux.IonResponse"/>, the spectrum's or <see cref="DefaultIonResponse"/>). Spectra are combined
        /// as rates, the only unit that compares across fill times, while each observation's own ions set the Poisson
        /// weights and the channel thresholds. Output stays in the instrument's units. Spectra without an injection
        /// time keep <see cref="CountsPerIon"/>.
        /// </summary>
        public bool IonsFromFillTime { get; set; }

        /// <summary>
        /// With <see cref="IonsFromFillTime"/>, the ion response of spectra whose analyzer the source does not name:
        /// 1, intensities in ions per second (an ion trap's or an Astral's, near enough).
        /// </summary>
        public double DefaultIonResponse { get; set; } = 1;

        /// <summary>
        /// Staggered profile data on a linear grid (an ion trap's), with <see cref="Joint"/>: the profile peak's sigma,
        /// in Th, which the joint solve's Gaussian and Centrix take. 0, the default, takes it from the run's MS2
        /// (<see cref="CentrixCalibration"/>: three point spacings on a linear ion trap, 0.6 Th on a Thermo Stellar at
        /// 200 kTh/s).
        /// </summary>
        public double LinearPeakSigmaTh { get; set; }

        /// <summary>
        /// The joint solve: split the measured profile among the bins (staggered) or source positions (ZT Scan) by the
        /// fitted peaks of each, then centroid each share (<see cref="JointApportioner"/>), rather than writing the fitted
        /// peaks themselves. Staggered, the fit carries the errors of the interpolated windows. ZT Scan, each position's
        /// share in a sweep is summed over the encoded bins that saw it and centroided by Centrix on the TOF grid
        /// (<see cref="GridCentroider"/>) in place of the fit's own runs of coefficients.
        /// </summary>
        public bool JointApportion { get; set; } = true;

        /// <summary>
        /// ZT Scan, with <see cref="JointApportion"/>: Centrix centroids each position's fitted profile (its peaks,
        /// B * beta) rather than its split measurement, which isolates the centroider from the measurement's noise.
        /// </summary>
        public bool JointCentrixFitted { get; set; }

        /// <summary>
        /// With <see cref="JointApportion"/>: centroid each bin's share with Centrix (<see cref="Centrix"/>); false
        /// writes the shares as profile, for a centroider of its own.
        /// </summary>
        public bool JointCentroid { get; set; } = true;

        /// <summary>
        /// With <see cref="JointCentroid"/>: the settings of the Centrix lasso that centroids each bin's share. Its peak
        /// sigma is <see cref="LinearPeakSigmaTh"/> and its grid spacing the profile's, whatever is set here.
        /// </summary>
        public CentrixParams Centrix { get; set; } = new CentrixParams();

        /// <summary>
        /// Staggered data, for measuring how sampling matters: when above 1, only every this many cycles' MS2 spectra
        /// are demultiplexed and written (a cycle being one pass of every window set); the others are dropped.
        /// </summary>
        public int ThinCycles { get; set; } = 1;

        /// <summary>
        /// Staggered data: fit each fragment channel's elution with chromatographic peaks of this shape to apportion
        /// each observation (<see cref="ElutionDemultiplexer"/>), instead of interpolating each window's own series.
        /// Null interpolates.
        /// </summary>
        public ElutionDemuxParams Elution { get; set; }

        /// <summary>
        /// Demultiplex and centroid profile spectra in one solve (<see cref="JointDemultiplexer"/>) instead of
        /// demultiplexing centroids channel by channel. Needs profile input on one TOF grid. The only solve for a
        /// scanning acquisition.
        /// </summary>
        public bool Joint { get; set; }

        /// <summary>Settings for <see cref="Joint"/>.</summary>
        public JointDemuxParams JointParameters { get; set; } = new JointDemuxParams();

        /// <summary>Sweeps whose output one block owns.</summary>
        public int BlockCycles { get; set; } = 12;

        /// <summary>Sweeps read beyond a block on each side, so its edge sweeps see their neighbors.</summary>
        public int CyclePad { get; set; } = 4;

        /// <summary>Encoded bins whose output one block owns.</summary>
        public int GroupBins { get; set; } = 16;

        /// <summary>Source positions solved beyond a block's own bins on each side.</summary>
        public int ContextBins { get; set; } = 10;

        /// <summary>Encoded bins a precursor's transmission reaches on each side.</summary>
        public int ReachBins { get; set; } = 9;

        /// <summary>
        /// Threads reading one sweep's spectra from the source, for a source that serves concurrent requests:
        /// the vendor readers do (SCIEX .wiff2: 4x on four threads, peaks identical). 1 reads serially.
        /// </summary>
        public int ReadThreads { get; set; } = 1;

        /// <summary>
        /// Demultiplexed peaks of neighbouring positions closer than this are summed into one in an output
        /// spectrum. The channel solve gives one fragment nearly the same m/z in every position; the joint solve
        /// centroids each position on its own, so the same fragment's centroids can lie a grid sample apart.
        /// </summary>
        public double MergePpm { get; set; } = ScanningLayout.MERGE_PPM;

        /// <summary>
        /// For the joint solve: neighbouring positions' centroids closer than this many TOF peak sigmas (at their
        /// m/z, <see cref="JointDemuxParams.SigmaAt"/>) are summed into one, in place of <see cref="MergePpm"/>;
        /// 0 uses <see cref="MergePpm"/>. Two Gaussians closer than sigma are not resolved (Centrix's merge); on
        /// the ZT Scan slice two sigmas left about 60% of one sigma's close doublets and found 3-4% more peptides.
        /// </summary>
        public double JointMergeSigmas { get; set; } = 2;

        /// <summary>
        /// Centroid MS1 with the joint solve (one bin, one position) instead of passing it through: needs profile
        /// MS1, which is on a TOF grid of its own, and takes each spectrum's own counts per ion (SCIEX MS1
        /// intensities are rates over an accumulation time that varies from spectrum to spectrum).
        /// </summary>
        public bool JointMs1 { get; set; }

        /// <summary>
        /// Fit the joint solve's MS2 with the TOF peak kernels measured from the file's first batch of sweeps
        /// (<see cref="TofPeakShape"/>) instead of the Gaussian of <see cref="JointDemuxParams.PeakSigmaSamples"/>.
        /// MS1, with <see cref="JointMs1"/>, is always fitted with its own measured kernels.
        /// </summary>
        public bool MeasuredPeakShape { get; set; }
    }

    /// <summary>
    /// The scanning-quadrupole scheme's part of <see cref="DemuxPipeline"/> (see <see cref="ScanningDemuxPipeline"/>):
    /// demultiplexes a scanning-quadrupole acquisition (SCIEX ZT Scan) and lays it out as
    /// <see cref="ScanningDemuxOptions.Layout"/> says. MS1 spectra pass through, or are centroided by the joint
    /// solve; each output MS2 spectrum is built on the acquired spectrum of the middle bin of its window, with the
    /// window and peaks replaced.
    /// </summary>
    /// <remarks>
    /// Blocks of sweeps are read in order, a batch at a time, and demultiplexed in parallel, one
    /// solve per block of encoded bins.
    /// </remarks>
    internal sealed class ScanningDemuxPlan : DemuxPlan
    {
        /// <summary>Where Centrix's Th settings (its noise windows) become TOF samples: mid-range for fragments.</summary>
        private const double CENTRIX_REFERENCE_MZ = 600;

        /// <summary>
        /// The support of MS1's measured TOF kernels, samples either side: the default
        /// <see cref="JointDemuxParams.PeakHalfWidth"/>, about 3 sigma of MS1's 1.6-1.7 sample peaks. Fixed, so a
        /// wider MS2 Gaussian does not change MS1, and within the <see cref="TofPeakShape.ISOLATION"/> samples the
        /// kernels are measured over.
        /// </summary>
        private const int SURVEY_PEAK_HALF_WIDTH = 5;

        private readonly IDemuxSource _source;
        private readonly ScanningKernel _kernel;
        private readonly ScanningDemuxOptions _options;
        private readonly TextWriter _log;
        private readonly List<int> _ms1OfCycle = new List<int>();
        private readonly List<int[]> _ms2OfCycle = new List<int[]>();   // by encoded bin; MISSING where the run has no spectrum
        private readonly double[] _centers;
        private readonly int _firstOutBin;
        private readonly int _lastOutBin;
        private readonly List<ScanningOutputSpectrum> _plan;
        private readonly List<(int Cycle, int Slot)> _output = new List<(int, int)>();
        private readonly Dictionary<int, List<(double[] Mz, double[] Ions)>> _peaks = new Dictionary<int, List<(double[], double[])>>();
        private readonly Dictionary<int, double[,]> _transmission = new Dictionary<int, double[,]>();
        private readonly object _lock = new object();
        private readonly HashSet<int> _isLayoutBase = new HashSet<int>();                // acquired spectra layout spectra are built on
        private bool _surveyCalibrated;
        private TofGrid _surveyGrid;                          // MS1's own grid: it is not the MS2 grid
        private JointDemuxParams _surveyParameters;           // the joint settings with MS1's peak width
        private double _surveyCountsPerIon = double.NaN;      // of the last MS1 spectrum whose low levels fitted
        private TofGrid _grid;
        private GridCentroider _centrix;                      // with JointApportion: centroids each position's share

        // A spectrum of fewer points does not show its grid; how many spectra and cycles are searched for one.
        private const int MIN_GRID_POINTS = 1000;
        private const int GRID_SEARCH_SPECTRA = 50;
        private const int GRID_SEARCH_CYCLES = 20;

        // An encoded bin whose spectrum is not in the file; the sweeps an irregular run's bins are taken from; and the
        // least share of its bins a sweep is kept with.
        private const int MISSING = -1;
        private const int BIN_SEARCH_SWEEPS = 200;
        private const double MIN_SWEEP_BINS = 0.5;

        public ScanningDemuxPlan(IDemuxSource source, ScanningKernel kernel, ScanningDemuxOptions options,
            TextWriter log)
        {
            if (!options.Raw && !options.Joint)
                throw new ArgumentException(@"A scanning acquisition is demultiplexed by the joint solve on its profile.");
            _source = source;
            _kernel = kernel;
            _options = options;
            _log = log;

            // A cycle is a survey scan and the sweep after it.
            DemuxSchemeDetector.FindCycles(source, _ms1OfCycle, _ms2OfCycle);
            _centers = AlignSweeps();
            CycleCount = _ms1OfCycle.Count;
            if (_centers.Length < 2)
                throw new ArgumentException(@"A scanning acquisition needs at least two encoded bins a sweep.");
            _firstOutBin = Array.FindIndex(_centers, c => c >= options.MinMz);
            _lastOutBin = Array.FindLastIndex(_centers, c => c < options.MaxMz);
            if (_firstOutBin < 0 || _lastOutBin < _firstOutBin)
                throw new ArgumentException(@"No encoded bin lies in the selected m/z range.");
            _plan = options.Raw
                ? new ScanningLayout(ScanningLayoutKind.tiled, 1).Plan(_firstOutBin, _lastOutBin)
                : options.Layout.Plan(_firstOutBin, _lastOutBin);

            int lastCycle = Math.Min(options.LastCycle, CycleCount - 1);
            for (int c = Math.Max(0, options.FirstCycle); c <= lastCycle; c++)
            {
                _output.Add((c, -1));
                for (int s = 0; s < _plan.Count; s++)
                    _output.Add((c, s));
            }
            FirstCycle = Math.Max(0, options.FirstCycle);
            LastCycle = lastCycle;
            for (int i = 0; i < _output.Count; i++)
            {
                if (_output[i].Slot >= 0)
                    _isLayoutBase.Add(SourceIndexOf(i));
            }
        }

        public int CycleCount { get; }
        public int FirstCycle { get; }
        public override int LastCycle { get; }

        /// <summary>Output spectra: each cycle's survey scan, then its layout spectra.</summary>
        public override int OutputCount
        {
            get { return _output.Count; }
        }

        /// <summary>A layout spectrum's cycle; -1 for a survey scan, which is not demultiplexed.</summary>
        public override int CycleOfOutput(int output)
        {
            var (cycle, slot) = _output[output];
            return slot < 0 ? -1 : cycle;
        }

        public override string DescribeBatch(int firstCycle, int lastCycle)
        {
            return string.Format(CultureInfo.InvariantCulture, @"  sweeps {0}-{1} of {2} written", firstCycle, lastCycle, CycleCount);
        }

        /// <summary>Whether an output spectrum is a survey scan (passed through, or centroided by <see cref="CentroidSurvey"/>).</summary>
        public bool IsSurvey(int index)
        {
            return _output[index].Slot < 0;
        }

        /// <summary>The acquired spectrum an output spectrum is built on: the MS1, or its window's middle bin.</summary>
        public int BaseIndex(int index)
        {
            return SourceIndexOf(index);
        }

        /// <summary>Whether an acquired spectrum is some layout spectrum's base (its header is worth keeping).</summary>
        public bool IsLayoutBase(int sourceIndex)
        {
            return _isLayoutBase.Contains(sourceIndex);
        }

        /// <summary>
        /// The native id of an output spectrum: that of the acquired spectrum it is built on, marked when that one stands in
        /// for a spectrum the file lacks, so no two output spectra share an id.
        /// </summary>
        public string OutputId(string acquiredId, int index)
        {
            var (cycle, slot) = _output[index];
            return slot < 0 || _ms2OfCycle[cycle][MiddleBin(slot)] != MISSING
                ? acquiredId
                : acquiredId + @" demux=" + slot.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>A layout spectrum's isolation window: the bins it reports.</summary>
        public void WindowOf(int index, out double low, out double high)
        {
            var planned = _plan[_output[index].Slot];
            low = _centers[planned.FirstBin] - HalfWidth(planned.FirstBin);
            high = _centers[planned.LastBin] + HalfWidth(planned.LastBin);
        }

        /// <summary>
        /// A profile MS1 spectrum's centroids from the joint solve with one bin and one position, on MS1's grid and
        /// at the spectrum's own counts per ion, close centroids merged within the peak's sigma, in counts. Null to
        /// leave it as read: when MS1 is not on one TOF grid, or has no ion scale to estimate.
        /// </summary>
        public (double[] Mz, double[] Counts)? CentroidSurvey(IReadOnlyList<double> mz, IReadOnlyList<double> counts)
        {
            if (mz == null || counts == null || mz.Count == 0)
                return null;
            double q = IonCalibration.CountsPerIon(counts, out double fit);
            lock (_lock)
            {
                if (!_surveyCalibrated)
                    CalibrateSurvey(mz, counts, q);
                if (fit >= IonCalibration.MIN_FIT)
                    _surveyCountsPerIon = q;
                else if (!double.IsNaN(_surveyCountsPerIon))
                    q = _surveyCountsPerIon;
            }
            var grid = _surveyGrid;
            var parameters = _surveyParameters;
            if (grid == null || double.IsNaN(q) || q <= 0)
                return null;
            var pointMz = new List<double>();
            var pointIons = new List<double>();
            for (int i = 0; i < mz.Count; i++)
            {
                if (counts[i] <= 0)
                    continue;
                pointMz.Add(mz[i]);
                pointIons.Add(counts[i] / q);
            }
            var unit = new ScanningUnit(new double[,] { { 1 } }, new[] { 0 }, new[] { 0 }, new[] { 0 }, 0, 0, 0, 0)
            {
                Mz = pointMz.ToArray(),
                Ions = pointIons.ToArray(),
                Row = new int[pointMz.Count],
                Cycle = new int[pointMz.Count],
            };
            var result = JointDemultiplexer.DemuxUnit(unit, parameters, grid);
            double sigmas = _options.JointMergeSigmas;
            Func<double, double> mergeWithin = null;
            if (sigmas > 0)
                mergeWithin = m => sigmas * parameters.SigmaAt(m) * 2 * Math.Sqrt(m) * grid.Step;
            ScanningLayout.Assemble(Array.Empty<ScanningPeak>(), result.Demultiplexed, out double[] centroidMz,
                out double[] centroidIons, _options.MergePpm, mergeWithin);
            var centroidCounts = new double[centroidIons.Length];
            for (int i = 0; i < centroidIons.Length; i++)
                centroidCounts[i] = centroidIons[i] * q;
            return (centroidMz, centroidCounts);
        }

        /// <summary>
        /// MS1's grid from the first MS1 spectrum sampled across the run that shows one, its middle first: for a run
        /// whose first MS1 spectrum is too empty to show it. Null when none does.
        /// </summary>
        private TofGrid SurveyGridInRun()
        {
            foreach (int c in FromMiddle(CycleCount, GRID_SEARCH_CYCLES))
            {
                int index = _ms1OfCycle[c];
                _source.Read(index, out var mz, out _);
                var grid = mz == null ? null : TofGrid.Detect(mz);
                _source.Release(index);
                if (grid != null)
                    return grid;
            }
            return null;
        }

        /// <summary>
        /// MS1's grid, from the first MS1 spectrum centroided (<see cref="SurveyGridInRun"/> when it shows none), and
        /// its peak shape, from the strong isolated peaks of
        /// 30 MS1 spectra from the middle of the run (MS1 peaks are wider in samples than MS2's).
        /// </summary>
        private void CalibrateSurvey(IReadOnlyList<double> mz, IReadOnlyList<double> counts, double countsPerIon)
        {
            _surveyCalibrated = true;
            _surveyGrid = TofGrid.Detect(mz.ToList()) ?? SurveyGridInRun();
            if (_surveyGrid == null)
            {
                _log.WriteLine(@"MS1: not on one TOF grid; passed through as read");
                return;
            }
            // The kernel from strong peaks only (400 ions or more at the top): MS1 is dense, and the top samples of
            // weaker ones are too noisy to centre and scale a peak by. So few MS1 peaks are strong and isolated (about
            // 13 a spectrum on ZT Scan) that it takes 30 spectra and 200 m/z bins.
            var shape = new TofPeakShape(Enumerable.Range(0, 11).Select(i => 200.0 * i).ToArray());
            for (int c = 0; c < 30 && CycleCount / 2 + c < _ms1OfCycle.Count; c++)
            {
                int index = _ms1OfCycle[CycleCount / 2 + c];
                _source.Read(index, out var sm, out var si);
                if (sm != null && si != null)
                {
                    double q = IonCalibration.CountsPerIon(si, out double fit);
                    if (fit < IonCalibration.MIN_FIT)
                        q = countsPerIon;
                    shape.Add(sm, si, _surveyGrid, 400 * q);
                }
                _source.Release(index);
            }
            _surveyParameters = _options.JointParameters.Copy();
            _surveyParameters.PeakHalfWidth = SURVEY_PEAK_HALF_WIDTH;
            var kernels = shape.Kernels(_surveyParameters.PeakHalfWidth, 50);
            if (kernels.HasValue)
            {
                _surveyParameters.PeakShapeMz = kernels.Value.Mz;
                _surveyParameters.PeakShapes = kernels.Value.Kernels;
            }
            _log.WriteLine(@"MS1: own TOF grid, step {0:E6}; peak shape {1} ({2} isolated peaks); counts per ion from each spectrum",
                _surveyGrid.Step, kernels.HasValue ? DescribeKernels(_surveyParameters) : @"the Gaussian of the sigma table (too few peaks)",
                shape.Peaks);
        }

        /// <summary>
        /// The acquired spectrum an output spectrum is built on: the MS1, or its window's middle bin, or when the file does
        /// not have that spectrum, the nearest bin of the sweep it does have.
        /// </summary>
        private int SourceIndexOf(int index)
        {
            var (cycle, slot) = _output[index];
            if (slot < 0)
                return _ms1OfCycle[cycle];
            var sweep = _ms2OfCycle[cycle];
            int middle = MiddleBin(slot);
            for (int distance = 0; distance < sweep.Length; distance++)
            {
                if (middle - distance >= 0 && sweep[middle - distance] != MISSING)
                    return sweep[middle - distance];
                if (middle + distance < sweep.Length && sweep[middle + distance] != MISSING)
                    return sweep[middle + distance];
            }
            throw new InvalidOperationException(@"A sweep without spectra was kept.");
        }

        private int MiddleBin(int slot)
        {
            return (_plan[slot].FirstBin + _plan[slot].LastBin) / 2;
        }

        /// <summary>
        /// Lines the sweeps up with the encoded bins, and gives the bins' centers, the same in every sweep. A run whose
        /// sweeps are all of one length needs nothing, but for its last: an acquisition that stops, or a file that is cut,
        /// after a survey scan or part-way through a sweep ends in a shorter one, which is left out. A file can also lack
        /// spectra anywhere (a conversion that drops the empty ones): then each spectrum is placed by its window, and a bin
        /// without one is read as empty, rather than its whole cycle lost.
        /// </summary>
        private double[] AlignSweeps()
        {
            int last = _ms2OfCycle.Count - 1;
            if (last < 0 || _ms2OfCycle.All(sweep => sweep.Length == 0))
                throw new ArgumentException(@"A scanning acquisition needs survey scans, each followed by a sweep of MS2 spectra.");
            int full = _ms2OfCycle[0].Length;
            if (full == 0 || _ms2OfCycle.Take(last).Any(sweep => sweep.Length != full))
                return AlignIrregularSweeps();
            if (_ms2OfCycle[last].Length != full)
            {
                _log.WriteLine(@"Left out the last sweep, {0} of {1} MS2 spectra", _ms2OfCycle[last].Length, full);
                DropCycle(last);
            }
            return TargetsOf(_ms2OfCycle[0]);
        }

        /// <summary>
        /// <see cref="AlignSweeps"/> for a run that lacks spectra: the bins are every window center seen in sweeps across
        /// the run. A sweep with under half of them is left out with its cycle, as is a last one that does not reach the
        /// last bin.
        /// </summary>
        private double[] AlignIrregularSweeps()
        {
            var sampled = FromMiddle(_ms2OfCycle.Count, BIN_SEARCH_SWEEPS).Select(c => TargetsOf(_ms2OfCycle[c]))
                .Where(targets => targets.Length > 1 && IsAscending(targets)).ToList();
            if (sampled.Count == 0)
                throw new ArgumentException(@"A scanning acquisition needs sweeps of MS2 spectra ascending in m/z.");
            var densest = sampled.OrderByDescending(targets => targets.Length).First(); // Array.Sort OK: OrderBy is stable
            var steps = densest.Skip(1).Select((target, i) => target - densest[i]).ToArray();
            double reach = 0.5 * MedianMath.SelectInPlace(steps, steps.Length / 2);
            var centers = new List<double>();
            foreach (double target in sampled.SelectMany(targets => targets).OrderBy(target => target)) // Array.Sort OK: equal doubles are indistinguishable
            {
                if (centers.Count == 0 || target - centers[centers.Count - 1] > reach)
                    centers.Add(target);
            }

            int empty = 0, unplaced = 0, dropped = 0;
            for (int c = _ms2OfCycle.Count - 1; c >= 0; c--)
            {
                var sweep = _ms2OfCycle[c];
                var targets = TargetsOf(sweep);
                var byBin = new int[centers.Count];
                Array.Fill(byBin, MISSING);
                int placed = 0;
                for (int i = 0; i < sweep.Length; i++)
                {
                    int bin = NearestIndex(centers, targets[i]);
                    if (Math.Abs(centers[bin] - targets[i]) > reach || byBin[bin] != MISSING)
                        continue;
                    byBin[bin] = sweep[i];
                    placed++;
                }
                bool isCutShort = c == _ms2OfCycle.Count - 1 && byBin[byBin.Length - 1] == MISSING;
                if (isCutShort || placed < MIN_SWEEP_BINS * centers.Count)
                {
                    DropCycle(c);
                    dropped++;
                    continue;
                }
                _ms2OfCycle[c] = byBin;
                empty += byBin.Length - placed;
                unplaced += sweep.Length - placed;
            }
            if (_ms2OfCycle.Count == 0)
                throw new ArgumentException(@"No sweep of the scanning acquisition has half its MS2 spectra.");
            _log.WriteLine(@"Sweeps of {0} MS2 spectra: {1} spectra are not in the file and are read as empty; left out {2} sweeps with too few, and {3} spectra that repeat a bin",
                centers.Count, empty, dropped, unplaced);
            return centers.ToArray();
        }

        private double[] TargetsOf(int[] sweep)
        {
            return sweep.Select(k => _source.Describe(k).Target).ToArray();
        }

        private void DropCycle(int cycle)
        {
            _ms1OfCycle.RemoveAt(cycle);
            _ms2OfCycle.RemoveAt(cycle);
        }

        private static bool IsAscending(double[] targets)
        {
            for (int i = 1; i < targets.Length; i++)
            {
                if (targets[i] <= targets[i - 1])
                    return false;
            }
            return true;
        }

        private static int NearestIndex(List<double> sorted, double value)
        {
            int index = sorted.BinarySearch(value);
            if (index >= 0)
                return index;
            index = ~index;
            if (index == sorted.Count || index > 0 && value - sorted[index - 1] <= sorted[index] - value)
                index--;
            return index;
        }

        /// <summary>The distance from an encoded bin's center to the next one's; the last bin's, to the one before.</summary>
        private double StepAt(int bin)
        {
            return bin + 1 < _centers.Length ? _centers[bin + 1] - _centers[bin] : _centers[bin] - _centers[bin - 1];
        }

        private double HalfWidth(int bin)
        {
            double left = bin > 0 ? _centers[bin] - _centers[bin - 1] : _centers[bin + 1] - _centers[bin];
            double right = bin + 1 < _centers.Length ? _centers[bin + 1] - _centers[bin] : left;
            return 0.25 * (left + right);
        }

        /// <summary>Sweeps demultiplexed together: enough blocks to keep every thread busy.</summary>
        public override int BatchCycles
        {
            get
            {
                int groups = Math.Max(1, (_lastOutBin - _firstOutBin + _options.GroupBins) / _options.GroupBins);
                return Math.Max(1, 2 * _options.Threads / groups) * _options.BlockCycles;
            }
        }

        /// <summary>
        /// The sweeps before this batch's context are written: no batch still to be solved needs them (raw
        /// output: the sweeps before the batch, which reads no context).
        /// </summary>
        public override void Forget(int firstCycle)
        {
            int keep = _options.Raw ? firstCycle : Math.Max(0, firstCycle - _options.CyclePad);
            foreach (int old in _peaks.Keys.Where(c => c < keep).ToList())
                DropSweep(old);
        }

        /// <summary>
        /// Reads a batch's sweeps and makes one solve per block of sweeps and group of encoded bins; raw output
        /// solves nothing.
        /// </summary>
        public override IReadOnlyList<DemuxWork> MakeWork(int firstCycle, int lastCycle, out double readSeconds)
        {
            var work = new List<DemuxWork>();
            readSeconds = 0;
            if (_options.Raw)
                return work;
            int readLo = Math.Max(0, _firstOutBin - _options.ContextBins - _options.ReachBins);
            int readHi = Math.Min(_centers.Length - 1, _lastOutBin + _options.ContextBins + _options.ReachBins);
            int padLo = Math.Max(0, firstCycle - _options.CyclePad);
            int padHi = Math.Min(CycleCount - 1, lastCycle + _options.CyclePad);
            var clock = Stopwatch.StartNew();
            var sweeps = new Dictionary<int, List<(double[] Mz, double[] Ions)>>();
            for (int c = padLo; c <= padHi; c++)
                sweeps[c] = SweepPeaks(c);
            readSeconds = clock.Elapsed.TotalSeconds;
            var grid = TofGridOf(sweeps);

            // One unit per block of sweeps and group of encoded bins, each made on its solve's thread just before its
            // solve: a unit copies its rows of every sweep it reads, several times the read, so made here a batch's
            // units were held until its last solve, two batches at a time. The sweeps are never changed once read.
            // The joint solve reads only the block's own sweeps (DemuxUnit skips the others), so its units copy no pad;
            // apportioning reads the pad too.
            bool corePeaksOnly = !_options.JointApportion;
            Func<ScanningUnit, ScanningUnitResult> solve;
            if (_options.JointApportion)
            {
                var parameters = _options.JointParameters;
                var centrix = _options.JointCentroid ? _centrix : null;
                double countsPerIon = _options.CountsPerIon;
                bool fitted = _options.JointCentrixFitted;
                solve = unit => SolveJointApportioned(unit, parameters, grid, centrix, countsPerIon, fitted);
            }
            else
            {
                var parameters = _options.JointParameters;
                solve = unit => JointDemultiplexer.DemuxUnit(unit, parameters, grid);
            }
            for (int k0 = firstCycle; k0 <= lastCycle; k0 += _options.BlockCycles)
            {
                int k1 = Math.Min(lastCycle, k0 + _options.BlockCycles - 1);
                int lo = corePeaksOnly ? k0 : Math.Max(padLo, k0 - _options.CyclePad);
                int hi = corePeaksOnly ? k1 : Math.Min(padHi, k1 + _options.CyclePad);
                var cycles = Enumerable.Range(lo, hi - lo + 1).ToArray();
                for (int g0 = _firstOutBin; g0 <= _lastOutBin; g0 += _options.GroupBins)
                {
                    int g1 = Math.Min(_lastOutBin, g0 + _options.GroupBins - 1);
                    int col0 = Math.Max(readLo, g0 - _options.ContextBins), col1 = Math.Min(readHi, g1 + _options.ContextBins);
                    int row0 = Math.Max(readLo, col0 - _options.ReachBins), row1 = Math.Min(readHi, col1 + _options.ReachBins);
                    var rowBins = Enumerable.Range(row0, row1 - row0 + 1).ToArray();
                    var columnBins = Enumerable.Range(col0, col1 - col0 + 1).ToArray();
                    if (!_transmission.TryGetValue(g0, out var a))
                    {
                        a = ScanningDemultiplexer.TransmissionMatrix(_kernel, rowBins.Select(b => _centers[b]).ToArray(),
                            columnBins.Select(b => _centers[b]).ToArray(), StepAt(g0));
                        _transmission[g0] = a;
                    }
                    // The loop variables change before the solves run, so the block is copied.
                    var block = (K0: k0, K1: k1, G0: g0, G1: g1);
                    work.Add(new DemuxWork(() =>
                    {
                        var making = Stopwatch.StartNew();
                        var unit = MakeUnit(a, rowBins, columnBins, cycles, block.G0, block.G1, block.K0, block.K1, sweeps);
                        double unitSeconds = making.Elapsed.TotalSeconds;
                        var result = solve(unit);
                        result.UnitSeconds = unitSeconds;
                        return result;
                    }, PointCount(rowBins, cycles, sweeps)));
                }
            }
            return work;
        }

        /// <summary>Peaks by (cycle, bin), then each layout spectrum from its bins and source positions.</summary>
        public override void LayOut(int firstCycle, int lastCycle, ScanningUnitResult[] results,
            IDictionary<int, (double[] Mz, double[] Ions)> peaks)
        {
            if (_options.Raw)
            {
                for (int c = firstCycle; c <= lastCycle; c++)
                {
                    var sweep = SweepPeaks(c);
                    for (int s = 0; s < _plan.Count; s++)
                        peaks[OutputIndex(c, s)] = sweep[_plan[s].FirstBin];
                }
                return;
            }
            var grid = _grid;
            var through = new Dictionary<(int, int), List<ScanningPeak>>();
            var demuxed = new Dictionary<(int, int), List<ScanningPeak>>();
            foreach (var result in results)
            {
                Bucket(result.PassedThrough, through);
                Bucket(result.Demultiplexed, demuxed);
            }
            var none = new List<ScanningPeak>();
            // The joint solve centroids each position on its own, so one fragment's centroids from neighbouring
            // positions can lie a grid sample apart: merged when closer than the TOF peak's sigma, in m/z
            // (dm/dk = 2 sqrt(m/z) step on the grid).
            Func<double, double> mergeWithin = null;
            if (grid != null && _options.JointMergeSigmas > 0)
            {
                var joint = _options.JointParameters;
                double sigmas = _options.JointMergeSigmas, step = grid.Step;
                mergeWithin = m => sigmas * joint.SigmaAt(m) * 2 * Math.Sqrt(m) * step;
            }
            for (int c = firstCycle; c <= lastCycle; c++)
            {
                int cycle = c;
                for (int s = 0; s < _plan.Count; s++)
                {
                    var planned = _plan[s];
                    var own = Enumerable.Range(planned.FirstBin, planned.LastBin - planned.FirstBin + 1)
                        .SelectMany(b => through.TryGetValue((cycle, b), out var list) ? list : none);
                    var sources = Enumerable.Range(planned.FirstSourceBin, planned.LastSourceBin - planned.FirstSourceBin + 1)
                        .SelectMany(b => demuxed.TryGetValue((cycle, b), out var list) ? list : none);
                    ScanningLayout.Assemble(own, sources, out double[] mz, out double[] ions, _options.MergePpm, mergeWithin);
                    peaks[OutputIndex(cycle, s)] = (mz, ions);
                }
            }
        }

        /// <summary>The output index of a cycle's layout spectrum: after the cycle's survey scan.</summary>
        private int OutputIndex(int cycle, int slot)
        {
            return (cycle - FirstCycle) * (_plan.Count + 1) + 1 + slot;
        }

        private static ScanningUnit MakeUnit(double[,] a, int[] rowBins, int[] columnBins, int[] cycles, int g0, int g1,
            int k0, int k1, Dictionary<int, List<(double[] Mz, double[] Ions)>> sweeps)
        {
            // Sized once: while the solve threads run, growing lists point by point costs more than the copy.
            int count = PointCount(rowBins, cycles, sweeps);
            var mz = new double[count];
            var ions = new double[count];
            var row = new int[count];
            var cycle = new int[count];
            int at = 0;
            for (int ci = 0; ci < cycles.Length; ci++)
            {
                var sweep = sweeps[cycles[ci]];
                for (int ri = 0; ri < rowBins.Length; ri++)
                {
                    var (m, v) = sweep[rowBins[ri]];
                    Array.Copy(m, 0, mz, at, m.Length);
                    Array.Copy(v, 0, ions, at, v.Length);
                    Array.Fill(row, ri, at, m.Length);
                    Array.Fill(cycle, ci, at, m.Length);
                    at += m.Length;
                }
            }
            return new ScanningUnit(a, rowBins, columnBins, cycles, g0, g1, k0, k1)
            {
                Mz = mz,
                Ions = ions,
                Row = row,
                Cycle = cycle,
            };
        }

        /// <summary>The points a unit of these rows and sweeps holds, before it is made.</summary>
        private static int PointCount(int[] rowBins, int[] cycles, Dictionary<int, List<(double[] Mz, double[] Ions)>> sweeps)
        {
            int count = 0;
            for (int ci = 0; ci < cycles.Length; ci++)
            {
                var sweep = sweeps[cycles[ci]];
                for (int ri = 0; ri < rowBins.Length; ri++)
                    count += sweep[rowBins[ri]].Mz.Length;
            }
            return count;
        }

        /// <summary>
        /// The TOF grid of the profile spectra, taken once from the first spectrum that shows it: every spectrum of a
        /// ZenoTOF 8600 run lies on the same grid. A run whose first sweeps are too empty takes it, and the peak
        /// shape, from sweeps across the run, its middle first.
        /// </summary>
        private TofGrid TofGridOf(Dictionary<int, List<(double[] Mz, double[] Ions)>> sweeps)
        {
            if (_grid != null)
                return _grid;
            bool anyProfile = false;
            _grid = GridOfSweeps(sweeps.Values, ref anyProfile);
            var shapeSweeps = sweeps;
            foreach (int c in FromMiddle(CycleCount, GRID_SEARCH_CYCLES))
            {
                if (_grid != null)
                    break;
                bool held = _peaks.ContainsKey(c);
                var sweep = SweepPeaks(c);
                _grid = GridOfSweeps(new[] { sweep }, ref anyProfile);
                shapeSweeps = new Dictionary<int, List<(double[] Mz, double[] Ions)>> { { c, sweep } };
                if (!held)
                    _peaks.Remove(c);
            }
            if (_grid == null)
            {
                throw new InvalidOperationException(anyProfile
                    ? @"The joint solve needs profile spectra on one TOF grid."
                    : @"The joint solve found no profile spectrum to take the TOF grid from.");
            }
            _log.WriteLine(@"TOF grid: step {0:E6} in sqrt(m/z)", _grid.Step);
            if (_options.MeasuredPeakShape)
                MeasurePeakShape(shapeSweeps);
            if (_options.JointApportion && _options.JointCentroid)
            {
                var joint = _options.JointParameters;
                _centrix = new GridCentroider(_grid, _options.Centrix, joint.SigmaAt, CENTRIX_REFERENCE_MZ);
                _log.WriteLine(@"Centrix on the TOF grid: peak sigma {0:F2} samples at 300 m/z, {1:F2} at 1200",
                    joint.SigmaAt(300), joint.SigmaAt(1200));
            }
            return _grid;
        }

        /// <summary>
        /// The TOF grid of the first of these sweeps' spectra that shows one, of up to <see cref="GRID_SEARCH_SPECTRA"/>
        /// with enough points, or null. <paramref name="anyProfile"/> is set when any had enough points.
        /// </summary>
        private static TofGrid GridOfSweeps(IEnumerable<List<(double[] Mz, double[] Ions)>> sweeps, ref bool anyProfile)
        {
            int tried = 0;
            foreach (var (mz, _) in sweeps.SelectMany(sweep => sweep))
            {
                if (mz.Length < MIN_GRID_POINTS)
                    continue;
                anyProfile = true;
                var grid = TofGrid.Detect(mz);
                if (grid != null)
                    return grid;
                if (++tried == GRID_SEARCH_SPECTRA)
                    break;
            }
            return null;
        }

        /// <summary>
        /// A unit's joint solve with the measured profile kept: the fit splits each point among the source positions its
        /// encoded bin transmits (<see cref="JointApportioner"/>); each core position's shares in each core sweep are
        /// summed by grid sample over the bins that saw it and divided by its transmission summed over them, the fit's
        /// scale, so the position's coefficients would be its share if the fit were exact; and the sum is centroided by
        /// Centrix in counts (<paramref name="countsPerIon"/>), its noise model's units, or kept as profile when there
        /// is no centroider. Peaks are keyed by source position and sweep, as the fit's centroids are. With
        /// <paramref name="fitted"/>, each core position's fitted profile is centroided instead of its share.
        /// </summary>
        internal static ScanningUnitResult SolveJointApportioned(ScanningUnit unit, JointDemuxParams parameters,
            TofGrid grid, GridCentroider centrix, double countsPerIon, bool fitted = false)
        {
            var coefficients = parameters.Copy();
            coefficients.KeepCoefficients = true;
            var fit = JointDemultiplexer.DemuxUnit(unit, coefficients, grid);
            if (fitted)
                return CentroidFitted(unit, fit, parameters, grid, centrix, countsPerIon);

            int rows = unit.RowBins.Length, columns = unit.ColumnBins.Length;
            var transmitted = new double[columns];
            for (int j = 0; j < columns; j++)
            {
                for (int r = 0; r < rows; r++)
                    transmitted[j] += unit.Transmission[r, j];
            }
            var shares = new Dictionary<(int Cycle, int Column), SortedDictionary<long, double>>();
            JointApportioner.Split(unit, fit, grid, parameters, p =>
            {
                int cycle = unit.Cycles[unit.Cycle[p]];
                return cycle >= unit.FirstCoreCycle && cycle <= unit.LastCoreCycle;
            }, (p, j, fraction) =>
            {
                int bin = unit.ColumnBins[j];
                if (bin < unit.FirstCoreBin || bin > unit.LastCoreBin || !(transmitted[j] > 0))
                    return;
                var key = (unit.Cycles[unit.Cycle[p]], j);
                if (!shares.TryGetValue(key, out var profile))
                {
                    profile = new SortedDictionary<long, double>();
                    shares[key] = profile;
                }
                long sample = grid.Index(unit.Mz[p]);
                profile.TryGetValue(sample, out double sum);
                profile[sample] = sum + unit.Ions[p] * fraction / transmitted[j];
            });

            var result = new ScanningUnitResult
            {
                Channels = fit.Channels,
                ChannelsSolved = fit.ChannelsSolved,
                IonsIn = fit.IonsIn,
            };
            foreach (var ((cycle, j), profile) in shares.OrderBy(e => e.Key.Cycle).ThenBy(e => e.Key.Column))
            {
                int bin = unit.ColumnBins[j];
                if (centrix == null)
                {
                    foreach (var (sample, ions) in profile)
                        result.Demultiplexed.Add(new ScanningPeak(bin, cycle, grid.Mz(sample), ions));
                    continue;
                }
                var samples = profile.Keys.ToArray();
                var counts = profile.Values.Select(ions => ions * countsPerIon).ToArray();
                foreach (var (mz, value) in centrix.Centroid(samples, counts))
                    result.Demultiplexed.Add(new ScanningPeak(bin, cycle, mz, value / countsPerIon));
            }
            return result;
        }

        /// <summary>Each core position's fitted profile in each core sweep, centroided by Centrix in counts.</summary>
        private static ScanningUnitResult CentroidFitted(ScanningUnit unit, ScanningUnitResult fit, JointDemuxParams parameters,
            TofGrid grid, GridCentroider centrix, double countsPerIon)
        {
            var profiles = new Dictionary<(int Cycle, int Column), SortedDictionary<long, double>>();
            foreach (var ((cycle, sample), peaks) in JointApportioner.FittedPeaks(unit, fit, grid, parameters))
            {
                foreach (var (j, value) in peaks)
                {
                    int bin = unit.ColumnBins[j];
                    if (bin < unit.FirstCoreBin || bin > unit.LastCoreBin)
                        continue;
                    if (!profiles.TryGetValue((cycle, j), out var profile))
                    {
                        profile = new SortedDictionary<long, double>();
                        profiles[(cycle, j)] = profile;
                    }
                    profile[sample] = value;
                }
            }
            var result = new ScanningUnitResult
            {
                Channels = fit.Channels,
                ChannelsSolved = fit.ChannelsSolved,
                IonsIn = fit.IonsIn,
            };
            foreach (var ((cycle, j), profile) in profiles.OrderBy(e => e.Key.Cycle).ThenBy(e => e.Key.Column))
            {
                var counts = profile.Values.Select(ions => ions * countsPerIon).ToArray();
                foreach (var (mz, value) in centrix.Centroid(profile.Keys.ToArray(), counts))
                    result.Demultiplexed.Add(new ScanningPeak(unit.ColumnBins[j], cycle, mz, value / countsPerIon));
            }
            return result;
        }

        /// <summary>
        /// The MS2 kernels measured from the first batch's profile sweeps (their points in ions), strong isolated
        /// peaks of 50 ions or more, for the joint settings every block of the run then solves with.
        /// </summary>
        private void MeasurePeakShape(Dictionary<int, List<(double[] Mz, double[] Ions)>> sweeps)
        {
            var shape = new TofPeakShape(new[] { 100.0, 300, 450, 600, 800, 1100, 2000 });
            foreach (var sweep in sweeps.Values)
            {
                foreach (var (mz, ions) in sweep)
                    shape.Add(mz, ions, _grid, 50);
            }
            var parameters = _options.JointParameters;
            var kernels = shape.Kernels(parameters.PeakHalfWidth, 100);
            if (!kernels.HasValue)
            {
                _log.WriteLine(@"TOF peak shape: {0} isolated peaks, too few in every m/z range; fitting with the Gaussian", shape.Peaks);
                return;
            }
            parameters.PeakShapeMz = kernels.Value.Mz;
            parameters.PeakShapes = kernels.Value.Kernels;
            _log.WriteLine(@"TOF peak shape (MS2, {0} isolated peaks): {1}", shape.Peaks, DescribeKernels(parameters));
        }

        /// <summary>Each measured kernel as its m/z, its centre value and its second moment.</summary>
        private static string DescribeKernels(JointDemuxParams parameters)
        {
            int half = parameters.PeakHalfWidth;
            return string.Join(@"; ", parameters.PeakShapeMz.Select((mz, i) => string.Format(CultureInfo.InvariantCulture,
                @"{0:F0} m/z B[0] {1:F3}, sigma {2:F2}", mz, parameters.PeakShapes[i][half], parameters.SigmaAt(mz))));
        }

        private static void Bucket(List<ScanningPeak> peaks, Dictionary<(int, int), List<ScanningPeak>> byCell)
        {
            foreach (var peak in peaks)
            {
                if (!byCell.TryGetValue((peak.Cycle, peak.Bin), out var list))
                {
                    list = new List<ScanningPeak>();
                    byCell[(peak.Cycle, peak.Bin)] = list;
                }
                list.Add(peak);
            }
        }

        /// <summary>
        /// Every encoded bin's nonzero peaks in one sweep, in ions, read once and kept while the
        /// sweep can still be a neighbor of a block. Only the bins demultiplexing reads are filled.
        /// </summary>
        private List<(double[] Mz, double[] Ions)> SweepPeaks(int cycle)
        {
            if (_peaks.TryGetValue(cycle, out var cached))
                return cached;
            int readLo = Math.Max(0, _firstOutBin - _options.ContextBins - _options.ReachBins);
            int readHi = Math.Min(_centers.Length - 1, _lastOutBin + _options.ContextBins + _options.ReachBins);
            var indices = _ms2OfCycle[cycle];
            var bins = new (double[], double[])[_centers.Length];
            Parallel.For(0, _centers.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, _options.ReadThreads) }, b =>
            {
                if (b < readLo || b > readHi || indices[b] == MISSING)
                {
                    bins[b] = (Array.Empty<double>(), Array.Empty<double>());
                    return;
                }
                _source.Read(indices[b], out var mzData, out var intensityData);
                var mzs = Array.Empty<double>();
                var values = Array.Empty<double>();
                if (mzData != null && intensityData != null)
                {
                    int count = Math.Min(mzData.Count, intensityData.Count), kept = 0;
                    for (int i = 0; i < count; i++)
                    {
                        if (intensityData[i] > 0)
                            kept++;
                    }
                    mzs = new double[kept];
                    values = new double[kept];
                    for (int i = 0, k = 0; i < count; i++)
                    {
                        if (intensityData[i] <= 0)
                            continue;
                        mzs[k] = mzData[i];
                        values[k++] = intensityData[i] / _options.CountsPerIon;
                    }
                }
                bins[b] = (mzs, values);
                _source.Release(indices[b]);
            });
            var sweep = bins.ToList();
            _peaks[cycle] = sweep;
            return sweep;
        }

        /// <summary>Forgets a sweep no block needs any more: its peaks, and whatever the source kept of it.</summary>
        private void DropSweep(int cycle)
        {
            _peaks.Remove(cycle);
            foreach (int index in _ms2OfCycle[cycle])
            {
                if (index != MISSING)
                    _source.Forget(index);
            }
        }

    }

    /// <summary>
    /// Demultiplexes a scanning-quadrupole acquisition (SCIEX ZT Scan) and lays it out as
    /// <see cref="ScanningDemuxOptions.Layout"/> says, on the shared <see cref="DemuxPipeline"/>. MS1 spectra pass
    /// through, or are centroided by the joint solve; each output MS2 spectrum is built on the acquired spectrum of the
    /// middle bin of its window, with the window and peaks replaced.
    /// </summary>
    public sealed class ScanningDemuxPipeline : DemuxPipeline
    {
        private readonly ScanningDemuxPlan _scanning;

        public ScanningDemuxPipeline(IDemuxSource source, ScanningKernel kernel, ScanningDemuxOptions options,
            TextWriter log)
            : this(new ScanningDemuxPlan(source, kernel, options, log), options, log)
        {
        }

        private ScanningDemuxPipeline(ScanningDemuxPlan plan, ScanningDemuxOptions options, TextWriter log)
            : base(plan, options, log)
        {
            _scanning = plan;
        }

        public int CycleCount
        {
            get { return _scanning.CycleCount; }
        }

        public int FirstCycle
        {
            get { return _scanning.FirstCycle; }
        }

        public int LastCycle
        {
            get { return _scanning.LastCycle; }
        }

        /// <summary>Whether an output spectrum is a survey scan (passed through, or centroided by <see cref="CentroidSurvey"/>).</summary>
        public bool IsSurvey(int index)
        {
            return _scanning.IsSurvey(index);
        }

        /// <summary>The acquired spectrum an output spectrum is built on: the MS1, or its window's middle bin.</summary>
        public int BaseIndex(int index)
        {
            return _scanning.BaseIndex(index);
        }

        /// <summary>Whether an acquired spectrum is some layout spectrum's base (its header is worth keeping).</summary>
        public bool IsLayoutBase(int sourceIndex)
        {
            return _scanning.IsLayoutBase(sourceIndex);
        }

        /// <summary>The native id of an output spectrum, given that of the acquired spectrum it is built on.</summary>
        public string OutputId(string acquiredId, int index)
        {
            return _scanning.OutputId(acquiredId, index);
        }

        /// <summary>A layout spectrum's isolation window: the bins it reports.</summary>
        public void WindowOf(int index, out double low, out double high)
        {
            _scanning.WindowOf(index, out low, out high);
        }

        /// <summary>A profile MS1 spectrum's centroids from the joint solve; null to leave it as read.</summary>
        public (double[] Mz, double[] Counts)? CentroidSurvey(IReadOnlyList<double> mz, IReadOnlyList<double> counts)
        {
            return _scanning.CentroidSurvey(mz, counts);
        }
    }
}
