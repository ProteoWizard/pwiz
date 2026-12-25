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
using Pwiz.Analysis;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.Common.Params;
using Pwiz.Data.MsData;
using Pwiz.Data.MsData.Encoding;
using Pwiz.Data.MsData.Readers;
using Pwiz.Data.MsData.Spectra;
using pwiz.Osprey.Centroid;
using pwiz.Osprey.Demux;

namespace pwiz.Osprey.DemuxTool
{
    /// <summary>
    /// Writes a demultiplexed mzML of a scanning-quadrupole (SCIEX ZT Scan) or stepped staggered
    /// acquisition, read from the vendor file (.wiff2 or .raw, vendor-centroided) or from an mzML,
    /// for evaluating the demultiplexing with any search engine before Osprey reads the data itself.
    /// </summary>
    internal static class Program
    {
        private const string USAGE =
            @"Usage: Osprey.DemuxTool --in <run.wiff2|.raw|.mzML> --out <demux.mzML> [--scheme scanning|staggered|none]" +
            @" [--kernel <profile.tsv>] [--layout centered:k|tiled:k|framed:k:m] [--threads N] [--cycles first:last]" + // Arg literal OK: DemuxTool's own option vocabulary
            @" [--mz low:high] [--ppm P] [--counts-per-ion C] [--min-out I] [--unweighted] [--weighting-passes N]" +
            @" [--l1-z Z] [--l1-refit] [--raw] [--profile] [--centroid vendor|events|centrix]" + // Arg literal OK: DemuxTool's own option vocabulary
            @" [--joint] [--joint-z Z] [--joint-relaxed] [--joint-keep-active] [--joint-param Name=Value] [--group-bins N] [--read-threads N] [--merge-ppm P] [--merge-sigmas F] [--ms1 vendor|joint] [--peak-shape gaussian|measured] [--solve-profile]" +
            @" [--channel-th T] [--min-channel-ions I] [--min-channel-cells N] [--block-channels] [--ions] [--ion-response A] [--elution-fwhm S] [--elution-param Name=Value] [--thin N] [--peak-sigma-th S] [--joint-fitted] [--joint-profile] [--joint-centrix] [--joint-centrix-fit] [--filter F]" +
            @" [--remultiplex K] [--centrix-sigma S] [--centrix-sigma-ms1 S] [--centrix-param Name=Value]"; // Arg literal OK: DemuxTool's own option vocabulary

        internal static int Main(string[] args)
        {
            string input = null, output = null, kernelPath = null;
            int remultiplex = 0;
            bool staggered = false, profile = false, eventCentroids = false, groupBinsSet = false, readThreadsSet = false;
            bool countsPerIonSet = false, ms1Set = false, schemeSet = false, noDemux = false, centrix = false;
            bool jointCentrix = false;
            var filters = new List<string>();
            var jointSet = new HashSet<string>();   // the joint settings --joint-param named, which defaults leave alone
            var options = new ScanningDemuxOptions();
            // The staggered joint solve's Centrix settings serve --centroid centrix too; the joint solve takes its sigma
            // from --peak-sigma-th.
            var centrixMs2 = options.Centrix;
            double centrixSigmaMs1 = 0, centrixSigmaMs2 = 0;
            for (int i = 0; i < args.Length; i++)
            {
                // Every option but the switches takes a value.
                string option = args[i];
                bool isSwitch = option == @"--raw" || option == @"--unweighted" || option == @"--block-channels" ||
                    option == @"--l1-refit" || option == @"--profile" ||
                    option == @"--joint" || option == @"--joint-relaxed" || option == @"--solve-profile" ||
                    option == @"--joint-keep-active" || option == @"--joint-fitted" || option == @"--joint-profile" ||
                    option == @"--joint-centrix" || option == @"--joint-centrix-fit" || option == @"--ions";
                if (!isSwitch && i + 1 >= args.Length)
                {
                    Console.Error.WriteLine(USAGE);
                    return 1;
                }
                string value = isSwitch ? string.Empty : args[++i];
                switch (option)
                {
                    case @"--in":
                        input = value;
                        break;
                    case @"--out":
                        output = value;
                        break;
                    case @"--kernel":
                        kernelPath = value;
                        break;
                    case @"--scheme":
                        // scanning: SCIEX ZT Scan (needs --kernel); staggered: stepped overlapping windows. Without it
                        // the run must look like a scanning acquisition (DemuxSchemeDetector.DetectScanning). none: no
                        // demultiplexing, the spectra only centroided (--centroid).
                        staggered = value == @"staggered";
                        noDemux = value == @"none";
                        schemeSet = true;
                        break;
                    case @"--layout":
                        options.Layout = ScanningLayout.Parse(value);
                        break;
                    case @"--threads": // Arg literal OK: DemuxTool's own option vocabulary
                        options.Threads = int.Parse(value, CultureInfo.InvariantCulture);
                        break;
                    case @"--ppm":
                        options.Parameters.ChannelTolerancePpm = double.Parse(value, CultureInfo.InvariantCulture);
                        break;
                    case @"--counts-per-ion":
                        // The intensity of one ion; otherwise estimated from the file's MS2 profile spectra.
                        options.CountsPerIon = double.Parse(value, CultureInfo.InvariantCulture);
                        countsPerIonSet = true;
                        break;
                    case @"--min-out":
                        options.JointParameters.MinOutputIons = double.Parse(value, CultureInfo.InvariantCulture);
                        break;
                    case @"--cycles":
                        string[] cycles = value.Split(':');
                        options.FirstCycle = int.Parse(cycles[0], CultureInfo.InvariantCulture);
                        options.LastCycle = int.Parse(cycles[1], CultureInfo.InvariantCulture);
                        break;
                    case @"--mz":
                        string[] range = value.Split(':');
                        options.MinMz = double.Parse(range[0], CultureInfo.InvariantCulture);
                        options.MaxMz = double.Parse(range[1], CultureInfo.InvariantCulture);
                        break;
                    case @"--block-channels":
                        // Each solve takes its signal from a block-wide channel rather than around the peak being divided.
                        options.Parameters.PeakCentered = false;
                        break;
                    case @"--unweighted":
                        options.Parameters.PoissonWeights = false;
                        break;
                    case @"--weighting-passes":
                        // Each staggered solve refitted this many times, with the counting-noise weights of the fit before.
                        options.Parameters.WeightingPasses = Math.Max(1, int.Parse(value, CultureInfo.InvariantCulture));
                        break;
                    case @"--l1-z":
                        // A lasso on each weighted solve of this many noise standard deviations per bin.
                        options.Parameters.L1Z = double.Parse(value, CultureInfo.InvariantCulture);
                        break;
                    case @"--l1-refit":
                        // Each lasso solve refitted without the penalty on the positions it kept.
                        options.Parameters.L1Refit = true;
                        break;
                    case @"--raw":
                        // The selected spectra as acquired, zeros dropped: the control arm.
                        options.Raw = true;
                        break;
                    case @"--profile":
                        // A vendor file read without vendor centroiding, to see what centroiding keeps.
                        profile = true;
                        break;
                    case @"--joint":
                        // Demultiplex and centroid the profile in one solve; reads the profile.
                        options.Joint = true;
                        profile = true;
                        break;
                    case @"--joint-z":
                        options.JointParameters.L1Z = double.Parse(value, CultureInfo.InvariantCulture);
                        break;
                    case @"--joint-relaxed":
                        options.JointParameters.Relaxed = true;
                        break;
                    case @"--merge-ppm":
                        // Neighbouring positions' demultiplexed peaks closer than this are summed into one; for
                        // the joint solve this replaces its sigma rule.
                        options.MergePpm = double.Parse(value, CultureInfo.InvariantCulture);
                        options.JointMergeSigmas = 0;
                        break;
                    case @"--peak-shape":
                        // measured: the joint solve fits MS2 with the TOF peak kernels measured from the file;
                        // gaussian (the default): with the Gaussian of the settings' sigma table.
                        options.MeasuredPeakShape = value == @"measured";
                        break;
                    case @"--ms1":
                        // joint (the default with --joint on a scanning acquisition): MS1 read as profile and centroided
                        // by the joint solve; vendor (the default otherwise, staggered --joint included): the vendor's
                        // centroids from a vendor file, else as read.
                        options.JointMs1 = value == @"joint";
                        ms1Set = true;
                        break;
                    case @"--merge-sigmas":
                        // Joint solve: neighbouring positions' centroids closer than this many TOF peak sigmas merge
                        // (default 2).
                        options.JointMergeSigmas = double.Parse(value, CultureInfo.InvariantCulture);
                        break;
                    case @"--read-threads":
                        // Threads reading a sweep's spectra; a vendor file defaults to 4, any other source to 1.
                        options.ReadThreads = int.Parse(value, CultureInfo.InvariantCulture);
                        readThreadsSet = true;
                        break;
                    case @"--group-bins":
                        // Encoded bins whose output one block owns (each block also solves its context).
                        options.GroupBins = int.Parse(value, CultureInfo.InvariantCulture);
                        groupBinsSet = true;
                        break;
                    case @"--channel-th":
                        // Staggered: fragment channels matched within this many Th on a linear axis (unit resolution).
                        options.Parameters.ChannelToleranceTh = double.Parse(value, CultureInfo.InvariantCulture);
                        break;
                    case @"--min-channel-ions":
                        // The ions a fragment channel needs over its block to be solved rather than split evenly
                        // among its bins.
                        options.Parameters.MinChannelIons = double.Parse(value, CultureInfo.InvariantCulture);
                        break;
                    case @"--min-channel-cells":
                        // The (spectrum, cycle) cells a fragment channel must be seen in to be solved rather than
                        // split evenly among its bins.
                        options.Parameters.MinChannelCells = int.Parse(value, CultureInfo.InvariantCulture);
                        break;
                    case @"--ions":
                        // Ions from each spectrum's fill time and its analyzer's ion response (IonResponse; Thermo ion trap,
                        // Astral, Orbitrap): spectra are combined as rates and written in their own units; each
                        // observation's ions set the Poisson weights and thresholds.
                        options.IonsFromFillTime = true;
                        break;
                    case @"--ion-response":
                        // With --ions: the ion response (alpha) of spectra whose analyzer the file does not name (default 1).
                        options.DefaultIonResponse = double.Parse(value, CultureInfo.InvariantCulture);
                        break;
                    case @"--elution-fwhm":
                        // Staggered: apportion by each channel's elution fitted with peaks of this FWHM (seconds).
                        options.Elution ??= new ElutionDemuxParams();
                        options.Elution.FwhmSeconds = double.Parse(value, CultureInfo.InvariantCulture);
                        break;
                    case @"--filter":
                        // An msconvert filter, in msconvert's syntax, applied in order after the reader's centroiding and
                        // before demultiplexing; with --scheme none, for cutting a slice of a run (the test fixtures).
                        filters.Add(value);
                        break;
                    case @"--remultiplex":
                        // A narrow-window run summed into K-fold staggered windows, written without demultiplexing: the
                        // input of a demultiplexing test whose truth is the narrow run.
                        remultiplex = int.Parse(value, CultureInfo.InvariantCulture);
                        staggered = true;
                        schemeSet = true;
                        break;
                    case @"--joint-profile":
                        // Staggered joint solve: write each bin's apportioned profile, for another centroider.
                        options.JointCentroid = false;
                        break;
                    case @"--joint-centrix":
                        // ZT Scan joint solve: split the measured profile among the source positions by the fit and
                        // centroid each position's share with Centrix on the TOF grid, instead of the fit's own centroids.
                        jointCentrix = true;
                        break;
                    case @"--joint-centrix-fit":
                        // ZT Scan joint solve: centroid each source position's fitted profile with Centrix on the TOF
                        // grid, in place of the fit's own centroids.
                        jointCentrix = true;
                        options.JointCentrixFitted = true;
                        break;
                    case @"--joint-fitted":
                        // Staggered joint solve: write the fitted peaks themselves instead of apportioning the measured profile.
                        options.JointApportion = false;
                        break;
                    case @"--peak-sigma-th":
                        // Staggered joint solve on an ion trap's linear grid: the profile peak's sigma, in Th.
                        options.LinearPeakSigmaTh = double.Parse(value, CultureInfo.InvariantCulture);
                        break;
                    case @"--thin":
                        // Staggered, for measuring how sampling matters: keep only every N-th cycle's MS2 spectra.
                        options.ThinCycles = int.Parse(value, CultureInfo.InvariantCulture);
                        break;
                    case @"--elution-param":
                        // Any scalar setting of the elution fit by its property name, for tuning.
                        options.Elution ??= new ElutionDemuxParams();
                        if (!SetParameter(options.Elution, value))
                        {
                            Console.Error.WriteLine(@"Unknown elution setting: {0}", value);
                            return 1;
                        }
                        break;
                    case @"--joint-param":
                        // Any scalar setting of the joint solve by its property name, for tuning; a table of numbers
                        // (PeakSigmaSamples, MergeSigmaSamples) as comma-separated values.
                        if (!SetParameter(options.JointParameters, value))
                        {
                            Console.Error.WriteLine(@"Unknown joint setting: {0}", value);
                            return 1;
                        }
                        jointSet.Add(value.Substring(0, value.IndexOf('=')));
                        break;
                    case @"--joint-keep-active":
                        // Keep coefficients that reach zero in the active set for the rest of the round.
                        options.JointParameters.PruneActive = false;
                        break;
                    case @"--solve-profile":
                        // Where the joint solve's time goes, summed over threads, logged at the end.
                        JointDemuxProfile.Enabled = true;
                        break;
                    case @"--centroid": // Arg literal OK: DemuxTool's own option vocabulary
                        // events: the profile centroided keeping every single ion event; vendor: the
                        // vendor library's centroids (the default for a vendor file); centrix: the profile
                        // read, and the output spectra centroided by the Centrix lasso (a linear ion trap's).
                        eventCentroids = value == @"events";
                        centrix = value == @"centrix";
                        if (centrix)
                            profile = true;
                        break;
                    case @"--centrix-sigma":
                        // Centrix: the MS2 profile peak's sigma, in Th (default: from the input, CentrixCalibration).
                        centrixSigmaMs2 = double.Parse(value, CultureInfo.InvariantCulture);
                        break;
                    case @"--centrix-sigma-ms1": // Arg literal OK: DemuxTool's own option vocabulary
                        // Centrix: the MS1 profile peak's sigma, in Th (default: from the input, CentrixCalibration).
                        centrixSigmaMs1 = double.Parse(value, CultureInfo.InvariantCulture);
                        break;
                    case @"--centrix-param":
                        // Any scalar setting of Centrix by its property name, for tuning, but the sigma and the grid
                        // spacing, which are set per MS level from their options or the data.
                        if (value.StartsWith(@"SigmaTh=", StringComparison.Ordinal) ||
                            value.StartsWith(@"GridSpacingTh=", StringComparison.Ordinal))
                        {
                            Console.Error.WriteLine(@"Set the Centrix sigma with --centrix-sigma, --centrix-sigma-ms1 or --peak-sigma-th; the grid spacing comes from the data: {0}", value); // Arg literal OK: DemuxTool's own option vocabulary
                            return 1;
                        }
                        if (!SetParameter(centrixMs2, value))
                        {
                            Console.Error.WriteLine(@"Unknown Centrix setting: {0}", value);
                            return 1;
                        }
                        break;
                    default:
                        Console.Error.WriteLine(USAGE);
                        return 1;
                }
            }
            // A scanning acquisition (ZT Scan) is always demultiplexed and centroided in one solve on its profile.
            if (!staggered && !noDemux && !options.Raw)
            {
                if (eventCentroids)
                {
                    Console.Error.WriteLine(@"--centroid events needs --raw or --scheme none: a scanning acquisition is demultiplexed on its profile."); // Arg literal OK: DemuxTool's own option vocabulary
                    return 1;
                }
                options.Joint = true;
                profile = true;
            }
            // The joint solve's cost grows with the positions it solves, context included, and each position
            // is local: larger blocks solve less context per bin kept (48 bins keep 48 of 68 positions, 16
            // keep 16 of 36) and leave fewer block edges.
            if (options.Joint && !groupBinsSet)
                options.GroupBins = staggered ? 16 : 48;
            // On the ZT Scan slice MS1 centroided by the joint solve found 3-7% more peptides than the vendor's
            // centroids (DIA-NN's tolerance pinned), at a CV 0.002-0.003 worse.
            if (options.Joint && !ms1Set)
                options.JointMs1 = !staggered;
            // Staggered, where the fit splits the measured profile, the solve's staggered settings; not where the fit's
            // own centroids are written (--joint-fitted), which they were not measured on.
            if (options.Joint && staggered && options.JointApportion)
                options.JointParameters.UseStaggeredDefaults(jointSet.Contains);
            // Scanning (ZT Scan), a Gaussian 1.3 times the measured MS2 peak width: the measured width splits single
            // ions into two centroids, and 1.3 found about 1% more precursors on three runs with 27% fewer centroids.
            if (options.Joint && !staggered)
                options.JointParameters.UseScanningDefaults(jointSet.Contains);
            // A scanning acquisition keeps the fit's own centroids unless asked to split and centroid with Centrix,
            // until that is shown to do better on the slice.
            if (!staggered)
                options.JointApportion = jointCentrix;
            if (staggered && options.JointMs1)
            {
                // The staggered plan passes MS1 through; --centroid centrix centroids it.
                Console.Error.WriteLine(@"--ms1 joint applies to a scanning acquisition; for staggered MS1 use --centroid centrix."); // Arg literal OK: DemuxTool's own option vocabulary
                return 1;
            }
            // A vendor reader serves concurrent requests, and decoding and centroiding its spectra is the slowest
            // step of a run read serially (about 2.6 s a sweep for a ZT Scan .wiff2).
            if (!readThreadsSet && input != null && SpectrumList_PeakPicker.SupportsVendorPeakPicking(input))
                options.ReadThreads = 4;
            if (input == null || output == null || (kernelPath == null && !staggered && !noDemux))
            {
                Console.Error.WriteLine(USAGE);
                return 1;
            }

            var stopwatch = Stopwatch.StartNew();
            var kernel = staggered || noDemux ? null : ScanningKernel.Load(kernelPath);
            if (kernel != null)
                Console.WriteLine(@"Kernel: {0}", kernel.Descriptor);
            Console.WriteLine(@"Layout: {0}{1}", staggered ? @"staggered bins" : options.Raw ? @"raw" : options.Layout.Name,
                options.Parameters.PoissonWeights ? string.Empty : @", unweighted");
            Console.WriteLine(@"Solve: {0}", options.Joint
                ? JointSolveSettings(options.JointParameters)
                : SolveSettings(options.Parameters));
            if (staggered)
            {
                Console.WriteLine(@"Staggered: {0}; channels {1}; ions {2}", options.Elution != null
                        ? @"elution fit, " + options.Elution.Descriptor
                        : @"interpolated windows",
                    options.Parameters.ChannelToleranceTh > 0
                        ? options.Parameters.ChannelToleranceTh.ToString(CultureInfo.InvariantCulture) + @" Th"
                        : options.Parameters.ChannelTolerancePpm.ToString(CultureInfo.InvariantCulture) + @" ppm",
                    options.IonsFromFillTime
                        ? @"intensity x fill time / the analyzer's ion response"
                        : @"intensity / " + options.CountsPerIon.ToString(CultureInfo.InvariantCulture));
            }

            // pwiz-sharp's default reader list holds only the open formats; vendor readers are
            // appended, as Osprey's own reader does on load.
            ReaderList.AdditionalReaders.Add(new Pwiz.Vendor.Sciex.Reader_Sciex());
            ReaderList.AdditionalReaders.Add(new Pwiz.Vendor.Thermo.Reader_Thermo());
            // Disposed on the way out, which closes the input: a caller in this process may read or delete it next.
            using var msd = new MSData();
            ReaderList.Default.Read(input, msd);
            // As msconvert does: each source file that is at hand is identified by its checksum.
            MSDataFile.CalculateSha1Checksums(msd);
            var provenance = new MzmlProvenance(msd, args);
            var spectra = msd.Run.SpectrumList;
            Console.WriteLine(@"Opened {0} spectra in {1:F0} s", spectra.Count, stopwatch.Elapsed.TotalSeconds);
            if (!countsPerIonSet && !noDemux)
            {
                // SCIEX reports rates, so an ion's worth of counts depends on the accumulation time: taken from the
                // file's own profile MS2 spectra, whose lowest levels are whole numbers of ions. The same in every
                // MS2 spectrum of a run; a centroided file has no such levels and keeps the default.
                double q = MS2CountsPerIon(spectra, out double fit, out int used);
                if (fit >= IonCalibration.MIN_FIT)
                {
                    options.CountsPerIon = q;
                    Console.WriteLine(@"Counts per ion (MS2): {0:F3}, from the lowest levels of {1} spectra (fit {2:F2})", q, used, fit);
                }
                else
                {
                    Console.WriteLine(@"Counts per ion (MS2): {0} by default; the spectra are centroided or have no single-ion levels (fit {1:F2})",
                        options.CountsPerIon, fit);
                }
            }
            if (eventCentroids)
            {
                // MS2 from the profile as acquired, each run of adjacent points one peak. MS1 keeps the
                // vendor's centroids: dense survey scans need a peak model, which this grouping lacks.
                double step = Ms2SamplingStep(spectra);
                if (SpectrumList_PeakPicker.SupportsVendorPeakPicking(input))
                    spectra = new SpectrumList_PeakPicker(spectra, null, true, @"1");
                var events = new SpectrumList_PeakPicker(spectra, new EventPeakDetector(step), false, @"2-");
                provenance.Claim(events);
                spectra = events;
                Console.WriteLine(@"Event centroiding (MS2; MS1 vendor): {0}", input);
            }
            else if (options.Joint && options.JointMs1)
            {
                Console.WriteLine(@"MS1 and MS2 as profile, both centroided by the joint solve: {0}", input);
            }
            else if (options.Joint && centrix)
            {
                // The joint solve centroids MS2 itself, from the profile; MS1 passes through as profile for Centrix to
                // centroid as the output is written.
                Console.WriteLine(@"MS1 as profile, centroided by Centrix; MS2 profile for the joint solve: {0}", input);
            }
            else if (options.Joint && SpectrumList_PeakPicker.SupportsVendorPeakPicking(input))
            {
                // The joint solve centroids MS2 itself, from the profile; MS1 passes through, so it takes the
                // vendor's centroids.
                spectra = new SpectrumList_PeakPicker(spectra, null, true, @"1");
                Console.WriteLine(@"Vendor centroiding (MS1; MS2 profile for the joint solve): {0}", input);
            }
            else if (options.Joint)
            {
                Console.WriteLine(@"Warning: MS1 passes through as read (profile, for profile input); only a vendor file is centroided.");
            }
            else if (!profile && options.JointMs1 && SpectrumList_PeakPicker.SupportsVendorPeakPicking(input))
            {
                // As acquired (--raw), on the vendor's MS2 centroids, MS1 centroided by the joint solve.
                spectra = new SpectrumList_PeakPicker(spectra, null, true, @"2-");
                Console.WriteLine(@"Vendor centroiding (MS2; MS1 profile for the joint solve): {0}", input);
            }
            else if (!profile && SpectrumList_PeakPicker.SupportsVendorPeakPicking(input))
            {
                // A vendor file (.wiff2) is read directly, centroided by the vendor library as
                // msconvert's "peakPicking vendor msLevel=1-" does; with no fallback detector a
                // reader that cannot centroid fails rather than handing profile data on.
                spectra = new SpectrumList_PeakPicker(spectra, null, true, @"1-");
                Console.WriteLine(@"Vendor centroiding: {0}", input);
            }
            if (filters.Count > 0)
            {
                spectra = SpectrumListFactory.Wrap(spectra, filters, msd);
                Console.WriteLine(@"Filters: {0}", string.Join(@"; ", filters));
            }
            if (!schemeSet)
            {
                var detection = DemuxSchemeDetector.DetectScanning(new PwizDemuxSource(spectra));
                Console.WriteLine(@"Scheme: {0}; {1} cycles, {2} bins of {3:F3} Th a sweep, a strong peak kept in {4} following bins",
                    detection.IsScanning ? @"scanning" : @"not scanning", detection.Cycles, detection.BinsPerCycle,
                    detection.BinWidth, detection.Persistence);
                if (!detection.IsScanning)
                {
                    Console.Error.WriteLine(@"{0} does not look like a scanning-quadrupole acquisition. Use --scheme staggered for " +
                        @"stepped overlapping windows, or --scheme scanning to demultiplex it as a scan anyway.", input);
                    return 1;
                }
            }
            ScanningDemuxSpectrumList scanning = null;
            StaggeredDemuxSpectrumList stepped = null;
            if (remultiplex > 1)
            {
                msd.Run.SpectrumList = new RemultiplexSpectrumList(spectra, remultiplex, provenance, Console.Out);
                WriteMzml(msd, output, provenance);
                Console.WriteLine(@"Wrote {0} in {1:F0} s", output, stopwatch.Elapsed.TotalSeconds);
                return 0;
            }
            if (noDemux)
            {
                // A slice keeps no chromatograms: the whole run's TIC and base peak traces outweigh it.
                if (filters.Count > 0)
                    msd.Run.ChromatogramList = null;
                msd.Run.SpectrumList = centrix
                    ? CentrixCentroided(spectra, spectra, centrixMs2, centrixSigmaMs1, centrixSigmaMs2, provenance)
                    : spectra;
                WriteMzml(msd, output, provenance);
                Console.WriteLine(@"Wrote {0} in {1:F0} s", output, stopwatch.Elapsed.TotalSeconds);
                return 0;
            }
            if (staggered)
            {
                stepped = new StaggeredDemuxSpectrumList(spectra, options, provenance, Console.Out);
                msd.Run.SpectrumList = stepped;
                Console.WriteLine(@"Indexed in {0:F0} s; writing {1} spectra", stopwatch.Elapsed.TotalSeconds, stepped.Count);
            }
            else
            {
                scanning = new ScanningDemuxSpectrumList(spectra, kernel, options, provenance, Console.Out);
                msd.Run.SpectrumList = scanning;
                Console.WriteLine(@"Indexed {0} sweeps in {1:F0} s; writing sweeps {2}-{3}, {4} spectra",
                    scanning.CycleCount, stopwatch.Elapsed.TotalSeconds, scanning.FirstCycle, scanning.LastCycle,
                    scanning.Count);
            }
            // The demultiplexed profile centroided as it is written.
            if (centrix)
            {
                msd.Run.SpectrumList = CentrixCentroided(msd.Run.SpectrumList, spectra, centrixMs2, centrixSigmaMs1, centrixSigmaMs2,
                    provenance);
            }

            var writing = Stopwatch.StartNew();
            WriteMzml(msd, output, provenance);
            double writeSeconds = writing.Elapsed.TotalSeconds;

            long channels = stepped?.Channels ?? scanning.Channels;
            long solved = stepped?.ChannelsSolved ?? scanning.ChannelsSolved;
            double ionsIn = stepped?.IonsIn ?? scanning.IonsIn;
            double passed = stepped?.IonsPassedThrough ?? scanning.IonsPassedThrough;
            Console.WriteLine(@"Wrote {0} in {1:F0} s: {2:N0} channels, {3:N0} solved; {4:P2} of {5:E3} ions passed through",
                output, stopwatch.Elapsed.TotalSeconds, channels, solved, passed / Math.Max(ionsIn, 1e-30), ionsIn);
            if (stepped != null && options.Elution != null)
            {
                Console.WriteLine(@"Elution fit: {0:P2} of the ions unexplained ({1})", stepped.IonsUnexplained / Math.Max(ionsIn, 1e-30),
                    options.Elution.ShareUnexplained ? @"shared equally among their spectrum's bins" : @"dropped");
            }
            if (JointDemuxProfile.Enabled && stepped != null)
            {
                // The rest is the output's wrappers (Centrix on MS1) and the writer's encoding and file.
                Console.WriteLine(@"writing: {0:F1} s; reading each output's acquired spectrum {1:F1} s, its peaks {2:F1} s " +
                    @"(the batches' solves waited for and laid out included), the rest {3:F1} s",
                    writeSeconds, stepped.SourceSeconds, stepped.PeaksSeconds,
                    writeSeconds - stepped.SourceSeconds - stepped.PeaksSeconds);
            }
            if (JointDemuxProfile.Enabled && scanning != null)
            {
                // The rest is the layout spectra's headers and the writer's encoding and file.
                Console.WriteLine(@"writing: {0:F1} s; reading MS1 spectra {1:F1} s, centroiding them {2:F1} s, the layout " +
                    @"spectra's peaks {3:F1} s (the batches read, their solves waited for and laid out included), the rest {4:F1} s",
                    writeSeconds, scanning.SurveySeconds, scanning.CentroidSeconds, scanning.PeaksSeconds,
                    writeSeconds - scanning.SurveySeconds - scanning.CentroidSeconds - scanning.PeaksSeconds);
            }
            if (JointDemuxProfile.Enabled)
            {
                Console.WriteLine(@"garbage collection: {0} gen 0, {1} gen 1, {2} gen 2 collections, {3:F1} s paused",
                    GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalPauseDuration().TotalSeconds);
                Console.WriteLine(JointDemuxProfile.Summary());
                Console.WriteLine(JointDemuxProfile.StageSummary());
                Console.WriteLine(JointDemuxProfile.PassSummary());
            }
            return 0;
        }

        /// <summary>
        /// The counts per ion of the source's MS2 spectra, estimated from the lowest levels of up to 50 of them from
        /// the middle of the run on, read as they come from the source (profile for a vendor file). NaN, with a fit
        /// of 0, for centroided spectra.
        /// </summary>
        private static double MS2CountsPerIon(ISpectrumList spectra, out double fit, out int used)
        {
            var intensities = new List<double>();
            used = 0;
            fit = 0;
            for (int i = spectra.Count / 2; i < spectra.Count && used < 50; i++)
            {
                var spectrum = spectra.GetSpectrum(i, true);
                if (spectrum.Params.CvParamValueOrDefault(CVID.MS_ms_level, 0) != 2)
                    continue;
                // Centroids are no sums of single-ion events: SCIEX's have quantized low levels of their own
                // (102.75 on the ZT Scan data), which are not an ion.
                if (spectrum.Params.HasCVParam(CVID.MS_centroid_spectrum))
                    return double.NaN;
                var values = spectrum.GetIntensityArray();
                if (values == null)
                    continue;
                intensities.AddRange(values.Data);
                used++;
            }
            return IonCalibration.CountsPerIon(intensities, out fit);
        }

        /// <summary>
        /// The digitizer's step in sqrt(m/z), from the densest of up to 50 profile MS2 spectra from the middle of the run
        /// on; NaN when none has enough points to show it.
        /// </summary>
        private static double Ms2SamplingStep(ISpectrumList spectra)
        {
            const int minPoints = 100;
            int used = 0, points = minPoints - 1;
            double step = double.NaN;
            for (int i = spectra.Count / 2; i < spectra.Count && used < 50; i++)
            {
                var spectrum = spectra.GetSpectrum(i, true);
                if (spectrum.Params.CvParamValueOrDefault(CVID.MS_ms_level, 0) != 2 || spectrum.Params.HasCVParam(CVID.MS_centroid_spectrum))
                    continue;
                used++;
                var mz = spectrum.GetMZArray()?.Data;
                if (mz == null || mz.Count <= points)
                    continue;
                points = mz.Count;
                step = EventCentroider.SamplingStep(mz);
            }
            return step;
        }

        /// <summary>
        /// The spectra's profiles centroided by Centrix with the settings, MS1 and MS2 each with its own peak sigma, as a
        /// linear ion trap scans them at their own rates. A sigma not given (0) is measured from the source's profile
        /// spectra, sampled across the run before any demultiplexing (<see cref="CentrixCalibration"/>).
        /// </summary>
        private static ISpectrumList CentrixCentroided(ISpectrumList spectra, ISpectrumList source, CentrixParams settings,
            double sigmaMs1, double sigmaMs2, MzmlProvenance provenance)
        {
            // Sampled for the points' spacing too, which a sparse spectrum does not show, so also with both sigmas given.
            var calibrator = new CentrixSigmaCalibrator();
            calibrator.Sample(source.Count, true, true, i =>
            {
                var spectrum = source.GetSpectrum(i, true);
                int level = spectrum.Params.CvParamValueOrDefault(CVID.MS_ms_level, 0);
                var mz = spectrum.GetMZArray()?.Data;
                var intensity = spectrum.GetIntensityArray()?.Data;
                if (level >= 1 && !spectrum.Params.HasCVParam(CVID.MS_centroid_spectrum) && mz != null && intensity != null)
                    calibrator.Add(level, mz, intensity);
            });
            for (int level = 1; level <= 2; level++)
            {
                if (!((level == 1 ? sigmaMs1 : sigmaMs2) > 0))
                    Console.WriteLine(@"Centrix MS{0} peak sigma: {1}", level, calibrator.Describe(level));
            }
            if (!(sigmaMs1 > 0))
                sigmaMs1 = calibrator.Sigma(1);
            if (!(sigmaMs2 > 0))
                sigmaMs2 = calibrator.Sigma(2);
            var ms1 = settings.Copy();
            ms1.SigmaTh = sigmaMs1;
            ms1.RunSpacingTh = calibrator.Spacing(1);
            var ms2 = settings.Copy();
            ms2.SigmaTh = sigmaMs2;
            ms2.RunSpacingTh = calibrator.Spacing(2);
            Console.WriteLine(@"Centrix centroiding: sigma {0:F3} Th MS1, {1:F3} Th MS2", sigmaMs1, sigmaMs2);
            var pickedMs1 = new SpectrumList_PeakPicker(spectra, new CentrixPeakDetector(ms1), false, @"1");
            provenance.Claim(pickedMs1, new UserParam(@"ms level", @"1"), SigmaSetting(sigmaMs1));
            var pickedMs2 = new SpectrumList_PeakPicker(pickedMs1, new CentrixPeakDetector(ms2), false, @"2-");
            provenance.Claim(pickedMs2, new UserParam(@"ms level", @"2-"), SigmaSetting(sigmaMs2));
            return pickedMs2;
        }

        /// <summary>A Centrix peak sigma as a setting of its data processing method: measured from the run when not given.</summary>
        private static UserParam SigmaSetting(double sigma)
        {
            return new UserParam(@"peak sigma", sigma.ToString(@"R", CultureInfo.InvariantCulture), @"xsd:double", CVID.MS_m_z);
        }

        /// <summary>
        /// Writes the mzML, with the record of what this program did to it (<see cref="MzmlProvenance.Finish"/>), through
        /// a partial file, so an interrupted run leaves no output that looks finished.
        /// </summary>
        private static void WriteMzml(MSData msd, string output, MzmlProvenance provenance)
        {
            provenance.Finish(msd);
            var config = new WriteConfig { Format = WriteFormat.Mzml };
            config.EncoderConfig.Precision = BinaryPrecision.Bits32;
            config.EncoderConfig.PrecisionOverrides[CVID.MS_m_z_array] = BinaryPrecision.Bits64;
            config.EncoderConfig.PrecisionOverrides[CVID.MS_time_array] = BinaryPrecision.Bits64;
            config.EncoderConfig.Compression = BinaryCompression.Zlib;
            string partial = output + @".partial";
            MSDataFile.Write(msd, partial, config);
            File.Move(partial, output, true);
        }

        /// <summary>Sets a scalar property of a solve's settings from Name=Value.</summary>
        private static bool SetParameter(object parameters, string assignment)
        {
            int equals = assignment.IndexOf('=');
            if (equals <= 0)
                return false;
            var property = parameters.GetType().GetProperty(assignment.Substring(0, equals));
            if (property == null || !property.CanWrite)
                return false;
            string text = assignment.Substring(equals + 1);
            if (property.PropertyType == typeof(double[]))
                property.SetValue(parameters, text.Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray());
            else if (property.PropertyType.IsArray)
                return false;
            else if (property.PropertyType.IsEnum)
                property.SetValue(parameters, Enum.Parse(property.PropertyType, text));
            else
                property.SetValue(parameters, Convert.ChangeType(text, property.PropertyType, CultureInfo.InvariantCulture));
            Console.WriteLine(@"Setting: {0}", assignment);
            return true;
        }

        /// <summary>The solve's settings, so each run's log records what produced its file.</summary>
        private static string SolveSettings(ScanningDemuxParams parameters)
        {
            var settings = parameters.PeakCentered ? @"per peak" : @"per channel";
            if (parameters.WeightingPasses > 1)
                settings += string.Format(CultureInfo.InvariantCulture, @", {0} weighting passes", parameters.WeightingPasses);
            if (parameters.L1Z > 0)
            {
                settings += string.Format(CultureInfo.InvariantCulture, @", L1 z {0}{1}", parameters.L1Z,
                    parameters.L1Refit ? @", refit" : string.Empty);
            }
            return settings;
        }

        /// <summary>
        /// The joint solve's settings, so each run's log records what produced its file: only those that take effect, as
        /// the solve decides (<see cref="JointDemuxParams.RefitsRelaxed"/>, <see cref="JointDemuxParams.FirstDescentTolerance"/>).
        /// </summary>
        private static string JointSolveSettings(JointDemuxParams parameters)
        {
            var settings = string.Format(CultureInfo.InvariantCulture, @"joint profile demux and centroiding, L1 z {0}{1}, min-out {2}",
                parameters.L1Z, parameters.RefitsRelaxed ? @", relaxed" : string.Empty, parameters.MinOutputIons);
            if (parameters.WarmStart)
                settings += @", warm start";
            if (parameters.FirstDescentTolerance > parameters.RelativeTolerance)
                settings += string.Format(CultureInfo.InvariantCulture, @", first descent to {0}", parameters.FirstDescentTolerance);
            if (parameters.GrowRelativeTolerance > 0)
                settings += string.Format(CultureInfo.InvariantCulture, @", growth to {0}", parameters.GrowRelativeTolerance);
            return settings;
        }
    }
}
