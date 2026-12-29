using System.Globalization;
using Agilent.MassSpectrometry.DataAnalysis;
using Agilent.MassSpectrometry.MIDAC;
using Pwiz.Analysis.PeakFilters;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.Common.Params;
using Pwiz.Data.MsData.Instruments;
using Pwiz.Data.MsData.Spectra;
using Pwiz.Util.Misc;
using Pwiz.Data.MsData.Processing;
using AgPolarity = Agilent.MassSpectrometry.DataAnalysis.IonPolarity;
using AgScanType = Agilent.MassSpectrometry.DataAnalysis.MSScanType;
using MidacLevel = Agilent.MassSpectrometry.MIDAC.MsLevel;
using MidacPolarity = Agilent.MassSpectrometry.MIDAC.Polarity;

#pragma warning disable CA1707

namespace Pwiz.Vendor.Agilent;

/// <summary>
/// <see cref="ISpectrumList"/> backed by an Agilent <see cref="AgilentRawData"/>. Initial
/// port of pwiz C++ <c>SpectrumList_Agilent</c>: handles Q-TOF / TQ / single-quad / TOF MS
/// scans (<c>Scan</c>, <c>ProductIon</c>, <c>PrecursorIon</c>, <c>NeutralLoss</c>/<c>NeutralGain</c>),
/// optionally <c>SelectedIon</c> / <c>MultipleReaction</c> when <c>simAsSpectra</c> /
/// <c>srmAsSpectra</c> is set on the constructor. <c>TotalIon</c> is always emitted as a chromatogram.
/// </summary>
/// <remarks>
/// Skipped: ion-mobility frames (MIDAC), non-MS UV/DAD spectra, all-ions scan promotion. Each is
/// a follow-up port; current scope covers the bulk of Q-TOF / TQ files.
/// </remarks>
public sealed class SpectrumList_Agilent : SpectrumListBase, IIonMobilitySpectrumList,
    IIonMobilityCcsConversion, IVendorCentroidingSpectrumList
{
    /// <summary>True iff the .d directory carries IMS data (delegates to
    /// <see cref="AgilentRawData.HasIonMobilityData"/>).</summary>
    public bool HasIonMobility => _raw.HasIonMobilityData;

    /// <inheritdoc cref="IIonMobilitySpectrumList.IonMobilityUnits"/>
    /// <remarks>Agilent IM is always reported as drift time in milliseconds.</remarks>
    public IonMobilityUnits IonMobilityUnits =>
        HasIonMobility ? IonMobilityUnits.DriftTimeMsec : IonMobilityUnits.None;

    /// <inheritdoc cref="IIonMobilitySpectrumList.HasCombinedIonMobility"/>
    /// <remarks>cpp parity: true iff IMS data is present AND <c>combineIonMobilitySpectra</c>
    /// was enabled in the reader config (3-array per-frame mode).</remarks>
    public bool HasCombinedIonMobility => HasIonMobility && _combineIms;

    /// <inheritdoc/>
    public bool IsWatersSonar => false;

    /// <inheritdoc cref="IIonMobilityCcsConversion.CanConvertIonMobilityAndCcs"/>
    /// <remarks>Delegates to MIDAC's <c>ImsCcsInfoReader.HasSingleFieldCcsInformation</c>;
    /// false for non-IM files and IM files without a single-field calibration.</remarks>
    public bool CanConvertIonMobilityAndCcs => _raw.CanConvertDriftTimeAndCcs;

    /// <inheritdoc/>
    public double IonMobilityToCcs(double ionMobility, double mz, int charge) =>
        _raw.DriftTimeToCcs(ionMobility, mz, charge);

    /// <inheritdoc/>
    public double CcsToIonMobility(double ccs, double mz, int charge) =>
        _raw.CcsToDriftTime(ccs, mz, charge);
    private readonly AgilentRawData _raw;
    private readonly bool _ownsRaw;
    private readonly InstrumentConfiguration? _defaultIc;
    private readonly bool _simAsSpectra;
    private readonly bool _srmAsSpectra;
    private readonly bool _combineIms;
    private readonly bool _ignoreZeroIntensityPoints;
    private readonly bool _acceptZeroLengthSpectra;
    private readonly List<IndexEntry> _index = new();
    // Point count of the last IM-combined frame read at each MS level (index 1 and 2), used to
    // pre-size the next frame's arrays. Only a sizing hint: a stale or racing value costs at
    // most one list regrowth, never a wrong result.
    private readonly int[] _imsCombinedPointCounts = new int[3];

    /// <summary>DataProcessing emitted as the document's <c>defaultDataProcessingRef</c>.</summary>
    public DataProcessing? Dp { get; set; }

    /// <inheritdoc/>
    public override DataProcessing? DataProcessing => Dp;

    /// <summary>Wraps <paramref name="raw"/>. When <paramref name="ownsRaw"/> is true, disposes
    /// the underlying reader on Dispose.</summary>
    public SpectrumList_Agilent(AgilentRawData raw, bool ownsRaw,
        InstrumentConfiguration? defaultInstrumentConfiguration,
        bool simAsSpectra, bool srmAsSpectra, bool combineIonMobilitySpectra = false,
        bool ignoreZeroIntensityPoints = false, bool acceptZeroLengthSpectra = false)
    {
        ArgumentNullException.ThrowIfNull(raw);
        _raw = raw;
        _ownsRaw = ownsRaw;
        _defaultIc = defaultInstrumentConfiguration;
        _simAsSpectra = simAsSpectra;
        _srmAsSpectra = srmAsSpectra;
        _combineIms = combineIonMobilitySpectra;
        _ignoreZeroIntensityPoints = ignoreZeroIntensityPoints;
        _acceptZeroLengthSpectra = acceptZeroLengthSpectra;
        CreateIndex();
    }

    private sealed class IndexEntry : SpectrumIdentity
    {
        public int RowNumber;
        public int ScanId;
        public AgScanType ScanType;
        public bool IsNonMs { get; set; }  // true => UV/DAD spectrum, fetched via GetNonMsSpectrumByRow
        public bool IsImsCombined { get; set; }  // true => IM-combined frame, fetched via MIDAC
        public bool IsImsDrift { get; set; }  // true => one IM drift bin, fetched via MIDAC
        public int FrameNumber;  // 1-based MIDAC frame number for IsImsCombined / IsImsDrift
        public int FrameIndex;  // 0-based frame ordinal, only for IsImsDrift (cpp IndexEntry::frameIndex)
        public int DriftBinIndex;  // MIDAC drift bin, only for IsImsDrift
    }

    /// <inheritdoc/>
    public override int Count => _index.Count;

    /// <inheritdoc/>
    public override SpectrumIdentity SpectrumIdentity(int index) => _index[index];

    private void CreateIndex()
    {
        // cpp SpectrumList_Agilent::createIndex has THREE branches (SpectrumList_Agilent.cpp:646-783):
        // IM + combined frames, IM + one spectrum per drift bin, and non-IM scan records. An IM .d
        // read without combineIonMobilitySpectra must take the middle one — routing it to the
        // non-IM branch below silently collapses the drift dimension, because MHDAC presents an IM
        // acquisition as one scan record per FRAME. (Measured on ImsSynthAllIons.d: cpp 1192
        // drift-bin spectra vs 97 frame records; on mulATM4.d.DeMP.d, 9884 vs 104.)
        if (_raw.HasIonMobilityData)
        {
            if (_combineIms) CreateImsCombinedIndex();
            else CreateImsDriftIndex();
            return;
        }

        long total = _raw.TotalScansPresent;
        for (int row = 0; row < total; row++)
        {
            IMSScanRecord rec;
            try { rec = _raw.GetScanRecord(row); }
            catch { continue; }
            var scanType = rec.MSScanType;

            // Chromatogram-centric scan types are emitted as chromatograms unless explicitly
            // promoted. TotalIon never becomes a spectrum (cpp same).
            if (scanType == AgScanType.TotalIon) continue;
            if (scanType == AgScanType.SelectedIon && !_simAsSpectra) continue;
            if (scanType == AgScanType.MultipleReaction && !_srmAsSpectra) continue;

            _index.Add(new IndexEntry
            {
                Index = _index.Count,
                Id = "scanId=" + rec.ScanID.ToString(CultureInfo.InvariantCulture),
                RowNumber = row,
                ScanId = rec.ScanID,
                ScanType = scanType,
            });
        }

        // Append non-MS (UV/DAD) spectra after the MS run. cpp does the same in
        // SpectrumList_Agilent::createIndex; ids look like `merged=<index> row=<rowNumber>`
        // where rowNumber is the 0-based offset into the DAD time grid.
        int nonMsCount = _raw.GetNonMsScanCount();
        for (int row = 0; row < nonMsCount; row++)
        {
            int idx = _index.Count;
            _index.Add(new IndexEntry
            {
                Index = idx,
                Id = $"merged={idx} row={row}",
                RowNumber = row,
                ScanId = -1,
                ScanType = AgScanType.Unspecified,
                IsNonMs = true,
            });
        }
    }

    /// <summary>
    /// One entry per MIDAC frame, with the cpp "merged=N frame=N" ID format
    /// (cpp SpectrumList_Agilent.cpp:664-675).
    /// </summary>
    private void CreateImsCombinedIndex()
    {
        int frames = _raw.ImsFrameCount;
        for (int i = 0; i < frames; i++)
        {
            int frameNumber = _raw.ImsFrameNumber(i);
            int scanId = i + 1;
            _index.Add(new IndexEntry
            {
                Index = _index.Count,
                Id = $"merged={scanId} frame={scanId}",
                RowNumber = i,
                ScanId = scanId,
                ScanType = AgScanType.Scan,
                IsImsCombined = true,
                FrameNumber = frameNumber,
            });
        }
    }

    /// <summary>
    /// One entry per (frame, non-empty drift bin) — cpp SpectrumList_Agilent.cpp:697-723 — or,
    /// when <c>acceptZeroLengthSpectra</c> is set, one entry per (frame, EVERY drift bin), which
    /// is cpp's <c>SpectrumList_Agilent.cpp:678-694</c> branch.
    /// The id is <c>scanId=frameIndex * driftBinsPerFrame + driftBinIndex</c>, where
    /// driftBinsPerFrame is the file-level <c>MaxNonTfsMsPerFrame</c> (cpp reads it off frame 0's
    /// <c>getDriftBinsPresent()</c>, which is the same file-level value).
    /// </summary>
    private void CreateImsDriftIndex()
    {
        var reader = _raw.ImsReader ?? throw new IOException(
            $"[SpectrumList_Agilent] {_raw.Path} reports ion-mobility data but MIDAC could not open it");

        int frames = _raw.ImsFrameCount;
        int driftBinsPerFrame = _raw.ImsDriftBinsPerFrame;

        for (int i = 0; i < frames; i++)
        {
            int frameNumber = _raw.ImsFrameNumber(i);

            if (_acceptZeroLengthSpectra)
            {
                // cpp SpectrumList_Agilent.cpp:678-694: emit every drift bin without asking MIDAC
                // which ones are non-empty and without the last-bin readback probe. Empty bins
                // come out as zero-length spectra (BuildImsDriftSpectrum already tolerates a null
                // drift scan), which is both the content and the performance half of the flag.
                for (int driftBinIndex = 0; driftBinIndex < driftBinsPerFrame; driftBinIndex++)
                {
                    int emptyScanId = (i * driftBinsPerFrame) + driftBinIndex;
                    _index.Add(new IndexEntry
                    {
                        Index = _index.Count,
                        Id = "scanId=" + emptyScanId.ToString(CultureInfo.InvariantCulture),
                        RowNumber = i,
                        ScanId = emptyScanId,
                        ScanType = AgScanType.Scan,
                        IsImsDrift = true,
                        FrameNumber = frameNumber,
                        FrameIndex = i,
                        DriftBinIndex = driftBinIndex,
                    });
                }
                continue;
            }

            short[] bins;
            try { bins = reader.NonEmptyDriftBins(frameNumber) ?? Array.Empty<short>(); }
            catch { continue; }

            for (int j = 0; j < bins.Length; j++)
            {
                int driftBinIndex = bins[j];

                // cpp HACK (SpectrumList_Agilent.cpp:704-707): "frame 25, bin 99 of
                // Test_ShewFromUimf returns a null spectrum but still comes back as non-empty".
                // cpp only pays for the probe on the LAST listed bin of each frame, which is
                // where it saw the problem; keep that so index building stays cheap.
                if (j + 1 == bins.Length && ReadDriftScan(reader, frameNumber, driftBinIndex) is null)
                    continue;

                int scanId = (i * driftBinsPerFrame) + driftBinIndex;
                _index.Add(new IndexEntry
                {
                    Index = _index.Count,
                    Id = "scanId=" + scanId.ToString(CultureInfo.InvariantCulture),
                    RowNumber = i,
                    ScanId = scanId,
                    ScanType = AgScanType.Scan,
                    IsImsDrift = true,
                    FrameNumber = frameNumber,
                    FrameIndex = i,
                    DriftBinIndex = driftBinIndex,
                });
            }
        }
    }

    /// <summary>
    /// Reads one drift bin — cpp <c>FrameImpl::getScan</c> (MidacData.cpp:467-479). Returns null
    /// where cpp throws, so callers can apply cpp's skip-the-bin behaviour.
    /// </summary>
    private static IMidacSpecDataMs? ReadDriftScan(IMidacImsReader reader, int frameNumber, int driftBinIndex)
    {
        IMidacSpecDataMs? specData = null;
        try { reader.FrameMs(frameNumber, driftBinIndex, MidacSpecFormat.ZeroBounded, true, ref specData); }
        catch { return null; }
        return specData;
    }

    /// <inheritdoc/>
    public string VendorCentroidName => "Agilent/MassHunter peak picking";

    /// <inheritdoc/>
    /// <remarks>
    /// MHDAC centroids by being asked for PeakElseProfile storage instead of ProfileElsePeak -
    /// the same one-enum difference as cpp getPeakSpectrumByRow vs getProfileSpectrumByRow
    /// (MassHunterData.cpp:706-714). It cannot centroid non-TOF devices, so cpp gates on device
    /// type (SpectrumList_Agilent.cpp:313-315) and falls back to its own detector; we do the
    /// same by returning the profile spectrum, which SpectrumList_PeakPicker then re-picks.
    /// Ion mobility spectra never reach here - they return from their own branches below,
    /// matching cpp setting canCentroid=false for them.
    /// </remarks>
    public Spectrum GetCentroidSpectrum(int index, bool getBinaryData, IntegerSet msLevelsToCentroid)
        => GetSpectrumImpl(index, ToDetailLevel(getBinaryData), msLevelsToCentroid);

    /// <inheritdoc/>
    public Spectrum GetCentroidSpectrum(int index, DetailLevel detailLevel, IntegerSet msLevelsToCentroid)
        => GetSpectrumImpl(index, detailLevel, msLevelsToCentroid);

    /// <inheritdoc/>
    public override Spectrum GetSpectrum(int index, bool getBinaryData = false)
        => GetSpectrumImpl(index, ToDetailLevel(getBinaryData), msLevelsToCentroid: null);

    /// <inheritdoc/>
    /// <remarks>
    /// Overridden, as cpp's is, so a request below <see cref="DetailLevel.FullMetadata"/> does not
    /// decode an ion mobility frame. Skyline asks for the ms level, retention time and precursors
    /// of every spectrum it then decides whether to read.
    /// </remarks>
    public override Spectrum GetSpectrum(int index, DetailLevel detailLevel)
        => GetSpectrumImpl(index, detailLevel, msLevelsToCentroid: null);

    private static DetailLevel ToDetailLevel(bool getBinaryData)
        => getBinaryData ? DetailLevel.FullData : DetailLevel.FullMetadata;

    /// <summary>MHDAC only centroids TOF-family devices; cpp SpectrumList_Agilent.cpp:313-315.</summary>
    private bool CanVendorCentroid =>
        _raw.DeviceType != DeviceType.Quadrupole && _raw.DeviceType != DeviceType.TandemQuadrupole;

    private Spectrum GetSpectrumImpl(int index, DetailLevel detailLevel, IntegerSet? msLevelsToCentroid)
    {
        if (index < 0 || index >= _index.Count)
            throw new ArgumentOutOfRangeException(nameof(index));
        var ie = _index[index];
        bool getBinaryData = detailLevel >= DetailLevel.FullData;

        if (ie.IsNonMs) return BuildNonMsSpectrum(index, ie, detailLevel);
        if (ie.IsImsCombined) return BuildImsCombinedSpectrum(index, ie, detailLevel);
        if (ie.IsImsDrift) return BuildImsDriftSpectrum(index, ie, detailLevel);

        var rec = _raw.GetScanRecord(ie.RowNumber);

        var spec = new Spectrum
        {
            Index = index,
            Id = ie.Id,
        };

        spec.ScanList.Set(CVID.MS_no_combination);
        var scan = new Scan
        {
            InstrumentConfiguration = _defaultIc,
        };
        spec.ScanList.Scans.Add(scan);

        int msLevel = TranslateAsMsLevel(ie.ScanType, rec.MSLevel);
        var spectrumType = TranslateAsSpectrumType(ie.ScanType);

        // Polarity.
        if (rec.IonPolarity == AgPolarity.Positive) spec.Params.Set(CVID.MS_positive_scan);
        else if (rec.IonPolarity == AgPolarity.Negative) spec.Params.Set(CVID.MS_negative_scan);

        // Run-level base peak / TIC / RT come from the scan record (faster than the full spec).
        // cpp routes base-peak-intensity / TIC through float arrays
        // (BinaryData<float> getBpcIntensities / getTicIntensities), so the rendered cvParam
        // value picks up boost lexical_cast<string>(float) precision = 6 significant figures.
        // Cast to float here to mirror — without this, the SDK's full-precision double
        // produces 12-digit values that miss the cpp reference by per-spectrum string diff.
        // Base peak m/z and RT come from the scan record; the base peak INTENSITY and the TIC do
        // not. cpp indexes the cached TIC/BPC chromatograms by row (SpectrumList_Agilent.cpp:
        // 215-216), and on centroided QTOF runs those disagree with the scan record by up to 12%.
        // Both arrays are float, hence the float rendering. Fall back to the scan record when the
        // SDK gave us no chromatogram or the row is out of range.
        var (ticIntensities, bpcIntensities) = _raw.ChromatogramIntensities;
        int row = ie.RowNumber;
        spec.Params.Set(CVID.MS_base_peak_m_z, rec.BasePeakMZ, CVID.MS_m_z);
        spec.Params.Set(CVID.MS_base_peak_intensity,
            row >= 0 && row < bpcIntensities.Length ? bpcIntensities[row] : (float)rec.BasePeakIntensity,
            CVID.MS_number_of_detector_counts);
        spec.Params.Set(CVID.MS_total_ion_current,
            row >= 0 && row < ticIntensities.Length ? ticIntensities[row] : (float)rec.Tic,
            CVID.MS_number_of_detector_counts);
        scan.Set(CVID.MS_scan_start_time, rec.RetentionTime, CVID.UO_minute);

        // Precursor: cpp uses MZOfInterest from the ScanRecord plus full spectrum metadata for
        // charge / intensity. For msLevel > 1 product/precursor scans we wire the isolation
        // window target from MZOfInterest.
        double mzOfInterest = rec.MZOfInterest;
        bool isNeutralLossOrGain = ie.ScanType == AgScanType.NeutralLoss || ie.ScanType == AgScanType.NeutralGain;
        Precursor? precursor = null;
        if (msLevel > 1 && mzOfInterest > 0)
        {
            precursor = new Precursor();
            if (ie.ScanType == AgScanType.PrecursorIon)
            {
                var product = new Product();
                product.IsolationWindow.Set(CVID.MS_isolation_window_target_m_z, mzOfInterest, CVID.MS_m_z);
                spec.Products.Add(product);
            }
            else if (isNeutralLossOrGain)
            {
                scan.Set(CVID.MS_analyzer_scan_offset, mzOfInterest, CVID.MS_m_z);
            }
            else
            {
                precursor.IsolationWindow.Set(CVID.MS_isolation_window_target_m_z, mzOfInterest, CVID.MS_m_z);
                var selected = new SelectedIon();
                selected.Set(CVID.MS_selected_ion_m_z, mzOfInterest, CVID.MS_m_z);
                precursor.SelectedIons.Add(selected);
            }
            CVID activation = TranslateAsActivation(_raw.DeviceType);
            precursor.Activation.Set(activation == CVID.CVID_Unknown ? CVID.MS_CID : activation);
            precursor.Activation.Set(CVID.MS_collision_energy, rec.CollisionEnergy, CVID.UO_electronvolt);
            spec.Precursors.Add(precursor);
        }

        // All-ions promotion, cpp SpectrumList_Agilent.cpp:263-284. An MS1 acquired with a
        // non-zero collision energy is an all-ions (All Ions MS/MS) scan: everything was
        // fragmented without isolating a precursor, so cpp reports it as MSn with a single
        // precursor spanning the whole scan range. cpp's guard is
        // `1 == msLevel || (2 == msLevel && isIonMobilityScan)`; this is the non-IM path, so
        // only the msLevel == 1 half can apply here - BuildImsDriftSpectrum carries the other.
        //
        // Without this the entire file is mislabelled: AE_30Apr19_negESI_0001.d came out as 723
        // ms-level-1 spectra with no precursorList, where cpp emits 723 ms-level-2 spectra with
        // one precursor each.
        bool reportMs2ForAllIons = false;
        if (msLevel == 1 && rec.CollisionEnergy > 0)
        {
            msLevel = 2;
            spectrumType = CVID.MS_MSn_spectrum;
            reportMs2ForAllIons = true;
            precursor = new Precursor();
            CVID allIonsActivation = TranslateAsActivation(_raw.DeviceType);
            precursor.Activation.Set(allIonsActivation == CVID.CVID_Unknown ? CVID.MS_CID : allIonsActivation);
            precursor.Activation.Set(CVID.MS_collision_energy, rec.CollisionEnergy, CVID.UO_electronvolt);
            spec.Precursors.Add(precursor);
        }

        spec.Params.Set(CVID.MS_ms_level, msLevel);
        spec.Params.Set(spectrumType);

        // Everything below needs the spectrum read, peaks included. cpp returns here below full
        // metadata (SpectrumList_Agilent.cpp:289). The isolation target and collision energy above
        // come from the scan record and are returned, because Skyline reads every MS/MS precursor
        // at instant metadata to skip DIA windows it has no targets in: without them it decodes
        // every MS/MS scan to make that check. The precursor charge, intensity and parent scan
        // come only from the read below. An all-ions or neutral-loss window spans the measured
        // mass range, also only known from that read, so those precursors are left out here.
        if (detailLevel < DetailLevel.FullMetadata)
        {
            if (reportMs2ForAllIons || isNeutralLossOrGain)
                spec.Precursors.Clear();
            return spec;
        }

        // cpp SpectrumList_Agilent.cpp:313 - `canCentroid && msLevelsToCentroid.contains(msLevel)`,
        // evaluated against the PROMOTED msLevel (cpp promotes at :270, gates at :313), which is
        // why this sits after the promotion above rather than at the entry point.
        bool doCentroid = msLevelsToCentroid?.Contains(msLevel) ?? false;

        // Pull the full spectrum to get peaks + scan-window range. Cpp prefers profile when
        // available unless centroiding is requested; we follow the same default.
        // A failure here used to be swallowed (`catch { specData = null; }`), which turned an
        // unreadable spectrum into a silently empty one: defaultArrayLength=0, no binary arrays,
        // no scan window — indistinguishable from a genuinely empty scan. cpp wraps the same SDK
        // call in CATCH_AND_FORWARD (MassHunterData.cpp:706-710) and lets the error out of
        // SpectrumList_Agilent::spectrum, so the conversion fails loudly instead of writing
        // wrong data. Match that.
        bool preferProfile = _raw.HasProfileData && !(doCentroid && CanVendorCentroid);
        IBDASpecData? specData = _raw.GetSpectrumByRow(ie.RowNumber, preferProfile);

        if (specData is not null)
        {
            var range = specData.MeasuredMassRange;
            if (range is not null)
                scan.ScanWindows.Add(new ScanWindow(range.Start, range.End, CVID.MS_m_z));

            // Profile-vs-centroid CV. mzML wants exactly one of these per spectrum.
            bool isProfile = specData.MSStorageMode == MSStorageMode.ProfileSpectrum;
            spec.Params.Set(isProfile ? CVID.MS_profile_spectrum : CVID.MS_centroid_spectrum);

            // cpp SpectrumList_Agilent.cpp:339-340: when the SDK reports centroided storage on
            // a non-IM scan, tag the scan window so consumers know the lower/upper limits came
            // from the centroided peak range (specData.MeasuredMassRange) rather than the
            // configured acquisition window. mzML doesn't have a CVID for this so cpp uses a
            // bare userParam.
            if (!isProfile && scan.ScanWindows.Count > 0)
                scan.ScanWindows[^1].UserParams.Add(new UserParam("centroided min/max"));

            // cpp SpectrumList_Agilent.cpp:375-387: for NL/NG (and all-ions MS2) the precursor
            // needs a broad isolation window covering the whole scan mass range plus a sentinel
            // selected ion at the midpoint — mzML's selectedIonList has minOccurs=1, so omitting
            // it produces an invalid file. The "real" precursor info lives in MS_analyzer_scan_offset
            // (set earlier on the scan) for NL/NG, and there's no specific precursor m/z, so cpp
            // synthesizes a placeholder mid-window ion to satisfy the schema.
            if (precursor is not null && (reportMs2ForAllIons || isNeutralLossOrGain) && range is not null)
            {
                double width = (range.End - range.Start) * 0.5;
                double targetMz = range.Start + width;
                precursor.IsolationWindow.Set(CVID.MS_isolation_window_target_m_z, targetMz, CVID.MS_m_z);
                precursor.IsolationWindow.Set(CVID.MS_isolation_window_lower_offset, width, CVID.MS_m_z);
                precursor.IsolationWindow.Set(CVID.MS_isolation_window_upper_offset, width, CVID.MS_m_z);
                var sentinel = new SelectedIon();
                sentinel.Set(CVID.MS_selected_ion_m_z, targetMz, CVID.MS_m_z);
                precursor.SelectedIons.Add(sentinel);
            }

            // Fill in precursor charge + intensity from the full spectrum data when present.
            if (precursor is not null && precursor.SelectedIons.Count > 0)
            {
                int chargeOut = 0;
                if (specData.GetPrecursorCharge(out chargeOut) && chargeOut > 0)
                    precursor.SelectedIons[0].Set(CVID.MS_charge_state, chargeOut);
                double intensityOut = 0;
                if (specData.GetPrecursorIntensity(out intensityOut) && intensityOut > 0)
                    precursor.SelectedIons[0].Set(CVID.MS_peak_intensity, intensityOut, CVID.MS_number_of_detector_counts);
                int parentScanId = specData.ParentScanId;
                if (parentScanId > 0)
                    precursor.SpectrumId = "scanId=" + parentScanId.ToString(CultureInfo.InvariantCulture);
            }

            int n = specData.TotalDataPoints;
            spec.DefaultArrayLength = n;
            // Unconditional, as cpp SpectrumList_Agilent.cpp:416-419 is: inside
            // DetailLevel_FullData it calls setMZIntensityArrays() with empty vectors and then
            // fills them, so a spectrum with zero points still carries
            // <binaryDataArrayList count="2"> holding two empty arrays. Guarding on n > 0
            // dropped the element entirely. Same defect as the ones fixed in
            // SpectrumList_Sciex and SpectrumList_Shimadzu.
            if (getBinaryData)
            {
                double[] x = specData.XArray ?? Array.Empty<double>();
                float[] y = specData.YArray ?? Array.Empty<float>();
                int len = Math.Min(Math.Min(x.Length, y.Length), n);
                if (isProfile && len >= 3)
                    (x, y) = TrimProfileZeros(x, y, len);
                else
                    y = SliceFloat(y, len);
                var doubleY = new double[y.Length];
                for (int i = 0; i < y.Length; i++) doubleY[i] = y[i];
                spec.SetMZIntensityArrays(SliceDouble(x, y.Length), doubleY, CVID.MS_number_of_detector_counts);

                // cpp SpectrumList_Agilent.cpp:514-533: lowest/highest observed m/z come from
                // the first / last non-zero-intensity points in the trimmed data. The "first
                // 10" window for lowest is a perf shortcut from cpp — Agilent profile data
                // begins with framing zeros, so the first non-zero typically lies in the first
                // few samples; capping at 10 avoids scanning the whole array. Highest scans
                // backward from the end. With centroided data (or post-trim profile), the
                // first/last samples are already non-zero so the loops short-circuit.
                if (x.Length > 0 && y.Length > 0)
                {
                    int loBound = Math.Min(10, y.Length);
                    for (int i = 0; i < loBound; i++)
                    {
                        if (y[i] > 0)
                        {
                            spec.Params.Set(CVID.MS_lowest_observed_m_z, x[i], CVID.MS_m_z);
                            break;
                        }
                    }
                    for (int i = y.Length - 1; i >= 0; i--)
                    {
                        if (y[i] > 0)
                        {
                            spec.Params.Set(CVID.MS_highest_observed_m_z, x[i], CVID.MS_m_z);
                            break;
                        }
                    }
                }
            }
        }
        else
        {
            spec.Params.Set(CVID.MS_centroid_spectrum);
        }

        return spec;
    }

    /// <summary>
    /// Builds one ion-mobility drift-bin spectrum — the <c>isIonMobilityScan &amp;&amp;
    /// !combineIonMobilitySpectra</c> path of cpp <c>SpectrumList_Agilent::spectrum</c>. The
    /// per-scan metadata that cpp reads off <c>MidacScanRecord</c> (MidacData.cpp:346-427) comes
    /// from the frame's <c>SpectrumDetails</c>; the peaks come from
    /// <c>FrameMs(frame, bin, ZeroBounded)</c> (cpp <c>FrameImpl::getScan</c>).
    /// </summary>
    private Spectrum BuildImsDriftSpectrum(int index, IndexEntry ie, DetailLevel detailLevel)
    {
        bool getBinaryData = detailLevel >= DetailLevel.FullData;
        var reader = _raw.ImsReader ?? throw new IOException(
            $"[SpectrumList_Agilent] {_raw.Path} reports ion-mobility data but MIDAC could not open it");

        var spec = new Spectrum { Index = index, Id = ie.Id };
        spec.ScanList.Set(CVID.MS_no_combination);
        var scan = new Scan { InstrumentConfiguration = _defaultIc };
        spec.ScanList.Scans.Add(scan);

        IMidacFrameInfo? frameInfo = null;
        try { frameInfo = reader.FrameInfo(ie.FrameNumber); } catch { /* SDK may throw on a bad frame */ }
        var details = frameInfo?.SpectrumDetails;

        // cpp MidacScanRecord accessors, in the same order SpectrumList_Agilent::spectrum uses them.
        int msLevel = 1;
        var scanType = AgScanType.Scan;
        double retentionTime = 0, mzOfInterest = 0, collisionEnergy = 0;
        if (details is not null)
        {
            msLevel = details.MsLevel == MidacLevel.MSMS ? 2 : 1;              // MidacData.cpp:356-359
            scanType = (AgScanType)(int)details.MsScanType;                   // MidacData.cpp:361-364
            if (details.IonPolarity == MidacPolarity.Positive) spec.Params.Set(CVID.MS_positive_scan);
            else if (details.IonPolarity == MidacPolarity.Negative) spec.Params.Set(CVID.MS_negative_scan);

            var acqTimes = details.AcqTimeRanges;                             // MidacData.cpp:351-354
            if (acqTimes is { Length: > 0 } && acqTimes[0] is not null) retentionTime = acqTimes[0].Min;

            var mzRanges = details.MzOfInterestRanges;                        // MidacData.cpp:391-394
            if (mzRanges is { Length: > 0 } && mzRanges[0] is { IsEmpty: false }) mzOfInterest = mzRanges[0].Center;

            // MidacData.cpp:406-415 — ramped CE reports (min, max); cpp takes the max of the two.
            var energy = details.FragmentationEnergyRange;
            if (energy is not null) collisionEnergy = Math.Max(energy.Min, energy.Max);
        }

        var spectrumType = TranslateAsSpectrumType(scanType);
        scan.Set(CVID.MS_scan_start_time, retentionTime, CVID.UO_minute);

        // MidacData reports DeviceType_Unknown (MidacData.cpp:198-201), so cpp's
        // translateAsActivationType yields plain MS_CID for every IM precursor.
        bool isNeutralLossOrGain = scanType == AgScanType.NeutralLoss || scanType == AgScanType.NeutralGain;
        Precursor? precursor = null;
        if (msLevel > 1 && mzOfInterest > 0)
        {
            precursor = new Precursor();
            if (scanType == AgScanType.PrecursorIon)
            {
                var product = new Product();
                product.IsolationWindow.Set(CVID.MS_isolation_window_target_m_z, mzOfInterest, CVID.MS_m_z);
                spec.Products.Add(product);
            }
            else if (isNeutralLossOrGain)
            {
                scan.Set(CVID.MS_analyzer_scan_offset, mzOfInterest, CVID.MS_m_z);
            }
            else
            {
                precursor.IsolationWindow.Set(CVID.MS_isolation_window_target_m_z, mzOfInterest, CVID.MS_m_z);
                var selected = new SelectedIon();
                selected.Set(CVID.MS_selected_ion_m_z, mzOfInterest, CVID.MS_m_z);
                precursor.SelectedIons.Add(selected);
            }
            precursor.Activation.Set(CVID.MS_CID);
            precursor.Activation.Set(CVID.MS_collision_energy, collisionEnergy, CVID.UO_electronvolt);
            spec.Precursors.Add(precursor);
        }

        // All-ions promotion (cpp SpectrumList_Agilent.cpp:263-284): an MS1 — or, in IM data, an
        // already-MS2 — frame acquired with a non-zero collision energy becomes an MSn spectrum
        // with one precursor spanning the whole scan range.
        bool reportMs2ForAllIons = false;
        // ReSharper disable once ConditionIsAlwaysTrueOrFalse
        if ((msLevel == 1 || msLevel == 2) && collisionEnergy > 0)
        {
            msLevel = 2;
            spectrumType = CVID.MS_MSn_spectrum;
            reportMs2ForAllIons = true;
            precursor = new Precursor();
            precursor.Activation.Set(CVID.MS_CID);
            precursor.Activation.Set(CVID.MS_collision_energy, collisionEnergy, CVID.UO_electronvolt);
            spec.Precursors.Add(precursor);
        }
        spec.Params.Set(CVID.MS_ms_level, msLevel);
        spec.Params.Set(spectrumType);

        // Everything below needs the drift scan decoded. cpp returns here below full metadata
        // (SpectrumList_Agilent.cpp:289). An all-ions or neutral-loss window spans the drift
        // scan's m/z range, so such a precursor is not complete yet and is left out: Skyline
        // takes the first precursors any level returns as final.
        if (detailLevel < DetailLevel.FullMetadata)
        {
            if (reportMs2ForAllIons || isNeutralLossOrGain)
                spec.Precursors.Clear();
            return spec;
        }

        var driftScan = ReadDriftScan(reader, ie.FrameNumber, ie.DriftBinIndex);

        double driftTime = 0;
        var driftRanges = driftScan?.DriftTimeRanges;                          // MidacData.cpp:683
        if (driftRanges is { Length: > 0 } && driftRanges[0] is not null) driftTime = driftRanges[0].Min;
        scan.Set(CVID.MS_ion_mobility_drift_time, driftTime, CVID.UO_millisecond);

        // Scan window defaults to the frame's m/z range and narrows to the drift scan's own
        // first/last sample when it has any (cpp SpectrumList_Agilent.cpp:351-371).
        double lowerLimit = 0, upperLimit = 0;
        var frameMzRange = frameInfo?.MzRange;
        if (frameMzRange is not null) { lowerLimit = frameMzRange.Min; upperLimit = frameMzRange.Max; }

        double[] xArray = driftScan?.XArray ?? Array.Empty<double>();
        float[] yArray = driftScan?.YArray ?? Array.Empty<float>();
        if (xArray.Length > 0)
        {
            lowerLimit = xArray[0];
            upperLimit = xArray[^1];
            double tic = 0;
            for (int i = 0; i < yArray.Length; i++) tic += yArray[i];
            spec.Params.Set(CVID.MS_total_ion_current, tic, CVID.MS_number_of_detector_counts);
        }
        scan.ScanWindows.Add(new ScanWindow(lowerLimit, upperLimit, CVID.MS_m_z));

        if (reportMs2ForAllIons || isNeutralLossOrGain)
        {
            // Claim a target window that encompasses all ions, plus a mid-window sentinel so
            // mzML's minOccurs=1 selectedIonList is satisfied (cpp :375-387).
            precursor ??= AddBarePrecursor(spec);
            double width = (upperLimit - lowerLimit) * 0.5;
            double targetMz = lowerLimit + width;
            precursor.IsolationWindow.Set(CVID.MS_isolation_window_target_m_z, targetMz, CVID.MS_m_z);
            precursor.IsolationWindow.Set(CVID.MS_isolation_window_lower_offset, width, CVID.MS_m_z);
            precursor.IsolationWindow.Set(CVID.MS_isolation_window_upper_offset, width, CVID.MS_m_z);
            var sentinel = new SelectedIon();
            sentinel.Set(CVID.MS_selected_ion_m_z, targetMz, CVID.MS_m_z);
            precursor.SelectedIons.Add(sentinel);
        }

        // IM drift scans are always profile: cpp forces MSStorageMode_ProfileSpectrum and
        // canCentroid=false for them (SpectrumList_Agilent.cpp:346-349, :406-409).
        spec.Params.Set(CVID.MS_profile_spectrum);

        int n = Math.Min(xArray.Length, yArray.Length);
        double[] mz;
        float[] intensity;
        if (xArray.Length < 3)
        {
            mz = SliceDouble(xArray, n);
            intensity = SliceFloat(yArray, n);
        }
        else
        {
            (mz, intensity) = TrimProfileZeros(xArray, yArray, n);
        }

        var intensityAsDouble = new double[intensity.Length];
        for (int i = 0; i < intensity.Length; i++) intensityAsDouble[i] = intensity[i];

        // cpp routes IM spectra through SpectrumList_MetadataFixer::calculatePeakMetadata
        // (:504-513): base peak / lowest / highest come from the non-zero samples only, and the
        // TIC set above is replaced by the same pass's total.
        var metadata = SpectrumListMetadataFixer.Calculate(mz, intensityAsDouble);
        if (mz.Length > 0)
        {
            spec.Params.Set(CVID.MS_base_peak_intensity, metadata.BasePeakIntensity, CVID.MS_number_of_detector_counts);
            spec.Params.Set(CVID.MS_base_peak_m_z, metadata.BasePeakMz, CVID.MS_m_z);
            spec.Params.Set(CVID.MS_lowest_observed_m_z, metadata.LowestMz, CVID.MS_m_z);
            spec.Params.Set(CVID.MS_highest_observed_m_z, metadata.HighestMz, CVID.MS_m_z);
        }
        spec.Params.Set(CVID.MS_total_ion_current, metadata.TotalIntensity, CVID.MS_number_of_detector_counts);

        spec.DefaultArrayLength = mz.Length;
        if (getBinaryData)
            spec.SetMZIntensityArrays(mz, intensityAsDouble, CVID.MS_number_of_detector_counts);

        return spec;
    }

    /// <summary>Adds an empty precursor for the all-ions / neutral-loss sentinel window when the
    /// scan record didn't supply one (cpp reaches <c>precursors.back()</c> only after one of the
    /// two blocks above has pushed one, so this is defensive).</summary>
    private static Precursor AddBarePrecursor(Spectrum spec)
    {
        var precursor = new Precursor();
        precursor.Activation.Set(CVID.MS_CID);
        spec.Precursors.Add(precursor);
        return precursor;
    }

    /// <summary>
    /// Builds an ion-mobility-combined spectrum (one per MIDAC frame). Mirrors cpp
    /// <c>SpectrumList_Agilent::spectrum</c> when <c>config_.combineIonMobilitySpectra=true</c>:
    /// drift_time on the scan as the midpoint of the frame's drift-time range, TIC from
    /// the frame info, and a 3-array binary payload (m/z + intensity + raw ion mobility)
    /// built by walking the frame's non-empty drift bins via MIDAC <c>FrameMs</c>.
    /// </summary>
    private Spectrum BuildImsCombinedSpectrum(int index, IndexEntry ie, DetailLevel detailLevel)
    {
        bool getBinaryData = detailLevel >= DetailLevel.FullData;
        var spec = new Spectrum
        {
            Index = index,
            Id = ie.Id,
        };
        spec.ScanList.Set(CVID.MS_no_combination);
        var scan = new Scan { InstrumentConfiguration = _defaultIc };
        spec.ScanList.Scans.Add(scan);

        var reader = _raw.ImsReader;
        if (reader is null)
        {
            spec.DefaultArrayLength = 0;
            return spec;
        }

        IMidacFrameInfo? frameInfo = null;
        try { frameInfo = reader.FrameInfo(ie.FrameNumber); }
        catch { /* SDK may throw for malformed frames */ }
        if (frameInfo is null)
        {
            spec.DefaultArrayLength = 0;
            return spec;
        }

        // Per-frame metadata. MS level comes from SpectrumDetails.MsLevel (cpp
        // MidacData.cpp:358 — MSMS → 2, else 1). Spectrum-type CVID derives from MsScanType
        // (cpp uses the same translateAsSpectrumType helper as non-IM scans).
        int msLevel = 1;
        CVID specType = CVID.MS_MS1_spectrum;
        double collisionEnergy = 0;
        try
        {
            var details = frameInfo.SpectrumDetails;
            if (details is not null)
            {
                int level = (int)(object)details.MsLevel!;
                msLevel = level == 2 ? 2 : 1;
                int scanTypeInt = (int)(object)details.MsScanType!;
                specType = TranslateAsSpectrumType((AgScanType)scanTypeInt);
                // ReSharper disable once EmptyGeneralCatchClause
                try { collisionEnergy = details.FragmentationEnergyRange?.Max ?? 0; } catch { }
            }
        }
        catch { /* defensive */ }

        // All-ions promotion: cpp SpectrumList_Agilent.cpp:264-284 promotes msLevel==1 with
        // CE>0 to msLevel=2 + MS_MSn_spectrum + a synthetic precursor (handled below).
        bool reportMs2ForAllIons = false;
        if (msLevel == 1 && collisionEnergy > 0)
        {
            msLevel = 2;
            specType = CVID.MS_MSn_spectrum;
            reportMs2ForAllIons = true;
        }
        bool isMs2 = msLevel == 2 || reportMs2ForAllIons;
        spec.Params.Set(CVID.MS_ms_level, msLevel);
        spec.Params.Set(specType);
        // Polarity tag — read from the SpectrumDetails enum (IMidacMsDetailsSpec.IonPolarity)
        // by integer value to avoid coupling to whichever subnamespace the enum lives in.
        // cpp's translateAsPolarityType maps Positive→MS_positive_scan, Negative→MS_negative_scan.
        try
        {
            var details = frameInfo.SpectrumDetails;
            if (details is not null)
            {
                int polInt = (int)(object)details.IonPolarity!;
                if (polInt == 0) spec.Params.Set(CVID.MS_positive_scan);
                else if (polInt == 1) spec.Params.Set(CVID.MS_negative_scan);
            }
        }
        catch { /* defensive */ }

        // RT from the frame's acquisition-time range start. cpp uses
        // scanRecordPtr->getRetentionTime() which sources the same MIDAC field for IM.
        try
        {
            double rt = frameInfo.AcqTimeRange?.Min ?? 0;
            scan.Set(CVID.MS_scan_start_time, rt, CVID.UO_minute);
        }
        // ReSharper disable once EmptyGeneralCatchClause
        catch { }

        // Drift-time midpoint, in milliseconds. cpp SpectrumList_Agilent.cpp:300.
        try
        {
            var dt = frameInfo.DriftTimeRange;
            if (dt is not null)
            {
                double mid = (dt.Min + dt.Max) / 2.0;
                scan.Set(CVID.MS_ion_mobility_drift_time, mid, CVID.UO_millisecond);
            }
        }
        // ReSharper disable once EmptyGeneralCatchClause
        catch { }

        // Frame-level TIC from the frame info; cpp does the same in :299. Note that for empty
        // frames cpp's accumulate over yArray returns NaN (uninitialized init value with the
        // boost accumulate signature) — emit NaN explicitly when the frame's Tic is 0 AND no
        // drift bins yield data (handled at end of method).
        double frameTic = double.NaN;
        try { frameTic = frameInfo.Tic; }
        // ReSharper disable once EmptyGeneralCatchClause
        catch { }

        // Scan window from the frame's m/z range. cpp Reader_Agilent_Detail.cpp:175 emits
        // (mzRange.start, mzRange.end) as MS m/z scan window.
        try
        {
            var mz = frameInfo.MzRange;
            if (mz is not null)
                scan.ScanWindows.Add(new ScanWindow(mz.Min, mz.Max, CVID.MS_m_z));
        }
        // ReSharper disable once EmptyGeneralCatchClause
        catch { }

        // For all-ions MSn frames cpp emits a synthetic precursor with a broad isolation
        // window covering the scan range (see SpectrumList_Agilent.cpp:375-387 — the same
        // sentinel-precursor pattern we used for NL/NG, kept here so combineIMS MSn spectra
        // satisfy mzML's selectedIonList minOccurs=1).
        if (isMs2)
        {
            var precursor = new Precursor();
            try
            {
                var mz = frameInfo.MzRange;
                if (mz is not null)
                {
                    double width = (mz.Max - mz.Min) * 0.5;
                    double targetMz = mz.Min + width;
                    precursor.IsolationWindow.Set(CVID.MS_isolation_window_target_m_z, targetMz, CVID.MS_m_z);
                    precursor.IsolationWindow.Set(CVID.MS_isolation_window_lower_offset, width, CVID.MS_m_z);
                    precursor.IsolationWindow.Set(CVID.MS_isolation_window_upper_offset, width, CVID.MS_m_z);
                    var sentinel = new SelectedIon();
                    sentinel.Set(CVID.MS_selected_ion_m_z, targetMz, CVID.MS_m_z);
                    precursor.SelectedIons.Add(sentinel);
                }
            }
            // ReSharper disable once EmptyGeneralCatchClause
            catch { }
            precursor.Activation.Set(CVID.MS_CID);
            if (collisionEnergy > 0)
                precursor.Activation.Set(CVID.MS_collision_energy, collisionEnergy, CVID.UO_electronvolt);
            spec.Precursors.Add(precursor);
        }

        // Everything below needs the frame's drift bins decoded, which costs as much as reading
        // the spectrum. cpp returns before opening the frame for anything short of full metadata
        // (SpectrumList_Agilent.cpp:289); the frame info above is already in hand, so its TIC is
        // still reported.
        if (detailLevel < DetailLevel.FullMetadata)
        {
            if (!double.IsNaN(frameTic))
                spec.Params.Set(CVID.MS_total_ion_current, frameTic, CVID.MS_number_of_detector_counts);
            spec.Params.Set(CVID.MS_profile_spectrum);
            return spec;
        }

        // Combined spectrum payload. cpp MidacData.cpp:515-576 walks each non-empty drift bin
        // via FrameMs(frameIndex+1, bin, format, mergeFlag=true, out specData) and appends
        // (m/z, intensity, drift_time) tuples across bins. Between bins it inserts a
        // zero-intensity sentinel point at the previous bin's last m/z to maintain stair-step
        // separation in the merged 1-D representation.
        //
        // ignoreZeroIntensityPoints (msconvert --ignoreMissingZeroSamples; cpp
        // SpectrumList_Agilent.cpp:434 / :541) switches the MIDAC request format to ZeroTrimmed,
        // drops any zero-intensity sample that survives it, and skips the per-bin trailing
        // sentinel — see cpp MidacData.cpp:549, :559 and :567. It changes defaultArrayLength as
        // well as the arrays, because both getCombinedSpectrumData and
        // getCombinedSpectrumDataSize take the flag.
        var specFormat = _ignoreZeroIntensityPoints
            ? MidacSpecFormat.ZeroTrimmed
            : MidacSpecFormat.ZeroBounded;
        // Points are appended straight into the spectrum's own arrays, pre-sized from the last
        // frame of the same MS level, rather than into growing lists that are copied afterwards.
        // A combined frame can hold a million or more points, so each avoided copy and regrowth
        // saves large-object-heap allocations and the full GCs they cause. Without binary data
        // only the summary values below are needed, so the points are not kept at all.
        // With binary data, all three arrays are always emitted - cpp does so even for empty
        // frames so consumers see a consistent structure (defaultArrayLength=0, three empty arrays).
        DetachableList<double>? mzData = null, intensityData = null, driftTimeData = null;
        if (getBinaryData)
        {
            int capacity = GetImsCombinedCapacityHint(msLevel);
            mzData = AddBinaryDataArray(spec, CVID.MS_m_z_array, CVID.MS_m_z, capacity);
            intensityData = AddBinaryDataArray(spec, CVID.MS_intensity_array, CVID.MS_number_of_detector_counts, capacity);
            driftTimeData = AddBinaryDataArray(spec, CVID.MS_raw_ion_mobility_array, CVID.UO_millisecond, capacity);
        }
        int pointCount = 0;
        double lastMz = 0, previousMz = 0;  // The last two m/z values emitted, for the bin sentinel
        double minMz = double.MaxValue, maxMz = 0;
        double computedTic = 0;
        double basePeakIntensity = 0;
        double basePeakMz = 0;
        try
        {
            short[]? bins = null;
            // ReSharper disable once EmptyGeneralCatchClause
            try { bins = reader.NonEmptyDriftBins(ie.FrameNumber); } catch { }
            if (bins is not null)
            {
                IMidacSpecDataMs? specData = null;
                foreach (var bin in bins)
                {
                    try { reader.FrameMs(ie.FrameNumber, bin, specFormat, true, ref specData); }
                    catch { continue; }
                    if (specData is null) continue;
                    var x = specData.XArray;
                    var y = specData.YArray;
                    if (x is null || y is null) continue;
                    int n = Math.Min(x.Length, y.Length);
                    if (n == 0) continue;
                    double driftTime = 0;
                    // ReSharper disable once EmptyGeneralCatchClause
                    try { driftTime = specData.DriftTimeRanges?[0]?.Min ?? 0; } catch { }
                    for (int i = 0; i < n; i++)
                    {
                        // cpp MidacData.cpp:558-560 — "ZeroTrimmed may actually have some zeros
                        // in it", so the explicit skip is still required.
                        if (_ignoreZeroIntensityPoints && y[i] == 0) continue;
                        double mz = x[i];
                        double intensity = y[i];
                        if (mzData is not null)
                        {
                            mzData.Add(mz);
                            intensityData!.Add(intensity);
                            driftTimeData!.Add(driftTime);
                        }
                        previousMz = lastMz;
                        lastMz = mz;
                        pointCount++;
                        if (intensity > 0)
                        {
                            computedTic += intensity;
                            if (mz < minMz) minMz = mz;
                            if (mz > maxMz) maxMz = mz;
                            if (intensity > basePeakIntensity)
                            {
                                basePeakIntensity = intensity;
                                basePeakMz = mz;
                            }
                        }
                    }
                    // One trailing sentinel after each bin's payload — cpp MidacData.cpp:
                    // 567-575 calls this out as a workaround for ZeroBounded missing the
                    // final trailing zero. m/z extrapolated by the last bin-internal delta;
                    // intensity 0; drift time = same as the bin we just emitted. cpp gates the
                    // whole block on !ignoreZeroIntensityPoints (MidacData.cpp:567).
                    if (!_ignoreZeroIntensityPoints && pointCount >= 2)
                    {
                        double sentinelMz = lastMz + (lastMz - previousMz);
                        if (mzData is not null)
                        {
                            mzData.Add(sentinelMz);
                            intensityData!.Add(0);
                            driftTimeData!.Add(driftTime);
                        }
                        previousMz = lastMz;
                        lastMz = sentinelMz;
                        pointCount++;
                    }
                }
            }
        }
        catch { /* fall through with whatever we accumulated */ }

        // Emit TIC. cpp's accumulate(yArray.begin(), yArray.end(), 0) initializes to int 0
        // and casts to double, so empty frames give 0.0 (not NaN). Prefer the frame-info
        // Tic when finite; fall back to the accumulated sum.
        double ticOut = !double.IsNaN(frameTic) ? frameTic : computedTic;
        spec.Params.Set(CVID.MS_total_ion_current, ticOut, CVID.MS_number_of_detector_counts);

        spec.DefaultArrayLength = pointCount;
        if (getBinaryData)
            SetImsCombinedCapacityHint(msLevel, pointCount);
        if (pointCount > 0 && minMz != double.MaxValue)
        {
            spec.Params.Set(CVID.MS_lowest_observed_m_z, minMz, CVID.MS_m_z);
            spec.Params.Set(CVID.MS_highest_observed_m_z, maxMz, CVID.MS_m_z);
        }
        if (basePeakIntensity > 0)
        {
            spec.Params.Set(CVID.MS_base_peak_m_z, basePeakMz, CVID.MS_m_z);
            spec.Params.Set(CVID.MS_base_peak_intensity, basePeakIntensity, CVID.MS_number_of_detector_counts);
        }
        // Spectrum representation: cpp marks IM combined frames as profile (MidacData.cpp
        // forces MSStorageMode_ProfileSpectrum at line 348).
        spec.Params.Set(CVID.MS_profile_spectrum);

        return spec;
    }

    /// <summary>
    /// Adds an empty binary data array to <paramref name="spec"/>, tagged the way
    /// <see cref="Spectrum.SetMZIntensityArrays"/> tags its arrays, and returns its data buffer
    /// pre-sized to <paramref name="capacity"/>.
    /// </summary>
    private static DetachableList<double> AddBinaryDataArray(Spectrum spec, CVID arrayType, CVID units, int capacity)
    {
        var array = new BinaryDataArray();
        array.Set(arrayType, "", units);
        array.Data.Capacity = capacity;
        spec.BinaryDataArrays.Add(array);
        return array.Data;
    }

    /// <summary>
    /// Expected point count for the next IM-combined frame at <paramref name="msLevel"/>: the
    /// last one seen plus 1/8 headroom, so a slightly larger frame does not force a regrowth.
    /// </summary>
    private int GetImsCombinedCapacityHint(int msLevel)
    {
        int lastCount = _imsCombinedPointCounts[msLevel == 2 ? 2 : 1];
        return lastCount + lastCount / 8;
    }

    private void SetImsCombinedCapacityHint(int msLevel, int pointCount)
    {
        _imsCombinedPointCounts[msLevel == 2 ? 2 : 1] = pointCount;
    }

    /// <summary>
    /// Builds a UV/DAD spectrum from <see cref="AgilentRawData.GetNonMsSpectrumByRow"/>.
    /// Mirrors cpp <c>SpectrumList_Agilent::getNonMsSpectrum</c>: tags MS_EMR_spectrum +
    /// MS_profile_spectrum, emits wavelength + intensity arrays, computes
    /// MS_lowest/highest_observed_wavelength from the first / last non-zero intensity points.
    /// </summary>
    private Spectrum BuildNonMsSpectrum(int index, IndexEntry ie, DetailLevel detailLevel)
    {
        bool getBinaryData = detailLevel >= DetailLevel.FullData;
        var spec = new Spectrum
        {
            Index = index,
            Id = ie.Id,
        };
        spec.Params.Set(CVID.MS_EMR_spectrum);
        spec.Params.Set(CVID.MS_profile_spectrum);

        spec.ScanList.Set(CVID.MS_no_combination);
        var scan = new Scan { InstrumentConfiguration = _defaultIc };
        spec.ScanList.Scans.Add(scan);

        // Even the start time comes from reading the trace, which cpp does at every level
        // (getNonMsSpectrum). Below full metadata only what needs no read is returned.
        if (detailLevel < DetailLevel.FullMetadata)
            return spec;

        var sd = _raw.GetNonMsSpectrumByRow(ie.RowNumber);
        if (sd is null)
        {
            spec.DefaultArrayLength = 0;
            return spec;
        }

        try
        {
            var rt = sd.AcquiredTimeRange;
            if (rt is not null && rt.Length > 0)
                scan.Set(CVID.MS_scan_start_time, rt[0].Start, CVID.UO_minute);
        }
        catch { /* non-fatal */ }

        double[] wavelengths = sd.XArray ?? Array.Empty<double>();
        float[] yArray = sd.YArray ?? Array.Empty<float>();
        int n = Math.Min(wavelengths.Length, yArray.Length);
        spec.DefaultArrayLength = n;

        // lowest/highest observed wavelength: first/last non-zero intensity points. cpp only
        // checks the first 10 / last n for the lower bound in a quirk we mirror exactly.
        if (n > 0)
        {
            int scanLow = Math.Min(10, n);
            for (int i = 0; i < scanLow; i++)
            {
                if (yArray[i] != 0f)
                {
                    spec.Params.Set(CVID.MS_lowest_observed_wavelength, wavelengths[i], CVID.UO_nanometer);
                    break;
                }
            }
            for (int i = n - 1; i > 0; i--)
            {
                if (yArray[i] != 0f)
                {
                    spec.Params.Set(CVID.MS_highest_observed_wavelength, wavelengths[i], CVID.UO_nanometer);
                    break;
                }
            }
        }

        if (getBinaryData && n > 0)
        {
            var w = new BinaryDataArray();
            w.Set(CVID.MS_wavelength_array, "", CVID.UO_nanometer);
            w.Data.Capacity = n;
            for (int i = 0; i < n; i++) w.Data.Add(wavelengths[i]);
            var y = new BinaryDataArray();
            y.Set(CVID.MS_intensity_array, "", CVID.MS_number_of_detector_counts);
            y.Data.Capacity = n;
            for (int i = 0; i < n; i++) y.Data.Add(yArray[i]);
            spec.BinaryDataArrays.Add(w);
            spec.BinaryDataArrays.Add(y);
        }

        return spec;
    }

    /// <summary>
    /// Mirrors the cpp Agilent profile-zero-filter: profile spectra return mostly-zero pairs;
    /// keep only points adjacent to at least one non-zero, plus the outermost zeros so consumers
    /// see the m/z bounds. Returns trimmed arrays sized to the kept count.
    /// </summary>
    private static (double[] mz, float[] intensity) TrimProfileZeros(double[] x, float[] y, int n)
    {
        var mz = new double[n];
        var inten = new float[n];
        int idx = 0;
        int last = n;
        // Find first non-zero.
        int i = 0;
        while (i < last && y[i] == 0f) i++;
        if (i >= last) return (Array.Empty<double>(), Array.Empty<float>());
        // Emit one preceding zero to anchor the lower bound.
        if (i > 0) { mz[idx] = x[i - 1]; inten[idx] = 0f; idx++; }
        mz[idx] = x[i]; inten[idx] = y[i]; idx++;
        i++;
        while (i < last)
        {
            if (y[i] != 0f) { mz[idx] = x[i]; inten[idx] = y[i]; idx++; i++; continue; }
            // emit one zero adjacent to a non-zero, then skip over the zero run
            mz[idx] = x[i]; inten[idx] = 0f; idx++;
            int z = i + 1;
            while (z < last && y[z] == 0f) z++;
            if (z < last)
            {
                if (z > i + 1) { mz[idx] = x[z - 1]; inten[idx] = 0f; idx++; }
                mz[idx] = x[z]; inten[idx] = y[z]; idx++;
                i = z + 1;
            }
            else break;
        }
        Array.Resize(ref mz, idx);
        Array.Resize(ref inten, idx);
        return (mz, inten);
    }

    private static double[] SliceDouble(double[] src, int len)
    {
        if (len == src.Length) return src;
        var dst = new double[len];
        Array.Copy(src, dst, len);
        return dst;
    }

    private static float[] SliceFloat(float[] src, int len)
    {
        if (len == src.Length) return src;
        var dst = new float[len];
        Array.Copy(src, dst, len);
        return dst;
    }

    /// <summary>Maps Agilent MSScanType to mzML spectrum-type CVID. Mirrors cpp <c>translateAsSpectrumType</c>.</summary>
    public static CVID TranslateAsSpectrumType(AgScanType t) => t switch
    {
        AgScanType.Scan => CVID.MS_MS1_spectrum,
        AgScanType.ProductIon => CVID.MS_MSn_spectrum,
        AgScanType.PrecursorIon => CVID.MS_precursor_ion_spectrum,
        AgScanType.SelectedIon => CVID.MS_SIM_spectrum,
        AgScanType.TotalIon => CVID.MS_SIM_spectrum,
        AgScanType.MultipleReaction => CVID.MS_SRM_spectrum,
        AgScanType.NeutralLoss => CVID.MS_constant_neutral_loss_spectrum,
        AgScanType.NeutralGain => CVID.MS_constant_neutral_gain_spectrum,
        _ => CVID.MS_MS1_spectrum,
    };

    /// <summary>
    /// Maps Agilent MSScanType + scan-record MSLevel to a mzML ms_level integer. Cpp
    /// <c>translateAsMSLevel</c> returns 1 for SIM/TIC and -1 for PrecursorIon (which mzML can't
    /// represent — we coerce to 2 since pwiz cpp's caller does the same effectively).
    /// </summary>
    public static int TranslateAsMsLevel(AgScanType t, MSLevel recordLevel) => t switch
    {
        AgScanType.Scan => 1,
        AgScanType.SelectedIon => 1,
        AgScanType.TotalIon => 1,
        AgScanType.ProductIon => 2,
        AgScanType.MultipleReaction => 2,
        AgScanType.NeutralLoss => 2,
        AgScanType.NeutralGain => 2,
        AgScanType.PrecursorIon => 2,
        _ => recordLevel == MSLevel.MSMS ? 2 : 1,
    };

    /// <summary>Mirrors cpp <c>translateAsActivationType</c>.</summary>
    public static CVID TranslateAsActivation(DeviceType deviceType) => deviceType switch
    {
        DeviceType.IonTrap => CVID.MS_trap_type_collision_induced_dissociation,
        DeviceType.TandemQuadrupole or DeviceType.Quadrupole or DeviceType.QuadrupoleTimeOfFlight
            => CVID.MS_beam_type_collision_induced_dissociation,
        DeviceType.TimeOfFlight => CVID.MS_in_source_collision_induced_dissociation,
        _ => CVID.MS_CID,
    };

    /// <inheritdoc/>
    protected override void DisposeCore()
    {
        if (_ownsRaw) _raw.Dispose();
        base.DisposeCore();
    }
}
