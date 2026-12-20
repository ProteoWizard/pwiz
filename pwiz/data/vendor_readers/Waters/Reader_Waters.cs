using System.Globalization;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.Common.Params;
using Pwiz.Data.MsData;
using Pwiz.Data.MsData.Instruments;
using Pwiz.Data.MsData.Processing;
using Pwiz.Data.MsData.Readers;
using Pwiz.Data.MsData.Sources;
using Pwiz.Util.Misc;

#pragma warning disable CA1707

namespace Pwiz.Vendor.Waters;

/// <summary>
/// <see cref="IReader"/> for Waters MassLynx <c>.raw</c> directories. Phase 1 of the port:
/// non-IMS, non-DDA, non-lockmass paths only. Mirrors pwiz C++ <c>Reader_Waters</c>.
/// </summary>
public sealed class Reader_Waters : IReader
{
    /// <inheritdoc/>
    public string TypeName => "Waters RAW";

    /// <inheritdoc/>
#if NO_VENDOR_SUPPORT
    public bool IsReadSupported => false;
#else
    public bool IsReadSupported => true;
#endif

    /// <inheritdoc/>
    public CVID CvType => CVID.MS_Waters_raw_format;

    /// <inheritdoc/>
    public IReadOnlyList<string> FileExtensions { get; } = new[] { ".raw" };

    /// <inheritdoc/>
    public CVID Identify(string filename, string? head)
    {
        ArgumentNullException.ThrowIfNull(filename);
        // Waters .raw is a directory containing one or more _FUNCnnn.DAT files. pwiz C++ uses
        // exactly this glob to identify Waters; we mirror it.
        if (!Directory.Exists(filename)) return CVID.CVID_Unknown;
        try
        {
            return WatersRawDirectory.FunctionDataFiles(filename).Count > 0 ? CvType : CVID.CVID_Unknown;
        }
        catch
        {
            return CVID.CVID_Unknown;
        }
    }

    /// <inheritdoc/>
    public void Read(string filename, MSData result, ReaderConfig? config = null)
    {
        ArgumentNullException.ThrowIfNull(filename);
        ArgumentNullException.ThrowIfNull(result);

#if NO_VENDOR_SUPPORT
        throw new VendorSupportNotEnabledException(
            "Waters .raw reading requires the vendor SDK. Rebuild pwiz-sharp with --i-agree-to-the-vendor-licenses to enable.");
#else
        int preferOnlyMsLevel = config?.PreferOnlyMsLevel ?? 0;
        bool srmAsSpectra = config?.SrmAsSpectra ?? false;
        bool ddaProcessing = config?.DdaProcessing ?? false;
        bool combineIms = config?.CombineIonMobilitySpectra ?? false;
        bool globalChromMs1Only = config?.GlobalChromatogramsAreMs1Only ?? false;
        bool ignoreCalibrationScans = config?.IgnoreCalibrationScans ?? false;
        bool reportSonarBins = config?.ReportSonarBins ?? false;
        // cpp SpectrumList_Waters.cpp:581 consumes this on the combine-IMS payload path.
        bool ignoreZeroIntensityPoints = config?.IgnoreZeroIntensityPoints ?? false;
        var mobilityFilter = config?.IsolationMzAndMobilityFilter ?? new List<Pwiz.Data.Common.Chemistry.MzMobilityWindow>();

        string fullPath = Path.GetFullPath(filename);
        if (!Directory.Exists(fullPath))
            throw new FileNotFoundException("Waters .raw directory not found: " + fullPath, fullPath);

        // The MassLynx SDK only accepts ANSI paths (createRawReaderFromPath takes char*). For
        // paths containing non-ASCII characters we substitute the Windows 8.3 short name for
        // each affected component — this is what pwiz C++ does in Reader_Waters::read via
        // get_non_unicode_path. After that, fail loudly if any non-ASCII chars remain (e.g.
        // 8.3 short names disabled on the volume), matching pwiz C++ which throws ReaderFail.
        fullPath = Filesystem.GetNonUnicodePath(fullPath);
        for (int i = 0; i < fullPath.Length; i++)
        {
            char c = fullPath[i];
            if (c < 32 || c > 126)
                throw new InvalidOperationException(
                    "Waters API does not support Unicode in filepaths and Windows 8.3 short " +
                    "names are unavailable for this path: " + fullPath);
        }

        var data = new WatersRawFile(fullPath);
        try
        {
            ReadImpl(result, data, fullPath, preferOnlyMsLevel, srmAsSpectra, ddaProcessing, combineIms, globalChromMs1Only, ignoreCalibrationScans, mobilityFilter, reportSonarBins, ignoreZeroIntensityPoints);
        }
        catch
        {
            data.Dispose();
            throw;
        }
#endif
    }

    private static void ReadImpl(MSData result, WatersRawFile data, string analysisDir,
        int preferOnlyMsLevel, bool srmAsSpectra, bool ddaProcessing, bool combineIms,
        bool globalChromatogramsAreMs1Only, bool ignoreCalibrationScans,
        List<Pwiz.Data.Common.Chemistry.MzMobilityWindow> mobilityFilter, bool reportSonarBins,
        bool ignoreZeroIntensityPoints)
    {
        // Every reader seeds the CV list; Waters was the only one that did not, so its mzML
        // came out with <cvList count="0"/>. That is invalid against mzML 1.1.0 - CVListType
        // requires at least one cv - and it leaves every cvRef="MS" in the document pointing at
        // an undeclared id. cpp does this for all formats in Reader::read.
        result.CVs.AddRange(MSData.DefaultCVList);

        // Identifier is the directory name minus the .raw extension (matches pwiz C++:
        // bfs::basename(p) drops the trailing extension component).
        string folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(analysisDir));
        result.Id = string.IsNullOrEmpty(Path.GetExtension(folderName))
            ? folderName
            : Path.GetFileNameWithoutExtension(folderName);

        AddSourceFiles(result, analysisDir);
        AddFileContent(result, data, preferOnlyMsLevel);

        // Software entries: MassLynx (the SDK that produced the data) + pwiz_Reader_Waters
        // (the conversion tool). The MassLynx version is the literal pwiz C++ used.
        var swMassLynx = new Software { Id = "MassLynx", Version = "4.1" };
        swMassLynx.Set(CVID.MS_MassLynx);
        result.Software.Add(swMassLynx);

        var swPwiz = new Software { Id = "pwiz_Reader_Waters", Version = MSData.PwizVersion };
        swPwiz.Set(CVID.MS_pwiz);
        result.Software.Add(swPwiz);

        var dpReader = new DataProcessing("pwiz_Reader_Waters_conversion");
        var pmConvert = new ProcessingMethod { Order = 0, Software = swPwiz };
        pmConvert.Set(CVID.MS_Conversion_to_mzML);
        dpReader.ProcessingMethods.Add(pmConvert);
        result.DataProcessings.Add(dpReader);

        var ic = new InstrumentConfiguration("IC");
        ic.Set(CVID.MS_Waters_instrument_model);
        result.InstrumentConfigurations.Add(ic);

        result.Run.Id = result.Id;
        result.Run.DefaultSourceFile = result.FileDescription.SourceFiles.FirstOrDefault();
        result.Run.DefaultInstrumentConfiguration = ic;
        result.Run.StartTimeStamp = ConvertHeaderTimestamp(data);

        var spectrumList = new SpectrumList_Waters(data, owns: true, preferOnlyMsLevel, srmAsSpectra, ddaProcessing, combineIms, ignoreCalibrationScans, mobilityFilter, reportSonarBins, ignoreZeroIntensityPoints)
        { Dp = dpReader };
        result.Run.SpectrumList = spectrumList;

        // srmAsSpectra has to reach BOTH lists: cpp ChromatogramList_Waters.cpp:314 drops the SRM
        // chromatograms when the transitions have moved into the spectrum list. The list already
        // implemented that; the flag was simply never passed, so the SRM data came out twice.
        var chromatogramList = new ChromatogramList_Waters(data, preferOnlyMsLevel,
            srmAsSpectra: srmAsSpectra,
            globalChromatogramsAreMs1Only: globalChromatogramsAreMs1Only,
            ignoreCalibrationScans: ignoreCalibrationScans)
        { Dp = dpReader };
        result.Run.ChromatogramList = chromatogramList;
    }

    private static void AddSourceFiles(MSData result, string analysisDir)
    {
        // pwiz C++ behavior: list every _FUNCnnn.DAT as a source file with Waters native id +
        // raw format CV; everything else (including header.txt, lmgt.inf, ...) is listed as
        // "no native id format" — except lmgt.inf (lockmass garbage trap log) which is skipped.
        var location = "file://" + analysisDir;
        var funcFiles = WatersRawDirectory.FunctionDataFiles(analysisDir);

        foreach (var path in funcFiles)
        {
            string fname = Path.GetFileName(path);
            var sf = new SourceFile { Id = fname, Name = fname, Location = location };
            sf.Set(CVID.MS_Waters_nativeID_format);
            sf.Set(CVID.MS_Waters_raw_format);
            result.FileDescription.SourceFiles.Add(sf);
        }

        foreach (var path in Directory.EnumerateFiles(analysisDir))
        {
            string fname = Path.GetFileName(path);
            // Skip files we already listed as function sources; skip lmgt.inf (lockmass log).
            if (fname.StartsWith("_FUNC", StringComparison.OrdinalIgnoreCase)
                && fname.EndsWith(".DAT", StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.Equals(fname, "lmgt.inf", StringComparison.OrdinalIgnoreCase))
                continue;

            var sf = new SourceFile { Id = fname, Name = fname, Location = location };
            sf.Set(CVID.MS_no_nativeID_format);
            result.FileDescription.SourceFiles.Add(sf);
        }
    }

    private static void AddFileContent(MSData result, WatersRawFile data, int preferOnlyMsLevel)
    {
        // The fileContent block lists which spectrumType CVs the spectrum list will produce.
        // pwiz C++ deduplicates by adding each translated spectrum type once.
        var seen = new HashSet<CVID>();
        foreach (int function in data.FunctionIndices)
        {
            int rawType;
            try { rawType = data.GetFunctionType(function); }
            catch { continue; }
            var ft = WatersDetail.FromMassLynxFunctionType(rawType);
            if (!WatersDetail.TranslateFunctionType(ft, out int msLevel, out CVID spectrumType)) continue;
            if (preferOnlyMsLevel > 0 && msLevel != preferOnlyMsLevel) continue;
            if (seen.Add(spectrumType))
                result.FileDescription.FileContent.Set(spectrumType);
        }
    }

    private static string ConvertHeaderTimestamp(WatersRawFile data)
    {
        // pwiz C++ format: "%d-%b-%Y %H:%M:%S" e.g. "04-Dec-2009 13:45:00". The MassLynx header
        // reports a wall-clock acquisition time without timezone info; pwiz C++ encodes it
        // verbatim as a UTC-marked ISO timestamp (no zone conversion). We mirror that exactly.
        string dateStr = data.GetHeaderProp("Acquired Date");
        if (string.IsNullOrEmpty(dateStr)) return string.Empty;
        string timeStr = data.GetHeaderProp("Acquired Time");
        string combined = string.IsNullOrEmpty(timeStr) ? dateStr : dateStr + " " + timeStr;

        var formats = new[]
        {
            "d-MMM-yyyy H:mm:ss",
            "dd-MMM-yyyy HH:mm:ss",
            "d-MMM-yyyy H:mm",
            "dd-MMM-yyyy HH:mm",
            "d-MMM-yyyy",
        };
        if (DateTime.TryParseExact(combined, formats, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var dt))
        {
            return dt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        }
        return string.Empty;
    }
}
