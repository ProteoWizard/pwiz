using Pwiz.Data.Common.Cv;
using Pwiz.Data.Common.Params;
using Pwiz.Data.MsData.Instruments;
using Pwiz.Data.MsData.Processing;
using Pwiz.Data.MsData.Spectra;
using Pwiz.Util.Misc;

#pragma warning disable CA1707

namespace Pwiz.Vendor.Sciex;

/// <summary>
/// <see cref="ISpectrumList"/> for both <c>.wiff</c> and <c>.wiff2</c> files. C# port of pwiz
/// cpp <c>SpectrumList_ABI</c>: walks (experiment, cycle) pairs in the selected sample,
/// drops empty cycles by checking BPC (or TIC when BPC isn't available), and emits one mzML
/// spectrum per surviving cycle, sorted by RT across all experiments. Works against the
/// <see cref="AbstractWiffFile"/> abstraction so a single code path covers both SDKs.
/// </summary>
public sealed class SpectrumList_Sciex : SpectrumListBase, IVendorCentroidingSpectrumList,
    IIonMobilitySpectrumList, IWatersSonarSpectrumList
{
    private readonly AbstractWiffFile _wiff;
    private readonly bool _ownsWiff;
    private readonly InstrumentConfiguration? _defaultIc;
    private readonly bool _simAsSpectra;
    private readonly bool _srmAsSpectra;
    private readonly bool _ignoreZeroIntensityPoints;
    private readonly bool _acceptZeroLengthSpectra;
    private readonly bool _verifyNonEmptySpectra;
    private readonly bool _reportSonarBins;
    private readonly List<IndexEntry> _index = new();

    // ZT Scan bins in sweep order when combined mode is on, else empty. See CombinedZtScan.
    private readonly List<ZtBin> _ztBins = new();
    private readonly object _cycleLock = new();

    /// <summary>One Q1 position of a ZT Scan sweep: its experiment and isolation window.</summary>
    private sealed record ZtBin(int ExperimentIndex, int BinIndex, double Low, double High)
    {
        public double Center => (Low + High) / 2;
    }

    /// <summary>DataProcessing emitted as the document's <c>defaultDataProcessingRef</c>.</summary>
    public DataProcessing? Dp { get; set; }

    /// <inheritdoc/>
    public override DataProcessing? DataProcessing => Dp;

    /// <summary>Wraps <paramref name="wiff"/>; <paramref name="ownsWiff"/> selects whether
    /// disposing the list disposes the wiff. <paramref name="ignoreZeroIntensityPoints"/> is
    /// cpp <c>Reader::Config::ignoreZeroIntensityPoints</c> (msconvert
    /// <c>--ignoreMissingZeroSamples</c>): when set, the SDK is asked NOT to synthesize the
    /// flanking zero samples around profile peaks. <paramref name="acceptZeroLengthSpectra"/>
    /// is cpp <c>Reader::Config::acceptZeroLengthSpectra</c> (msconvert
    /// <c>--acceptZeroLengthSpectra</c>): when set, the index is built from the TIC without
    /// probing each cycle for content, so empty cycles survive into the output.
    /// <paramref name="verifyNonEmptySpectra"/> is
    /// <c>ReaderConfig.VerifyNonEmptySpectraAtIndex</c> - cpp's per-cycle read, which is optional
    /// here because of its cost. <paramref name="combineIonMobilitySpectra"/> turns on
    /// <see cref="CombinedZtScan"/>, and <paramref name="reportSonarBins"/> picks what its third
    /// array holds.</summary>
    public SpectrumList_Sciex(AbstractWiffFile wiff, bool ownsWiff,
        InstrumentConfiguration? defaultInstrumentConfiguration,
        bool simAsSpectra, bool srmAsSpectra, bool ignoreZeroIntensityPoints = false,
        bool acceptZeroLengthSpectra = false, bool verifyNonEmptySpectra = false,
        bool combineIonMobilitySpectra = false, bool reportSonarBins = false)
    {
        ArgumentNullException.ThrowIfNull(wiff);
        _wiff = wiff;
        _ownsWiff = ownsWiff;
        _defaultIc = defaultInstrumentConfiguration;
        _simAsSpectra = simAsSpectra;
        _srmAsSpectra = srmAsSpectra;
        _ignoreZeroIntensityPoints = ignoreZeroIntensityPoints;
        _acceptZeroLengthSpectra = acceptZeroLengthSpectra;
        _verifyNonEmptySpectra = verifyNonEmptySpectra;
        _reportSonarBins = reportSonarBins;
        if (combineIonMobilitySpectra)
        {
            FindZtScanBins();
            // reportSonarBins is Skyline asking for SONAR-style bin numbers, which it can filter on
            // by binary search over separate bin spectra; anyone else gets the combined spectra.
            _ztBinSpectra = _ztBins.Count > 0 && reportSonarBins;
        }
        CreateIndex();
    }

    private enum EntryKind
    {
        Spectrum,       // one experiment's spectrum in one cycle
        CombinedSweep,  // a whole ZT Scan sweep; ExperimentIndex is its first bin's
        SweepBin,       // one bin of a ZT Scan sweep, presented as SONAR-style IM data
    }

    private sealed class IndexEntry : SpectrumIdentity
    {
        public int ExperimentIndex;
        public int Cycle;            // 1-based cycle within experiment
        public WiffExperimentType ExperimentType;
        public int MsLevel;
        public EntryKind Kind;
    }

    // True when a ZT Scan sweep's bins stay separate spectra, but grouped like uncombined Waters
    // SONAR: each at its cycle's time, with the whole sweep as its precursor and its bin number as
    // its ion mobility, so a caller can binary-search a cycle's bins by bin number. Peaks are read a
    // whole cycle at a time and served from _cycleCache.
    private readonly bool _ztBinSpectra;
    private (int Cycle, bool AddZeros, bool Centroid, Dictionary<int, BinPeaks> Bins)? _cycleCache;

    /// <summary>
    /// True when each cycle's ZT Scan sweep is one spectrum: every Q1 bin's peaks concatenated, in
    /// sweep order, with a third and fourth array giving each peak's quadrupole position - the
    /// bin's isolation window as <c>scanning quadrupole position lower/upper bound m/z</c> arrays,
    /// or, with reportSonarBins, the bin number in the lower-bound array as Waters SONAR reports
    /// it. Callers map a precursor m/z to the bins that transmit it with
    /// <see cref="SonarMzToBinRange"/>, which is how Skyline extracts from SONAR data. Needs a
    /// method-level isolation window on every bin (wiff2 only); otherwise the bins stay separate
    /// spectra. A cycle's bins are read together, several SDK requests at once.
    /// </summary>
    public bool CombinedZtScan => _ztBins.Count > 0 && !_ztBinSpectra;

    private void FindZtScanBins()
    {
        var bins = new List<ZtBin>();
        for (int e = 0; e < _wiff.ExperimentCount; e++)
        {
            var exp = _wiff.GetExperiment(e);
            if (exp.ZtScan is not { } zt)
                continue;
            if (exp.IsolationBounds is not var (low, high))
                return;
            bins.Add(new ZtBin(e, zt.BinIndex, low, high));
        }
        if (bins.Count == 0)
            return;
        bins.Sort((a, b) => a.BinIndex.CompareTo(b.BinIndex));
        _ztBins.AddRange(bins);
    }

    /// <summary>One bin's peaks in one cycle.</summary>
    private sealed record BinPeaks(int ExperimentIndex, double[] XValues, double[] YValues);

    /// <summary>
    /// Every bin's peaks for <paramref name="cycle1Based"/>, in sweep order, with the bins' read
    /// requests made several at a time: each is independent, and decoding dominates them.
    /// </summary>
    private List<BinPeaks> ReadCycleBins(int cycle1Based, bool addZeros, bool centroid)
    {
        var results = new BinPeaks?[_ztBins.Count];
        Parallel.For(0, _ztBins.Count, new ParallelOptions { MaxDegreeOfParallelism = PublicReadParallelism }, b =>
        {
            var bin = _ztBins[b];
            if (_wiff.GetExperiment(bin.ExperimentIndex).GetSpectrum(cycle1Based, addZeros, centroid) is { } spectrum)
                results[b] = new BinPeaks(bin.ExperimentIndex, spectrum.XValues, spectrum.YValues);
        });
        return results.OfType<BinPeaks>().ToList();
    }

    /// <summary>What <see cref="CreateIndex"/> needs from one experiment.</summary>
    private sealed record ExperimentIndexData(AbstractWiffExperiment Experiment, WiffExperimentType Type, int MsLevel,
        double[] Times, double[] Intensities, bool[]? HasPrecursorInfo);

    /// <summary>Experiment <paramref name="e"/>'s index data, or null when it is not indexed.</summary>
    private ExperimentIndexData? GetExperimentIndexData(int e)
    {
        AbstractWiffExperiment exp;
        try { exp = _wiff.GetExperiment(e); }
        catch { return null; }

        var expType = exp.ExperimentType;
        int msLevel = exp.GetMsLevelForCycle(1);

        if (expType == WiffExperimentType.MRM && !_srmAsSpectra) return null;
        if (expType == WiffExperimentType.SIM && !_simAsSpectra) return null;

        double[] times, intensities;
        if (_acceptZeroLengthSpectra)
        {
            // cpp SpectrumList_ABI.cpp:298-306: the flag's whole point is to skip the
            // expensive per-cycle emptiness probe, so the index is built off the TIC alone
            // (never the BPC, which some SDK paths compute by scanning the spectra).
            (times, intensities) = exp.GetTic();
        }
        else
        {
            (times, intensities) = exp.GetBpc();
            if (times.Length == 0) (times, intensities) = exp.GetTic();
        }

        // The precursor check in CreateIndex, for every cycle at once where the reader can answer
        // without reading spectra (wiff2); otherwise one spectrum read per cycle.
        bool[]? hasPrecursorInfo = _acceptZeroLengthSpectra && expType == WiffExperimentType.Product
            ? exp.GetHasPrecursorInfoByCycle()
            : null;
        return new ExperimentIndexData(exp, expType, msLevel, times, intensities, hasPrecursorInfo);
    }

    // Concurrent SDK requests: enough to overlap the decoding without crowding out the caller.
    private static readonly int PublicReadParallelism = Math.Clamp(Environment.ProcessorCount, 1, 8);

    /// <inheritdoc/>
    public override int Count => _index.Count;

    /// <inheritdoc/>
    public override SpectrumIdentity SpectrumIdentity(int index) => _index[index];

    private void CreateIndex()
    {
        // Mirrors cpp SpectrumList_ABI::createIndex: walk each experiment, drop empty cycles by
        // checking BPC (fall back to TIC) intensity > 0, then sort survivors by RT across all
        // experiments. Native id includes period/cycle/experiment in the cpp order.
        var sortedByTime = new SortedDictionary<double, List<(int Experiment, int Cycle, WiffExperimentType Type, int MsLevel, EntryKind Kind)>>();

        // cpp SpectrumList_ABI.cpp:283 — the acceptZeroLengthSpectra branch keeps every wiff1
        // TIC cycle regardless of intensity, but still drops zero-intensity cycles on wiff2.
        bool isWiff2 = _wiff.WiffPath.EndsWith(".wiff2", StringComparison.OrdinalIgnoreCase);

        var combinedBins = _ztBins.Select(b => b.ExperimentIndex).ToHashSet();

        // On wiff2 each experiment's index data is a few independent SDK requests, the first of
        // which loads that experiment's scan records unless they were preloaded (~240 ms apiece on
        // a 430-experiment ZT Scan file), so the experiments are fetched in parallel. Legacy .wiff
        // stays one experiment at a time.
        var prefetched = new ExperimentIndexData?[_wiff.ExperimentCount];
        bool parallel = isWiff2;
        if (parallel)
        {
            Parallel.For(0, _wiff.ExperimentCount, new ParallelOptions { MaxDegreeOfParallelism = PublicReadParallelism }, e =>
            {
                if (!combinedBins.Contains(e))
                    prefetched[e] = GetExperimentIndexData(e);
            });
        }

        for (int e = 0; e < _wiff.ExperimentCount; e++)
        {
            if (combinedBins.Contains(e))
                continue;
            if ((parallel ? prefetched[e] : GetExperimentIndexData(e)) is not var (exp, expType, msLevel, times, intensities, hasPrecursorInfo))
                continue;

            int n = Math.Min(times.Length, intensities.Length);
            for (int i = 0; i < n; i++)
            {
                if (_acceptZeroLengthSpectra)
                {
                    // cpp SpectrumList_ABI.cpp:303-305. wiff1 keeps every cycle (that is what
                    // "accept zero length spectra" buys you); wiff2 still needs intensity > 0
                    // because its TIC is padded across experiments. Product (MS2) experiments
                    // additionally require precursor info, which is the one per-cycle read cpp
                    // still pays for on this branch.
                    if (isWiff2 && intensities[i] <= 0) continue;
                    if (expType == WiffExperimentType.Product
                        && !(hasPrecursorInfo is not null
                            ? i < hasPrecursorInfo.Length && hasPrecursorInfo[i]
                            : exp.GetSpectrum(i + 1, addZeros: false, centroid: false)?.HasPrecursorInfo == true))
                        continue;
                }
                // cpp SpectrumList_ABI.cpp:314 drops a cycle unless BOTH the per-cycle BPC
                // (fallback TIC) intensity is > 0 AND getSpectrum(...)->getDataSize(false, true)
                // is > 0. This is the first half.
                else if (intensities[i] <= 0)
                    continue;
                // The second half, off by default because of what it costs: it reads the file's
                // entire spectral payload at index-build time, on EVERY open including
                // GraphFullScan's scan-load reopen, which made opening a large TripleTOF MS1
                // .wiff exceed the full-scan graph's load timeout on .NET 8. msconvert turns it
                // on; interactive callers leave it off and accept the empty spectra.
                //
                // There is no cheap stand-in for it. A cycle-TIC > 0 test looked equivalent -
                // the TIC is Spectrum::getSumY, a sum over the points getDataSize counts - and
                // it does catch the sentinel cycles (wine yeast sampleA_2.wiff has 834 MS2
                // cycles reporting base peak 1.0 at m/z 2.35e-07 with nothing behind them). But
                // the implication does not hold in the other direction: "checkmix 1.wiff"
                // sample 7 cycle 58 reports a cycle TIC of exactly 0.0 while carrying 9 real
                // points with a base peak of 2.0, and cpp keeps it. Gating on the TIC dropped
                // that cycle and shifted every id after it.
                //
                // addZeros:false is cpp's ignoreZeroIntensityPoints:true, so this counts the
                // same points getDataSize(false, true) counts.
                //
                // Legacy .wiff only. On wiff2 each GetSpectrum is a full SDK read request, so
                // probing every cycle at index-build time cost more than the conversion itself:
                // 250814_ZTScan_100spd_A_3_G1.wiff2 went from 97 s to over 420 s and started
                // timing out in the corpus sweep. Nothing is given up - every file the probe
                // fixes is a legacy .wiff (the 448 unreadable cycles in 20061108_CPTAC_1B468,
                // the 834 sentinel cycles in wine yeast sampleA_2, and five others) - and wiff2
                // is already better guarded, because its GetBpc returns empty so `intensities`
                // above is the TIC, a stricter emptiness test than the base peak.
                else if (_verifyNonEmptySpectra && !isWiff2
                         && (exp.GetSpectrum(i + 1, addZeros: false, centroid: false)?.XValues.Length ?? 0) == 0)
                    continue;

                if (!sortedByTime.TryGetValue(times[i], out var list))
                {
                    list = new List<(int, int, WiffExperimentType, int, EntryKind)>();
                    sortedByTime[times[i]] = list;
                }
                list.Add((e, i + 1, expType, msLevel, EntryKind.Spectrum));
            }
        }

        // After the other experiments, so that where a sweep shares its time with a cycle's MS1
        // the MS1 still comes first: a caller grouping a cycle's bins by that time (Skyline) reads
        // on from the first bin and would step over a spectrum that follows the bins.
        if (_ztBins.Count > 0)
            AddZtScanSweeps(sortedByTime);

        foreach (var (_, entries) in sortedByTime)
        {
            foreach (var (e, c, expType, msLevel, kind) in entries)
            {
                _index.Add(new IndexEntry
                {
                    Index = _index.Count,
                    // "merged=" marks a combined spectrum, as for Waters IMS blocks; Skyline looks for it.
                    Id = kind == EntryKind.CombinedSweep
                        ? $"merged={_ztBins.Count} sample={_wiff.SampleNumber} period=1 cycle={c} experiment={e + 1}"
                        : $"sample={_wiff.SampleNumber} period=1 cycle={c} experiment={e + 1}",
                    ExperimentIndex = e,
                    Cycle = c,
                    ExperimentType = expType,
                    MsLevel = msLevel,
                    Kind = kind,
                });
            }
        }
    }

    /// <summary>
    /// The ZT Scan sweeps, at each cycle's first-bin time, from the bins' TICs alone: no spectrum
    /// is read and no per-cycle precursor check is needed, since every bin has its isolation window
    /// from the method. Combined, one entry per cycle in which any bin has signal; as bin spectra,
    /// one entry per bin with signal, in sweep order.
    /// </summary>
    private void AddZtScanSweeps(
        SortedDictionary<double, List<(int Experiment, int Cycle, WiffExperimentType Type, int MsLevel, EntryKind Kind)>> sortedByTime)
    {
        var first = _wiff.GetExperiment(_ztBins[0].ExperimentIndex);
        // Several at once: without the scan-record preload, each bin's first request has the SDK
        // load that experiment's scan records, ~240 ms apiece on a 430-experiment ZT Scan file.
        var binTics = new (double[] Times, double[] Intensities)[_ztBins.Count];
        Parallel.For(0, _ztBins.Count, new ParallelOptions { MaxDegreeOfParallelism = PublicReadParallelism },
            b => binTics[b] = _wiff.GetExperiment(_ztBins[b].ExperimentIndex).GetTic());
        var binIntensities = binTics.Select(t => t.Intensities).ToArray();
        // The bins share their cycles; the cycle times come from the longest TIC, as GetTic
        // returns empty arrays rather than throwing when a read fails.
        var times = binTics.MaxBy(t => t.Times.Length).Times;
        int msLevel = first.GetMsLevelForCycle(1);
        for (int i = 0; i < times.Length; i++)
        {
            bool HasSignal(int b) => i < binIntensities[b].Length && binIntensities[b][i] > 0;
            // As for a wiff2 experiment's own spectra, with or without acceptZeroLengthSpectra.
            if (!Enumerable.Range(0, _ztBins.Count).Any(HasSignal))
                continue;
            if (!sortedByTime.TryGetValue(times[i], out var list))
            {
                list = new();
                sortedByTime[times[i]] = list;
            }
            if (!_ztBinSpectra)
            {
                list.Add((_ztBins[0].ExperimentIndex, i + 1, WiffExperimentType.Product, msLevel, EntryKind.CombinedSweep));
                continue;
            }
            for (int b = 0; b < _ztBins.Count; b++)
            {
                if (HasSignal(b))
                    list.Add((_ztBins[b].ExperimentIndex, i + 1, WiffExperimentType.Product, msLevel, EntryKind.SweepBin));
            }
        }
    }

    /// <inheritdoc/>
    public override Spectrum GetSpectrum(int index, bool getBinaryData = false)
        => GetSpectrumImpl(index, ToDetailLevel(getBinaryData), msLevelsToCentroid: null);

    /// <inheritdoc/>
    public override Spectrum GetSpectrum(int index, DetailLevel detailLevel)
        => GetSpectrumImpl(index, detailLevel, msLevelsToCentroid: null);

    /// <inheritdoc/>
    // cpp SpectrumList_PeakPicker.cpp:139 — "ABI/Analyst peak picking" for the Sciex
    // (mode_ == 3) branch. Match exactly so the dataProcessing userParam string diffs out.
    public string VendorCentroidName => "ABI/Analyst peak picking";

    /// <inheritdoc/>
    public Spectrum GetCentroidSpectrum(int index, bool getBinaryData, IntegerSet msLevelsToCentroid)
        => GetSpectrumImpl(index, ToDetailLevel(getBinaryData), msLevelsToCentroid);

    /// <inheritdoc/>
    public Spectrum GetCentroidSpectrum(int index, DetailLevel detailLevel, IntegerSet msLevelsToCentroid)
        => GetSpectrumImpl(index, detailLevel, msLevelsToCentroid);

    private static DetailLevel ToDetailLevel(bool getBinaryData)
        => getBinaryData ? DetailLevel.FullData : DetailLevel.FullMetadata;

    private Spectrum GetSpectrumImpl(int index, DetailLevel detailLevel, IntegerSet? msLevelsToCentroid)
    {
        if (index < 0 || index >= _index.Count)
            throw new ArgumentOutOfRangeException(nameof(index));
        var ie = _index[index];
        if (ie.Kind == EntryKind.CombinedSweep)
            return GetCombinedSpectrum(ie, detailLevel, msLevelsToCentroid);
        if (ie.Kind == EntryKind.SweepBin)
            return GetSweepBinSpectrum(ie, detailLevel, msLevelsToCentroid);
        var exp = _wiff.GetExperiment(ie.ExperimentIndex);
        int msLevel = exp.GetMsLevelForCycle(ie.Cycle);

        var spec = new Spectrum
        {
            Index = index,
            Id = ie.Id,
        };

        spec.Params.Set(CVID.MS_ms_level, msLevel);

        // cpp SpectrumList_ABI.cpp:157 - `doCentroid = msLevelsToCentroid.contains(msLevel)`.
        bool centroid = msLevelsToCentroid?.Contains(msLevel) ?? false;
        // cpp SpectrumList_ABI.cpp:148 — the spectrum-type term is a pure function of the
        // EXPERIMENT type; the ms level (:146-147) is emitted separately and does not feed into
        // it. The two can legitimately disagree: an MRM3 wiff2 acquisition runs a full-scan
        // ("TOFMS") experiment whose cycles report ms level 3, and cpp emits
        // `ms level = 3` + `MS1 spectrum` for it.
        var spectrumType = TranslateAsSpectrumType(ie.ExperimentType);
        spec.Params.Set(spectrumType);
        if (exp.Polarity == WiffPolarity.Positive) spec.Params.Set(CVID.MS_positive_scan);
        else if (exp.Polarity == WiffPolarity.Negative) spec.Params.Set(CVID.MS_negative_scan);

        spec.ScanList.Set(CVID.MS_no_combination);
        var scan = new Scan { InstrumentConfiguration = _defaultIc };
        spec.ScanList.Scans.Add(scan);

        // Profile vs centroid + AddZeros padding for profile data are handled inside the
        // AbstractWiffSpectrum implementation (legacy: AddZeros via Clearcore2; wiff2: AddFramingZeros
        // via the SDK request). cpp SpectrumList_ABI.cpp:254/:261 passes
        // config_.ignoreZeroIntensityPoints into both getData and getDataSize, and both WIFF
        // SDK layers turn it into "don't add zeros": legacy WiffFile.cpp:836/:872 gate
        // AddZeros(spectrum, 1) on !ignoreZeroIntensityPoints, and WiffFile2.ipp:803/:812 pass
        // addZeros = !ignoreZeroIntensityPoints as the request's AddFramingZeros. So the
        // default (flag off) is addZeros=true, which is what makes the swath centroid output
        // match the cpp reference exactly (765 points/spectrum on the swath.api fixture, vs 255
        // with addZeros=false). Fetched here (before scan-window / start-time emission) because
        // the spectrum's StartTimeMinutes is the cpp-equivalent start time and is preferred
        // over the experiment-cycle RT when the SDK reports it. This is a metadata read: the
        // peaks, and the centroiding, wait for the first XValues/YValues access, as cpp's
        // SpectrumImpl waits for getData/getDataSize.
        var ms = exp.GetSpectrum(ie.Cycle, addZeros: !_ignoreZeroIntensityPoints, centroid: centroid);
        // From full metadata up the peaks are needed for defaultArrayLength anyway. Reading them
        // before the precursor lets a wiff2 spectrum take its precursor from that read instead of
        // making a plain one first (Wiff2Spectrum.MetadataSpectrum).
        if (detailLevel >= DetailLevel.FullMetadata)
            _ = ms?.XValues;

        // cpp SpectrumList_ABI.cpp:139-141: scan_start_time is `spectrum->getStartTime()` and is
        // emitted only when that is > 0. It is the SPECTRUM's start time, never the experiment's
        // per-cycle RT: legacy WIFF reports spectrumInfo->StartRT (WiffFile.cpp:810), which is one
        // cycle earlier than the experiment-cycle RT, and wiff2 reports the cycle scan time the
        // read request was issued with (WiffFile2.ipp:194) — both are AbstractWiffSpectrum
        // .StartTimeMinutes here. Falling back to exp.GetRetentionTime when StartRT is 0 would
        // synthesize a scan start time cpp does not emit (legacy WIFF reports StartRT == 0 for the
        // first cycle of some acquisitions, e.g. UV/_Sample_Run_004.wiff cycle 1).
        //
        // The fallback survives only for the case cpp cannot reach: a spectrum the SDK refused to
        // hand us at all (cpp would have thrown out of getSpectrum).
        double rtMin = ms?.StartTimeMinutes ?? 0;
        if (ms is null)
        {
            try { rtMin = exp.GetRetentionTime(ie.Cycle); } catch { /* not all experiments have RT */ }
        }
        if (rtMin > 0) scan.Set(CVID.MS_scan_start_time, rtMin, CVID.UO_minute);

        // 1-based experiment number; matches cpp's `msExperiment->getExperimentNumber()`.
        scan.Set(CVID.MS_preset_scan_configuration, ie.ExperimentIndex + 1);

        // cpp SpectrumList_ABI.cpp:152-154: scan window comes from
        // experiment->getAcquisitionMassRange, which returns (0, 0) for MRM/SIM and
        // (StartMass, EndMass) for full-scan. cpp pushes a ScanWindow unconditionally,
        // so MRM-as-spectra references include a `[0, 0]` scan window (the SDK throws
        // when we'd ask StartMass on an MRM; treat the throw as "(0, 0)").
        double scanLo = 0, scanHi = 0;
        try { scanLo = exp.StartMass; scanHi = exp.EndMass; }
        catch (ArgumentException) { /* MRM / SIM — keep (0, 0) */ }
        scan.ScanWindows.Add(new ScanWindow(scanLo, scanHi, CVID.MS_m_z));

        if (ms is not null)
        {
            // cpp WiffFile.cpp:738: pointsAreContinuous = !CentroidMode && expType != MRM && expType != SIM.
            // Mark MRM/SIM as centroid regardless of the SDK's CentroidMode flag (each
            // transition is a stick, not a continuum).
            bool isTransition = ms.ExperimentType is WiffExperimentType.MRM or WiffExperimentType.SIM;
            spec.Params.Set(centroid || ms.CentroidMode || isTransition
                ? CVID.MS_centroid_spectrum
                : CVID.MS_profile_spectrum);

            if (msLevel > 1 && ms.HasPrecursorInfo)
            {
                // cpp SpectrumList_ABI.cpp:164-229. `centerMz` starts at 0 and is filled in only
                // by getIsolationInfo (:172-176), which is itself gated on getHasIsolationInfo();
                // every isolation-window cvParam below then hangs off `centerMz > 0` (:183, :200).
                // So a cycle that has a precursor m/z but no isolation window emits
                // selectedIonList + activation and NO isolationWindow — which is exactly what an
                // MRM3 wiff2 acquisition looks like (its experiment is "TOFMS", and wiff2's
                // getHasIsolationInfo is `experimentType == Product`, WiffFile2.ipp:732).
                //
                // cpp also does `selectedMz = centerMz` when there is isolation info (:175), but
                // in both SDK paths that is the same number PrecursorMz already returns — legacy
                // WiffFile.cpp:774 sets `centerMz = getHasPrecursorInfo() ? selectedMz : ...`
                // (and this block only runs when there IS precursor info), and wiff2
                // WiffFile2.ipp:744/:790 sources both from IsolationWindow->IsolationWindowTarget.
                // So one property serves both roles here.
                double centerMz = ms.HasIsolationInfo ? ms.PrecursorMz : 0;

                if (spectrumType == CVID.MS_precursor_ion_spectrum)
                {
                    // cpp SpectrumList_ABI.cpp:178-194: a precursor-ion scan (Q3 parked on a
                    // fixed fragment while Q1 scans) is modelled as a PRODUCT — the isolation
                    // window describes the scanned-for product ion, and mzML's <product> element
                    // carries an isolationWindow and nothing else, so no selectedIon and no
                    // activation (and therefore no collision energy) are emitted for these.
                    // cpp pushes the product even when it ends up empty (:193).
                    var product = new Product();
                    if (centerMz > 0)
                    {
                        product.IsolationWindow.Set(CVID.MS_isolation_window_target_m_z, centerMz, CVID.MS_m_z);
                        if (ms.IsolationLowerOffset > 0 && ms.IsolationUpperOffset > 0)
                        {
                            product.IsolationWindow.Set(CVID.MS_isolation_window_lower_offset, ms.IsolationLowerOffset, CVID.MS_m_z);
                            product.IsolationWindow.Set(CVID.MS_isolation_window_upper_offset, ms.IsolationUpperOffset, CVID.MS_m_z);
                        }
                    }
                    spec.Products.Add(product);
                }
                else
                {
                    var precursor = new Precursor();
                    if (centerMz > 0)
                    {
                        precursor.IsolationWindow.Set(CVID.MS_isolation_window_target_m_z, centerMz, CVID.MS_m_z);
                        // cpp SpectrumList_ABI.cpp:203-206 emits both offsets or neither, keyed on
                        // `lowerLimit > 0 && upperLimit > 0` (the absolute window bounds, not the
                        // offsets); the offsets themselves are those bounds' distance from centerMz.
                        if (ms.IsolationLowerOffset > 0 && ms.IsolationUpperOffset > 0)
                        {
                            precursor.IsolationWindow.Set(CVID.MS_isolation_window_lower_offset, ms.IsolationLowerOffset, CVID.MS_m_z);
                            precursor.IsolationWindow.Set(CVID.MS_isolation_window_upper_offset, ms.IsolationUpperOffset, CVID.MS_m_z);
                        }
                    }

                    var selected = new SelectedIon();
                    selected.Set(CVID.MS_selected_ion_m_z, ms.PrecursorMz, CVID.MS_m_z);
                    if (ms.PrecursorCharge > 0)
                        selected.Set(CVID.MS_charge_state, ms.PrecursorCharge);
                    precursor.SelectedIons.Add(selected);

                    if (ms.Activation == WiffActivation.EAD)
                    {
                        precursor.Activation.Set(CVID.MS_electron_activated_dissociation);
                        if (ms.ElectronKineticEnergy > 0)
                            precursor.Activation.Set(CVID.MS_electron_beam_energy, ms.ElectronKineticEnergy, CVID.UO_electronvolt);
                    }
                    else
                    {
                        precursor.Activation.Set(CVID.MS_beam_type_collision_induced_dissociation);
                    }
                    // cpp SpectrumList_ABI.cpp:223-224 — `if (collisionEnergy > 0)`, where
                    // collisionEnergy was filled in only by getIsolationInfo (:172-176). Both halves
                    // matter: the value comes from the isolation info (see
                    // AbstractWiffSpectrum.CollisionEnergy), and a non-positive value is dropped
                    // rather than emitted as 0.
                    if (ms.CollisionEnergy > 0)
                        precursor.Activation.Set(CVID.MS_collision_energy, ms.CollisionEnergy, CVID.UO_electronvolt);
                    spec.Precursors.Add(precursor);
                }
            }

            // cpp SpectrumList_ABI.cpp:231 returns here at instant metadata only. Everything below
            // needs the peaks (defaultArrayLength) or a whole-experiment chromatogram (TIC, base
            // peak), and cpp's fast metadata reads the peaks for getDataSize (:261, "forces the
            // WIFF reader to get the data"). Fast metadata stops here too: a caller asking for it -
            // Skyline's per-spectrum ms level, start time and precursor walk - has everything it
            // asked for.
            if (detailLevel < DetailLevel.FullMetadata)
                return spec;

            // TIC: cpp WiffFile2.ipp:718 reads `spectrum->getSumY()` from a precomputed per-cycle
            // intensities array (`experiment->cycleIntensities()`). Summing the centroided
            // YValues here doesn't match — centroiding redistributes intensity across fewer
            // bins so the total ends up smaller than the raw cycle TIC. Use the SDK's per-cycle
            // value instead via AbstractWiffExperiment.GetCycleTic, which the wiff2 path
            // implements by caching GetExperimentTic.
            //
            // Base peak (MS_base_peak_intensity / MS_base_peak_m_z): legacy WIFF surfaces these
            // per-spectrum; wiff2 doesn't. WiffSpectrum.BasePeak returns null on wiff2 so the
            // CV params are emitted only when the SDK actually has them, matching cpp.
            //
            // cpp SpectrumList_ABI.cpp:240 is `if (!config_.acceptZeroLengthSpectra &&
            // spectrum->getBasePeakY() > 0)`: the base-peak lookup forces the SDK to build the
            // whole experiment's base-peak chromatogram, which is exactly the expensive work
            // acceptZeroLengthSpectra exists to avoid, so the flag suppresses both cvParams.
            // The `> 0` half is already inside GetBasePeak (it returns null for y <= 0).
            double[] xs = ms.XValues;
            double[] ys = ms.YValues;
            int len = Math.Min(xs.Length, ys.Length);

            spec.Params.Set(CVID.MS_total_ion_current, exp.GetCycleTic(ie.Cycle), CVID.MS_number_of_detector_counts);
            if (!_acceptZeroLengthSpectra && ms.BasePeak is var (bpMz, bpIntensity))
            {
                spec.Params.Set(CVID.MS_base_peak_m_z, bpMz, CVID.MS_m_z);
                spec.Params.Set(CVID.MS_base_peak_intensity, bpIntensity, CVID.MS_number_of_detector_counts);
            }

            if (detailLevel == DetailLevel.FullData)
            {
                spec.DefaultArrayLength = len;
                // Unconditional, as cpp SpectrumList_ABI.cpp:250 is: it calls
                // setMZIntensityArrays() with empty vectors and then fills them, so a spectrum
                // with zero points still carries <binaryDataArrayList count="2"> holding two
                // empty arrays. Guarding on len > 0 dropped the element entirely, which under
                // vendor peak picking left 57 wiff files short a child per zero-peak spectrum
                // versus cpp. Same defect as the one fixed in SpectrumList_Shimadzu.
                spec.SetMZIntensityArrays(SliceDouble(xs, len), SliceDouble(ys, len), CVID.MS_number_of_detector_counts);
            }
            else
            {
                spec.DefaultArrayLength = xs.Length;
            }
        }
        else
        {
            spec.Params.Set(CVID.MS_centroid_spectrum);
        }

        return spec;
    }

    /// <summary>
    /// A cycle's whole ZT Scan sweep as one MS2 spectrum (see <see cref="CombinedZtScan"/>). Its
    /// precursor is the sweep's whole Q1 range; each peak's own Q1 position is in the third and
    /// fourth arrays. The bins' collision energies differ, so none is reported.
    /// </summary>
    /// <summary>
    /// One bin of a cycle's ZT Scan sweep, as uncombined SONAR-style data (see _ztBinSpectra): the
    /// cycle's first-bin time, the whole sweep as precursor, and the bin number in a
    /// <c>scanning quadrupole bin</c> scan userParam beside the bin's own quadrupole bounds.
    /// Metadata needs no read; the peaks come from one read of the whole cycle, kept until the next.
    /// </summary>
    private Spectrum GetSweepBinSpectrum(IndexEntry ie, DetailLevel detailLevel, IntegerSet? msLevelsToCentroid)
    {
        var exp = _wiff.GetExperiment(ie.ExperimentIndex);
        var bin = _ztBins.First(b => b.ExperimentIndex == ie.ExperimentIndex);
        int msLevel = exp.GetMsLevelForCycle(ie.Cycle);
        bool centroid = msLevelsToCentroid?.Contains(msLevel) ?? false;

        var spec = new Spectrum { Index = ie.Index, Id = ie.Id };
        spec.Params.Set(CVID.MS_ms_level, msLevel);
        spec.Params.Set(CVID.MS_MSn_spectrum);
        if (exp.Polarity == WiffPolarity.Positive) spec.Params.Set(CVID.MS_positive_scan);
        else if (exp.Polarity == WiffPolarity.Negative) spec.Params.Set(CVID.MS_negative_scan);
        spec.Params.Set(centroid ? CVID.MS_centroid_spectrum : CVID.MS_profile_spectrum);

        spec.ScanList.Set(CVID.MS_no_combination);
        var scan = new Scan { InstrumentConfiguration = _defaultIc };
        spec.ScanList.Scans.Add(scan);
        double rtMin = _wiff.GetExperiment(_ztBins[0].ExperimentIndex).GetRetentionTime(ie.Cycle);
        if (rtMin > 0) scan.Set(CVID.MS_scan_start_time, rtMin, CVID.UO_minute);
        scan.Set(CVID.MS_preset_scan_configuration, ie.ExperimentIndex + 1);
        scan.ScanWindows.Add(new ScanWindow(exp.StartMass, exp.EndMass, CVID.MS_m_z));
        scan.UserParams.Add(new UserParam("scanning quadrupole bin", bin.BinIndex.ToString(System.Globalization.CultureInfo.InvariantCulture), "xsd:int"));
        scan.UserParams.Add(new UserParam("scanning quadrupole position lower bound", bin.Low.ToString("R", System.Globalization.CultureInfo.InvariantCulture), "xsd:double", CVID.MS_m_z));
        scan.UserParams.Add(new UserParam("scanning quadrupole position upper bound", bin.High.ToString("R", System.Globalization.CultureInfo.InvariantCulture), "xsd:double", CVID.MS_m_z));

        double low = _ztBins[0].Low, high = _ztBins[^1].High, target = (low + high) / 2;
        var precursor = new Precursor();
        precursor.IsolationWindow.Set(CVID.MS_isolation_window_target_m_z, target, CVID.MS_m_z);
        precursor.IsolationWindow.Set(CVID.MS_isolation_window_lower_offset, target - low, CVID.MS_m_z);
        precursor.IsolationWindow.Set(CVID.MS_isolation_window_upper_offset, high - target, CVID.MS_m_z);
        precursor.SelectedIons.Add(new SelectedIon(target));
        // No collision energy: it differs from bin to bin, and a cycle's bins must report the same
        // precursor to be read together as one run.
        precursor.Activation.Set(CVID.MS_beam_type_collision_induced_dissociation);
        spec.Precursors.Add(precursor);

        if (detailLevel < DetailLevel.FullMetadata)
            return spec;

        bool addZeros = !_ignoreZeroIntensityPoints;
        BinPeaks? peaks;
        lock (_cycleLock)
        {
            if (_cycleCache is not { } cache || cache.Cycle != ie.Cycle || cache.AddZeros != addZeros || cache.Centroid != centroid)
            {
                var bins = ReadCycleBins(ie.Cycle, addZeros, centroid);
                cache = (ie.Cycle, addZeros, centroid, bins.ToDictionary(b => b.ExperimentIndex));
                _cycleCache = cache;
            }
            cache.Bins.TryGetValue(ie.ExperimentIndex, out peaks);
        }
        var xs = peaks?.XValues ?? Array.Empty<double>();
        var ys = peaks?.YValues ?? Array.Empty<double>();
        spec.Params.Set(CVID.MS_total_ion_current, exp.GetCycleTic(ie.Cycle), CVID.MS_number_of_detector_counts);
        spec.DefaultArrayLength = xs.Length;
        if (detailLevel == DetailLevel.FullData)
            spec.SetMZIntensityArrays(xs, ys, CVID.MS_number_of_detector_counts);
        return spec;
    }

    private Spectrum GetCombinedSpectrum(IndexEntry ie, DetailLevel detailLevel, IntegerSet? msLevelsToCentroid)
    {
        var first = _wiff.GetExperiment(_ztBins[0].ExperimentIndex);
        int msLevel = first.GetMsLevelForCycle(ie.Cycle);
        bool centroid = msLevelsToCentroid?.Contains(msLevel) ?? false;

        var spec = new Spectrum { Index = ie.Index, Id = ie.Id };
        spec.Params.Set(CVID.MS_ms_level, msLevel);
        spec.Params.Set(CVID.MS_MSn_spectrum);
        if (first.Polarity == WiffPolarity.Positive) spec.Params.Set(CVID.MS_positive_scan);
        else if (first.Polarity == WiffPolarity.Negative) spec.Params.Set(CVID.MS_negative_scan);
        spec.Params.Set(centroid ? CVID.MS_centroid_spectrum : CVID.MS_profile_spectrum);

        spec.ScanList.Set(CVID.MS_no_combination);
        var scan = new Scan { InstrumentConfiguration = _defaultIc };
        spec.ScanList.Scans.Add(scan);
        double rtMin = first.GetRetentionTime(ie.Cycle);
        if (rtMin > 0) scan.Set(CVID.MS_scan_start_time, rtMin, CVID.UO_minute);
        scan.Set(CVID.MS_preset_scan_configuration, ie.ExperimentIndex + 1);
        scan.ScanWindows.Add(new ScanWindow(first.StartMass, first.EndMass, CVID.MS_m_z));

        double low = _ztBins[0].Low, high = _ztBins[^1].High, target = (low + high) / 2;
        var precursor = new Precursor();
        precursor.IsolationWindow.Set(CVID.MS_isolation_window_target_m_z, target, CVID.MS_m_z);
        precursor.IsolationWindow.Set(CVID.MS_isolation_window_lower_offset, target - low, CVID.MS_m_z);
        precursor.IsolationWindow.Set(CVID.MS_isolation_window_upper_offset, high - target, CVID.MS_m_z);
        precursor.SelectedIons.Add(new SelectedIon(target));
        precursor.Activation.Set(CVID.MS_beam_type_collision_induced_dissociation);
        spec.Precursors.Add(precursor);

        if (detailLevel < DetailLevel.FullMetadata)
            return spec;

        // The lock also covers the merge below, whose working arrays are shared between spectra.
        Monitor.Enter(_cycleLock);
        try
        {
            return AddCombinedPeaks(spec, ie, detailLevel, centroid);
        }
        finally
        {
            Monitor.Exit(_cycleLock);
        }
    }

    private Spectrum AddCombinedPeaks(Spectrum spec, IndexEntry ie, DetailLevel detailLevel, bool centroid)
    {
        var bins = ReadCycleBins(ie.Cycle, addZeros: !_ignoreZeroIntensityPoints, centroid);
        int peakCount = bins.Sum(b => b.XValues.Length);
        double tic = 0;
        foreach (var bin in _ztBins)
            tic += _wiff.GetExperiment(bin.ExperimentIndex).GetCycleTic(ie.Cycle);
        spec.Params.Set(CVID.MS_total_ion_current, tic, CVID.MS_number_of_detector_counts);
        spec.DefaultArrayLength = peakCount;
        if (detailLevel < DetailLevel.FullData)
            return spec;

        var binByExperiment = _ztBins.ToDictionary(b => b.ExperimentIndex);
        // As Waters SONAR: with reportSonarBins the lower bound carries the bin number, which
        // SonarMzToBinRange speaks, and the upper bound is 0; otherwise both are m/z bounds.
        var lowValues = bins.Select(b => _reportSonarBins ? binByExperiment[b.ExperimentIndex].BinIndex : binByExperiment[b.ExperimentIndex].Low).ToArray();
        var highValues = bins.Select(b => _reportSonarBins ? 0 : binByExperiment[b.ExperimentIndex].High).ToArray();
        MergeByMz(bins, peakCount, out var mzs, out var intensities, out var binOfPoint);
        var qLows = new double[peakCount];
        var qHighs = new double[peakCount];
        for (int p = 0; p < peakCount; p++)
        {
            qLows[p] = lowValues[binOfPoint[p]];
            qHighs[p] = highValues[binOfPoint[p]];
        }
        AddBinaryDataArray(spec, CVID.MS_m_z_array, CVID.MS_m_z, 0).Attach(mzs, peakCount);
        AddBinaryDataArray(spec, CVID.MS_intensity_array, CVID.MS_number_of_detector_counts, 0).Attach(intensities, peakCount);
        AddBinaryDataArray(spec, CVID.MS_scanning_quadrupole_position_lower_bound_m_z_array, CVID.MS_m_z, 0).Attach(qLows, peakCount);
        AddBinaryDataArray(spec, CVID.MS_scanning_quadrupole_position_upper_bound_m_z_array, CVID.MS_m_z, 0).Attach(qHighs, peakCount);
        return spec;
    }

    // MergeByMz's working arrays, kept between spectra (a combined spectrum runs to millions of
    // points, and allocating these afresh each time kept the garbage collector busy). Grown as
    // needed; used under _cycleLock.
    private double[] _mergeMzA = Array.Empty<double>(), _mergeMzB = Array.Empty<double>();
    private double[] _mergeInA = Array.Empty<double>(), _mergeInB = Array.Empty<double>();
    private ushort[] _mergeBinA = Array.Empty<ushort>(), _mergeBinB = Array.Empty<ushort>();

    private static void EnsureLength<T>(ref T[] array, int length)
    {
        if (array.Length < length)
            array = new T[Math.Max(length, array.Length + array.Length / 4)];
    }

    /// <summary>
    /// The points of <paramref name="bins"/> - each already in m/z order - in m/z order across all
    /// of them, with each point's intensity and the index of its bin: a bottom-up merge of the
    /// runs, about log2(bins) linear passes with each pass's pairs merged in parallel, instead of
    /// sorting the whole combined spectrum. Callers that need m/z order (Skyline sorts any spectrum
    /// with an ion mobility array that is not) then get it for free. <paramref name="mzs"/> and
    /// <paramref name="intensities"/> are new arrays of exactly <paramref name="peakCount"/>;
    /// <paramref name="binOfPoint"/> is a working array, valid until the next merge.
    /// </summary>
    private void MergeByMz(IReadOnlyList<BinPeaks> bins, int peakCount,
        out double[] mzs, out double[] intensities, out ushort[] binOfPoint)
    {
        if (bins.Count > ushort.MaxValue)
            throw new NotSupportedException($"{bins.Count} bins in one sweep");
        EnsureLength(ref _mergeMzA, peakCount);
        EnsureLength(ref _mergeMzB, peakCount);
        EnsureLength(ref _mergeInA, peakCount);
        EnsureLength(ref _mergeInB, peakCount);
        EnsureLength(ref _mergeBinA, peakCount);
        EnsureLength(ref _mergeBinB, peakCount);
        var (mzA, inA, binA) = (_mergeMzA, _mergeInA, _mergeBinA);
        var runs = new int[bins.Count + 1];
        for (int b = 0; b < bins.Count; b++)
        {
            int start = runs[b], length = bins[b].XValues.Length;
            bins[b].XValues.CopyTo(mzA, start);
            bins[b].YValues.AsSpan(0, length).CopyTo(inA.AsSpan(start));
            binA.AsSpan(start, length).Fill((ushort)b);
            runs[b + 1] = start + length;
        }
        var (mzB, inB, binB) = (_mergeMzB, _mergeInB, _mergeBinB);
        if (runs.Length <= 2)
        {
            // Nothing to merge: one run (or none) is already in order.
            mzs = mzA.AsSpan(0, peakCount).ToArray();
            intensities = inA.AsSpan(0, peakCount).ToArray();
            binOfPoint = binA;
            return;
        }
        while (runs.Length > 2)
        {
            int last = runs.Length - 1;
            var merged = new int[(last + 1) / 2 + 1];
            // The last pass writes the m/z and intensity arrays the spectrum will own.
            if (merged.Length == 2)
            {
                mzB = new double[peakCount];
                inB = new double[peakCount];
            }
            var (srcMz, srcIn, srcBin, dstMz, dstIn, dstBin, bounds) = (mzA, inA, binA, mzB, inB, binB, runs);
            Parallel.For(0, merged.Length - 1, r =>
            {
                int left = bounds[2 * r], mid = bounds[Math.Min(2 * r + 1, last)], right = bounds[Math.Min(2 * r + 2, last)];
                int i = left, j = mid, k = left;
                while (i < mid && j < right)
                {
                    if (srcMz[j] < srcMz[i])
                    {
                        dstMz[k] = srcMz[j]; dstIn[k] = srcIn[j]; dstBin[k++] = srcBin[j++];
                    }
                    else
                    {
                        dstMz[k] = srcMz[i]; dstIn[k] = srcIn[i]; dstBin[k++] = srcBin[i++];
                    }
                }
                int n = mid - i;
                Array.Copy(srcMz, i, dstMz, k, n);
                Array.Copy(srcIn, i, dstIn, k, n);
                Array.Copy(srcBin, i, dstBin, k, n);
                k += n;
                n = right - j;
                Array.Copy(srcMz, j, dstMz, k, n);
                Array.Copy(srcIn, j, dstIn, k, n);
                Array.Copy(srcBin, j, dstBin, k, n);
                merged[r + 1] = right;
            });
            (mzA, mzB) = (mzB, mzA);
            (inA, inB) = (inB, inA);
            (binA, binB) = (binB, binA);
            runs = merged;
        }
        mzs = mzA;
        intensities = inA;
        binOfPoint = binA;
    }

    private static DetachableList<double> AddBinaryDataArray(Spectrum spec, CVID arrayType, CVID units, int capacity)
    {
        var array = new BinaryDataArray();
        array.Set(arrayType, "", units);
        array.Data.Capacity = capacity;
        spec.BinaryDataArrays.Add(array);
        return array.Data;
    }

    // ZT Scan's quadrupole transmits about ten bins' width (FWHM ~11.8 Da for 1.18 Da bins,
    // measured on 250814_ZTScan_100spd_A_3_G1), so a precursor shows up in the bins within half
    // that of their centres.
    private const double ZtScanTransmissionBins = 10;

    /// <inheritdoc/>
    public IonMobilityUnits IonMobilityUnits => _ztBins.Count > 0 ? IonMobilityUnits.WatersSonar : IonMobilityUnits.None;

    /// <inheritdoc/>
    public bool HasCombinedIonMobility => CombinedZtScan;

    /// <inheritdoc/>
    /// <remarks>True for combined ZT Scan, which is the same kind of data: m/z filtered by a
    /// scanning quadrupole, reported per peak by quadrupole position.</remarks>
    public bool IsWatersSonar => _ztBins.Count > 0;

    /// <inheritdoc/>
    /// <remarks>For combined ZT Scan: the bins whose transmission window covers
    /// <paramref name="precursorMz"/> ± <paramref name="tolerance"/>.</remarks>
    public (int Start, int End) SonarMzToBinRange(double precursorMz, double tolerance)
    {
        if (_ztBins.Count == 0)
            return (-1, -1);
        double step = (_ztBins[^1].Center - _ztBins[0].Center) / Math.Max(1, _ztBins.Count - 1);
        double reach = tolerance + step * ZtScanTransmissionBins / 2;
        int start = -1, end = -1;
        foreach (var bin in _ztBins)
        {
            if (Math.Abs(bin.Center - precursorMz) > reach)
                continue;
            if (start < 0) start = bin.BinIndex;
            end = bin.BinIndex;
        }
        return (start, end);
    }

    /// <inheritdoc/>
    public double SonarBinToPrecursorMz(int bin) =>
        _ztBins.FirstOrDefault(b => b.BinIndex == bin)?.Center ?? 0;

    private static double[] SliceDouble(double[] src, int len)
    {
        if (len == src.Length) return src;
        var dst = new double[len];
        Array.Copy(src, dst, len);
        return dst;
    }

    /// <summary>Maps a wiff experiment type to an mzML spectrum-type CVID. Port of cpp
    /// <c>Reader_ABI_Detail.cpp:196-209 (translateAsSpectrumType)</c>, which switches on the
    /// experiment type alone — the ms level is deliberately not consulted.</summary>
    public static CVID TranslateAsSpectrumType(WiffExperimentType expType) => expType switch
    {
        WiffExperimentType.MS => CVID.MS_MS1_spectrum,
        WiffExperimentType.Product => CVID.MS_MSn_spectrum,
        WiffExperimentType.Precursor => CVID.MS_precursor_ion_spectrum,
        WiffExperimentType.NeutralGainOrLoss => CVID.MS_constant_neutral_loss_spectrum,
        WiffExperimentType.SIM => CVID.MS_SIM_spectrum,
        WiffExperimentType.MRM => CVID.MS_SRM_spectrum,
        _ => CVID.MS_MSn_spectrum,
    };

    /// <inheritdoc/>
    protected override void DisposeCore()
    {
        if (_ownsWiff) _wiff.Dispose();
        base.DisposeCore();
    }
}
