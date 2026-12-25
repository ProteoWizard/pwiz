using Pwiz.Data.Common.Cv;
using Pwiz.Data.Common.Diff;
using Pwiz.Data.Common.Params;
using Pwiz.Data.MsData;
using Pwiz.Data.MsData.Diff;
using Pwiz.Data.MsData.Encoding;
using Pwiz.Data.MsData.Instruments;
using Pwiz.Data.MsData.Mzml;
using Pwiz.Data.MsData.Processing;
using Pwiz.Data.MsData.Readers;
using Pwiz.Data.MsData.Sources;
using Pwiz.Data.MsData.Mgf;
using Pwiz.Data.MsData.Spectra;
using Pwiz.Util;
using Pwiz.Util.Misc;
using System.Runtime.CompilerServices;

namespace Pwiz.TestHarness;

/// <summary>
/// Predicate that decides whether a given <c>.d</c> / <c>.raw</c> / etc. path should be tested
/// by <see cref="VendorReaderTestHarness.TestReader"/>. Port of
/// <c>pwiz::util::TestPathPredicate</c>.
/// </summary>
public abstract class TestPathPredicate
{
    /// <summary>True when <paramref name="rawPath"/> is a real vendor source this predicate matches.</summary>
    public abstract bool Matches(string rawPath);
}

/// <summary>Predicate that matches by filename.</summary>
public sealed class IsNamedRawFile : TestPathPredicate
{
    private readonly HashSet<string> _names;

    /// <summary>Matches any of the given filenames (case-insensitive, filename only).</summary>
    public IsNamedRawFile(params string[] names)
    {
        _names = new HashSet<string>(names ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc/>
    public override bool Matches(string rawPath) =>
        _names.Contains(Path.GetFileName(rawPath.TrimEnd('/', '\\')));
}

/// <summary>Test orchestration result — accumulates pass/fail counts across harness runs.</summary>
public sealed class TestResult
{
    /// <summary>Total number of vendor sources tested.</summary>
    public int TotalTests { get; set; }

    /// <summary>Number of sources where the diff was non-empty or an exception was thrown.</summary>
    public int FailedTests { get; set; }

    /// <summary>Per-source failure messages collected during the run.</summary>
    public List<string> FailureMessages { get; } = new();

    /// <summary>Merges <paramref name="other"/> into this result.</summary>
    public TestResult Add(TestResult other)
    {
        ArgumentNullException.ThrowIfNull(other);
        TotalTests += other.TotalTests;
        FailedTests += other.FailedTests;
        FailureMessages.AddRange(other.FailureMessages);
        return this;
    }

    /// <summary>Throws if any failures were recorded (or if no tests ran at all).</summary>
    public void Check()
    {
        if (TotalTests == 0)
            throw new InvalidOperationException("no vendor test data found — supply a valid rootPath");
        if (FailedTests > 0)
            throw new InvalidOperationException(
                $"failed {FailedTests} of {TotalTests} tests:\n" + string.Join('\n', FailureMessages));
    }
}

/// <summary>
/// Per-fixture scratch context for the vendor harness `[TestMethod]`s. A test method calls
/// <see cref="Run"/> once per config variant it wants to exercise on the fixture and ends with
/// <see cref="Check"/>; the context aggregates results across the calls and asserts that every
/// <see cref="Run"/> resulted in exactly one fixture being matched (so a typo in a fixture name
/// fails loudly instead of silently passing). Lives next to <see cref="TestResult"/> so all
/// three vendor test classes (Bruker, Thermo, Waters) can reuse it.
/// </summary>
public sealed class FixtureRunContext
{
    private readonly IReader _reader;
    private readonly string _root;
    private readonly TestPathPredicate _predicate;
    private readonly string _fixtureName;
    private readonly TestResult _result = new();
    private readonly double? _diffPrecision;
    private int _runs;

    /// <summary>
    /// Constructs the context. Returns from a per-fixture SetUp helper.
    /// <paramref name="diffPrecision"/> is the reader-wide diff precision, applied to every
    /// <see cref="Run"/> whose config does not set one of its own. It mirrors the pwiz C++
    /// pattern where the reader test declares one base <c>ReaderTestConfig</c> with
    /// <c>diffPrecision</c> set and copies it into each per-variant config.
    /// </summary>
    public FixtureRunContext(IReader reader, string rootPath, TestPathPredicate predicate, string fixtureName,
        double? diffPrecision = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(rootPath);
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(fixtureName);
        _reader = reader;
        _root = rootPath;
        _predicate = predicate;
        _fixtureName = fixtureName;
        _diffPrecision = diffPrecision;
    }

    /// <summary>Runs the harness for this fixture under <paramref name="config"/> and accumulates the result.</summary>
    public void Run(ReaderTestConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.DiffPrecision ??= _diffPrecision;
        _runs++;
        _result.Add(VendorReaderTestHarness.TestReader(_reader, _root, _predicate, config));
    }

    /// <summary>
    /// Asserts that all accumulated runs passed and that <see cref="Run"/> matched exactly one
    /// fixture each time (predicate hit rate == call count). Throws on mismatch; the exception
    /// surfaces as a test failure in the calling MSTest method (TestHarness.csproj deliberately
    /// doesn't reference MSTest, so we can't call Assert.Fail directly here).
    /// </summary>
    public void Check()
    {
        if (_result.FailedTests > 0)
            throw new InvalidOperationException(
                $"{_fixtureName}: {_result.FailedTests} of {_result.TotalTests} runs failed:\n" +
                string.Join('\n', _result.FailureMessages));
        if (_result.TotalTests != _runs)
            throw new InvalidOperationException(
                $"{_fixtureName}: harness ran {_result.TotalTests} reads but {_runs} were expected (one per Run() call) — predicate may have failed to match");

        // Finalizer regression probe: after all config runs, verify that opening the fixture and
        // dropping it WITHOUT Dispose still releases the file handle on GC (i.e. the reader's
        // backing data has a finalizer). Runs here -- not inline per config -- because a genuinely
        // missing finalizer leaks a handle that locks the fixture, which would otherwise cascade
        // into the disposed-path probe of the remaining config runs.
        var finalizerResult = VendorReaderTestHarness.ProbeFinalizers(_reader, _root, _predicate);
        if (finalizerResult.FailedTests > 0)
            throw new InvalidOperationException(
                $"{_fixtureName}: reader finalizer did not release the file for " +
                $"{finalizerResult.FailedTests} of {finalizerResult.TotalTests} fixture(s):\n" +
                string.Join('\n', finalizerResult.FailureMessages));

        // Centroid MS-level gate: a reader must not vendor-centroid a spectrum whose MS level the
        // caller did not select. Read-only, so it can run after the finalizer probe.
        var gateResult = VendorReaderTestHarness.ProbeCentroidMsLevelGate(_reader, _root, _predicate);
        if (gateResult.FailedTests > 0)
            throw new InvalidOperationException(
                $"{_fixtureName}: reader ignored the centroid msLevel set for " +
                $"{gateResult.FailedTests} of {gateResult.TotalTests} fixture(s):\n" +
                string.Join('\n', gateResult.FailureMessages));
    }
}

/// <summary>
/// Test harness that mirrors pwiz C++ <c>VendorReaderTestHarness</c>. For each vendor source
/// directory under a supplied root that matches a <see cref="TestPathPredicate"/>, the reader
/// is invoked, the in-memory <see cref="MSData"/> is compared against a sibling reference mzML
/// (filename derived from the run id and <see cref="ReaderTestConfig"/>).
/// </summary>
/// <remarks>
/// Scope vs. pwiz C++: we run the core <b>read + diff against reference mzML</b> cycle. We do
/// not (yet) exercise round-trip through mzXML/MGF/mz5/mzMLb serializers, Unicode rename, or
/// thread-safety variants — those can be layered on later.
/// </remarks>
public static class VendorReaderTestHarness
{
    /// <summary>
    /// When true, each fixture WRITES its reference mzML instead of comparing against one, and
    /// the run reports success without having verified anything. Port of cpp's
    /// <c>--generate-mzML</c>, which pwiz-sharp had no equivalent of - references could only be
    /// produced by the cpp harness, so pwiz-sharp could never be the source of truth for them.
    /// </summary>
    /// <remarks>
    /// <para>cpp parses <c>--generate-mzML</c> from argv because its harness IS the test
    /// executable (<c>parseArgs</c> in VendorReaderTestHarness.cpp). pwiz-sharp's tests are
    /// vstest-hosted class libraries with no argv of their own, so the switch is this flag,
    /// set by the per-vendor <c>Regenerate_*_References</c> methods in the vendor test
    /// projects - whose <c>[TestMethod]</c> attribute is commented out so they are not
    /// discovered until someone deliberately enables one.</para>
    ///
    /// <para>Deliberately not something a normal run can reach: a generating run rewrites
    /// committed test data and every assertion it would otherwise make passes vacuously.
    /// Regenerate, then run the suite again WITHOUT it - a generated reference that does not
    /// then compare equal means the generate path and the compare path disagree, which is the
    /// one failure this mode can hide.</para>
    /// </remarks>
    public static bool GenerateReferences { get; set; }

    /// <summary>
    /// Iterates immediate children of <paramref name="rootPath"/> and, for any matching
    /// <paramref name="predicate"/>, reads through <paramref name="reader"/> and compares to
    /// the reference mzML at <c>rootPath/&lt;ResultFilename&gt;</c>. Failures are accumulated
    /// into the returned <see cref="TestResult"/>; call <see cref="TestResult.Check"/> to throw.
    /// </summary>
    public static TestResult TestReader(
        IReader reader,
        string rootPath,
        TestPathPredicate predicate,
        ReaderTestConfig? config = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(rootPath);
        ArgumentNullException.ThrowIfNull(predicate);
        config ??= new ReaderTestConfig();

        var result = new TestResult();
        if (!Directory.Exists(rootPath))
            throw new DirectoryNotFoundException($"Test data root not found: {rootPath}");

        foreach (var entry in Directory.EnumerateFileSystemEntries(rootPath))
        {
            if (!predicate.Matches(entry)) continue;
            result.TotalTests++;
            try
            {
                TestOne(reader, entry, rootPath, config);
            }
            catch (Exception e)
            {
                result.FailedTests++;
                // Preserve the full exception chain (type + message + stack) so flaky vendor-SDK
                // failures surface a useful call site in TC instead of just the bare message.
                // RuntimeBinderException's Message is "Cannot perform runtime binding on a null
                // reference" which is useless without the stack frame that hit the dynamic call.
                result.FailureMessages.Add(
                    $"{Path.GetFileName(entry.TrimEnd('/', '\\'))}: {e.GetType().Name}: {e.Message}\n"
                    + Indent(e.StackTrace ?? "(no stack trace)", 2)
                    + (e.InnerException is null
                        ? string.Empty
                        : "\n  ---> " + Indent(e.InnerException.ToString(), 6).TrimStart()));
            }
        }

        return result;
    }

    /// <summary>
    /// Runs the undisposed-open finalizer probe (<see cref="AssertFinalizerReleasesFile"/>) once for
    /// every fixture under <paramref name="rootPath"/> matching <paramref name="predicate"/>, and
    /// aggregates any failures. <see cref="FixtureRunContext.Check"/> calls this AFTER all config
    /// runs: a genuinely-missing finalizer leaves the fixture locked, so running it inline with the
    /// per-config reads would cascade into the disposed-path <see cref="AssertFilesUnlocked"/> probe.
    /// </summary>
    public static TestResult ProbeFinalizers(IReader reader, string rootPath, TestPathPredicate predicate)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(rootPath);
        ArgumentNullException.ThrowIfNull(predicate);

        var result = new TestResult();
        if (!Directory.Exists(rootPath)) return result;

        foreach (var entry in Directory.EnumerateFileSystemEntries(rootPath))
        {
            if (!predicate.Matches(entry)) continue;
            result.TotalTests++;
            try
            {
                AssertFinalizerReleasesFile(reader, entry, new ReaderTestConfig());
            }
            catch (Exception e)
            {
                result.FailedTests++;
                result.FailureMessages.Add(
                    $"{Path.GetFileName(entry.TrimEnd('/', '\\'))}: {e.GetType().Name}: {e.Message}\n"
                    + Indent(e.StackTrace ?? "(no stack trace)", 2));
            }
        }
        return result;
    }

    /// <summary>
    /// Verifies that every <see cref="IVendorCentroidingSpectrumList"/> reader honours the MS-level
    /// set it is given, for each fixture under <paramref name="rootPath"/> matching
    /// <paramref name="predicate"/>.
    /// </summary>
    /// <remarks>
    /// <para>The property checked is deliberately data-agnostic: with an EMPTY set, nothing is
    /// selected, so <c>GetCentroidSpectrum</c> must return exactly what <c>GetSpectrum</c> returns.
    /// That holds for any fixture without knowing what is in it, and it is the whole gate in one
    /// assertion. Every reader failed it before the gate existed - each hard-coded "centroid this"
    /// and ignored the caller - which is how a UV/DAD trace reached MassLynx's centroider and came
    /// back empty (834 of 1000 spectra in QCsynapt_#021_040319_A1Dnp_01.raw).</para>
    /// <para>What this does NOT assert: that an INCLUDED MS level must change the spectrum.
    /// Declining is legitimate - Thermo only has a centroid stream for FTMS analyzers, Agilent's
    /// MHDAC will not centroid quadrupole data - so requiring a difference would fail the readers
    /// that behave correctly.</para>
    /// <para>Nor does it check that a spectrum never carries both <c>profile spectrum</c> and
    /// <c>centroid spectrum</c>: readers set both ON PURPOSE (SpectrumList_Shimadzu, mirroring cpp
    /// :217+:244) to tell the peak picker the source was profile. Stripping the contradiction is
    /// the picker's job, so that assertion lives in the picker's own test.</para>
    /// </remarks>
    public static TestResult ProbeCentroidMsLevelGate(IReader reader, string rootPath, TestPathPredicate predicate)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(rootPath);
        ArgumentNullException.ThrowIfNull(predicate);

        var result = new TestResult();
        if (!Directory.Exists(rootPath)) return result;

        foreach (var entry in Directory.EnumerateFileSystemEntries(rootPath))
        {
            if (!predicate.Matches(entry)) continue;
            result.TotalTests++;
            try
            {
                AssertCentroidGateIsHonored(reader, entry);
            }
            catch (Exception e)
            {
                result.FailedTests++;
                result.FailureMessages.Add(
                    $"{Path.GetFileName(entry.TrimEnd('/', '\\'))}: {e.GetType().Name}: {e.Message}");
            }
        }
        return result;
    }

    private static void AssertCentroidGateIsHonored(IReader reader, string rawPath)
    {
        using var msd = new MSData();
        try
        {
            reader.Read(rawPath, msd, new ReaderConfig());
        }
        catch (VendorSupportNotEnabledException)
        {
            return; // vendor SDK not built into this configuration
        }

        var list = msd.Run.SpectrumList;
        if (list is not IVendorCentroidingSpectrumList vendor || list.Count == 0)
            return;

        var selectsNothing = new IntegerSet();
        foreach (int i in SampleSpectrumIndices(list.Count))
        {
            var plain = list.GetSpectrum(i, true);
            var gated = vendor.GetCentroidSpectrum(i, true, selectsNothing);
            string diff = MSDataDiff.DescribeSpectrum(plain, gated);
            if (diff.Length > 0)
                throw new InvalidOperationException(
                    $"spectrum {i} ('{plain.Id}') changed under an EMPTY msLevel set, so the reader "
                    + $"centroided a spectrum the caller did not select:\n{Indent(diff, 2)}");
        }
    }

    /// <summary>
    /// Checks that what a reader reports below <see cref="DetailLevel.FullMetadata"/> agrees with
    /// its full-metadata read. A reader may leave the ms level, start time or polarity out at a
    /// lower level - Skyline then asks again one level up - but a value it does report is taken as
    /// final, so it must not differ. Precursors are stricter: Skyline escalates only while a level
    /// returns none, so the first non-empty list is the one it uses, field by field (isolation
    /// offsets, activation, charge, the polarity that signs the m/z). That list must match the
    /// full read exactly, except for the selected ion's peak intensity, which readers take from
    /// the precursor scan's peaks and Skyline does not read. Below full metadata a reader also
    /// reads no peaks, as cpp's readers do not: a metadata pass over a file must not cost a
    /// decode of every spectrum in it. Every spectrum is checked, since a reader's metadata path
    /// can differ by scan type anywhere in a run.
    /// </summary>
    private static void AssertLowerDetailLevelsAgree(ISpectrumList list, int first, int last, string referenceFilename)
    {
        for (int i = first; i <= last; i++)
        {
            var full = list.GetSpectrum(i, DetailLevel.FullMetadata);
            foreach (var level in new[] { DetailLevel.InstantMetadata, DetailLevel.FastMetadata })
            {
                var low = list.GetSpectrum(i, level);
                string where = $"[{referenceFilename}] spectrum {i} ('{full.Id}') at {level}";
                AssertNoPeaks(where, low);
                AssertReportedValueAgrees(where, "ms level",
                    low.Params.CvParam(CVID.MS_ms_level), full.Params.CvParam(CVID.MS_ms_level));
                if (low.ScanList.Scans.Count > 0 && full.ScanList.Scans.Count > 0)
                    AssertReportedValueAgrees(where, "scan start time",
                        low.ScanList.Scans[0].CvParam(CVID.MS_scan_start_time),
                        full.ScanList.Scans[0].CvParam(CVID.MS_scan_start_time));
                if (level == DetailLevel.FastMetadata && full.Params.HasCVParam(CVID.MS_ms_level))
                    AssertFastMetadataHasMsLevelAndStartTime(where, low, full);
                AssertPolarityAgrees(where, low, full);
                if (low.Precursors.Count == 0)
                    continue;
                RemovePeakIntensities(low);
                RemovePeakIntensities(full);
                string diff = MSDataDiff.DescribePrecursors(full.Precursors, low.Precursors);
                if (diff.Length > 0)
                    throw new InvalidOperationException(
                        $"{where}: precursors differ from FullMetadata (a = full, b = {level}):\n{Indent(diff, 2)}");
            }
        }
    }

    /// <summary>
    /// A peak count or a populated array below full metadata means the reader read the peaks.
    /// </summary>
    private static void AssertNoPeaks(string where, Spectrum low)
    {
        int arrayPoints = low.BinaryDataArrays.Sum(a => a.Data.Count);
        if (low.DefaultArrayLength != 0 || arrayPoints != 0)
            throw new InvalidOperationException(
                $"{where}: read peaks (defaultArrayLength {low.DefaultArrayLength}, {arrayPoints} array points)");
    }

    private static void AssertReportedValueAgrees(string where, string what, CVParam low, CVParam full)
    {
        if (!low.IsEmpty && low.Value != full.Value)
            throw new InvalidOperationException(
                $"{where}: {what} is {low.Value}, but {(full.IsEmpty ? "absent" : full.Value)} at FullMetadata");
    }

    /// <summary>
    /// Skyline asks every spectrum for its ms level and start time from instant metadata up, and
    /// a level that leaves either out raises that request for the rest of the file. Fast metadata
    /// is the last level that reads no peaks, so an MS spectrum must report both there.
    /// </summary>
    private static void AssertFastMetadataHasMsLevelAndStartTime(string where, Spectrum low, Spectrum full)
    {
        if (!low.Params.HasCVParam(CVID.MS_ms_level))
            throw new InvalidOperationException($"{where}: no ms level, which FullMetadata reports");
        bool fullHasStartTime = full.ScanList.Scans.Count > 0
            && full.ScanList.Scans[0].HasCVParam(CVID.MS_scan_start_time);
        bool lowHasStartTime = low.ScanList.Scans.Count > 0
            && low.ScanList.Scans[0].HasCVParam(CVID.MS_scan_start_time);
        if (fullHasStartTime && !lowHasStartTime)
            throw new InvalidOperationException($"{where}: no scan start time, which FullMetadata reports");
    }

    /// <summary>
    /// Skyline signs each precursor m/z with the polarity of the spectrum its precursors came
    /// from, taking a missing polarity as positive, so a lower level that returns precursors must
    /// report the full read's polarity; one that returns none may leave it out.
    /// </summary>
    private static void AssertPolarityAgrees(string where, Spectrum low, Spectrum full)
    {
        var lowPolarity = low.Params.CvParamChild(CVID.MS_scan_polarity);
        var fullPolarity = full.Params.CvParamChild(CVID.MS_scan_polarity);
        if ((low.Precursors.Count > 0 || !lowPolarity.IsEmpty) && lowPolarity.Cvid != fullPolarity.Cvid)
            throw new InvalidOperationException(
                $"{where}: polarity is {Describe(lowPolarity)}, but {Describe(fullPolarity)} at FullMetadata");

        static string Describe(CVParam polarity) => polarity.IsEmpty ? "absent" : polarity.Name;
    }

    private static void RemovePeakIntensities(Spectrum spectrum)
    {
        foreach (var ion in spectrum.Precursors.SelectMany(p => p.SelectedIons))
            ion.CVParams.RemoveAll(c => c.Cvid == CVID.MS_peak_intensity);
    }

    /// <summary>
    /// Head and tail of the run. Both ends matter: Waters interleaves its non-MS DAD spectra from
    /// index 0, while Agilent appends them after the whole MS run, so sampling one end would miss
    /// the other vendor's non-MS spectra entirely.
    /// </summary>
    private static IEnumerable<int> SampleSpectrumIndices(int count, int perEnd = 25)
    {
        if (count <= perEnd * 2)
        {
            for (int i = 0; i < count; i++) yield return i;
            yield break;
        }
        for (int i = 0; i < perEnd; i++) yield return i;
        for (int i = count - perEnd; i < count; i++) yield return i;
    }

    private static void TestOne(IReader reader, string rawPath, string rootPath, ReaderTestConfig config)
    {
        bool readSucceeded = false;
        try
        {
            ReadAndDiff(reader, rawPath, rootPath, config, out readSucceeded);
        }
        finally
        {
            // ReadAndDiff disposed msd already (the using-scope exits before this finally
            // runs). The check has to happen AFTER disposal so any vendor file handles are
            // released — that's what makes it a useful regression guard against missing
            // Dispose plumbing.
            if (readSucceeded)
                AssertFilesUnlocked(rawPath, IsKnownLeakySdkPath(rawPath, config));
        }
    }

    /// <summary>True iff <paramref name="rawPath"/>+<paramref name="config"/> hits a known
    /// vendor-SDK case where managed-side <c>Dispose</c> doesn't release the native file
    /// handle on .NET 8. Soft-fails the post-test rename probe rather than failing the test
    /// outright. cpp's .NET-Framework builds don't have this issue; the cases are listed
    /// per-file-format below.</summary>
    private static bool IsKnownLeakySdkPath(string rawPath, ReaderTestConfig config)
    {
        // 1. wiff2: SCIEX.Apis.Data.v1 + the bundled Clearcore2 hold native readers
        //    in the wiff2 ALC; full release waits for ALC unload (next process).
        if (rawPath.EndsWith(".wiff2", StringComparison.OrdinalIgnoreCase))
            return true;
        // 2. legacy .wiff with simAsSpectra / srmAsSpectra: Clearcore2 builds extra
        //    transition tables when MRM/SIM experiments are pulled into the spectrum
        //    list; those allocate native readers that survive Dispose / GC pairs.
        //    Confirmed by tracing: every Dispose in the cascade succeeds and returns,
        //    but the file remains locked. Same SDK-lifetime story as wiff2.
        if (rawPath.EndsWith(".wiff", StringComparison.OrdinalIgnoreCase)
            && (config.SrmAsSpectra || config.SimAsSpectra))
            return true;
        return false;
    }

    private static void ReadAndDiff(IReader reader, string rawPath, string rootPath, ReaderTestConfig config,
        out bool readSucceeded)
    {
        readSucceeded = false;

        // 1. Read the raw file through the vendor reader. `using` cascades disposal to the
        // SpectrumList / ChromatogramList, releasing the underlying vendor file handle once
        // the diff is done.
        using var msd = new MSData();
        var readerConfig = new ReaderConfig
        {
            PreferOnlyMsLevel = config.PreferOnlyMsLevel,
            CombineIonMobilitySpectra = config.CombineIonMobilitySpectra,
            SimAsSpectra = config.SimAsSpectra,
            SrmAsSpectra = config.SrmAsSpectra,
            // cpp VendorReaderTestHarness.cpp:343 sets adjustUnknownTimeZonesToHostTimeZone=false
            // so reference mzMLs don't pick up the build agent's local TZ. Mirror that here.
            AdjustUnknownTimeZonesToHostTimeZone = false,
            SortAndJitter = config.SortAndJitter,
            PeakPicking = config.PeakPicking,
            DdaProcessing = config.DdaProcessing,
            GlobalChromatogramsAreMs1Only = config.GlobalChromatogramsAreMs1Only,
            IgnoreCalibrationScans = config.IgnoreCalibrationScans,
            IsolationMzAndMobilityFilter = config.IsolationMzAndMobilityFilter,
            IgnoreZeroIntensityPoints = config.IgnoreZeroIntensityPoints,
            // Multi-sample WIFF / WIFF2 inputs: cpp's testReader passes runIndex through
            // to Reader::read, and Sciex's reader uses it to pick which sample to open.
            // ReaderTestConfig.RunIndex is nullable (most fixtures don't care); fall
            // through to 0 = first sample.
            RunIndex = config.RunIndex ?? 0,
        };
        try
        {
            reader.Read(rawPath, msd, readerConfig);
        }
        catch (VendorSupportNotEnabledException ex)
        {
            // Vendor SDK not compiled into this build (NO_VENDOR_SUPPORT). Verify Identify()
            // still recognizes the source and call it a pass — full read+diff parity is the
            // job of the with-vendor-DLLs build. NOTE: catch only this specific subclass so
            // legitimate NotSupportedException from a reader (e.g. "format X not yet ported")
            // bubbles up as a real test failure.
            string head = ReadHead(rawPath);
            CVID identified = reader.Identify(rawPath, head);
            if (identified == CVID.CVID_Unknown)
                throw new InvalidOperationException(
                    $"identify-only mode: Read() threw VendorSupportNotEnabledException AND Identify() returned CVID_Unknown for {rawPath}. " +
                    $"Underlying message: {ex.Message}");
            Console.WriteLine(
                $"[identify-only] {Path.GetFileName(rawPath.TrimEnd('/', '\\'))}: vendor SDK not built into this configuration; " +
                $"Identify() returned {identified}. Full read+diff is skipped.");
            return;
        }
        // A reader that read the file has to say so: IsReadSupported is what a caller asks
        // instead of trying a file. (The converse does not hold - Bruker reads most of its
        // formats off Windows but not YEP / FID, which throw above.)
        if (!reader.IsReadSupported)
            throw new InvalidOperationException(
                $"{reader.TypeName} read {rawPath} but reports IsReadSupported false.");

        string sourceName = Path.GetFileName(rawPath.TrimEnd('/', '\\'));

        // 1a. Apply config-driven SpectrumList wrappers (peak picking, etc.) before mangling.
        config.Wrap(msd);

        // 1b. Apply IndexRange — pwiz C++ uses indexRange = (a, b) for a few reference
        // fixtures that only ship the first spectrum (e.g. -globalChromatogramsAreMs1Only).
        // We materialize the requested range into a SpectrumListSimple so the subsequent
        // diff sees only those spectra (and the SpectrumIdentity index numbers stay 0-based
        // contiguous, matching the cpp output).
        // Most vendor readers (Mobilion, Sciex, Agilent, Shimadzu, ...) build their
        // SpectrumList and ChromatogramList around shared backing data, so disposing
        // the SpectrumList tears down state the parallel ChromatogramList still needs
        // for the diff. We orphan the original SL here (replaced with `simple`) but
        // hold a reference until the diff is done, then dispose explicitly to release
        // SDK handles deterministically — without that, MSData.Dispose only cascades
        // into `simple` (a managed-only list with no SDK handles) and the original SL
        // leaks until GC catches up. cpp's harness doesn't have this problem because
        // its IndexRange path operates on the shared SpectrumList directly.
        // The orphaned-list dispose has to wait until after the round-trips below run,
        // because the parallel ChromatogramList (which mzMLb's MzmlWriter walks) shares
        // backing data with the orphaned SpectrumList for vendors like Mobilion. Earlier
        // versions disposed right after the reference diff and crashed in the mzMLb
        // round-trip with ObjectDisposedException on the vendor data.
        ISpectrumList? orphanedSpectrumList = null;
        if (config.IndexRange is { } range && msd.Run.SpectrumList is { } sl)
        {
            int start = Math.Max(0, range.Start);
            int end = Math.Min(sl.Count - 1, range.End);
            var simple = new SpectrumListSimple { Dp = sl.DataProcessing };
            for (int i = start; i <= end; i++)
            {
                var spec = sl.GetSpectrum(i, getBinaryData: true);
                spec.Index = i - start;
                simple.Spectra.Add(spec);
            }
            orphanedSpectrumList = sl;
            msd.Run.SpectrumList = simple;
            RecordIndexFilter(msd, start, end);
        }

        // 2. Mangle paths + checksums + pwiz software to match how the reference mzML was written.
        CalculateSourceFileChecksums(msd.FileDescription.SourceFiles);
        VerifyPwizSoftwareVersion(msd);

        // GENERATE MODE writes the reference instead of comparing against it — see
        // GenerateReferences.
        //
        // Position matters and is not obvious. cpp's generate() writes after
        // calculateSourceFileChecksums and wrap() and before anything else, so a reference holds
        // the REAL sourceFile location and the REAL reader software id. The two Mangle calls
        // below exist only to let the in-memory comparison tolerate that a reference was written
        // on another machine by another pwiz build; they are diff scaffolding, not file content.
        // Writing after them bakes the scaffolding in — the first attempt here produced
        // `<software id="current_x0020_pwiz">` in place of `pwiz_Reader_Mobilion`, and a
        // `file:///` location, in every regenerated reference.
        if (GenerateReferences)
        {
            WriteReference(msd, ReferencePath(config, msd, rootPath, out string generatedName),
                           generatedName, config.DoublePrecision);
            return;
        }

        MangleSourceFileLocations(sourceName, msd.FileDescription.SourceFiles);
        ManglePwizSoftware(msd);

        // 3. Locate the reference mzML and read it. Prefer a pwiz-sharp-specific
        // override at <test-assembly-dir>/Reference/<filename> if present, else fall
        // back to the cpp tree at <rootPath>/<filename>. The override path lets us
        // ship pwiz-sharp-only references (e.g. fixtures cpp doesn't carry, or
        // intermediate references during alignment work) without retriggering every
        // cpp vendor TC config — pwiz/data/vendor_readers/<Vendor>/test/Reference/ is opt-in
        // per test project (csproj copies Reference/*.mzML into bin). See
        // pwiz/data/vendor_readers/UNIFI/test/Reference/README.md for the rationale.
        string referencePath = ReferencePath(config, msd, rootPath, out string referenceFilename);
        if (!File.Exists(referencePath))
            throw new FileNotFoundException(
                $"reference mzML not found at {referencePath} (uncomment the [TestMethod] on this " +
                "vendor's Regenerate_*_References test and run it to write one)");

        MSData referenceMsd;
        using (var fs = File.OpenRead(referencePath))
            // RepairPeakOrder off: a golden file is compared as stored. A reference can hold peaks
            // in a legitimately non-ascending order - SIM-as-spectra writes them in transition
            // order, and hasNonMzOrderingAxis exempts SRM/CRM but deliberately not SIM - so
            // repairing on read would sort the reference while the vendor-read side under test
            // keeps the vendor's order, and every such fixture would diff. It would also cost the
            // comparison its teeth in the other direction, silently accepting a vendor reader that
            // began sorting output the reference says is unsorted.
            referenceMsd = new MzmlReader { RepairPeakOrder = false }.Read(fs);

        // 4. Apply the same "hack in memory" treatment to the reference MSData (strip trailing
        // sourceFile pwiz writes on load; normalize paths/pwiz software).
        HackInMemoryMSData(sourceName, referenceMsd);

        // 5. Diff.
        var diffConfig = config.BuildDiffConfig();
        diffConfig.IgnoreVersions = true; // tolerate minor pwiz version drift
        string diff = MSDataDiff.Describe(msd, referenceMsd, diffConfig);
        if (diff.Length > 0)
            // Name the reference. A fixture can be run under a dozen configs in one test method,
            // and without this the failure only identifies the .d directory - which config
            // diverged is left to guesswork.
            throw new InvalidOperationException($"[{referenceFilename}] {diff}");

        // 5a. The reference is written at full data; a metadata-only read must not contradict it.
        // An IndexRange list holds spectra read at full data, so its range is checked on the list
        // it was cut from.
        if (orphanedSpectrumList is not null && config.IndexRange is { } checkedRange)
            AssertLowerDetailLevelsAgree(orphanedSpectrumList, Math.Max(0, checkedRange.Start),
                Math.Min(orphanedSpectrumList.Count - 1, checkedRange.End), referenceFilename);
        else if (msd.Run.SpectrumList is { } spectra)
            AssertLowerDetailLevelsAgree(spectra, 0, spectra.Count - 1, referenceFilename);

        // 6. mzXML round-trip: write to mzXML, parse it back, verify the spectrum data made the
        // round trip. mzXML loses most metadata (instrument config, multi-scan combineIMS,
        // scan-list combination type, userParam units), so the check restricts to the data
        // path via DescribeSpectraDataOnly. Mirrors cpp VendorReaderTestHarness's mzXML diff
        // pattern — cpp uses a much-extended Diff with non-mzML tolerances we don't port.
        if (config.TestMzxmlRoundTrip && msd.Run.SpectrumList is not null)
        {
            using var mem = new MemoryStream();
            new Pwiz.Data.MsData.MzXml.MzxmlWriter().Write(msd, mem);
            mem.Position = 0;
            var roundtripped = new MSData();
            Pwiz.Data.MsData.MzXml.MzxmlReader.Read(mem, roundtripped);

            // A combined ion mobility spectrum's peaks ascend in m/z only within each mobility
            // bin, and mzXML does not carry the mobility array that gives that order its meaning,
            // so the round-tripped copy comes back repaired into m/z order while the vendor-read
            // original is deliberately left alone. Only a set-of-peaks comparison can hold.
            //
            // SIM-as-spectra is the same situation reached by a different route: the peaks are in
            // transition order, and hasNonMzOrderingAxis exempts SRM/CRM but deliberately not SIM,
            // so the reader repairs them on the way back in. (SRM-as-spectra needs no entry here -
            // being exempt, it is never repaired and stays order-exact.) Matches the mzMLb leg
            // below. Order is still pinned down: TryPairPeaks pairs by value, so a scrambled
            // permutation would not be accepted as equal, only a differently-ordered one.
            string mzxmlReport = MSDataDiff.DescribeSpectraDataOnly(
                msd, roundtripped, config.DiffPrecision ?? 1e-6,
                ignorePeakOrder: config.CombineIonMobilitySpectra || config.SimAsSpectra);
            if (mzxmlReport.Length > 0)
                throw new InvalidOperationException("mzXML round-trip diff:\n" + mzxmlReport);
        }

        // 7. MGF round-trip: same idea, but MGF only carries MS2+ peak lists with precursors,
        // so we filter the original first and compare that filtered subset against the parsed
        // MGF. Mirrors cpp VendorReaderTestHarness's mzML↔MGF check.
        if (config.TestMgfRoundTrip && config.PreferOnlyMsLevel != 2 && msd.Run.SpectrumList is not null)
        {
            var filtered = BuildMgfFilteredCopy(msd);
            if (filtered.Run.SpectrumList?.Count > 0)
            {
                using var mem = new MemoryStream();
                using (var writer = new StreamWriter(mem, leaveOpen: true))
                    new MgfSerializer().Write(filtered, writer);
                mem.Position = 0;
                MSData roundtripped;
                using (var rdr = new StreamReader(mem))
                    roundtripped = new MgfSerializer().Read(rdr);

                string mgfReport = MSDataDiff.DescribeSpectraDataOnly(
                    filtered, roundtripped, config.DiffPrecision ?? 1e-6,
                    MSDataDiff.LossyMsLevelMode.MgfFlatten,
                    ignorePeakOrder: config.CombineIonMobilitySpectra);
                if (mgfReport.Length > 0)
                    throw new InvalidOperationException("MGF round-trip diff:\n" + mgfReport);
            }
        }

        // 8. mzMLb round-trip: write to HDF5-backed mzML, read it back, verify the spectrum
        // data made the trip. One round-trip exercises every mzMLb writer/reader path
        // in one go:
        //   - m/z array: numpress_linear (opaque-bytes AppendBytes + DecodeDoublesFromRawBytes)
        //   - intensity array: 32-bit float (float-narrow + _float-suffixed dataset)
        //   - other arrays (time / wavelength / etc.): default 64-bit double (_double path)
        // Mirrors cpp msconvert's "--filter numpress" + default intensity precision.
        //
        // Diff tolerance has to accommodate the lossy narrowing. The dominant
        // source of error is float32 precision on intensity arrays: single-precision
        // float has ~7 sig digits, so an intensity of 1e7 has ULP ~1.0. 1.0 absolute
        // is a safe envelope across all the vendor fixtures we exercise (m/z is
        // numpress_linear which round-trips much tighter than that).
        // mzMLb writes are path-bound (HDF5 needs random file I/O), so materialize
        // to %TEMP%.
        // The two HDF5-backed round-trips below both re-parse the round-tripped file's
        // embedded mzML XML. Under a CLR coverage profiler (dotCover, etc.) the
        // per-method instrumentation overhead on the XML reader's tight inner loop
        // amplifies a 1–2 s parse into 10+ minutes — confirmed with dotnet-stack:
        // single CPU-bound thread parked in MzmlReader.ReadMzmlBody. To keep TC
        // coverage runs reasonable, only the per-vendor rep fixture (smallest one,
        // flagged via <see cref="ReaderTestConfig.RunRoundTripUnderProfiler"/>) runs
        // the round-trip under profiler; everyone else short-circuits. Off-profiler
        // dev runs always run the full round-trip suite.
        bool skipRoundTripForProfiler =
            IsCoverageProfilerActive() && !config.RunRoundTripUnderProfiler;

        if (config.TestMzmlbRoundTrip && !skipRoundTripForProfiler && msd.Run.SpectrumList is not null)
        {
            var encoderConfig = new Pwiz.Data.MsData.Encoding.BinaryEncoderConfig();
            encoderConfig.PrecisionOverrides[CVID.MS_intensity_array] =
                Pwiz.Data.MsData.Encoding.BinaryPrecision.Bits32;
            encoderConfig.NumpressOverrides[CVID.MS_m_z_array] =
                Pwiz.Data.MsData.Encoding.BinaryNumpress.Linear;
            RunMzmlbRoundTrip(msd, config, encoderConfig, diffPrecision: 1.0);
        }

        // 9. mzPeak round-trip: Parquet-archive format under active development in this
        // branch. Same shape as the mzMLb round-trip — write the in-memory MSData, read
        // it back through the adapter, diff at the spectrum-data level. Tolerance matches
        // mzMLb (1.0 abs) because mzPeak narrows intensity to float32 too.
        if (config.TestMzPeakRoundTrip && msd.Run.SpectrumList is not null)
        {
            RunMzPeakRoundTrip(msd, diffPrecision: 1.0);
        }

        // mz5 round-trip removed — there's no in-process mz5 writer (the C# port is
        // read-only), and the previous workaround (write mzML, shell out to cpp
        // msconvert.exe --mz5, read the mz5 back) made pwiz-sharp's CI results depend
        // on whichever cpp build happened to live in the agent's build-nt-x86 tree.
        // That coupling produced reproducible "we didn't change anything but the
        // vendor mz5 tests started failing" surprises (see TC build 3993953 vs 3991833:
        // cpp version stamp drifted between runs, breaking these on the agent without
        // any pwiz-sharp change). The mzMLb round-trip above already covers the same
        // HDF5-backed binary-format round-trip path with no out-of-process dependency.
        // The Mz5ReaderAdapter itself is tested independently against committed cpp-
        // written mz5 fixtures (see test/MsData.Tests/Mz5CppFixtureTests).

        // Round-trips are done; safe now to release the orphaned SpectrumList's SDK
        // handles (and the shared vendor data that the ChromatogramList rode on top of).
        // If a round-trip threw, the orphan leaks until MSData.Dispose — same as
        // pre-IndexRange behavior.
        orphanedSpectrumList?.Dispose();

        // We finished a real read+diff (vs. taking the identify-only short-circuit). Tell
        // TestOne to run the file-unlock probe once `using var msd` releases vendor handles.
        readSucceeded = true;
    }

    /// <summary>
    /// One mzMLb write+read cycle. Writes <paramref name="msd"/> via
    /// <see cref="Pwiz.Data.MsData.MzMlb.MzMlbWriter"/> (configured with the supplied
    /// <paramref name="encoderConfig"/>) to a temp file, reads it back with
    /// <see cref="Pwiz.Data.MsData.Readers.MzMlbReaderAdapter"/>, and diffs the spectrum
    /// data at the requested precision.
    /// </summary>
    private static void RunMzmlbRoundTrip(
        MSData msd,
        ReaderTestConfig config,
        Pwiz.Data.MsData.Encoding.BinaryEncoderConfig? encoderConfig,
        double diffPrecision)
    {
        string tmp = Path.Combine(
            Path.GetTempPath(),
            $"harness-mzmlb-{Guid.NewGuid():N}.mzMLb");
        try
        {
            new Pwiz.Data.MsData.MzMlb.MzMlbWriter(encoderConfig).Write(msd, tmp);
            var roundtripped = new MSData();
            new Pwiz.Data.MsData.Readers.MzMlbReaderAdapter().Read(tmp, roundtripped);
            // The left side came straight from a vendor reader, which never reorders peaks; the
            // right side came back through the mzML reader, which does. Where the vendor's peak
            // order is not ascending m/z the two therefore cannot line up positionally, and only
            // a set-of-peaks comparison can hold. Two configs produce such an order: a combined
            // ion mobility scan (m/z ascends only within each mobility bin) and SIM rendered as
            // spectra (one point per transition, in the order the method defined them - a form
            // pwiz deliberately does NOT exempt from the repair, see
            // SpectrumListBase.HasNonMzOrderingAxis).
            string report = MSDataDiff.DescribeSpectraDataOnly(msd, roundtripped, diffPrecision,
                ignorePeakOrder: config.CombineIonMobilitySpectra || config.SimAsSpectra);
            if (report.Length > 0)
                throw new InvalidOperationException("mzMLb round-trip diff:\n" + report);
        }
        finally
        {
            // ReSharper disable once EmptyGeneralCatchClause
            try { File.Delete(tmp); } catch { }
        }
    }

    /// <summary>
    /// Full-metadata round-trip diff for the lossless binary formats (mzMLb, mzPeak), which are
    /// meant to be mzML-complete. Unlike <see cref="MSDataDiff.DescribeSpectraDataOnly"/> this
    /// compares the whole document (file description, instrument configurations, data processing,
    /// per-spectrum scan/precursor metadata, chromatograms). <paramref name="precision"/> is the
    /// absolute tolerance that accommodates the format's float32 intensity narrowing.
    /// </summary>
    private static string DescribeRoundTripFull(MSData original, MSData roundtripped, double precision)
        => MSDataDiff.DescribeRoundTrip(original, roundtripped, precision);

    /// <summary>
    /// One mzPeak write+read cycle. Writes <paramref name="msd"/> via
    /// <see cref="Pwiz.Data.MsData.MzPeak.WriterMzPeak"/> to a temp <c>.mzpeak</c> path,
    /// reads it back with <see cref="Pwiz.Data.MsData.Readers.MzPeakReaderAdapter"/>,
    /// and diffs the spectrum data at the requested precision.
    /// </summary>
    private static void RunMzPeakRoundTrip(MSData msd, double diffPrecision)
    {
        string tmp = Path.Combine(
            Path.GetTempPath(),
            $"harness-mzpeak-{Guid.NewGuid():N}.mzpeak");
        try
        {
            Pwiz.Data.MsData.MzPeak.WriterMzPeak.Write(msd, tmp);
            var roundtripped = new MSData();
            new Pwiz.Data.MsData.Readers.MzPeakReaderAdapter().Read(tmp, roundtripped);
            string report = DescribeRoundTripFull(msd, roundtripped, diffPrecision);
            if (report.Length > 0)
                throw new InvalidOperationException("mzPeak round-trip diff:\n" + report);

            // Cross-stack verify: when MZPEAK_VERIFY_NET_SCRIPT points at a
            // dotnet-script .csx that opens the file with mzPeak.NET, invoke
            // it as a subprocess and fail this round-trip on non-zero exit.
            // Gated on the env var so the in-process round-trip can still run
            // on machines without dotnet-script installed.
            VerifyMzPeakDotNet(tmp);
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    private static void VerifyMzPeakDotNet(string mzpeakPath)
    {
        string? scriptPath = Environment.GetEnvironmentVariable("MZPEAK_VERIFY_NET_SCRIPT");
        if (string.IsNullOrEmpty(scriptPath)) return;

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("script");
        psi.ArgumentList.Add(scriptPath);
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(mzpeakPath);

        using var proc = System.Diagnostics.Process.Start(psi)
            ?? throw new InvalidOperationException("could not start dotnet script process");
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        if (proc.ExitCode != 0)
        {
            // On failure, copy the .mzpeak aside so we can re-run the verifier
            // manually. The original path lives under %TEMP% and is deleted by
            // the surrounding finally, so without this we'd lose the artifact.
            string saved = Path.Combine(Path.GetTempPath(), $"mzpeak-failed-{Path.GetFileName(mzpeakPath)}");
            try { File.Copy(mzpeakPath, saved, overwrite: true); } catch { }
            throw new InvalidOperationException(
                $"mzPeak.NET cross-stack verify failed (exit {proc.ExitCode}):\n"
                + $"saved bad file to: {saved}\n"
                + stdout + stderr);
        }
    }

    /// <summary>
    /// True when the current process is being instrumented by a .NET coverage / profiler
    /// tool (dotCover, OpenCover, coverlet collector, etc.). Detected via the standard
    /// CLR profiling env vars (<c>CORECLR_ENABLE_PROFILING</c>=<c>1</c> or
    /// <c>COR_ENABLE_PROFILING</c>=<c>1</c>) — every CLR profiler sets these before the
    /// runtime spins up. We use this to short-circuit the HDF5-backed round-trips,
    /// whose embedded-mzML re-parse is multiplicative-slow under per-method
    /// instrumentation (see comment at the round-trip call site).
    /// </summary>
    private static bool IsCoverageProfilerActive()
    {
        return string.Equals(Environment.GetEnvironmentVariable("CORECLR_ENABLE_PROFILING"), "1", StringComparison.Ordinal)
            || string.Equals(Environment.GetEnvironmentVariable("COR_ENABLE_PROFILING"), "1", StringComparison.Ordinal);
    }

    /// <summary>
    /// After the reader has been disposed, assert that THIS process holds no handle on the
    /// vendor source. That is the regression we want to catch: a vendor SpectrumList that
    /// missed a Dispose, an MSData/Run that didn't propagate one, a Converter without a
    /// `using`.
    /// </summary>
    /// <remarks>
    /// cpp <c>VendorReaderTestHarness.cpp</c> lines 1004–1019 renames the source and back, and
    /// this port did too until a shared-fixture race showed the rename answers a wider question
    /// than the one being asked — see the comment on the check below.
    /// </remarks>
    private static void AssertFilesUnlocked(string rawPath, bool knownLeakySdk = false,
        string probeDescription = "after Dispose",
        string lockHint = "Likely a missing Dispose somewhere in the SpectrumList -> backing-data chain.")
    {
        if (!File.Exists(rawPath) && !Directory.Exists(rawPath)) return;

        // Some vendor SDKs queue native handle release through a finalizer / thread-local
        // disposal path that's only synchronous after a GC pass. Force one before the probe
        // so the test asks "are handles released after Dispose + GC?" rather than "right
        // now?". Also retry briefly in case Windows hasn't fully reaped the handle yet.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // Ask whether WE still hold a handle, instead of renaming the fixture to see if the OS
        // objects. The rename was a proxy for that question and answered a wider one: it fails
        // for a handle held by ANY process, so a sibling suite reading the same shared fixture
        // failed this probe with nothing wrong in our code (CI build #500: msconvert, spawned
        // by Installer.Tests, holding FT-HCD-MSX.raw). It also mutated shared state on every
        // run, and on Linux it could never fail at all, because POSIX allows renaming an open
        // file and a directory containing one.
        //
        // Retry as the rename did: an SDK that queues handle release through a finalizer can
        // still need a moment after the GC pair above.
        const int maxAttempts = 5;
        var verdict = FileLockReporter.HandleCheck.Unsupported;
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            verdict = FileLockReporter.SelfHoldsPath(rawPath);
            if (verdict != FileLockReporter.HandleCheck.SelfHolds) break;
            Thread.Sleep(100);
        }

        if (verdict == FileLockReporter.HandleCheck.Unsupported)
        {
            // Not a pass. Say so, rather than let an unimplemented platform read as green.
            Console.Error.WriteLine(
                $"warning: cannot check handles on {rawPath} {probeDescription}: no " +
                $"implementation for this platform, so the probe was skipped.");
            return;
        }
        if (verdict == FileLockReporter.HandleCheck.SelfDoesNotHold)
            return;

        string holders = FileLockReporter.Describe(rawPath);
        // cpp VendorReaderTestHarness.cpp:1014-1016 has the same HACK for Bruker YEP/FID
        // CompassXtract leaks. We tag the cases where Clearcore2 / wiff2 deliberately
        // retain handles on .NET 8 (see IsKnownLeakySdkPath in TestOne) and soft-fail
        // those — the read+diff already passed, so the probe's only role here would be to
        // flag a regression in our own Dispose plumbing, not in SDK lifetime.
        if (knownLeakySdk)
        {
            Console.Error.WriteLine(
                $"warning: this process still holds a handle on {rawPath} {probeDescription} " +
                $"(vendor SDK retains handles on .NET 8 - see " +
                $"VendorReaderTestHarness.IsKnownLeakySdkPath)" +
                $"{Environment.NewLine}{holders}");
            return;
        }
        throw new InvalidOperationException(
            $"This process still holds a handle on {rawPath} {probeDescription}. " +
            $"{lockHint}" +
            $"{Environment.NewLine}{holders}");
    }

    // Run the undisposed-open finalizer probe only once per fixture path (finalizer behavior is
    // config-independent, and the probe re-opens the file, which isn't free). Guarded for the
    // rare parallel case.
    private static readonly HashSet<string> _finalizerProbedPaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Regression guard for the vendor readers' finalizers: open <paramref name="rawPath"/> through
    /// the reader WITHOUT disposing it, drop the reference, force GC + finalizers, then assert this
    /// process holds no handle on it. A reader that owns a native handle / SQLite connection must release
    /// it from a finalizer so a caller who forgets Dispose (or whose Dispose is GC-deferred) doesn't
    /// leave the file locked -- exactly the leak that broke Skyline's Bruker <c>.d</c> cleanup on CI
    /// while the disposed-path <see cref="AssertFilesUnlocked"/> probe passed. Runs once per fixture
    /// and honours the same <see cref="IsKnownLeakySdkPath"/> soft-fail list (vendor SDKs that retain
    /// handles until process/ALC exit -- e.g. wiff2 -- can't satisfy this either).
    /// </summary>
    private static void AssertFinalizerReleasesFile(IReader reader, string rawPath, ReaderTestConfig config)
    {
        lock (_finalizerProbedPaths)
        {
            if (!_finalizerProbedPaths.Add(rawPath.TrimEnd('/', '\\')))
                return; // already probed this fixture in this process
        }

        if (!OpenWithoutDispose(reader, rawPath, config))
            return; // vendor SDK not built into this configuration; no handle was opened to probe

        // AssertFilesUnlocked forces GC.Collect() + GC.WaitForPendingFinalizers() before the check,
        // which is the pass that has to run the reader's finalizer to release the handle.
        AssertFilesUnlocked(rawPath, IsKnownLeakySdkPath(rawPath, config),
            "after finalizer (source opened without Dispose)",
            "The reader owns a native handle / SQLite connection but its finalizer did not release it " +
            "on GC -- add or fix the finalizer on the SpectrumList/ChromatogramList backing data.");
    }

    /// <summary>
    /// Opens <paramref name="rawPath"/> and touches its lists to force the vendor file handle open,
    /// then returns WITHOUT disposing the <see cref="MSData"/> -- so the only thing that can release
    /// the handle afterward is the reader's finalizer on the next GC. NoInlining so the MSData local
    /// is unreachable (collectable) once this returns. Returns false when the vendor SDK isn't
    /// compiled into this build (nothing was opened to probe).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool OpenWithoutDispose(IReader reader, string rawPath, ReaderTestConfig config)
    {
        var msd = new MSData();
        var readerConfig = new ReaderConfig { RunIndex = config.RunIndex ?? 0 };
        try
        {
            reader.Read(rawPath, msd, readerConfig);
        }
        catch (VendorSupportNotEnabledException)
        {
            return false;
        }

        // Force lazy handle acquisition so there is actually an open handle to leak.
        if (msd.Run.SpectrumList is { Count: > 0 } sl)
            _ = sl.GetSpectrum(0, true);
        if (msd.Run.ChromatogramList is { Count: > 0 } cl)
            _ = cl.GetChromatogram(0, true);

        // Intentionally NOT disposing msd: the finalizer is what we're testing.
        return true;
    }

    /// <summary>
    /// Reads the first ~512 bytes of <paramref name="rawPath"/> as a Latin-1 string for
    /// header-sniffing identifiers. Returns an empty string for directories or when the file
    /// is unreadable; callers fall back to filename-based identification in that case.
    /// </summary>
    private static string ReadHead(string rawPath)
    {
        try
        {
            if (Directory.Exists(rawPath)) return string.Empty;
            using var fs = File.OpenRead(rawPath);
            Span<byte> buf = stackalloc byte[512];
            int n = fs.Read(buf);
            if (n <= 0) return string.Empty;
            return System.Text.Encoding.Latin1.GetString(buf[..n]);
        }
        catch { return string.Empty; }
    }

    /// <summary>
    /// Builds an <see cref="MSData"/> whose SpectrumList contains only the MS2+ precursor-bearing
    /// spectra of <paramref name="original"/> — i.e. the subset MGF would actually emit. Mirrors
    /// cpp <c>SpectrumList_MGF_Filter</c> in <c>VendorReaderTestHarness.cpp</c>.
    /// </summary>
    private static MSData BuildMgfFilteredCopy(MSData original)
    {
        var copy = new MSData { Id = original.Id };
        var sl = original.Run.SpectrumList;
        if (sl is null) return copy;

        var filtered = new SpectrumListSimple();
        for (int i = 0; i < sl.Count; i++)
        {
            var spec = sl.GetSpectrum(i, getBinaryData: true);
            if (!MgfSerializer.IsMgfWritable(spec)) continue;
            // NOTE: do NOT mutate spec.Index here. Some source lists (e.g. the SpectrumListSimple
            // produced by the IndexRange path) hand back the SAME spectrum instances the original
            // MSData holds, so re-indexing them would corrupt the original's indices — which then
            // surfaces in the later full-metadata mzMLb/mzPeak round-trips as a spurious
            // "index: A vs B" diff. MGF doesn't use Spectrum.Index, and the MGF round-trip diff is
            // position-based, so leaving the original index intact is correct.
            filtered.Spectra.Add(spec);
        }
        copy.Run.SpectrumList = filtered;
        return copy;
    }

    // ---------- helpers ported from VendorReaderTestHarness.cpp ----------

    /// <summary>
    /// Records the index subset in the document's dataProcessing, so a reference says on its
    /// face which spectra it holds.
    /// </summary>
    /// <remarks>
    /// Without this a subsetted reference is indistinguishable from a complete one: cpp's
    /// SpectrumList_Filter contributes no processingMethod, and ReaderTestConfig.resultFilename
    /// has a suffix for every other variant (-centroid, -combineIMS, -ignoreZeros, ...) but none
    /// for indexRange. A reference holding 101 of 19570 spectra is therefore written under the
    /// plain filename with nothing to indicate it, which is how the container's vendor sweep
    /// came to compare full conversions against partial references and report them as matching.
    ///
    /// MS:1001486 "data filtering" is the nearest standard term — there is no CV accession for
    /// an index subset specifically — so the range itself rides along as a userParam, mirroring
    /// how SpectrumList_PeakPicker pairs MS_peak_picking with a userParam naming its mode.
    /// </remarks>
    public static void RecordIndexFilter(MSData msd, int start, int end)
    {
        ArgumentNullException.ThrowIfNull(msd);
        var dp = msd.Run.SpectrumList?.DataProcessing;
        if (dp is null) return;

        var method = new ProcessingMethod
        {
            Order = dp.ProcessingMethods.Count,
            Software = dp.ProcessingMethods.FirstOrDefault()?.Software,
        };
        method.Set(CVID.MS_data_filtering);
        method.UserParams.Add(new UserParam("index filter", $"{start}-{end}"));
        dp.ProcessingMethods.Add(method);
    }

    /// <summary>
    /// Resolves which reference file this fixture+config pairs with, preferring a pwiz-sharp
    /// override at <c>&lt;test-assembly-dir&gt;/Reference/&lt;filename&gt;</c> over the cpp tree
    /// at <paramref name="rootPath"/>.
    /// </summary>
    /// <remarks>
    /// Shared by the compare path and the generate path on purpose: if they resolved
    /// independently, generating could write one file while the next ordinary run read another,
    /// and the symptom would be a regenerated reference that "did not take".
    ///
    /// The override lets the C# readers ship their own references (fixtures cpp does not carry, or
    /// intermediate ones during alignment work) without retriggering every cpp vendor TC config
    /// — it is opt-in per test project, whose csproj copies Reference/*.mzML into bin. See
    /// pwiz/data/vendor_readers/UNIFI/test/Reference/README.md.
    /// </remarks>
    public static string ReferencePath(ReaderTestConfig config, MSData msd, string rootPath,
                                       out string referenceFilename)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(msd);
        referenceFilename = config.ResultFilename(msd.Run.Id + ".mzML");
        string overridePath = Path.Combine(AppContext.BaseDirectory, "Reference", referenceFilename);
        return File.Exists(overridePath) ? overridePath : Path.Combine(rootPath, referenceFilename);
    }

    /// <summary>
    /// Writes <paramref name="msd"/> out as the reference mzML at <paramref name="path"/>.
    /// </summary>
    /// <remarks>
    /// Written unindexed, matching how the committed references were produced — an index would
    /// add byte offsets that shift whenever anything upstream of them changes, making every
    /// reference diff on content that carries no information.
    ///
    /// Writes via a temp file and then moves: a generating run walks dozens of fixtures, and a
    /// crash partway through the largest ones (Mobilion's is ~19570 spectra) would otherwise
    /// leave a truncated but plausible-looking mzML in the tree, which the next ordinary run
    /// would compare against and report as a reader regression.
    /// </remarks>
    /// <param name="msd">The document to write.</param>
    /// <param name="path">Destination reference path.</param>
    /// <param name="referenceFilename">Bare filename, for the log line.</param>
    /// <param name="doublePrecision">
    /// <see cref="ReaderTestConfig.DoublePrecision"/>: 64-bit arrays for the vendors whose data
    /// needs it (Bruker TDF), 32-bit otherwise — one precision for every array, as cpp does.
    /// </param>
    public static void WriteReference(MSData msd, string path, string referenceFilename,
                                      bool doublePrecision)
    {
        ArgumentNullException.ThrowIfNull(msd);
        string directory = Path.GetDirectoryName(path)
                           ?? throw new ArgumentException($"no directory in reference path: {path}", nameof(path));
        Directory.CreateDirectory(directory);

        string temp = path + ".generating";
        try
        {
            // Encoding has to match how the references were written, and that is neither
            // MzmlWriter's default (uncompressed, 64-bit) nor msconvert's (zlib, 64-bit m/z with
            // 32-bit intensities). cpp's generate() uses ONE precision for every array:
            //
            //   writeConfig.binaryDataEncoderConfig.precision =
            //       config.doublePrecision ? Precision_64 : Precision_32;
            //   writeConfig.binaryDataEncoderConfig.compression = Compression_Zlib;
            //
            // Getting this wrong is invisible to the tests - the values decode identically
            // either way, so everything still passes - and shows up only as every reference
            // swapping MS:1000521 (32-bit float) for MS:1000523 (64-bit) and roughly doubling
            // in size.
            var encoder = new BinaryEncoderConfig
            {
                Compression = BinaryCompression.Zlib,
                Precision = doublePrecision ? BinaryPrecision.Bits64 : BinaryPrecision.Bits32,
            };
            using (var fs = File.Create(temp))
                // Indexed defaults to true; the committed references are not indexed, and the
                // envelope is 100+ lines of byte offsets plus a fileChecksum that change
                // whenever anything above them shifts.
                new MzmlWriter(encoder) { Indexed = false }.Write(msd, fs);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            if (File.Exists(temp)) { try { File.Delete(temp); } catch { /* best effort */ } }
            throw;
        }

        int spectra = msd.Run.SpectrumList?.Count ?? 0;
        int chromatograms = msd.Run.ChromatogramList?.Count ?? 0;
        Console.WriteLine(
            $"[generate] wrote {referenceFilename}: {spectra} spectra, {chromatograms} chromatograms -> {path}");
    }

    /// <summary>
    /// Rewrites absolute <c>file://...</c> locations in <paramref name="sourceFiles"/> to be
    /// path-agnostic (start at the source name). Port of <c>mangleSourceFileLocations</c>.
    /// </summary>
    public static void MangleSourceFileLocations(string sourceName, IEnumerable<SourceFile> sourceFiles)
    {
        ArgumentNullException.ThrowIfNull(sourceFiles);
        foreach (var sf in sourceFiles)
        {
            if (string.IsNullOrEmpty(sf.Location)) continue;
            if (sf.Location.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;

            int idx = sf.Location.IndexOf(sourceName, StringComparison.Ordinal);
            if (idx >= 0)
                sf.Location = "file:///" + sf.Location[idx..];
            else
                sf.Location = "file:///";
        }
    }

    /// <summary>
    /// Normalizes the pwiz software entry in <paramref name="msd"/> to a stable id so a
    /// pwiz version change doesn't require regenerating every reference mzML. Port of
    /// <c>manglePwizSoftware</c> — we pick the first pwiz entry, rename to <c>current pwiz</c>,
    /// remove the rest, and re-point ProcessingMethod refs. The version is set to
    /// <see cref="MSData.PwizVersion"/>; <see cref="VerifyPwizSoftwareVersion"/> checks the
    /// reader's own output before this hides it.
    /// </summary>
    public static void ManglePwizSoftware(MSData msd)
    {
        ArgumentNullException.ThrowIfNull(msd);

        var pwizIndices = new List<int>();
        for (int i = 0; i < msd.Software.Count; i++)
            if (msd.Software[i].HasCVParam(CVID.MS_pwiz))
                pwizIndices.Add(i);

        if (pwizIndices.Count == 0) return;

        var pwizSoftware = msd.Software[pwizIndices[0]];
        pwizSoftware.Id = "current pwiz";
        pwizSoftware.Version = MSData.PwizVersion; // normalize so different-versioned refs match

        // Collapse to a single DataProcessing (keep the first one only).
        if (msd.DataProcessings.Count > 1)
            msd.DataProcessings.RemoveRange(1, msd.DataProcessings.Count - 1);

        foreach (var dp in msd.DataProcessings)
            foreach (var pm in dp.ProcessingMethods)
                pm.Software = pwizSoftware;

        // Remove other pwiz software entries (reverse order so indices stay valid).
        for (int k = pwizIndices.Count - 1; k >= 1; k--)
            msd.Software.RemoveAt(pwizIndices[k]);
    }

    /// <summary>
    /// Throws unless every pwiz software entry a reader produced carries
    /// <see cref="MSData.PwizVersion"/>, as cpp readers stamped <c>msdata::Version::str()</c>.
    /// Must run before <see cref="ManglePwizSoftware"/>, which overwrites the version.
    /// </summary>
    public static void VerifyPwizSoftwareVersion(MSData msd)
    {
        ArgumentNullException.ThrowIfNull(msd);
        foreach (var sw in msd.Software)
        {
            if (sw.HasCVParam(CVID.MS_pwiz) && sw.Version != MSData.PwizVersion)
            {
                throw new InvalidOperationException(
                    $"pwiz software '{sw.Id}' has version '{sw.Version}', expected '{MSData.PwizVersion}'");
            }
        }
    }

    /// <summary>
    /// Computes a SHA-1 for each <see cref="SourceFile"/> referring to a local file and sets
    /// the <see cref="CVID.MS_SHA_1"/> param. Port of <c>calculateSourceFileChecksums</c>.
    /// </summary>
    public static void CalculateSourceFileChecksums(IEnumerable<SourceFile> sourceFiles)
    {
        ArgumentNullException.ThrowIfNull(sourceFiles);
        const string uriPrefix = "file://";
        foreach (var sf in sourceFiles)
        {
            if (!sf.Location.StartsWith(uriPrefix, StringComparison.OrdinalIgnoreCase)) continue;

            // Readers emit one of three shapes (they mirror cpp, which is inconsistent about
            // the slash count):
            //   "file:///" + "C:\dir"  -> rest = "/C:\dir"   (Thermo, Agilent, Shimadzu, UIMF, ...)
            //   "file://"  + "C:\dir"  -> rest = "C:\dir"    (Waters, Bruker, Sciex)
            //   "file:///" + "/dir"    -> rest = "//dir"     (any reader, POSIX)
            // Uri.LocalPath is no help: it reads the POSIX form's leading "//" as a UNC
            // authority (\\dir\...). Strip all leading slashes, then decide from the shape:
            // a drive-letter path is already absolute, anything else is a POSIX absolute path
            // that needs its single leading slash restored.
            string trimmed = sf.Location[uriPrefix.Length..].TrimStart('/');
            string localDir = trimmed.Length >= 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':'
                ? trimmed                          // drive-letter path: already absolute
                : "/" + trimmed;                   // POSIX absolute path: restore one slash

            string? localPath = Filesystem.FindFileIgnoringCase(localDir, sf.Name);
            if (localPath is null) continue;
            sf.Set(CVID.MS_SHA_1, Sha1Calculator.HashFile(localPath));
        }
    }

    /// <summary>Prefixes every non-empty line of <paramref name="text"/> with
    /// <paramref name="spaces"/> spaces. Used to nest stack traces under the failure header.</summary>
    private static string Indent(string text, int spaces)
    {
        ArgumentNullException.ThrowIfNull(text);
        string pad = new(' ', spaces);
        return string.Join('\n', text.Split('\n').Select(l => l.Length == 0 ? l : pad + l));
    }

    /// <summary>
    /// Post-read normalization applied to the <b>reference</b> MSData loaded from the mzML
    /// fixture so it's directly comparable to a freshly-read vendor MSData. Port of
    /// <c>hackInMemoryMSData</c>.
    /// </summary>
    public static void HackInMemoryMSData(string sourceName, MSData msd)
    {
        ArgumentNullException.ThrowIfNull(msd);
        // NOTE: pwiz C++ strips the last sourceFile here because its mzML loader appends the
        // mzML path as a self-reference. Our MzmlReader doesn't, so we don't strip.
        MangleSourceFileLocations(sourceName, msd.FileDescription.SourceFiles);
        ManglePwizSoftware(msd);
    }
}
