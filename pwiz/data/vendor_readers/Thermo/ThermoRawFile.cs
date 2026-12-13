// AI assistance: Codex (GPT-6) <noreply .at. openai.com>
using ThermoFisher.CommonCore.Data;
using ThermoFisher.CommonCore.Data.Business;
using ThermoFisher.CommonCore.Data.FilterEnums;
using ThermoFisher.CommonCore.Data.Interfaces;
using ThermoFisher.CommonCore.RawFileReader;

#pragma warning disable CA1707

namespace Pwiz.Vendor.Thermo;

/// <summary>
/// Thin managed wrapper around a thread-owned Thermo <c>IRawDataPlus</c>. C# equivalent of
/// pwiz::vendor_api::Thermo::RawFile (<c>RawFile.h/.cpp</c>).
/// </summary>
public sealed class ThermoRawFile : IDisposable
{
    // Mutable so Dispose() can null them out — the cpp `gcroot<>::reset()` equivalent.
    // The Thermo SDK's IRawDataPlus / IRawFileThreadManager hold the native file handle
    // through a CLR finalizer; just calling Dispose() on them isn't enough to release the
    // file lock. We need (a) Dispose them, (b) drop our managed references so the GC can
    // reach the SDK objects, (c) GC.Collect to run their finalizers. Without (b), the
    // SDK objects stay rooted via this ThermoRawFile (which the SpectrumList_Thermo /
    // ChromatogramList_Thermo wrappers keep alive), so GC.Collect can't reap them.
    private IRawFileThreadManager? _manager;
    private IRawDataPlus? _raw;
    private bool _disposed;

    /// <summary>The on-disk path the file was opened from.</summary>
    public string Filename { get; }

    /// <summary>The active SDK <see cref="IRawDataPlus"/> handle for the MS controller.
    /// Throws <see cref="ObjectDisposedException"/> after <see cref="Dispose()"/>.</summary>
    public IRawDataPlus Raw =>
        _raw ?? throw new ObjectDisposedException(nameof(ThermoRawFile));

    /// <summary>1-based index of the first MS scan in the file (cpp <c>RunHeader::FirstSpectrum</c>).</summary>
    public int FirstScan { get; }

    /// <summary>1-based index of the last MS scan in the file (cpp <c>RunHeader::LastSpectrum</c>).</summary>
    public int LastScan { get; }

    /// <summary>Run id used as the <c>id</c> on the emitted <see cref="Pwiz.Data.MsData.Run"/> —
    /// the source filename without its extension, matching cpp.</summary>
    public string RunId { get; }

    /// <summary>
    /// Acquisition timestamp exactly as the SDK reports it: the instrument's local-clock
    /// reading, carrying no time zone. Thermo does not tell us which zone it came from, which
    /// is why cpp treats it as the HOST's zone and shifts it - see
    /// <c>RawFileImpl::getCreationDate</c> and <c>ReaderConfig.FormatStartTimeStamp</c>.
    /// Formatting belongs to the reader, which knows the config; this stays raw.
    /// <see cref="DateTime.MinValue"/> when the SDK will not give one up.
    /// </summary>
    public DateTime CreationDateRaw { get; }

    /// <summary>Opens <paramref name="filename"/>, validates it carries usable MS data, selects
    /// the first MS controller, and reads the run header / acquisition timestamp.</summary>
    /// <exception cref="FileNotFoundException">No file at the given path.</exception>
    /// <exception cref="InvalidDataException">SDK reports the file is errored, mid-acquisition,
    /// or has no MS controllers.</exception>
    public ThermoRawFile(string filename)
    {
        ArgumentNullException.ThrowIfNull(filename);
        if (!File.Exists(filename))
            throw new FileNotFoundException("Thermo RAW file not found", filename);
        Filename = filename;

        // The SDK reports IsError for a symlink on Linux. Keep the supplied name for
        // the run and its diagnostics, and give only the SDK the final target.
        // Resolve from a full path so a bare file name anchors a relative link in this directory.
        string sdkPath = File.ResolveLinkTarget(Path.GetFullPath(filename), returnFinalTarget: true)?.FullName ?? filename;
        _manager = RawFileReaderAdapter.ThreadedFileFactory(sdkPath);
        try
        {
            _raw = _manager.CreateThreadAccessor();
            _raw.IncludeReferenceAndExceptionData = true;

            if (Raw.IsError)
                throw new InvalidDataException($"Thermo RAW file reports IsError: {filename}");
            if (Raw.InAcquisition)
                throw new InvalidDataException($"Thermo RAW file is still being acquired: {filename}");
            if (Raw.GetInstrumentCountOfType(Device.MS) == 0)
                throw new InvalidDataException($"Thermo RAW file has no MS controllers: {filename}");

            Raw.SelectInstrument(Device.MS, 1);

            var hdr = Raw.RunHeaderEx;
            FirstScan = hdr.FirstSpectrum;
            LastScan = hdr.LastSpectrum;
            RunId = Path.GetFileNameWithoutExtension(filename);
            try
            {
                CreationDateRaw = Raw.FileHeader.CreationDate;
            }
            catch { CreationDateRaw = default; }
        }
        catch
        {
            // ThreadedFileFactory opens the .raw file lazily on first access; if any
            // downstream probe fails (corrupt file, no MS controllers, etc.) release the
            // manager so the OS file lock drops. Otherwise Skyline's bad-file test-cleanup
            // fails with "process cannot access the file because it is being used by
            // another process".
            // ReSharper disable once EmptyGeneralCatchClause
            if (_raw is IDisposable rd) try { rd.Dispose(); } catch { }
            // ReSharper disable once EmptyGeneralCatchClause
            if (_manager is IDisposable md) try { md.Dispose(); } catch { }
            _raw = null;
            _manager = null;
            System.GC.Collect();
            System.GC.WaitForPendingFinalizers();
            throw;
        }
    }

    /// <summary>SDK <c>RetentionTimeFromScanNumber</c> in minutes for a 1-based scan number.</summary>
    public double RetentionTimeMinutes(int scanNumber) =>
        Raw.RetentionTimeFromScanNumber(scanNumber);

    /// <summary>Maps the SDK's <c>MSOrderType</c> for the given scan to a 1..10 ms level.
    /// Neutral-loss/-gain and parent-ion scans (<c>Nl</c>/<c>Ng</c>/<c>Par</c>) are MS2; unknown
    /// orders default to MS1 to mirror cpp.</summary>
    public int MsLevel(int scanNumber)
    {
        var order = Raw.GetFilterForScanNumber(scanNumber).MSOrder;
        return order switch
        {
            MSOrderType.Ms => 1,
            MSOrderType.Ms2 => 2,
            MSOrderType.Ms3 => 3,
            MSOrderType.Ms4 => 4,
            MSOrderType.Ms5 => 5,
            MSOrderType.Ms6 => 6,
            MSOrderType.Ms7 => 7,
            MSOrderType.Ms8 => 8,
            MSOrderType.Ms9 => 9,
            MSOrderType.Ms10 => 10,
            MSOrderType.Nl => 2,
            MSOrderType.Ng => 2,
            MSOrderType.Par => 2,
            _ => 1,
        };
    }

    /// <summary>Diagnostic: dump trailer key/value pairs matching one of the given substrings.</summary>
    public string DebugDumpTrailers(int scanNumber, params string[] labelSubstrings)
    {
        var sb = new System.Text.StringBuilder();
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            var hdr = Raw.GetTrailerExtraHeaderInformation();
            for (int i = 0; i < hdr.Length; i++)
            {
                string lbl = hdr[i].Label;
                bool keep = labelSubstrings.Length == 0;
                foreach (var s in labelSubstrings)
                    if (lbl.Contains(s, StringComparison.OrdinalIgnoreCase)) { keep = true; break; }
                if (!keep) continue;
                object? v = null;
                // ReSharper disable once EmptyGeneralCatchClause
                try { v = Raw.GetTrailerExtraValue(scanNumber, i); } catch { }
                sb.AppendLine(ci, $"  trailer[{i}] '{lbl}' = '{v}'");
            }
        }
        catch (Exception ex) { sb.AppendLine(ci, $"  trailer err: {ex.Message}"); }
        return sb.ToString();
    }

    /// <summary>Diagnostic: filter isolation widths per index for a scan.</summary>
    public double[] FilterIsolationWidths(int scanNumber)
    {
        var f = Raw.GetFilterForScanNumber(scanNumber);
        var result = new double[f.MassCount];
        for (int i = 0; i < f.MassCount; i++)
        {
            try { result[i] = f.GetIsolationWidth(i); }
            catch { result[i] = double.NaN; }
        }
        return result;
    }

    /// <summary>
    /// Reads (masses, intensities) for <paramref name="scanNumber"/>. When
    /// <paramref name="preferCentroid"/> is true, returns centroided peaks using whichever
    /// Thermo API matches the scan's analyzer: <c>GetCentroidStream</c> for FTMS profile
    /// scans, <c>Scan.ToCentroid(Scan.FromFile(...))</c> for non-FTMS profile scans. Scans
    /// already acquired as centroid or with no vendor centroider available fall through to
    /// the segmented stream.
    /// </summary>
    public (double[] Masses, double[] Intensities) GetPeaks(int scanNumber, bool preferCentroid)
    {
        if (preferCentroid)
        {
            var filter = Raw.GetFilterForScanNumber(scanNumber);
            if (filter.MassAnalyzer == MassAnalyzerType.MassAnalyzerFTMS)
            {
                // FTMS: the centroid stream is populated during acquisition.
                var stream = Raw.GetCentroidStream(scanNumber, true);
                if (stream?.Masses is { } m && stream.Intensities is { } i)
                    return (m, i);
            }
            else if (filter.ScanData == ScanDataType.Profile)
            {
                // Non-FTMS profile (e.g. ITMS): use Thermo's CommonCore centroider, which
                // wraps the same XRawfile label-data peak detector pwiz C++ uses via
                // GetLabelData. ToCentroid returns a Scan whose SegmentedScan holds the
                // centroided peaks (CentroidScan stays null — it's reserved for FTMS).
                var profile = Scan.FromFile(Raw, scanNumber, System.Globalization.CultureInfo.InvariantCulture);
                if (profile is not null && CanFragmentEverySegment(profile))
                {
                    var centroid = Scan.ToCentroid(profile);
                    if (centroid?.SegmentedScan is { Positions: { Length: > 0 } p2, Intensities: var intensities })
                        return (p2, intensities!);
                }
            }
        }

        var seg = Raw.GetSegmentedScanFromScanNumber(scanNumber, null);
        return (seg.Positions ?? Array.Empty<double>(), seg.Intensities ?? Array.Empty<double>());
    }

    /// <summary>
    /// True when every segment of <paramref name="scan"/> has enough points for the SDK's
    /// centroider to accept it.
    /// </summary>
    /// <remarks>
    /// <c>Scan.ToCentroid</c> cannot survive its own helper: it builds one
    /// <c>Fragment(i)</c> per segment, and <c>Fragment</c> returns NULL for any segment with
    /// fewer than two points, which <c>MergeSegments</c> then dereferences unguarded
    /// (<c>ThermoFisher.CommonCore.Data.Business.Scan</c>). So an empty profile scan crashes the
    /// centroider with a NullReferenceException rather than yielding no peaks: scan 2 of
    /// 20May24_P3_LHS_line_003.raw is an ITMS MS3 with <c>SegmentSizes [0]</c>, and it aborted
    /// the whole conversion.
    /// <para>cpp never meets this because XRawfile's <c>GetMassListFromScanNum</c> does its own
    /// centroiding and simply returns zero peaks; cpp emits that spectrum with
    /// <c>defaultArrayLength=0</c>. Declining here falls through to the segmented stream, which
    /// yields the same empty arrays.</para>
    /// </remarks>
    private static bool CanFragmentEverySegment(Scan scan)
    {
        var segmented = scan.SegmentedScan;
        var sizes = segmented?.SegmentSizes;
        if (segmented is null || sizes is null || segmented.SegmentCount == 0) return false;
        for (int i = 0; i < segmented.SegmentCount && i < sizes.Length; i++)
            if (sizes[i] < 2) return false;
        return true;
    }

    /// <summary>Native id string in pwiz's Thermo format (MS controller).</summary>
    public static string NativeId(int scanNumber) =>
        $"controllerType=0 controllerNumber=1 scan={scanNumber}";

    /// <summary>
    /// Native id string for any controller. The controllerType integer matches the cpp
    /// <c>ControllerType</c> enum (Win64): 0=MS, 1=Analog, 2=ADCard, 3=UV, 4=PDA, 5=Other.
    /// </summary>
    public static string NativeId(int scanNumber, Device controller, int controllerNumber) =>
        $"controllerType={(int)controller} controllerNumber={controllerNumber} scan={scanNumber}";

    /// <summary>Number of PDA controllers on the file (0 if none).</summary>
    public int PdaControllerCount
    {
        get { try { return Raw.GetInstrumentCountOfType(Device.Pda); } catch { return 0; } }
    }

    // ---- Instrument method isolation-width lookup ----
    // Older LTQ-class instruments often return 1.0 (or 0) from filter.GetIsolationWidth even
    // when the real method width was configured as e.g. 2.0. pwiz C++ parses the embedded
    // instrument-method text for "Isolation Width:" / "MS{n} Isolation Width:" lines and uses
    // them to fill in the gap — port of RawFile.cpp parseInstrumentMethod (1921+).
    private Dictionary<int, Dictionary<int, double>>? _widthBySegmentAndEvent;
    private Dictionary<int, Dictionary<int, double>>? _defaultWidthBySegmentAndMsLevel;
    private string _methodInstrumentModel = string.Empty;

    /// <summary>
    /// Instrument model named by an "Instrument model - X" line in the instrument method or
    /// status log, or empty when there is none.
    /// </summary>
    /// <remarks>
    /// cpp resolves the model from three sources in priority order (RawFile.cpp:361-399): this
    /// line first (parseInstrumentMethod runs before the rest of the constructor and sets
    /// instrumentModel_ at RawFile.cpp:1976), then InstrumentData.Model, then
    /// InstrumentData.Name. Older instruments leave BOTH SDK properties empty -
    /// MAT95XP-File001.RAW is one - and are identifiable only from the method text.
    /// </remarks>
    public string MethodInstrumentModel
    {
        get { EnsureMethodParsed(); return _methodInstrumentModel; }
    }

    /// <summary>Per-scan-event isolation width parsed from the instrument method; 0 if unknown.</summary>
    public double GetMethodIsolationWidth(int scanSegment, int scanEvent)
    {
        EnsureMethodParsed();
        return _widthBySegmentAndEvent!.TryGetValue(scanSegment, out var byEvent)
            && byEvent.TryGetValue(scanEvent, out var w)
                ? w : 0.0;
    }

    /// <summary>Per-msLevel default isolation width parsed from the instrument method; 0 if unknown.</summary>
    public double GetMethodDefaultIsolationWidth(int scanSegment, int msLevel)
    {
        EnsureMethodParsed();
        return _defaultWidthBySegmentAndMsLevel!.TryGetValue(scanSegment, out var byLvl)
            && byLvl.TryGetValue(msLevel, out var w)
                ? w : 0.0;
    }

    /// <summary>Diagnostic: returns a summary of parsed isolation-width lookups.</summary>
    public string DebugMethodIsolationWidths()
    {
        EnsureMethodParsed();
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("widthBySegmentAndEvent:");
        foreach (var (seg, byEvt) in _widthBySegmentAndEvent!)
            foreach (var (evt, w) in byEvt)
                sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"  seg={seg} evt={evt} width={w}");
        sb.AppendLine("defaultWidthBySegmentAndMsLevel:");
        foreach (var (seg, byLvl) in _defaultWidthBySegmentAndMsLevel!)
            foreach (var (lvl, w) in byLvl)
                sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"  seg={seg} msLevel={lvl} width={w}");
        return sb.ToString();
    }

    /// <summary>
    /// Returns the 1-based <c>(SegmentNumber, ScanEventNumber)</c> for <paramref name="scanNumber"/>,
    /// matching the numbering used by the instrument-method text (where "Segment 1 Information"
    /// and " 1: scan event ..." are 1-indexed). CommonCore's <c>ScanStatistics</c> reports
    /// both as 0-based, so we add 1 to align with the method parser's keys.
    /// </summary>
    public (int SegmentNumber, int ScanEventNumber) GetScanSegmentAndEvent(int scanNumber)
    {
        var s = Raw.GetScanStatsForScanNumber(scanNumber);
        return (s.SegmentNumber + 1, s.ScanEventNumber + 1);
    }

    private void EnsureMethodParsed()
    {
        if (_widthBySegmentAndEvent is not null) return;
        _widthBySegmentAndEvent = new Dictionary<int, Dictionary<int, double>>();
        _defaultWidthBySegmentAndMsLevel = new Dictionary<int, Dictionary<int, double>>();

        // Concatenate instrument methods + status log (pwiz C++ does both).
        var sb = new System.Text.StringBuilder();
        try
        {
            int count = Raw.InstrumentMethodsCount;
            for (int i = 0; i < count; i++)
            {
                string? m = Raw.GetInstrumentMethod(i);
                if (!string.IsNullOrEmpty(m)) { sb.Append(m); sb.Append('\n'); }
            }
        }
        catch (Exception ex)
        {
            // Method fetch can fail on some files.
            Console.Error.WriteLine($"[ThermoRawFile] {Path.GetFileName(Filename)}: {MethodTextUnavailable("instrument method")}: {ex.Message}");
        }
        try
        {
            var statusLog = Raw.GetStatusLogForRetentionTime(0);
            if (statusLog?.Labels is { } labels && statusLog.Values is { } values)
            {
                int n = Math.Min(labels.Length, values.Length);
                for (int i = 0; i < n; i++)
                {
                    sb.Append(labels[i]); sb.Append(' '); sb.Append(values[i]); sb.Append('\n');
                }
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ThermoRawFile] {Path.GetFileName(Filename)}: {MethodTextUnavailable("status log")}: {ex.Message}");
        }

        ParseInstrumentMethodText(sb.ToString(), _widthBySegmentAndEvent, _defaultWidthBySegmentAndMsLevel,
            out _methodInstrumentModel);
    }

    // The method and status-log text is the only source of the method isolation widths (per
    // event and per-MS-level defaults alike) and of the method-derived instrument model.
    private static string MethodTextUnavailable(string part) =>
        $"{part} unreadable; any method isolation widths or instrument model it holds are unavailable";

    // Regex patterns ported from RawFile.cpp:1939-1949. Kept internal + static for cheap init.
    private static readonly System.Text.RegularExpressions.Regex s_segmentRegex =
        new(@"^\s*Segment (\d+) Information\s*$", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex s_scanEventRegex =
        new(@"^\s*(\d+):.*$", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex s_isolationWidthRegex =
        new(@"^\s*Isolation Width:\s*(\S+)\s*$", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex s_isoWRegex =
        new(@"^\s*MS.*:.*\s+IsoW\s+(\S+)\s*$", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex s_repeatedEventRegex =
        new(@"^\s*Scan Event (\d+) repeated for top (\d+)\s*$", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex s_defaultIsoWidthRegex =
        new(@"^\s*MS(\d+) Isolation Width:\s*(\S+)\s*$", System.Text.RegularExpressions.RegexOptions.Compiled);
    // RawFile.cpp:1958 - the status-log/method line that names the instrument model.
    private static readonly System.Text.RegularExpressions.Regex s_methodInstrumentModelRegex =
        new(@"^\s*Instrument model\s*-\s*(.+?)\s*$", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex s_defaultIsoWindowRegex =
        new(@"^\s*Isolation Window \(m/z\) =\s*(\S+)\s*$", System.Text.RegularExpressions.RegexOptions.Compiled);

    internal static void ParseInstrumentMethodText(
        string text,
        Dictionary<int, Dictionary<int, double>> widthBySegmentAndEvent,
        Dictionary<int, Dictionary<int, double>> defaultWidthBySegmentAndMsLevel,
        out string instrumentModel)
    {
        instrumentModel = string.Empty;
        int segment = 1, scanEvent = 0;
        bool inScanEventDetails = false;
        bool inDataDependentSettings = false;
        var ci = System.Globalization.CultureInfo.InvariantCulture;

        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            System.Text.RegularExpressions.Match m;

            if ((m = s_segmentRegex.Match(line)).Success)
            {
                segment = int.Parse(m.Groups[1].Value, ci);
                continue;
            }

            // cpp RawFile.cpp:1974 tests this before anything scan-event related, and takes
            // the LAST occurrence since it overwrites instrumentModel_ on each match.
            if ((m = s_methodInstrumentModelRegex.Match(line)).Success)
            {
                instrumentModel = m.Groups[1].Value;
                continue;
            }

            if (line.Contains("Scan Event Details", StringComparison.OrdinalIgnoreCase))
            {
                inScanEventDetails = true;
                continue;
            }

            if (inScanEventDetails)
            {
                if ((m = s_scanEventRegex.Match(line)).Success)
                {
                    scanEvent = int.Parse(m.Groups[1].Value, ci);
                    continue;
                }

                if ((m = s_isolationWidthRegex.Match(line)).Success
                    || (m = s_isoWRegex.Match(line)).Success)
                {
                    if (double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, ci, out double w))
                    {
                        if (!widthBySegmentAndEvent.TryGetValue(segment, out var dict))
                            widthBySegmentAndEvent[segment] = dict = new Dictionary<int, double>();
                        dict[scanEvent] = w;
                    }
                    continue;
                }

                if ((m = s_repeatedEventRegex.Match(line)).Success)
                {
                    int baseEvent = int.Parse(m.Groups[1].Value, ci);
                    int repeatCount = int.Parse(m.Groups[2].Value, ci);
                    if (widthBySegmentAndEvent.TryGetValue(segment, out var dict)
                        && dict.TryGetValue(baseEvent, out var baseWidth))
                    {
                        for (int i = baseEvent + 1; i < baseEvent + repeatCount; i++)
                            dict[i] = baseWidth;
                    }
                    continue;
                }

                if (string.IsNullOrWhiteSpace(line)) inScanEventDetails = false;
            }

            if (line.Contains("Data Dependent Settings", StringComparison.OrdinalIgnoreCase)
                || line.Contains("Scan DIAScan", StringComparison.OrdinalIgnoreCase))
            {
                inDataDependentSettings = true;
                continue;
            }

            if (inDataDependentSettings)
            {
                if ((m = s_defaultIsoWidthRegex.Match(line)).Success)
                {
                    if (int.TryParse(m.Groups[1].Value, out int lvl)
                        && double.TryParse(m.Groups[2].Value, System.Globalization.NumberStyles.Float, ci, out double w))
                    {
                        if (!defaultWidthBySegmentAndMsLevel.TryGetValue(segment, out var dict))
                            defaultWidthBySegmentAndMsLevel[segment] = dict = new Dictionary<int, double>();
                        dict[lvl] = w;
                    }
                    continue;
                }

                if ((m = s_defaultIsoWindowRegex.Match(line)).Success)
                {
                    if (double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, ci, out double w))
                    {
                        if (!defaultWidthBySegmentAndMsLevel.TryGetValue(segment, out var dict))
                            defaultWidthBySegmentAndMsLevel[segment] = dict = new Dictionary<int, double>();
                        dict[2] = w;
                    }
                    continue;
                }

                if (string.IsNullOrWhiteSpace(line)) inDataDependentSettings = false;
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Finalizer safety net: a <see cref="ThermoRawFile"/> dropped without <see cref="Dispose()"/>
    /// would keep the <c>.raw</c> locked until a "natural" GC finalized the SDK objects -- so a
    /// caller who forgets Dispose (or whose Dispose is deferred) leaves the file locked past the
    /// test cleanup's <c>GC.WaitForPendingFinalizers()</c> pass. Release the SDK objects here too.
    /// </summary>
    ~ThermoRawFile()
    {
        Dispose(false);
    }

    private void Dispose(bool disposing)
    {
        if (_disposed) return;
        _disposed = true;

        // Mirror pwiz cpp's RawFileImpl::~RawFileImpl() x64 path (RawFile.cpp:400):
        //
        //     raw_.reset();           // drop the gcroot to IRawDataPlus
        //     rawManager_.reset();    // drop the gcroot to IRawFileThreadManager
        //     System::GC::Collect();  // run their finalizers synchronously
        //
        // Step 1: explicitly Dispose the SDK objects (in case the SDK closes the file
        // synchronously on Dispose; some Thermo SDK versions do, some don't).
        if (_raw is IDisposable rawDisposable)
            // ReSharper disable once EmptyGeneralCatchClause
            try { rawDisposable.Dispose(); } catch { }
        if (_manager is IDisposable mgrDisposable)
            // ReSharper disable once EmptyGeneralCatchClause
            try { mgrDisposable.Dispose(); } catch { }

        // Step 2: drop our managed references — this matches cpp's `gcroot::reset()`. After
        // this, the SDK objects have no path back through us. If the SDK doesn't keep them
        // in a static cache, they're now unreachable and can be finalized.
        _raw = null;
        _manager = null;

        // Step 3: force the GC + finalizer cycle. The Thermo SDK on .NET 8 closes its
        // native file handle in the IRawDataPlus / IRawFileThreadManager finalizer; without
        // GC.Collect the .raw stays locked until the next "natural" GC pass, which can be
        // arbitrarily delayed. Skip this when running FROM the finalizer thread (disposing ==
        // false): GC.WaitForPendingFinalizers() would deadlock (we're on that thread). Disposing
        // the SDK objects above + dropping the refs still lets their finalizer run on the next GC.
        if (disposing)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }
}
