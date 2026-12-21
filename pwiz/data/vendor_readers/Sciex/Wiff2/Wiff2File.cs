using Pwiz.Util.Misc;
using SCIEX.Apis.Data.v1;
using SCIEX.Apis.Data.v1.Contracts;

#pragma warning disable CA1707

namespace Pwiz.Vendor.Sciex.Wiff2;

/// <summary>
/// The one <see cref="ISampleDataApi"/> for the process, and the per-path reader counts that
/// decide who closes a file.
/// </summary>
/// <remarks>
/// <para><b>One api.</b> cpp's <c>WiffFile2.ipp</c> keeps a function-local
/// <c>static gcroot&lt;ISampleDataApi^&gt;</c> and we do the same, because an api per reader
/// leaks: every <c>CreateSampleDataApi</c> leaves a
/// <c>Clearcore2.RFLight.SampleDataProvider.SampleDataProviderServer</c> rooted by its own
/// periodic timer, and the SDK offers no shutdown - neither <see cref="ISampleDataApi"/> nor
/// <c>DataApiFactory</c> is <see cref="IDisposable"/>, and <c>CloseFile</c> closes a file, not
/// the server. Measured at ~34 KB per open, linear, with nothing able to release it.</para>
/// <para><b>Counts per path.</b> Sharing the api makes arbitration necessary: the SDK keeps one
/// pooled storage location (a SQLite connection) per path, and <c>CloseFile</c> purges it for
/// every reader on that path at once - which a reader with a request in flight sees as an
/// <c>ObjectDisposedException</c> or a SQLite misuse error, and the catch blocks in
/// <see cref="Wiff2File"/> would turn into empty spectra rather than a failure. Counting readers
/// per path, and closing only when the last one goes, removes that: when the count reaches zero
/// there is by definition no one left mid-request, and the close runs under the path's lock, so
/// a reader arriving while it is in progress is admitted only once it is done. Skyline reaches
/// the dangerous shape whenever it imports a multi-sample file as one replicate per sample,
/// because this reader is one per SAMPLE where cpp's is one per FILE.</para>
/// <para>Readers on different paths are deliberately NOT serialized against each other - they
/// share the api concurrently, as cpp's have for years.</para>
/// </remarks>
internal static class Wiff2Sdk
{
    // The cpp WiffFile2.ipp ships this license key in source; we re-use it.
    private const string LICENSE_KEY =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>"
        + "<license_key>"
        + "<company_name>Proteowizard</company_name>"
        + "<product_name>Sciex Data API</product_name>"
        + "<features />"
        + "<key_data>t6QaoUk9a7EedqZ/V/WAE98aSv1Z0tgvmnYXSveHSvLNChvDdMXh3A==</key_data>"
        + "</license_key>";

    /// <summary>
    /// Guards <see cref="s_paths"/> only, and is held for a dictionary lookup and nothing else.
    /// A path's count and sources are guarded by locking its <see cref="PathState"/>, which the
    /// last reader out holds across its <c>CloseFile</c> calls - see <see cref="RemoveReader"/>.
    /// Both are separate from <see cref="s_apiGate"/> on purpose: a reader's finalizer releases
    /// its claim under these locks, and the finalizer thread must not be able to stall behind
    /// the SDK initialization that creating the api runs.
    /// </summary>
    private static readonly object s_gate = new();

    /// <summary>Guards creating <see cref="s_api"/>, which can be slow.</summary>
    private static readonly object s_apiGate = new();

    private static ISampleDataApi? s_api;

    /// <summary>
    /// Per-path reader count and the sources to close when it reaches zero. Entries are never
    /// removed: the state for a path has to survive a count returning to zero, since the next
    /// reader on it starts the cycle again. The residue is one small entry per distinct path
    /// opened in the process.
    /// </summary>
    private static readonly Dictionary<string, PathState> s_paths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The shared api, created on first use. Deliberately not a <see cref="Lazy{T}"/> with
    /// <see cref="LazyThreadSafetyMode.ExecutionAndPublication"/>: that caches the factory's
    /// exception forever, so one transient failure - and this SDK's initialization is known to
    /// fail transiently on assembly resolution - would disable .wiff2 for the rest of the
    /// process. The api-per-open code this replaced recovered on the next attempt, and so does
    /// this: a throw leaves <see cref="s_api"/> null.
    /// </summary>
    internal static ISampleDataApi Api
    {
        get
        {
            lock (s_apiGate)
            {
                return s_api ??= new DataApiFactory { LicenseKey = LICENSE_KEY }.CreateSampleDataApi()
                    ?? throw new InvalidOperationException("CreateSampleDataApi returned null");
            }
        }
    }

    /// <summary>
    /// Counts a reader as open on <paramref name="sdkPath"/>. Waits for a last-reader close in
    /// progress on the path, so the caller's first SDK request cannot land inside it.
    /// </summary>
    internal static void AddReader(string sdkPath)
    {
        var state = StateFor(sdkPath);
        lock (state)
            state.OpenCount++;
    }

    /// <summary>
    /// Records sources for the last reader on <paramref name="sdkPath"/> to close.
    /// </summary>
    /// <remarks>
    /// The count is per PATH but <c>ISample.Sources</c> is per SAMPLE, and a multi-sample file is
    /// read as one reader per sample - so a reader that is not the last one out would otherwise
    /// close nothing and its sample's sources would never be released at all. Collecting them
    /// here hands every one of them to whoever does close.
    /// </remarks>
    internal static void AddSources(string sdkPath, ISourceFile[]? sources)
    {
        if (sources is null || sources.Length == 0)
            return;
        var state = StateFor(sdkPath);
        lock (state)
        {
            var known = state.Sources;
            foreach (var source in sources)
            {
                if (source is not null && !known.Contains(source))
                    known.Add(source);
            }
        }
    }

    /// <summary>
    /// Drops a reader from <paramref name="sdkPath"/> and, when it was the last one there, closes
    /// every source any reader on the path reported. Safe to call for a path never claimed, and
    /// from the finalizer thread.
    /// </summary>
    /// <remarks>
    /// The close happens under the path's lock, the same one <see cref="AddReader"/> takes to
    /// admit the next reader. Releasing the lock between the decrement and the close would let a
    /// new reader claim the path and start its first request in the gap, and the close would
    /// then purge the pool under it - the exact hazard the count exists to prevent. Under the
    /// lock the two orders are both safe: the new reader claims first and the count never
    /// reaches zero, or the close finishes first and the new reader's request re-creates the
    /// storage location. The lock is per path, so readers of other files never wait here.
    /// </remarks>
    internal static void RemoveReader(string sdkPath)
    {
        PathState? state;
        lock (s_gate)
            s_paths.TryGetValue(sdkPath, out state);
        // A path with no state, or a count already at zero, means nothing is open: a reader
        // whose constructor never claimed, or a second Dispose racing the first. Closing on
        // that basis would purge the pool under whoever opened the path next.
        if (state is null)
            return;
        lock (state)
        {
            if (state.OpenCount == 0 || --state.OpenCount > 0)
                return;
            var sources = state.Sources;
            state.Sources = new List<ISourceFile>();
            // Close every source, not just the first - multi-source wiff2 files (rare but the
            // SDK reports them) leave handles dangling otherwise.
            foreach (var source in sources)
            {
                // ReSharper disable once EmptyGeneralCatchClause
                try { Api.CloseFile(source); } catch { }
            }
        }
    }

    /// <summary>The path's state, created on first use.</summary>
    private static PathState StateFor(string sdkPath)
    {
        lock (s_gate)
        {
            if (!s_paths.TryGetValue(sdkPath, out var state))
                s_paths[sdkPath] = state = new PathState();
            return state;
        }
    }

    /// <summary>Locked on its own instance for every access to its fields.</summary>
    private sealed class PathState
    {
        internal int OpenCount;
        internal List<ISourceFile> Sources = new();
    }
}

/// <summary>
/// <see cref="AbstractWiffFile"/> implementation backed by the modern <see cref="ISampleDataApi"/> SDK
/// for <c>.wiff2</c> files. C# equivalent of pwiz cpp <c>WiffFile2Impl</c>. Lives in the
/// side-by-side <see cref="Wiff2LoadContext"/> so its compile-time references to bundled
/// (PKT=null) <c>SCIEX.Apis.Data.v1.Contracts</c> resolve correctly without conflicting with
/// the legacy <c>.wiff</c> path's signed Clearcore2 dlls in the default ALC.
/// </summary>
internal sealed class Wiff2File : AbstractWiffFile
{
    /// <summary>
    /// The path handed to the SDK, which is what the SDK pools its storage location under and so
    /// what <see cref="Wiff2Sdk"/> counts readers by. Not <see cref="WiffPath"/>, which keeps the
    /// caller's spelling for metadata. Note this is a normalized full path, not a canonical file
    /// identity: two spellings that <c>Path.GetFullPath</c> does not reconcile (a
    /// long-path prefix, a subst drive, a junction) still count separately.
    /// </summary>
    private readonly string _sdkPath;
    private readonly List<ISample> _allSamples;
    private readonly ISample _msSample;
    private readonly Wiff2Experiment[] _experiments;
    private int _disposed;

    public override string WiffPath { get; }
    public override int SampleNumber { get; }
    public override int SampleCount => _allSamples.Count;
    /// <summary>
    /// The open sample's name, with cpp's duplicate-count suffix applied when another sample in
    /// the file shares it (<c>WiffFile2.ipp:373-392</c> builds the same list). Taken from the
    /// whole sample list rather than <c>_msSample.SampleName</c>, since a duplicate's " (2)"
    /// can only be known from the names preceding it. Cached: the list does not change.
    /// </summary>
    public override string SampleName => _uniqueSampleName ??= ResolveUniqueSampleName();
    private string? _uniqueSampleName;

    public override string[] AllSampleNames
    {
        get
        {
            var names = new List<string>(_allSamples.Count);
            foreach (var s in _allSamples)
                names.Add(s.SampleName ?? string.Empty);
            return DisambiguateSampleNames(names);
        }
    }

    private string ResolveUniqueSampleName()
    {
        var unique = AllSampleNames;
        int index0 = SampleNumber - 1;
        return index0 >= 0 && index0 < unique.Length
            ? unique[index0]
            : _msSample.SampleName ?? string.Empty;
    }
    public override int ExperimentCount => _experiments.Length;
    public override AbstractWiffExperiment GetExperiment(int experimentIndex) => _experiments[experimentIndex];

    public override DateTime StartTimestampRaw
    {
        get
        {
            try
            {
                if (string.IsNullOrEmpty(_msSample.StartTimestamp)) return default;
                // cpp WiffFile2.ipp:484-500 parses the SDK timestamp with DateTime::Parse —
                // which for TZ-tagged input converts to system local — and then takes those
                // LOCAL components as a zone-less ptime. Whether that gets shifted to the host
                // zone afterwards is the caller's decision (Reader_ABI passes the config flag),
                // so this returns the parsed value and does not format or shift it.
                if (DateTime.TryParse(_msSample.StartTimestamp,
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None,
                        out var dt))
                    return dt;
            }
            // ReSharper disable once EmptyGeneralCatchClause
            catch { }
            return default;
        }
    }

    public override string? InstrumentModelName
    {
        get
        {
            try
            {
                foreach (var det in _msSample.InstrumentDetails ?? Array.Empty<IInstrumentDetail>())
                {
                    if (det.DeviceType == 0) return det.DeviceModelName;
                }
            }
            // ReSharper disable once EmptyGeneralCatchClause
            catch { }
            return null;
        }
    }

    public override string? InstrumentSerialNumber
    {
        get
        {
            try
            {
                foreach (var det in _msSample.InstrumentDetails ?? Array.Empty<IInstrumentDetail>())
                {
                    if (det.DeviceType == 0) return det.SerialNumber;
                }
            }
            // ReSharper disable once EmptyGeneralCatchClause
            catch { }
            return null;
        }
    }

    // wiff2 has no ADC traces or DAD data — cpp WiffFile2 always returns 0 / empty.
    public override int AdcChannelCount => 0;
    public override string GetAdcChannelName(int channelIndex) => string.Empty;
    public override (double[] Times, double[] Intensities) GetAdcTrace(int channelIndex)
        => (Array.Empty<double>(), Array.Empty<double>());
    public override bool HasDadData => false;
    public override (double[] Times, double[] Intensities) GetTotalWavelengthChromatogram()
        => (Array.Empty<double>(), Array.Empty<double>());

    public Wiff2File(string wiff2Path, int sampleIndex0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(wiff2Path);
        if (!File.Exists(wiff2Path)) throw new FileNotFoundException("WIFF2 not found", wiff2Path);
        WiffPath = wiff2Path;
        // The SCIEX.Apis SDK derives the sample/experiment/storage-location ids from this path
        // and resolves them through an ANSI native file layer (Clearcore2.SampleData
        // FileIdGenerator). A path with characters outside the current code page mangles that
        // lookup -> FileNotFoundException on the first GetExperiments/GetSpectra call. Feed it the
        // Windows 8.3 short name for any non-ASCII component (cpp's WiffFile2 sidesteps this by
        // handing the SDK a narrow ANSI-code-page std::string). WiffPath keeps the original for
        // metadata / SourceFile emission.
        _sdkPath = Filesystem.GetNonUnicodePath(Path.GetFullPath(wiff2Path));

        // Claim the path before the first SDK call rather than after the reads below have
        // succeeded, so that another reader's Dispose cannot close the file while this
        // constructor is between GetSamples and GetExperiments.
        Wiff2Sdk.AddReader(_sdkPath);
        try
        {
            var api = Wiff2Sdk.Api;
            var sampleRequest = api.RequestFactory.CreateSamplesReadRequest();
            sampleRequest.AbsolutePathToWiffFile = _sdkPath;

            _allSamples = new List<ISample>();
            var sampleReader = api.GetSamples(sampleRequest);
            while (sampleReader.MoveNext()) _allSamples.Add(sampleReader.GetCurrent());
            if (_allSamples.Count == 0) throw new InvalidDataException($"WIFF2 reports zero samples: {wiff2Path}");
            // Register before the range check: GetSamples has already opened the file, so a throw
            // from here on still has something to release. cpp closes allSamples[0]'s first
            // source for the same reason - it is the file-level handle.
            Wiff2Sdk.AddSources(_sdkPath, _allSamples[0].Sources);
            if (sampleIndex0 < 0 || sampleIndex0 >= _allSamples.Count)
                throw new ArgumentOutOfRangeException(nameof(sampleIndex0),
                    $"sample index {sampleIndex0} out of [0, {_allSamples.Count})");
            SampleNumber = sampleIndex0 + 1;
            _msSample = _allSamples[sampleIndex0];
            Wiff2Sdk.AddSources(_sdkPath, _msSample.Sources);

            var experimentRequest = api.RequestFactory.CreateExperimentsReadRequest(_msSample.Id, true);
            var sdkExperiments = new List<IExperiment>();
            var experimentReader = api.GetExperiments(experimentRequest);
            while (experimentReader.MoveNext()) sdkExperiments.Add(experimentReader.GetCurrent());
            var ztBins = BuildZtScanBins(sdkExperiments);
            _experiments = new Wiff2Experiment[sdkExperiments.Count];
            for (int i = 0; i < _experiments.Length; i++)
                _experiments[i] = new Wiff2Experiment(api, _msSample, sdkExperiments[i], ztBins?[i]);
        }
        catch
        {
            // Release the claim, and close the file if that leaves nobody on this path. The
            // sources registered above are exactly what makes this possible: a constructor that
            // throws never gets a Dispose, so this is the only chance to unlock the file.
            CloseIfLastReader();
            throw;
        }
    }

    /// <summary>
    /// Detects a ZT Scan acquisition and maps each TOFMSMS experiment to its bin within the
    /// quadrupole sweep; null for anything that is not a ZT Scan. See <see cref="ZtScanBin"/>.
    ///
    /// Unlike the legacy container, wiff2 stores the CE ramp endpoints verbatim
    /// (CERampStart / CERampStop) alongside a "ZTScan" group name, so no reconstruction from the
    /// lossy CE / CES pair is needed here. Both are programmatic method keys rather than rendered
    /// labels, so this detection is not sensitive to the acquisition software's language.
    /// </summary>
    private ZtScanBin?[]? BuildZtScanBins(List<IExperiment> sdkExperiments)
    {
        try
        {
            var api = Wiff2Sdk.Api;
            var method = api.GetMsMethodParameters(api.RequestFactory.CreateMethodParametersReadRequest(_msSample.Id));
            if (method?.Experiments is null) return null;

            double rampStart = 0, rampEnd = 0;
            bool isZtScan = false, haveRamp = false;
            foreach (var methodExperiment in method.Experiments)
            {
                if (!string.Equals(methodExperiment.GroupName, "ZTScan", StringComparison.OrdinalIgnoreCase)) continue;
                isZtScan = true;
                if (TryReadParameter(methodExperiment, "CERampStart", out rampStart)
                    && TryReadParameter(methodExperiment, "CERampStop", out rampEnd))
                {
                    haveRamp = true;
                    break;
                }
            }
            if (!isZtScan || !haveRamp || rampStart == rampEnd) return null;

            var productIndices = new List<int>();
            for (int i = 0; i < sdkExperiments.Count; i++)
                if (sdkExperiments[i].ScanType == "TOFMSMS") productIndices.Add(i);
            // One bin is not a sweep; leave such a file on the SDK's value.
            if (productIndices.Count < 2) return null;

            var bins = new ZtScanBin?[sdkExperiments.Count];
            for (int bin = 0; bin < productIndices.Count; bin++)
                bins[productIndices[bin]] = new ZtScanBin(rampStart, rampEnd, bin, productIndices.Count);
            return bins;
        }
        catch { return null; }
    }

    /// <summary>Reads a named MS-method parameter as a double; false when absent or unparsable.</summary>
    private static bool TryReadParameter(
        SCIEX.Apis.Data.v1.Contracts.MethodParameters.IExperiment methodExperiment, string key, out double value)
    {
        value = 0;
        if (methodExperiment.Parameters is null) return false;
        foreach (var parameter in methodExperiment.Parameters)
        {
            if (!string.Equals(parameter.Key, key, StringComparison.OrdinalIgnoreCase)) continue;
            if (parameter.Values is null) continue;
            foreach (var raw in parameter.Values)
            {
                if (raw is null) continue;
                if (raw is IConvertible)
                {
                    try
                    {
                        value = Convert.ToDouble(raw, System.Globalization.CultureInfo.InvariantCulture);
                        return true;
                    }
                    // ReSharper disable once EmptyGeneralCatchClause
                    catch { }
                }
                if (double.TryParse(raw.ToString(), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out value))
                    return true;
            }
        }
        return false;
    }

    public override void Dispose()
    {
        CloseIfLastReader();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// A reader dropped without <see cref="Dispose"/> would pin this path's reader count above
    /// zero forever, and no later reader on the path could ever close the file. The legacy
    /// <c>WiffFile</c> carries the same guard for the same reason.
    /// </summary>
    ~Wiff2File()
    {
        CloseIfLastReader();
    }

    /// <summary>
    /// Drops this reader's claim on the path and, if it was the last one, closes every source any
    /// reader on that path reported. Safe to call twice and from the finalizer.
    /// </summary>
    private void CloseIfLastReader()
    {
        // Interlocked rather than a bool: Dispose can race itself (a cancelled import unwinding
        // while the owning document is torn down), and a double release would drop the count
        // twice and purge the SDK's pooled storage location under a live sibling reader.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        // Null when the constructor threw before it reached the path - the argument and
        // existence checks come first - and the finalizer still runs for that object. Nothing
        // was claimed, and an exception escaping a finalizer terminates the process rather
        // than surfacing the original failure. The legacy WiffFile guards its fields the same way.
        if (_sdkPath is null)
            return;
        Wiff2Sdk.RemoveReader(_sdkPath);
    }
}

/// <summary><see cref="AbstractWiffExperiment"/> backed by the modern SCIEX <see cref="IExperiment"/>.</summary>
internal sealed class Wiff2Experiment : AbstractWiffExperiment
{
    private readonly ISampleDataApi _api;
    private readonly ISample _sample;
    private readonly IExperiment _exp;
    private (int[] Cycles, double[] RetentionTimes)? _cyclesCache;
    private bool _retentionFetchFailed;

    // Static flags mirroring cpp's framingZerosThrowsError / doCentroidThrowsError: once a
    // particular SDK option throws, disable it for the rest of the run rather than retrying.
    private static bool s_framingZerosThrowsError;
    private static bool s_doCentroidThrowsError;

    public Wiff2Experiment(ISampleDataApi api, ISample sample, IExperiment exp, ZtScanBin? ztScan = null)
    {
        _api = api;
        _sample = sample;
        _exp = exp;
        ZtScan = ztScan;
    }

    /// <inheritdoc/>
    public override ZtScanBin? ZtScan { get; }

    // "TOFMS" / "TOFMSMS" are what the ZenoTOF writes. Triple-quad style acquisitions (seen in
    // an ACO-CE compound optimization file) report "ProductIon" for their MS2 experiments and
    // "Q1MI" (Q1 multiple ion) for single-point Q1 monitoring, which is SIM: the legacy .wiff
    // SDK's SIM experiment type is the same Q1 MI scan. Like legacy SIM, it becomes one SIM
    // chromatogram per monitored ion, and spectra only when simAsSpectra is set.
    public override WiffExperimentType ExperimentType => ExperimentTypeFor(_exp.ScanType);

    /// <summary>The experiment type for an SDK <c>IExperiment.ScanType</c> string.</summary>
    internal static WiffExperimentType ExperimentTypeFor(string? scanType) => scanType switch
    {
        "TOFMS" => WiffExperimentType.MS,
        "TOFMSMS" => WiffExperimentType.Product,
        "ProductIon" => WiffExperimentType.Product,
        "Q1MI" => WiffExperimentType.SIM,
        "MRM" => WiffExperimentType.MRM,
        "SIM" => WiffExperimentType.SIM,
        _ => WiffExperimentType.MS,
    };

    /// <summary>
    /// True for a "Q1MI" (Q1 multiple ion) experiment: one measured intensity per monitored ion,
    /// each ion being the centre of its mass range's isolation window.
    /// </summary>
    internal static bool IsQ1MultipleIon(string? scanType) => scanType == "Q1MI";

    /// <summary>
    /// The monitored m/z of each mass range of a "Q1MI" experiment, in mass range order: the
    /// centre of its isolation window. Null for any other experiment, or if a range has none.
    /// </summary>
    internal static double[]? Q1MultipleIonMzs(IExperiment exp)
    {
        if (!IsQ1MultipleIon(exp.ScanType) || exp.MassRanges is not { Length: > 0 } ranges)
            return null;
        var mzs = new double[ranges.Length];
        for (int i = 0; i < ranges.Length; i++)
        {
            if (ranges[i]?.IsolationWindow is not IScanWindow iw)
                return null;
            mzs[i] = (iw.Start + iw.End) / 2;
        }
        return mzs;
    }

    public override WiffPolarity Polarity => _exp.IsPositivePolarityScan ? WiffPolarity.Positive : WiffPolarity.Negative;

    /// <inheritdoc/>
    public override (double Low, double High)? IsolationBounds =>
        _exp.MassRanges is { Length: > 0 } ranges && ranges[0]?.IsolationWindow is IScanWindow iw && iw.End > iw.Start
            ? (iw.Start, iw.End)
            : null;

    public override double StartMass => ScanRange?.Start ?? 0;

    public override double EndMass => ScanRange?.End ?? 0;

    /// <summary>
    /// The experiment's scanned m/z range: its selection window, or, on a "Q1MI" experiment
    /// where the SDK leaves that unbounded (0 to double.MaxValue), the span of the isolation
    /// windows Q1 actually transmitted.
    /// </summary>
    private (double Start, double End)? ScanRange
    {
        get
        {
            if (_exp.MassRanges is not { Length: > 0 } ranges || ranges[0] is not { } range)
                return null;
            if (IsQ1MultipleIon(_exp.ScanType) && range.SelectionWindow is not { End: < double.MaxValue })
            {
                double start = double.MaxValue, end = double.MinValue;
                foreach (var r in ranges)
                {
                    if (r?.IsolationWindow is not IScanWindow iw)
                        continue;
                    start = Math.Min(start, iw.Start);
                    end = Math.Max(end, iw.End);
                }
                if (start <= end)
                    return (start, end);
            }
            return range.SelectionWindow is IScanWindow sw ? (sw.Start, sw.End) : null;
        }
    }

    public override int CycleCount
    {
        get
        {
            EnsureCyclesLoaded();
            return _cyclesCache?.Cycles.Length ?? 0;
        }
    }

    public override double GetRetentionTime(int cycle1Based)
    {
        EnsureCyclesLoaded();
        if (_cyclesCache is { } c && cycle1Based >= 1 && cycle1Based <= c.RetentionTimes.Length)
            return c.RetentionTimes[cycle1Based - 1];
        return 0;
    }

    public override int GetMsLevelForCycle(int cycle1Based) => _exp.MsLevel <= 0 ? 1 : _exp.MsLevel;

    public override AbstractWiffSpectrum? GetSpectrum(int cycle1Based, bool addZeros, bool centroid)
    {
        double scanTime = GetRetentionTime(cycle1Based);
        // A "Q1MI" spectrum is one measured intensity per monitored ion, already a centroid:
        // the SDK's centroider turns it into an empty spectrum, and framing zeros (skipped for
        // centroid data, as in WiffFile) would break the point-per-mass-range m/z mapping.
        if (IsQ1MultipleIon(_exp.ScanType))
        {
            centroid = false;
            addZeros = false;
        }
        // No read here: cpp's Spectrum2Impl is built from the scan time alone and reads the SDK
        // spectrum only when asked for the precursor or the data (WiffFile2.ipp:741-852).
        return new Wiff2Spectrum(this, _exp, scanTime, addZeros, centroid, ZtScan);
    }

    public override (double[] Times, double[] Intensities) GetBpc()
    {
        // wiff2 SDK doesn't expose BPC (cpp WiffFile2.ipp:700-710 returns empty).
        return (Array.Empty<double>(), Array.Empty<double>());
    }

    private (double[] Times, double[] Intensities)? _ticCache;
    public override (double[] Times, double[] Intensities) GetTic()
    {
        if (_ticCache is { } cached) return cached;
        try
        {
            var req = _api.RequestFactory.CreateExperimentTicReadRequest();
            req.SampleId = _sample.Id;
            req.ExperimentId = _exp.Id;
            var tic = _api.GetExperimentTic(req);
            _ticCache = (tic.XValues ?? Array.Empty<double>(),
                         tic.YValues ?? Array.Empty<double>());
            return _ticCache.Value;
        }
        catch
        {
            _ticCache = (Array.Empty<double>(), Array.Empty<double>());
            return _ticCache.Value;
        }
    }

    // wiff2 MRM experiments are not read as transitions yet.
    public override IReadOnlyList<WiffMrmTarget> SrmTransitions => Array.Empty<WiffMrmTarget>();

    private IReadOnlyList<WiffSimTarget>? _simTargets;

    /// <summary>
    /// One SIM target per monitored ion of a "Q1MI" experiment. The SDK's mass ranges carry no
    /// dwell time, collision energy, schedule or compound name, so those are left at 0 / null.
    /// </summary>
    public override IReadOnlyList<WiffSimTarget> SimTransitions => _simTargets ??=
        Q1MultipleIonMzs(_exp)?.Select(mz => new WiffSimTarget
        {
            Mass = mz,
            DwellTimeMs = 0,
            CollisionEnergy = 0,
            StartTime = 0,
            EndTime = 0,
            CompoundName = null,
        }).ToArray() ?? Array.Empty<WiffSimTarget>();

    public override (double[] Times, double[] Intensities) GetSic(int transitionIndex)
    {
        if (transitionIndex < 0 || transitionIndex >= SimTransitions.Count)
            return (Array.Empty<double>(), Array.Empty<double>());
        var req = _api.RequestFactory.CreateMrmXicReadRequest();
        req.SampleId = _sample.Id;
        req.ExperimentId = _exp.Id;
        req.MassIndexes = new List<int> { transitionIndex };
        var reader = _api.GetMrmXic(req);
        if (!reader.MoveNext() || reader.GetCurrent() is not { } xic)
            return (Array.Empty<double>(), Array.Empty<double>());
        return (xic.XValues ?? Array.Empty<double>(), xic.YValues ?? Array.Empty<double>());
    }

    /// <summary>
    /// One metadata-only <c>GetSpectraInfo</c> request over the experiment's cycles. The SDK takes
    /// the precursor from the scan records with the same rules <c>GetSpectra</c> uses, so this
    /// matches <see cref="Wiff2Spectrum.HasPrecursorInfo"/> without reading the spectra.
    /// </summary>
    public override bool[]? GetHasPrecursorInfoByCycle()
    {
        EnsureCyclesLoaded();
        if (_cyclesCache is not { } c || c.Cycles.Length == 0 || c.RetentionTimes.Length != c.Cycles.Length)
            return null;
        try
        {
            var positions = CyclePositions(c.Cycles);
            var req = _api.RequestFactory.CreateSpectraInfoReadRequest();
            req.SampleId = _sample.Id;
            req.ExperimentId = _exp.Id;
            req.Range.Start = c.RetentionTimes[0];
            req.Range.End = c.RetentionTimes[^1];
            var result = new bool[c.Cycles.Length];
            var answered = new bool[c.Cycles.Length];
            var reader = _api.GetSpectraInfo(req);
            while (reader.MoveNext())
            {
                if (reader.GetCurrent() is not { } info || PositionOf(positions, info.Id) is not int index)
                    continue;
                result[index] = info.Precursor?.IsolationWindow is { } iso && iso.IsolationWindowTarget != 0;
                answered[index] = true;
            }
            // Every cycle must have its own answer; otherwise the caller reads the spectra, rather
            // than dropping the cycles this request left out.
            return Array.TrueForAll(answered, a => a) ? result : null;
        }
        catch (Exception e)
        {
            System.Diagnostics.Trace.TraceWarning($"[Wiff2File] reading precursor info failed, reading spectra instead: {e.Message}");
            return null;
        }
    }

    // wiff2 SDK doesn't surface per-cycle base-peak metadata; cpp's WiffFile2 path
    // skips emitting MS_base_peak_* on wiff2 spectra. Returning null lets the
    // SpectrumList omit those CV params (matching the cpp wiff2 references).
    public override (double Mz, double Intensity)? GetBasePeak(int cycle1Based) => null;

    private void EnsureCyclesLoaded()
    {
        if (_cyclesCache is not null || _retentionFetchFailed) return;
        try
        {
            var req = _api.RequestFactory.CreateExperimentCyclesReadRequest();
            req.SampleId = _sample.Id;
            req.ExperimentId = _exp.Id;
            var resp = _api.GetExperimentCycles(req);
            _cyclesCache = (resp.Cycles ?? Array.Empty<int>(),
                            resp.RetentionTimes ?? Array.Empty<double>());
        }
        catch
        {
            _retentionFetchFailed = true;
            _cyclesCache = (Array.Empty<int>(), Array.Empty<double>());
        }
    }

    /// <summary>cpp <c>Spectrum2Impl::getSpectrumWithOptions</c> port: fall back when
    /// AddFramingZeros / ConvertToCentroid throw and disable that option for the rest of the run.</summary>
    internal ISpectrum? FetchSpectrumWithRetry(double scanTime, bool addZeros, bool centroid)
    {
        addZeros = addZeros && !s_framingZerosThrowsError;
        centroid = centroid && !s_doCentroidThrowsError;
        try
        {
            return FetchSpectrum(scanTime, addZeros, centroid);
        }
        catch (Exception)
        {
            if (addZeros) { s_framingZerosThrowsError = true; return FetchSpectrumWithRetry(scanTime, false, centroid); }
            if (centroid) { s_doCentroidThrowsError = true; return FetchSpectrumWithRetry(scanTime, addZeros, false); }
            throw;
        }
    }

    private ISpectrum? FetchSpectrum(double scanTime, bool addZeros, bool centroid)
    {
        if (TryReadForward(scanTime, addZeros, centroid, out var spectrum))
            return spectrum;
        var reader = _api.GetSpectra(SpectraRequest(scanTime, scanTime, addZeros, centroid));
        return reader.MoveNext() ? reader.GetCurrent() : null;
    }

    private ISpectraReadRequest SpectraRequest(double start, double end, bool addZeros, bool centroid)
    {
        var req = _api.RequestFactory.CreateSpectraReadRequest();
        req.SampleId = _sample.Id;
        req.ExperimentId = _exp.Id;
        req.Range.Start = start;
        req.Range.End = end;
        req.AddFramingZeros = addZeros ? 1 : 0;
        req.ConvertToCentroid = centroid;
        req.CentroidOption = SCIEX.Apis.Data.v1.Types.CentroidOptions.IntensitySumAbove50Percent;
        return req;
    }

    // A request costs the SDK far more than a step of an open reader, and a run is read in cycle
    // order (spectra in time order, a ZT Scan sweep's bins a cycle at a time), so each experiment
    // keeps a reader over the rest of the run and steps it forward. A reader skips at most
    // MAX_FORWARD_SKIP spectra, which it decodes for nothing; any other request is read on its own.
    private const int MAX_FORWARD_SKIP = 4;

    private readonly object _forwardLock = new();
    private ForwardReader?[]? _forward;           // by (addZeros, centroid)
    private Dictionary<int, int>? _positions;     // cycle number -> position in _cyclesCache
    private bool _forwardFailed;

    /// <summary>
    /// The spectrum at <paramref name="scanTime"/> from this experiment's open reader with these
    /// options, opening one when the request follows the last one made with them. False when the
    /// spectrum has to be read on its own.
    /// </summary>
    private bool TryReadForward(double scanTime, bool addZeros, bool centroid, out ISpectrum? spectrum)
    {
        spectrum = null;
        EnsureCyclesLoaded();
        if (_forwardFailed || _cyclesCache is not { } c || c.RetentionTimes.Length != c.Cycles.Length)
            return false;
        int position = Array.BinarySearch(c.RetentionTimes, scanTime);
        if (position < 0)
            return false;
        lock (_forwardLock)
        {
            if (_positions == null)
            {
                // A time names one cycle only when the times strictly increase; a request by time
                // with a repeated one could read a different cycle than the reader hands out.
                for (int i = 1; i < c.RetentionTimes.Length; i++)
                {
                    if (c.RetentionTimes[i] <= c.RetentionTimes[i - 1])
                    {
                        _forwardFailed = true;
                        return false;
                    }
                }
                _positions = CyclePositions(c.Cycles);
            }
            _forward ??= new ForwardReader?[4];
            int key = (addZeros ? 2 : 0) + (centroid ? 1 : 0);
            var forward = _forward[key] ??= new ForwardReader();
            int previous = forward.LastRequested;
            forward.LastRequested = position;
            if (forward.Reader != null && (position < forward.Position || position - forward.Position > MAX_FORWARD_SKIP + 1))
                forward.Close();
            if (forward.Reader == null)
            {
                if (position != previous + 1)
                    return false;
                forward.Reader = _api.GetSpectra(SpectraRequest(scanTime, c.RetentionTimes[^1], addZeros, centroid));
                forward.Position = position - 1;
                forward.Current = null;
            }
            try
            {
                while (forward.Position < position)
                {
                    if (!forward.Reader.MoveNext())
                    {
                        forward.Close();
                        return false;
                    }
                    var next = forward.Reader.GetCurrent();
                    if (next is null || PositionOf(_positions, next.Id) is not int nextPosition || nextPosition <= forward.Position)
                    {
                        // Not the cycle numbering this reader relies on: read every spectrum on its own.
                        _forwardFailed = true;
                        forward.Close();
                        return false;
                    }
                    forward.Position = nextPosition;
                    forward.Current = next;
                }
            }
            catch
            {
                forward.Close();
                throw;
            }
            // Past the requested position: the reader had no spectrum for it, as a request for it alone would not.
            if (forward.Position != position)
                return false;
            spectrum = forward.Current;
            return true;
        }
    }

    private static Dictionary<int, int> CyclePositions(int[] cycles)
    {
        var positions = new Dictionary<int, int>(cycles.Length);
        for (int i = 0; i < cycles.Length; i++)
            positions[cycles[i]] = i;
        return positions;
    }

    /// <summary>The position of the cycle a spectrum's SDK id names, or null.</summary>
    private static int? PositionOf(Dictionary<int, int> positions, string? id) =>
        int.TryParse(id, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int cycle)
        && positions.TryGetValue(cycle, out int position)
            ? position
            : null;

    /// <summary>An open spectra reader over the rest of the run, and the spectrum it is on.</summary>
    private sealed class ForwardReader
    {
        public ISpectraReader? Reader;
        public int Position = -1;          // position of Current
        public ISpectrum? Current;
        public int LastRequested = -2;

        // The SDK's readers are not disposable; dropping one releases it.
        public void Close()
        {
            Reader = null;
            Current = null;
            Position = -1;
        }
    }
}

/// <summary>
/// <see cref="AbstractWiffSpectrum"/> backed by the modern SCIEX <see cref="ISpectrum"/>, read on
/// first use. Port of cpp <c>Spectrum2Impl</c>: the peaks come from a read with the requested
/// framing zeros and centroiding, and the precursor from whatever has been read already, or from a
/// plain read when nothing has (<c>getLastSpectrum</c>), so a metadata-only request never pays
/// for the SDK's centroider.
/// </summary>
internal sealed class Wiff2Spectrum : AbstractWiffSpectrum
{
    private readonly Wiff2Experiment _experiment;
    private readonly IExperiment _exp;
    private readonly double _scanTime;
    private readonly bool _addZeros;
    private readonly bool _centroid;
    private readonly ZtScanBin? _ztScan;

    private ISpectrum? _data;
    private bool _dataRead;
    private ISpectrum? _plain;
    private bool _plainRead;

    public Wiff2Spectrum(Wiff2Experiment experiment, IExperiment exp, double scanTime,
        bool addZeros, bool centroid, ZtScanBin? ztScan = null)
    {
        _experiment = experiment;
        _exp = exp;
        _scanTime = scanTime;
        _addZeros = addZeros;
        _centroid = centroid;
        _ztScan = ztScan;
    }

    // wiff2 reports profile data unless the SDK is asked to centroid (ConvertToCentroid), which
    // the spectrum list then marks itself; SIM ("Q1MI") spectra are marked centroid there too.
    public override bool CentroidMode => false;
    public override double[] XValues
    {
        get
        {
            var x = DataSpectrum?.XValues ?? Array.Empty<double>();
            // A "Q1MI" (Q1 multiple ion) experiment monitors one ion per mass range, and the SDK
            // reports each point's m/z as 0, so put each at its ion's m/z; anything that does not
            // fit that shape is left as is.
            if (Wiff2Experiment.Q1MultipleIonMzs(_exp) is not { } mzs || mzs.Length != x.Length || x.Any(v => v != 0))
                return x;
            return mzs;
        }
    }
    public override double[] YValues => DataSpectrum?.YValues ?? Array.Empty<double>();

    public override bool HasPrecursorInfo => Isolation is { } iso && iso.IsolationWindowTarget != 0;
    public override double PrecursorMz => Isolation?.IsolationWindowTarget ?? 0;
    public override int PrecursorCharge => Precursor?.PrecursorChargeState ?? 0;

    // cpp WiffFile2.ipp:732 — `Spectrum2Impl::getHasIsolationInfo()` is
    // `experiment->experimentType == Product`, i.e. only a product ion scan ("TOFMSMS", or
    // "ProductIon" on a triple-quad style acquisition) carries isolation info. cpp's
    // SpectrumList_ABI.cpp:172 gates the whole getIsolationInfo call on it, so a non-product
    // experiment emits no collision energy even when the SDK's ISpectrum happens to carry a
    // Precursor with a CE ramp (see CEOptPGMOG_redo.wiff2, where C# used to emit CE and cpp
    // emitted none).
    public override bool HasIsolationInfo => Wiff2Experiment.ExperimentTypeFor(_exp.ScanType) == WiffExperimentType.Product;

    // cpp WiffFile2.ipp:734-757 (Spectrum2Impl::getIsolationInfo). Note cpp's early returns:
    // a null Precursor, a null IsolationWindow, or a null CollisionEnergy all leave
    // collisionEnergy at its 0 initializer. cpp does NOT take fabs here (unlike the legacy
    // path), and SpectrumList_ABI.cpp:223 then drops any non-positive value.
    public override double CollisionEnergy
    {
        get
        {
            if (!HasIsolationInfo || Precursor is not { } precursor || precursor.IsolationWindow is null) return 0;
            // A ZT Scan bin's CE is a point on a hardware ramp the SDK does not record per bin —
            // ISpectrum.Precursor.CollisionEnergy reports the ramp MIDPOINT on every bin of the
            // sweep. Reconstruct it from the method's endpoints instead. See ZtScanBin.
            if (_ztScan is not null) return _ztScan.CollisionEnergy;
            var ce = precursor.CollisionEnergy;
            if (ce is null) return 0;
            double rampStart = ce.CollisionEnergyRampStart;
            double rampEnd = ce.CollisionEnergyRampEnd;
            if (rampStart == 0) return rampEnd;
            if (rampEnd == 0) return rampStart;
            return (rampEnd + rampStart) / 2;
        }
    }

    public override WiffActivation Activation
    {
        get
        {
            var fragMode = _exp.FragmentationMode;
            if (fragMode.HasValue
                && (fragMode.Value == SCIEX.Apis.Data.v1.Types.FragmentationMode.EAD
                    || fragMode.Value == SCIEX.Apis.Data.v1.Types.FragmentationMode.EAD_Conventional_Trapping))
                return WiffActivation.EAD;
            return WiffActivation.CID;
        }
    }

    // The wiff2 SDK's IIsolationWindow.LowerOffset/UpperOffset are misnamed — they're absolute
    // m/z bounds of the isolation window, not offsets from the target m/z. mzML expects
    // half-window-widths from the target. cpp's SpectrumList_ABI guards on both bounds being
    // > 0 before emitting offsets (ABI/SpectrumList_ABI.cpp:203); mirror that here so
    // unset/zero SDK values (which signal "no isolation window specified") don't produce
    // a bogus offset == target_m_z.
    public override double IsolationLowerOffset =>
        Isolation is not { } iso || iso.LowerOffset <= 0 || iso.UpperOffset <= 0
            ? 0
            : Math.Max(0, iso.IsolationWindowTarget - iso.LowerOffset);
    public override double IsolationUpperOffset =>
        Isolation is not { } iso || iso.LowerOffset <= 0 || iso.UpperOffset <= 0
            ? 0
            : Math.Max(0, iso.UpperOffset - iso.IsolationWindowTarget);
    public override double ElectronKineticEnergy => _exp.ElectronKe ?? 0;

    // cpp WiffFile2.ipp:194 — `Spectrum2Impl::getStartTime() { return scanTime; }`, where
    // scanTime is the cycle retention time the spectra read request was issued with. The wiff2
    // SDK has no per-spectrum StartRT of its own, so this IS the spectrum's start time; report
    // it here rather than leaving SpectrumList_Sciex to fall back to the experiment-cycle RT
    // (cpp has no such fallback — see the note there).
    public override double StartTimeMinutes => _scanTime;

    // Per the existing comment in SpectrumList_Sciex, the wiff2 SDK doesn't expose
    // per-cycle base-peak metadata; cpp emits these only for legacy WIFF.
    public override (double Mz, double Intensity)? BasePeak => null;

    public override WiffExperimentType ExperimentType => Wiff2Experiment.ExperimentTypeFor(_exp.ScanType);

    private IPrecursor? Precursor => MetadataSpectrum?.Precursor;

    private IIsolationWindow? Isolation => Precursor?.IsolationWindow;

    /// <summary>The read with the requested framing zeros and centroiding, made once.</summary>
    private ISpectrum? DataSpectrum
    {
        get
        {
            if (!_dataRead)
            {
                _data = _plainRead && !_addZeros && !_centroid
                    ? _plain
                    : _experiment.FetchSpectrumWithRetry(_scanTime, _addZeros, _centroid);
                _dataRead = true;
            }
            return _data;
        }
    }

    /// <summary>
    /// cpp <c>Spectrum2Impl::getLastSpectrum</c>: the spectrum already read, or a plain read
    /// (no framing zeros, no centroiding) when there is none - framing and centroiding change the
    /// peaks, not the precursor.
    /// </summary>
    private ISpectrum? MetadataSpectrum
    {
        get
        {
            if (_dataRead)
                return _data;
            if (!_plainRead)
            {
                _plain = _experiment.FetchSpectrumWithRetry(_scanTime, false, false);
                _plainRead = true;
            }
            return _plain;
        }
    }
}
