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
using System.Linq;

namespace pwiz.Osprey.Demux
{
    /// <summary>Settings for <see cref="ScanningDemultiplexer"/>.</summary>
    public sealed class ScanningDemuxParams
    {
        /// <summary>How far a peak may lie from its fragment channel's center, in ppm.</summary>
        public double ChannelTolerancePpm { get; set; } = 10;

        /// <summary>
        /// Staggered data: when positive, fragment channels are matched in Th on a linear m/z axis instead of in ppm,
        /// as unit-resolution (ion trap) centroids need.
        /// </summary>
        public double ChannelToleranceTh { get; set; }

        /// <summary>
        /// A channel with fewer ions over its block is not solved: its peaks are split evenly among their window's bins.
        /// 0, the default, solves every channel.
        /// </summary>
        public double MinChannelIons { get; set; }

        /// <summary>A channel seen in fewer (spectrum, cycle) cells is not solved either; 1, the default, solves every channel.</summary>
        public int MinChannelCells { get; set; } = 1;

        /// <summary>
        /// Refit each solve with Poisson row weights 1 / max(mu, <see cref="WeightFloorIons"/>),
        /// mu from the unweighted fit (spec 6.2). It cuts the counting noise demultiplexing adds,
        /// most at low abundance.
        /// </summary>
        public bool PoissonWeights { get; set; } = true;

        /// <summary>
        /// How many times each solve is refitted with <see cref="PoissonWeights"/>, each time with the weights of the fit
        /// before: 1 takes them from the unweighted fit alone, whose errors on a weak fragment beside a strong one go
        /// into its weights; more move toward the counts' maximum likelihood split.
        /// </summary>
        public int WeightingPasses { get; set; } = 1;

        /// <summary>
        /// The non-negative lasso: each bin's L1 penalty in the weighted refit, as this many standard deviations of the
        /// bin's score under Poisson noise, sqrt((A^T W A)_jj) (0: off). A bin stays at zero unless the evidence for it,
        /// given the others, exceeds that, wherever the background is. Needs <see cref="PoissonWeights"/>.
        /// </summary>
        public double L1Z { get; set; }

        /// <summary>
        /// With <see cref="L1Z"/>: solve again without the penalty over the bins the lasso kept (a relaxed lasso), so
        /// it chooses the bins and the shares are not shrunk.
        /// </summary>
        public bool L1Refit { get; set; }

        /// <summary>The expected count below which a row's weight stops growing, in ions.</summary>
        public double WeightFloorIons { get; set; } = 0.5;

        /// <summary>
        /// Staggered data: each solve takes every window's signal within the channel tolerance of the m/z of the peak
        /// being divided, instead of the signal assigned to its channel. A block's channels meet at fixed boundaries,
        /// and one that falls inside an ion's m/z scatter hides part of the ion from the solve.
        /// </summary>
        public bool PeakCentered { get; set; } = true;
    }

    /// <summary>
    /// One block of a scanning-quadrupole acquisition: a run of encoded bins over a run of sweeps,
    /// its transmission matrix, and its peaks.
    /// </summary>
    public sealed class ScanningUnit
    {
        /// <param name="transmission">
        /// Rows: the encoded bins whose spectra are in the block (<paramref name="rowBins"/>).
        /// Columns: the source positions solved for (<paramref name="columnBins"/>).
        /// Entry: the transmission of a precursor at that position into that bin's spectrum.
        /// </param>
        /// <param name="rowBins">Encoded bin index of each row.</param>
        /// <param name="columnBins">Encoded bin index of each column.</param>
        /// <param name="cycles">The sweeps in the block, in acquisition order.</param>
        /// <param name="firstCoreBin">First encoded bin whose output the block owns.</param>
        /// <param name="lastCoreBin">Last encoded bin whose output the block owns.</param>
        /// <param name="firstCoreCycle">First sweep whose output the block owns.</param>
        /// <param name="lastCoreCycle">Last sweep whose output the block owns.</param>
        public ScanningUnit(double[,] transmission, int[] rowBins, int[] columnBins, int[] cycles,
            int firstCoreBin, int lastCoreBin, int firstCoreCycle, int lastCoreCycle)
        {
            if (transmission.GetLength(0) != rowBins.Length || transmission.GetLength(1) != columnBins.Length)
                throw new ArgumentException(@"The transmission matrix does not match the row and column bins.");
            Transmission = transmission;
            RowBins = rowBins;
            ColumnBins = columnBins;
            Cycles = cycles;
            FirstCoreBin = firstCoreBin;
            LastCoreBin = lastCoreBin;
            FirstCoreCycle = firstCoreCycle;
            LastCoreCycle = lastCoreCycle;
        }

        public double[,] Transmission { get; }
        public int[] RowBins { get; }
        public int[] ColumnBins { get; }
        public int[] Cycles { get; }
        public int FirstCoreBin { get; }
        public int LastCoreBin { get; }
        public int FirstCoreCycle { get; }
        public int LastCoreCycle { get; }

        /// <summary>Peak m/z values.</summary>
        public double[] Mz { get; set; }

        /// <summary>Peak intensities in ions.</summary>
        public double[] Ions { get; set; }

        /// <summary>Each peak's row (an index into <see cref="RowBins"/>).</summary>
        public int[] Row { get; set; }

        /// <summary>Each peak's sweep (an index into <see cref="Cycles"/>).</summary>
        public int[] Cycle { get; set; }

        /// <summary>
        /// Each sweep's rows' exposure, by sweep (an index into <see cref="Cycles"/>) then row: the ions a row's values
        /// counted per unit, when the values are rates on a reference fill time (the row's own acquisition's fill time,
        /// or its acquisitions' either side, over the reference). Null when every value is its own spectrum's ions.
        /// </summary>
        public double[][] RowExposure { get; set; }

        /// <summary>
        /// Each sweep's values per unit of rate, by sweep (an index into <see cref="Cycles"/>), when the sweeps are on
        /// different scales (staggered passes, each in ions at its own median fill time): a warm start
        /// (<see cref="JointDemuxParams.WarmStart"/>) carries a coefficient to the next sweep times the ratio. Null when
        /// every sweep is on the same scale.
        /// </summary>
        public double[] SweepScale { get; set; }

    }

    /// <summary>
    /// One block of a stepped staggered acquisition (Orbitrap, Astral): its windows (rows), the
    /// narrow bins they tile (columns), each window's acquisitions in the block, the spectra
    /// whose output it owns, and their peaks.
    /// </summary>
    public sealed class InterpolatedUnit
    {
        /// <param name="transmission">Rows: windows. Columns: bins. Entry: the share of the bin the window isolates.</param>
        /// <param name="columnBins">Bin index of each column.</param>
        /// <param name="rowTimes">Each window's acquisition times in the block, increasing.</param>
        /// <param name="rowSpectra">The spectrum of each of those acquisitions.</param>
        /// <param name="outputRow">For each output spectrum, its window (row).</param>
        /// <param name="outputAcquisition">For each output spectrum, its index among its row's acquisitions.</param>
        /// <param name="outputTime">For each output spectrum, its acquisition time.</param>
        /// <param name="outputSpectrum">For each output spectrum, its index in the input.</param>
        /// <param name="firstCoreBin">First bin whose output the block owns.</param>
        /// <param name="lastCoreBin">Last bin whose output the block owns.</param>
        public InterpolatedUnit(double[,] transmission, int[] columnBins, double[][] rowTimes, int[][] rowSpectra,
            int[] outputRow, int[] outputAcquisition, double[] outputTime, int[] outputSpectrum, int firstCoreBin,
            int lastCoreBin)
        {
            Transmission = transmission;
            ColumnBins = columnBins;
            RowTimes = rowTimes;
            RowSpectra = rowSpectra;
            OutputRow = outputRow;
            OutputAcquisition = outputAcquisition;
            OutputTime = outputTime;
            OutputSpectrum = outputSpectrum;
            FirstCoreBin = firstCoreBin;
            LastCoreBin = lastCoreBin;
        }

        public double[,] Transmission { get; }
        public int[] ColumnBins { get; }
        public double[][] RowTimes { get; }
        public int[][] RowSpectra { get; }
        public int[] OutputRow { get; }
        public int[] OutputAcquisition { get; }
        public double[] OutputTime { get; }
        public int[] OutputSpectrum { get; }
        public int FirstCoreBin { get; }
        public int LastCoreBin { get; }

        /// <summary>Peak m/z values.</summary>
        public double[] Mz { get; set; }

        /// <summary>Peak intensities in ions.</summary>
        public double[] Ions { get; set; }

        /// <summary>Each peak's window (row).</summary>
        public int[] Row { get; set; }

        /// <summary>Each peak's acquisition (an index into its row's <see cref="RowTimes"/>).</summary>
        public int[] Acquisition { get; set; }

        /// <summary>
        /// Each row's acquisitions' exposure, parallel to <see cref="RowTimes"/>: the ions an observation counted per
        /// unit of its value, when the values are rates on one reference fill time (its fill time over the reference,
        /// <see cref="ScanningDemuxOptions.IonsFromFillTime"/>). Null when every value is its own spectrum's ions.
        /// </summary>
        public double[][] RowExposure { get; set; }

        /// <summary>A peak's ions as its spectrum counted them: its value times its acquisition's exposure.</summary>
        public double CountedIons(int peak)
        {
            return RowExposure == null ? Ions[peak] : Ions[peak] * RowExposure[Row[peak]][Acquisition[peak]];
        }
    }

    /// <summary>One output peak: an encoded bin, a sweep, an m/z and an intensity in ions.</summary>
    public struct ScanningPeak
    {
        public ScanningPeak(int bin, int cycle, double mz, double ions)
        {
            Bin = bin;
            Cycle = cycle;
            Mz = mz;
            Ions = ions;
        }

        public int Bin { get; }
        public int Cycle { get; }
        public double Mz { get; }
        public double Ions { get; }
    }

    /// <summary>What one block produced for the encoded bins and sweeps it owns.</summary>
    public sealed class ScanningUnitResult
    {
        /// <summary>Peaks of channels too weak to fit, or near no channel, as acquired.</summary>
        public List<ScanningPeak> PassedThrough { get; } = new List<ScanningPeak>();

        /// <summary>Demultiplexed channel intensities, by the source position they belong to.</summary>
        public List<ScanningPeak> Demultiplexed { get; } = new List<ScanningPeak>();

        public int Channels { get; set; }
        public int ChannelsSolved { get; set; }

        public double IonsIn { get; set; }
        public double IonsPassedThrough { get; set; }

        /// <summary>
        /// Ions of solved channels' observed peaks that no fitted signal explains (the elution fit), dropped or, with
        /// <see cref="ElutionDemuxParams.ShareUnexplained"/>, shared equally among the spectrum's bins.
        /// </summary>
        public double IonsUnexplained { get; set; }

        /// <summary>Seconds spent making the unit on the solve's own thread, for a unit made just before its solve.</summary>
        public double UnitSeconds { get; set; }
    }

    /// <summary>
    /// Demultiplexes a stepped staggered acquisition's centroids one product ion at a time
    /// (<see cref="DemuxInterpolatedUnit"/>): at each acquired spectrum's time, the ion's intensities in the
    /// overlapping windows are y = A x, x &gt;= 0, with A which windows cover which narrow bins. Also builds the
    /// transmission matrix of a scanning quadrupole (SCIEX ZT Scan), whose profile <see cref="JointDemultiplexer"/>
    /// demultiplexes and centroids in one solve.
    /// </summary>
    /// <remarks>
    /// <para>Each solve is an NNLS on the rows and columns the signal reaches, then a refit with Poisson row weights
    /// from that first fit, with an optional lasso (<see cref="ScanningDemuxParams.L1Z"/>).</para>
    /// <para>Deterministic: channels, rows, columns and spectra are processed in index order, and the solver breaks
    /// ties to the lowest index. A block's result depends only on its own input, so the result does not depend on the
    /// thread count.</para>
    /// </remarks>
    public static class ScanningDemultiplexer
    {
        /// <summary>
        /// Shares of an observed staggered peak below this are not written: they are round-off of
        /// the solve, not signal (as in <see cref="DemuxParams"/>'s share floor).
        /// </summary>
        public const double SHARE_FLOOR = 1e-6;

        /// <summary>
        /// The transmission matrix for a block: A[i, j] is the transmission of a precursor spread
        /// uniformly over source bin j into the spectrum of bin i, averaged over the source bin
        /// and scaled so a precursor at the center of its own bin averages 1.
        /// </summary>
        /// <param name="kernel">Transmission as a function of (bin center - precursor m/z).</param>
        /// <param name="rowCenters">Center m/z of each row's encoded bin.</param>
        /// <param name="columnCenters">Center m/z of each source bin.</param>
        /// <param name="binWidth">Width of a source bin, in Th.</param>
        public static double[,] TransmissionMatrix(ScanningKernel kernel, double[] rowCenters, double[] columnCenters,
            double binWidth)
        {
            const int points = 21;
            double center = KernelScale(kernel, binWidth);
            var a = new double[rowCenters.Length, columnCenters.Length];
            for (int i = 0; i < rowCenters.Length; i++)
            {
                for (int j = 0; j < columnCenters.Length; j++)
                {
                    double sum = 0;
                    for (int p = 0; p < points; p++)
                        sum += kernel.Evaluate(rowCenters[i] - (columnCenters[j] + Offset(p, points, binWidth)));
                    a[i, j] = sum / points / center;
                }
            }
            return a;
        }

        /// <summary>
        /// The kernel's average over a source bin centered on its encoded bin: the scale that makes
        /// <see cref="TransmissionMatrix"/> 1 for a precursor at its own bin's center.
        /// </summary>
        private static double KernelScale(ScanningKernel kernel, double binWidth)
        {
            const int points = 21;
            double center = 0;
            for (int p = 0; p < points; p++)
                center += kernel.Evaluate(Offset(p, points, binWidth));
            center /= points;
            if (center <= 0)
                throw new ArgumentException(@"The kernel does not transmit at zero offset.");
            return center;
        }

        /// <summary>
        /// Demultiplexes one block of a stepped staggered acquisition with the same channels and
        /// the same weighted per-channel solve. The windows are acquired at different times, so at
        /// each output spectrum's time every window's channel intensity is interpolated from that
        /// window's own acquisitions (the spectrum's own window is exact at its own time), and the
        /// spectrum keeps the bins of its window.
        /// </summary>
        /// <remarks>
        /// Demultiplexed peaks are labeled with their bin and the spectrum they belong to;
        /// pass-through peaks with bin -1 and their spectrum, for the caller to share among the
        /// spectrum's bins.
        /// </remarks>
        public static ScanningUnitResult DemuxInterpolatedUnit(InterpolatedUnit unit, ScanningDemuxParams parameters,
            RtInterpolation interpolation = RtInterpolation.makima)
        {
            var result = new ScanningUnitResult();
            int peaks = unit.Mz.Length;
            int rows = unit.RowTimes.Length, outputs = unit.OutputRow.Length, columns = unit.ColumnBins.Length;
            var a = unit.Transmission;
            OutputOwnership(unit, out var keep, out var ownOutput);

            // Channels are found, and judged strong, by the ions their spectra counted; values combine as they are.
            var counted = unit.Ions;
            if (unit.RowExposure != null)
            {
                counted = new double[peaks];
                for (int i = 0; i < peaks; i++)
                    counted[i] = unit.CountedIons(i);
            }
            var channel = new int[peaks];
            result.Channels = FindChannels(unit.Mz, counted, parameters, parameters.MinChannelIons, channel);
            var order = OrderByChannel(channel, result.Channels);

            var series = new double[rows][];
            var outputOf = new int[rows][];  // the output spectrum of each acquisition, or -1
            for (int r = 0; r < rows; r++)
            {
                series[r] = new double[unit.RowTimes[r].Length];
                outputOf[r] = new int[unit.RowTimes[r].Length];
                for (int q = 0; q < outputOf[r].Length; q++)
                    outputOf[r][q] = -1;
            }
            for (int s = 0; s < outputs; s++)
                outputOf[unit.OutputRow[s]][unit.OutputAcquisition[s]] = s;
            var rowHasSignal = new bool[rows];
            var y = new double[rows * outputs];
            var observed = new List<int>[outputs];  // the channel's peaks in each output spectrum
            for (int s = 0; s < outputs; s++)
                observed[s] = new List<int>();
            var solveObserved = new bool[outputs];
            var solveOutputs = new List<int>();     // the outputs among them, in order
            var solver = new ChannelSolver(a, parameters)
            {
                CellExposure = ExposureByCell(unit),
                L1Z = parameters.L1Z,
                RefitSupport = parameters.L1Z > 0 && parameters.L1Refit,
                MeasuredRow = unit.OutputRow,
            };
            var gatherer = parameters.PeakCentered ? new PeakGatherer(unit, parameters, interpolation) : null;
            Action<int, int, double[], int[]> apportion = (s, nc, x, cols) =>
                Apportion(unit, keep, observed[s], s, nc, x, cols, result.Demultiplexed);
            int k = 0;
            while (k < peaks)
            {
                int ch = channel[order[k]];
                int end = k;
                while (end < peaks && channel[order[end]] == ch)
                    end++;

                double ions = 0, weightedMz = 0;
                int cells = 0;
                for (int m = k; m < end; m++)
                {
                    int i = order[m];
                    var rowSeries = series[unit.Row[i]];
                    if (rowSeries[unit.Acquisition[i]] == 0)
                        cells++;
                    rowSeries[unit.Acquisition[i]] += unit.Ions[i];
                    rowHasSignal[unit.Row[i]] = true;
                    ions += counted[i];
                    weightedMz += unit.Ions[i] * unit.Mz[i];
                    if (OwnsPassThrough(unit, ownOutput, i))
                        result.IonsIn += unit.Ions[i];
                }

                bool strong = ch >= 0 && ions >= parameters.MinChannelIons && cells >= parameters.MinChannelCells;
                if (!strong)
                {
                    for (int m = k; m < end; m++)
                    {
                        int i = order[m];
                        if (!OwnsPassThrough(unit, ownOutput, i))
                            continue;
                        result.PassedThrough.Add(new ScanningPeak(-1, unit.RowSpectra[unit.Row[i]][unit.Acquisition[i]],
                            unit.Mz[i], unit.Ions[i]));
                        result.IonsPassedThrough += unit.Ions[i];
                    }
                }
                else
                {
                    // Only spectra where the channel was observed are solved: their observed peaks
                    // are what gets apportioned.
                    for (int m = k; m < end; m++)
                    {
                        int i = order[m];
                        int s = outputOf[unit.Row[i]][unit.Acquisition[i]];
                        if (s < 0)
                            continue;
                        observed[s].Add(i);
                        if (solveObserved[s])
                            continue;
                        solveObserved[s] = true;
                        solveOutputs.Add(s);
                    }
                    solveOutputs.Sort(); // Array.Sort OK: distinct outputs
                    if (gatherer != null)
                    {
                        foreach (int s in solveOutputs)
                        {
                            gatherer.MoveTo(observed[s], s);
                            solver.SolvePeak(gatherer, s, outputs, apportion);
                        }
                    }
                    else
                    {
                        for (int r = 0; r < rows; r++)
                        {
                            if (!rowHasSignal[r])
                                continue;
                            var times = unit.RowTimes[r];
                            foreach (int s in solveOutputs)
                            {
                                y[r * outputs + s] = Math.Max(0, RtInterpolator.Interpolate(interpolation, times, series[r],
                                    times.Length, unit.OutputTime[s]));
                            }
                        }
                        solver.Solve(y, outputs, solveObserved, apportion);
                        for (int r = 0; r < rows; r++)
                        {
                            if (rowHasSignal[r])
                                Array.Clear(y, r * outputs, outputs);
                        }
                    }
                    result.ChannelsSolved++;
                    foreach (int s in solveOutputs)
                    {
                        observed[s].Clear();
                        solveObserved[s] = false;
                    }
                    solveOutputs.Clear();
                }
                for (int r = 0; r < rows; r++)
                {
                    if (!rowHasSignal[r])
                        continue;
                    Array.Clear(series[r], 0, series[r].Length);
                    rowHasSignal[r] = false;
                }
                k = end;
            }
            return result;
        }

        /// <summary>The peaks by channel, those of none (-1) first, each channel's in their own order.</summary>
        private static int[] OrderByChannel(int[] channel, int channels)
        {
            var start = new int[channels + 2];
            foreach (int ch in channel)
                start[ch + 2]++;
            for (int c = 1; c < start.Length; c++)
                start[c] += start[c - 1];
            var order = new int[channel.Length];
            for (int i = 0; i < channel.Length; i++)
                order[start[channel[i] + 1]++] = i;
            return order;
        }

        /// <summary>
        /// Which bins each output spectrum of a staggered unit keeps (its window's, within the block's own bins), and
        /// which spectra the unit owns the pass-through peaks of: those whose window's first bin is one of the block's
        /// own, so exactly one block passes each through.
        /// </summary>
        internal static void OutputOwnership(InterpolatedUnit unit, out bool[] keep, out Dictionary<int, bool> ownOutput)
        {
            var a = unit.Transmission;
            int outputs = unit.OutputRow.Length, columns = unit.ColumnBins.Length;
            keep = new bool[outputs * columns];
            ownOutput = new Dictionary<int, bool>();
            for (int s = 0; s < outputs; s++)
            {
                int r = unit.OutputRow[s];
                int firstBin = int.MaxValue;
                for (int j = 0; j < columns; j++)
                {
                    if (a[r, j] < 0.5)
                        continue;
                    firstBin = Math.Min(firstBin, unit.ColumnBins[j]);
                    keep[s * columns + j] = unit.ColumnBins[j] >= unit.FirstCoreBin && unit.ColumnBins[j] <= unit.LastCoreBin;
                }
                ownOutput[unit.OutputSpectrum[s]] = firstBin >= unit.FirstCoreBin && firstBin <= unit.LastCoreBin;
            }
        }

        /// <summary>A staggered unit's fragment channels, in Th when the settings give a Th tolerance, else in ppm.</summary>
        internal static int FindChannels(double[] mz, double[] ions, ScanningDemuxParams parameters, double minIons, int[] channel)
        {
            return parameters.ChannelToleranceTh > 0
                ? FragmentChannelFinder.FindLinear(mz, ions, parameters.ChannelToleranceTh, minIons, channel)
                : FragmentChannelFinder.Find(mz, ions, parameters.ChannelTolerancePpm, minIons, channel);
        }

        /// <summary>
        /// Splits each observed peak of output spectrum <paramref name="s"/> among the bins of its
        /// window by the solution's shares, (transmission x solved intensity) over their sum, at the
        /// peak's own m/z, as pwiz's demultiplexer does. A spectrum's bins then sum to what was
        /// acquired, no peak is invented, and no m/z moves; a solution of zero over the window
        /// drops the peak.
        /// </summary>
        internal static void Apportion(InterpolatedUnit unit, bool[] keep, List<int> observed, int s, int nc, double[] x,
            int[] cols, List<ScanningPeak> output)
        {
            int r = unit.OutputRow[s], columns = unit.ColumnBins.Length;
            double total = 0;
            for (int jj = 0; jj < nc; jj++)
                total += unit.Transmission[r, cols[jj]] * x[jj];
            if (total <= 0)
                return;
            foreach (int i in observed)
            {
                for (int jj = 0; jj < nc; jj++)
                {
                    int j = cols[jj];
                    if (!keep[s * columns + j] || x[jj] <= 0)
                        continue;
                    double share = unit.Transmission[r, j] * x[jj] / total;
                    if (share >= SHARE_FLOOR)
                        output.Add(new ScanningPeak(unit.ColumnBins[j], unit.OutputSpectrum[s], unit.Mz[i], unit.Ions[i] * share));
                }
            }
        }

        internal static bool OwnsPassThrough(InterpolatedUnit unit, Dictionary<int, bool> ownOutput, int peak)
        {
            int spectrum = unit.RowSpectra[unit.Row[peak]][unit.Acquisition[peak]];
            return ownOutput.TryGetValue(spectrum, out bool own) && own;
        }

        private static double Offset(int point, int points, double binWidth)
        {
            return ((point + 0.5) / points - 0.5) * binWidth;
        }

        /// <summary>
        /// Solves one channel sweep by sweep, reusing its buffers from channel to channel within a
        /// block (one per block, so not shared across threads).
        /// </summary>
        /// <summary>
        /// The exposure of each (row, output) cell the per-channel solve sees, row-major as its counts: the row's own
        /// acquisition's at that acquisition's time, else interpolated linearly in time between the row's acquisitions
        /// either side (the nearer one's outside them; 1 for a row with none). Null when the unit has no exposures.
        /// </summary>
        private static double[] ExposureByCell(InterpolatedUnit unit)
        {
            if (unit.RowExposure == null)
                return null;
            int rows = unit.RowTimes.Length, outputs = unit.OutputTime.Length;
            var exposure = new double[rows * outputs];
            for (int r = 0; r < rows; r++)
            {
                for (int s = 0; s < outputs; s++)
                    exposure[r * outputs + s] = InterpolateLinear(unit.RowTimes[r], unit.RowExposure[r], unit.OutputTime[s]);
            }
            return exposure;
        }

        /// <summary>
        /// The linear interpolation of values at increasing times to a time: exact at a time given, the nearer end's
        /// value outside them, 1 with none.
        /// </summary>
        internal static double InterpolateLinear(double[] times, double[] values, double time)
        {
            int n = times.Length;
            if (n == 0)
                return 1;
            if (time <= times[0])
                return values[0];
            if (time >= times[n - 1])
                return values[n - 1];
            int hi = Array.BinarySearch(times, time);
            if (hi >= 0)
                return values[hi];
            hi = ~hi;
            double f = (time - times[hi - 1]) / (times[hi] - times[hi - 1]);
            return values[hi - 1] + f * (values[hi] - values[hi - 1]);
        }

        private sealed class ChannelSolver
        {
            private readonly double[,] _a;
            private readonly int _rows;
            private readonly int _columns;
            private readonly ScanningDemuxParams _parameters;
            private readonly int[] _rowIndex;
            private readonly int[] _columnIndex;
            private readonly double[] _gram;
            private readonly double[] _weighted;
            private readonly double[] _atb;
            private readonly double[] _x;
            private readonly double[] _mu;
            private readonly double[] _rowWeight;  // with exposures: each used row's Poisson weight in its value's units
            private readonly double[] _value;      // each used row's count, and with exposures its exposure
            private readonly double[] _exposure;
            private readonly double[] _start;
            private readonly bool[] _rowSignal;
            private readonly int[] _rowStart;      // used row rr's entries are [_rowStart[rr], _rowStart[rr + 1])
            private readonly int[] _nzColumn;      // an entry's column, as an index into the channel's columns
            private readonly double[] _nzValue;
            private readonly NnlsSolver.Workspace _workspace;
            private readonly int[] _support;       // the refit's columns, as indices into the channel's columns
            private readonly double[] _supportGram;
            private readonly double[] _supportAtb;
            private readonly double[] _supportX;
            private readonly double[] _supportStart;
            private readonly int[][] _rowsOf;      // the rows that see each column, and the columns each row sees
            private readonly int[][] _columnsOf;
            private readonly bool[] _tested;       // columns whose rows have been looked at for signal

            public ChannelSolver(double[,] a, ScanningDemuxParams parameters)
            {
                _a = a;
                _rows = a.GetLength(0);
                _columns = a.GetLength(1);
                _parameters = parameters;
                _rowIndex = new int[_rows];
                _columnIndex = new int[_columns];
                _gram = new double[_columns * _columns];
                _weighted = new double[_columns * _columns];
                _atb = new double[_columns];
                _x = new double[_columns];
                _mu = new double[_rows];
                _rowWeight = new double[_rows];
                _value = new double[_rows];
                _exposure = new double[_rows];
                _start = new double[_columns];
                _rowSignal = new bool[_rows];
                _rowStart = new int[_rows + 1];
                _nzColumn = new int[_rows * _columns];
                _nzValue = new double[_rows * _columns];
                _workspace = new NnlsSolver.Workspace(_columns);
                _support = new int[_columns];
                _supportGram = new double[_columns * _columns];
                _supportAtb = new double[_columns];
                _supportX = new double[_columns];
                _supportStart = new double[_columns];
                _rowsOf = Enumerable.Range(0, _columns)
                    .Select(j => Enumerable.Range(0, _rows).Where(r => _a[r, j] > 0).ToArray()).ToArray();
                _columnsOf = Enumerable.Range(0, _rows)
                    .Select(r => Enumerable.Range(0, _columns).Where(j => _a[r, j] > 0).ToArray()).ToArray();
                _tested = new bool[_columns];
            }

            /// <summary>
            /// Solves the channel whose counts are <paramref name="y"/> (rows x times, row-major)
            /// at each time <paramref name="solveTime"/> selects, and hands each solution to
            /// <paramref name="solved"/> as (time, column count, solution, the solution's columns).
            /// </summary>
            public void Solve(double[] y, int cycles, bool[] solveTime, Action<int, int, double[], int[]> solved)
            {
                // The columns any of the channel's signal-bearing rows could come from, and the
                // rows that see any of those columns (their zeros are information too).
                for (int r = 0; r < _rows; r++)
                    _rowSignal[r] = RowHasSignal(y, r, cycles);
                int nc = 0;
                for (int j = 0; j < _columns; j++)
                {
                    for (int r = 0; r < _rows; r++)
                    {
                        if (_rowSignal[r] && _a[r, j] > 0)
                        {
                            _columnIndex[nc++] = j;
                            break;
                        }
                    }
                }
                int nr = UseRows(nc);
                for (int c = 0; c < cycles; c++)
                {
                    if (!solveTime[c] || !CycleHasSignal(y, c, cycles))
                        continue;
                    for (int rr = 0; rr < nr; rr++)
                    {
                        int cell = _rowIndex[rr] * cycles + c;
                        _value[rr] = y[cell];
                        if (CellExposure != null)
                            _exposure[rr] = CellExposure[cell];
                    }
                    SolveLoaded(MeasuredRow == null ? -1 : MeasuredRow[c], nr, nc);
                    solved(c, nc, _x, _columnIndex);
                }
            }

            /// <summary>
            /// Solves for the peaks the gatherer is at, of output <paramref name="s"/> of <paramref name="outputs"/>, over
            /// only the columns that can bear on them (<see cref="ConnectedColumns"/>), and hands the solution on as
            /// <see cref="Solve"/> does.
            /// </summary>
            public void SolvePeak(PeakGatherer gatherer, int s, int outputs, Action<int, int, double[], int[]> solved)
            {
                int nc = ConnectedColumns(gatherer, MeasuredRow[s]);
                if (nc == 0)
                    return;
                int nr = UseRows(nc);
                for (int rr = 0; rr < nr; rr++)
                {
                    _value[rr] = gatherer.Signal(_rowIndex[rr]);
                    if (CellExposure != null)
                        _exposure[rr] = CellExposure[_rowIndex[rr] * outputs + s];
                }
                SolveLoaded(MeasuredRow[s], nr, nc);
                solved(s, nc, _x, _columnIndex);
            }

            /// <summary>
            /// The columns that can bear on a row's: its own, and those reached from them through rows they share. A column
            /// none of whose rows has signal is zero in any non-negative solution, so it is left out, and no column
            /// beyond it counts either: the rest of the block has the same solution with these or without them.
            /// </summary>
            private int ConnectedColumns(PeakGatherer gatherer, int row)
            {
                Array.Clear(_tested, 0, _columns);
                int nc = AddColumnsWithSignal(gatherer, row, 0);
                for (int next = 0; next < nc; next++)
                {
                    foreach (int r in _rowsOf[_columnIndex[next]])
                        nc = AddColumnsWithSignal(gatherer, r, nc);
                }
                Array.Sort(_columnIndex, 0, nc); // Array.Sort OK: distinct columns
                return nc;
            }

            private int AddColumnsWithSignal(PeakGatherer gatherer, int row, int nc)
            {
                foreach (int j in _columnsOf[row])
                {
                    if (_tested[j])
                        continue;
                    _tested[j] = true;
                    foreach (int r in _rowsOf[j])
                    {
                        if (gatherer.Signal(r) <= 0)
                            continue;
                        _columnIndex[nc++] = j;
                        break;
                    }
                }
                return nc;
            }

            /// <summary>
            /// Takes the rows that see any of the first <paramref name="nc"/> columns of <see cref="_columnIndex"/>, with
            /// their nonzero entries over those columns, compactly (a row sees only a few), and their A^T A.
            /// </summary>
            private int UseRows(int nc)
            {
                int nr = 0, nnz = 0;
                for (int r = 0; r < _rows; r++)
                {
                    int start = nnz;
                    for (int jj = 0; jj < nc; jj++)
                    {
                        double value = _a[r, _columnIndex[jj]];
                        if (value <= 0)
                            continue;
                        _nzColumn[nnz] = jj;
                        _nzValue[nnz] = value;
                        nnz++;
                    }
                    if (nnz == start)
                        continue;
                    _rowIndex[nr] = r;
                    _rowStart[nr] = start;
                    nr++;
                    _rowStart[nr] = nnz;
                }
                Array.Clear(_gram, 0, nc * nc);
                for (int rr = 0; rr < nr; rr++)
                    AddOuterProduct(_gram, nc, rr, 1);
                return nr;
            }

            /// <summary>
            /// Solves for the used rows' values. <paramref name="measuredRow"/> is the row the peaks being divided came
            /// from (-1: none).
            /// </summary>
            private void SolveLoaded(int measuredRow, int nr, int nc)
            {
                SolveUnweighted(nr, nc);
                if (_parameters.PoissonWeights)
                    SolveWeighted(nr, nc);
                if (measuredRow >= 0 && L1Z > 0 && !Explains(measuredRow, nc))
                    SolveUnpenalized(nr, nc);
                else if (RefitSupport)
                    Refit(nr, nc);
            }

            /// <summary>
            /// The first fit, without weights. Most columns of a small problem have signal, so the solver starts from all
            /// of them and drops the ones that do not rather than adding one at a time; the solution is the same.
            /// </summary>
            private void SolveUnweighted(int nr, int nc)
            {
                ComputeAtb(nr, nc, null);
                for (int jj = 0; jj < nc; jj++)
                    _start[jj] = _atb[jj] / _gram[jj * nc + jj];
                NnlsSolver.SolveNormal(_gram, _atb, nc, _x, _workspace, 0, _start);
            }

            /// <summary>
            /// The Poisson-weighted refit. Rows whose expected count from the unweighted fit is at
            /// or below the floor all share the weight 1 / floor, so the weighted A^T W A is that
            /// weight times A^T A, corrected only for the few rows above the floor. With exposures,
            /// each row's counts are its value times its exposure e, so its weight in its value's
            /// units is e / max(mu, floor / e), every row its own. Repeated
            /// <see cref="ScanningDemuxParams.WeightingPasses"/> times, each from the last one's expected counts.
            /// </summary>
            private void SolveWeighted(int nr, int nc)
            {
                for (int pass = 0; pass < _parameters.WeightingPasses; pass++)
                    WeightAndSolve(nr, nc);
            }

            private void WeightAndSolve(int nr, int nc)
            {
                double floor = _parameters.WeightFloorIons;
                if (CellExposure == null)
                {
                    double baseWeight = 1 / floor;
                    for (int i = 0; i < nc * nc; i++)
                        _weighted[i] = baseWeight * _gram[i];
                }
                else
                {
                    Array.Clear(_weighted, 0, nc * nc);
                }
                for (int rr = 0; rr < nr; rr++)
                {
                    double mu = 0;
                    for (int e = _rowStart[rr]; e < _rowStart[rr + 1]; e++)
                        mu += _nzValue[e] * _x[_nzColumn[e]];
                    _mu[rr] = mu;
                    if (CellExposure != null)
                    {
                        double exposure = _exposure[rr];
                        _rowWeight[rr] = exposure / Math.Max(mu, floor / exposure);
                        AddOuterProduct(_weighted, nc, rr, _rowWeight[rr]);
                    }
                    else if (mu > floor)
                    {
                        AddOuterProduct(_weighted, nc, rr, 1 / mu - 1 / floor);
                    }
                }
                ComputeAtb(nr, nc, _mu);
                PenalizeZ(nc);
                // The weighted solution usually has the unweighted one's support: start there.
                Array.Copy(_x, _start, nc);
                NnlsSolver.SolveNormal(_weighted, _atb, nc, _x, _workspace, 0, _start);
            }

            /// <summary>
            /// A lasso on the weighted solve only, per column: this many standard deviations of the
            /// column's score under Poisson noise, sqrt((A^T W A)_jj) (0: none).
            /// </summary>
            public double L1Z { get; set; }

            /// <summary>
            /// Refit each penalized solve without the penalty over the columns it kept, with the
            /// same row weights (a relaxed lasso).
            /// </summary>
            public bool RefitSupport { get; set; }

            /// <summary>
            /// The row each time's measured peaks came from (null: none). A penalty that leaves that row unexplained
            /// would drop peaks that were acquired, so such a time is solved again without it.
            /// </summary>
            public int[] MeasuredRow { get; set; }

            private bool Explains(int row, int nc)
            {
                for (int jj = 0; jj < nc; jj++)
                {
                    if (_x[jj] > 0 && _a[row, _columnIndex[jj]] > 0)
                        return true;
                }
                return false;
            }

            private void SolveUnpenalized(int nr, int nc)
            {
                double l1Z = L1Z;
                L1Z = 0;
                SolveUnweighted(nr, nc);
                if (_parameters.PoissonWeights)
                    SolveWeighted(nr, nc);
                L1Z = l1Z;
            }

            /// <summary>
            /// Each (row, time) count's exposure, row-major as the counts: the ions its spectrum counted per unit of it
            /// (null: every count is its own ions). Sets each row's Poisson weight.
            /// </summary>
            public double[] CellExposure { get; set; }

            /// <summary>
            /// The weighted normal equations become A^T W A x = A^T W y - L1Z sqrt((A^T W A)_jj): a zero
            /// column stays zero while its score, A^T W (y - A x), is within L1Z standard deviations.
            /// </summary>
            private void PenalizeZ(int nc)
            {
                if (L1Z <= 0)
                    return;
                for (int jj = 0; jj < nc; jj++)
                    _atb[jj] -= L1Z * Math.Sqrt(_weighted[jj * nc + jj]);
            }

            /// <summary>
            /// The relaxed lasso's second step: the last solve's positive columns refitted without the
            /// penalty, with the weights of <see cref="SolveWeighted"/> (none when Poisson weights are
            /// off), starting from the penalized solution.
            /// </summary>
            private void Refit(int nr, int nc)
            {
                int ns = 0;
                for (int jj = 0; jj < nc; jj++)
                {
                    if (_x[jj] > 0)
                        _support[ns++] = jj;
                }
                if (ns == 0)
                    return;
                bool weighted = _parameters.PoissonWeights;
                ComputeAtb(nr, nc, weighted ? _mu : null);
                var gram = weighted ? _weighted : _gram;
                for (int s = 0; s < ns; s++)
                {
                    _supportAtb[s] = _atb[_support[s]];
                    _supportStart[s] = _x[_support[s]];
                    for (int t = 0; t < ns; t++)
                        _supportGram[s * ns + t] = gram[_support[s] * nc + _support[t]];
                }
                NnlsSolver.SolveNormal(_supportGram, _supportAtb, ns, _supportX, _workspace, 0, _supportStart);
                Array.Clear(_x, 0, nc);
                for (int s = 0; s < ns; s++)
                    _x[_support[s]] = _supportX[s];
            }

            /// <summary>
            /// A^T y, or A^T W y when mu is given: weights 1 / max(mu, floor), or with exposures the rows'
            /// own (<see cref="SolveWeighted"/>).
            /// </summary>
            private void ComputeAtb(int nr, int nc, double[] mu)
            {
                Array.Clear(_atb, 0, nc);
                for (int rr = 0; rr < nr; rr++)
                {
                    double value = _value[rr];
                    if (value == 0)
                        continue;
                    if (mu != null && CellExposure != null)
                        value *= _rowWeight[rr];
                    else if (mu != null)
                        value /= Math.Max(mu[rr], _parameters.WeightFloorIons);
                    for (int e = _rowStart[rr]; e < _rowStart[rr + 1]; e++)
                        _atb[_nzColumn[e]] += _nzValue[e] * value;
                }
            }

            /// <summary>Adds weight times the outer product of used row rr with itself to an nc x nc matrix.</summary>
            private void AddOuterProduct(double[] matrix, int nc, int rr, double weight)
            {
                int start = _rowStart[rr], end = _rowStart[rr + 1];
                for (int e = start; e < end; e++)
                {
                    double scaled = weight * _nzValue[e];
                    int offset = _nzColumn[e] * nc;
                    for (int f = start; f < end; f++)
                        matrix[offset + _nzColumn[f]] += scaled * _nzValue[f];
                }
            }

            private static bool RowHasSignal(double[] y, int r, int cycles)
            {
                for (int c = 0; c < cycles; c++)
                {
                    if (y[r * cycles + c] > 0)
                        return true;
                }
                return false;
            }

            private bool CycleHasSignal(double[] y, int c, int cycles)
            {
                for (int r = 0; r < _rows; r++)
                {
                    if (y[r * cycles + c] > 0)
                        return true;
                }
                return false;
            }
        }
    }
}
