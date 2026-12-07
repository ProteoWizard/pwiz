using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData;
using Pwiz.Data.MsData.Spectra;
using Pwiz.TestHarness;
using Pwiz.Util.Misc;

namespace Pwiz.Vendor.Bruker.Tests;

/// <summary>
/// End-to-end tests modeled on pwiz C++ <c>Reader_Bruker_Test.cpp</c>: each vendor <c>.d</c>
/// directory is read through <see cref="Reader_Bruker"/>, the in-memory <see cref="Pwiz.Data.MsData.MSData"/>
/// is normalized via <see cref="VendorReaderTestHarness"/>, and the result is diffed against the
/// sibling reference mzML shipped with the pwiz test tree.
/// </summary>
/// <remarks>
/// Organized per-fixture (one <c>[TestMethod]</c> per <c>.d</c> directory) — each method runs
/// every config variant we have a reference mzML for and aggregates per-call results into a
/// single <see cref="TestResult"/>. Mirrors the cpp shape where one harness invocation tests
/// one (predicate, config) and many invocations roll up to a single pass/fail. Method names
/// preserve the fixture filename's casing, with <c>.</c> / <c>-</c> normalized to <c>_</c>.
/// </remarks>
[TestClass]
public class ReaderBrukerTests
{
    private static string? FindTestDataRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            string candidate = Path.Combine(dir, "pwiz", "data", "vendor_readers", "Bruker",
                "Reader_Bruker_Test.data");
            if (Directory.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    /// <summary>
    /// Skyline asks each spectrum for its ms level and start time at instant metadata before it
    /// reads the data. cpp returns before the peaks below full metadata (SpectrumList_Bruker.cpp:282);
    /// BAF and TSF decoded them for every such question, so a profile import read each spectrum
    /// several times. What the early return reports must still agree with a full read, including
    /// the representation that keeps vendor peak picking from raising the request.
    /// </summary>
    [TestMethod]
    public void Reader_Bruker_InstantMetadata_AgreesWithFullRead()
    {
        string? root = FindTestDataRoot();
        if (root is null) { Assert.Inconclusive("Bruker test data tree not found."); return; }
        int compared = 0;
        foreach (var name in new[] { "CsI_Pos_0_G1_000003.d", "timsTOF_autoMSMS_Urine_50s_neg.d", "20percLaser_100fold_1_0_H6_MS.d" })
        {
            string d = Path.Combine(root, name);
            if (!Directory.Exists(d))
                continue;
            compared++;
            IReadOnlyList<string> problems;
            try { problems = DetailLevelChecks.InstantMetadataMismatches(new Reader_Bruker(), d, 50); }
            catch (Pwiz.Data.MsData.Readers.VendorSupportNotEnabledException)
            {
                Assert.Inconclusive("Bruker SDK not compiled into this build.");
                return;
            }
            Assert.AreEqual(0, problems.Count, name + ":\n" + string.Join("\n", problems.Take(10)));
        }
        if (compared == 0)
            Assert.Inconclusive("None of the instant-metadata fixtures are present.");
    }

    [TestMethod]
    public void Reader_Bruker_20percLaser_100fold_1_0_H6_MS()
    {
        // MALDI TSF fixture. Smallest Bruker .d — designated coverage rep, so the
        // HDF5-backed round-trips run for at least one Bruker fixture under TC dotCover.
        // Coverage: base + ms1-centroid. (cpp also has ms2-centroid; not currently exercised.)
        var ctx = SetUp("20percLaser_100fold_1_0_H6_MS.d");
        if (ctx is null) return;

        ctx.Run(new ReaderTestConfig { RunRoundTripUnderProfiler = true });
        // DoublePrecision mirrors pwiz cpp Reader_Bruker_Test.cpp: config.doublePrecision is set
        // at :133, immediately after config.peakPicking at :131, and neither is ever cleared - so
        // every peak-picked Bruker tier from that point on is written with 64-bit arrays. The
        // committed references agree exactly: every tracked -centroid reference here carries
        // MS:1000523 and every non-centroid one MS:1000521. Bruker is the only vendor cpp does
        // this for; all other vendors' -centroid references are 32-bit.
        //
        // It matters only when regenerating (see Regenerate_Bruker_References): the compare path
        // never sees it, because MSDataDiff filters the 32/64-bit cvParams out of the diff. Left
        // unset, regeneration silently rewrites these references at 32-bit, and the verification
        // re-run then fails on m/z - float32 ULP near m/z 500 is ~3e-5, against a 1e-6 absolute
        // tolerance - looking like a reader regression rather than a missing flag.
        ctx.Run(new ReaderTestConfig { PeakPicking = true, DoublePrecision = true, PreferOnlyMsLevel = 1 });

        ctx.Check();
    }

    [TestMethod]
    public void Reader_Bruker_timsTOF_autoMSMS_Urine_50s_neg()
    {
        // auto-MSMS TSF fixture.
        // Coverage: base + ms1-centroid + ms2-centroid.
        var ctx = SetUp("timsTOF_autoMSMS_Urine_50s_neg.d");
        if (ctx is null) return;

        ctx.Run(new ReaderTestConfig());
        ctx.Run(new ReaderTestConfig { PeakPicking = true, DoublePrecision = true, PreferOnlyMsLevel = 1 });
        ctx.Run(new ReaderTestConfig { PeakPicking = true, DoublePrecision = true, PreferOnlyMsLevel = 2 });

        ctx.Check();
    }

    [TestMethod]
    public void Reader_Bruker_Hela_QC_PASEF_Slot1_first_6_frames()
    {
        // PASEF TDF fixture.
        // Coverage: base + the 3 combineIMS-centroid variants. Every combineIMS config carries
        // PeakPicking for the same reason spelled out in Reader_Bruker_ThyroglobMRM000003 below:
        // Reader_Bruker_Test.cpp:131 sets config.peakPicking before every combineIMS tier and
        // never clears it, so -combineIMS-centroid / -ms1-centroid / -ms2-centroid are the only
        // combineIMS references cpp writes today.
        //
        // The non-centroid -combineIMS, -combineIMS-ms1 and -combineIMS-ms2 references are
        // leftovers from an older cpp revision - nothing generates or checks them there. Running
        // against them was asserting our own output back at us, and it cost something real: they
        // have no chromatogramList, so matching them meant the reader suppressed the chromatogram
        // list for combineIMS-without-peak-picking, which made ordinary
        // `msconvert-sharp --combineIonMobilitySpectra` differ from msconvert (0 chromatograms
        // vs 22). The suppression is gone; these tiers go with it.
        //
        // NOTE: Reference mzMLs also exist for non-combineIMS ms1/ms2/centroid variants and
        // globalChromatogramsAreMs1Only/ms2-noMsMsWithoutPrecursor-centroid; not yet covered.
        // Non-COMBINED ion mobility is deliberately not covered on either side - the uncombined
        // form of this data is far too large to keep as a reference (cpp's own uncombined PASEF
        // tier is commented out at Reader_Bruker_Test.cpp:156-158).
        var ctx = SetUp("Hela_QC_PASEF_Slot1-first-6-frames.d");
        if (ctx is null) return;

        ctx.Run(new ReaderTestConfig());

        // CombineIMS + PeakPicking variants: pwiz cpp takes a vendor-centroid path that
        // preserves per-scan mobility arrays + emits CCS / collision_energy userParams; our
        // SpectrumList_PeakPicker reduces the merged profile to CWT centroids and drops
        // mobility. Tracked separately; harness scaffolding kept so the variants stay visible.
        var combineIms = new ReaderTestConfig { CombineIonMobilitySpectra = true, PeakPicking = true, DoublePrecision = true };
        ctx.Run(combineIms);
        ctx.Run(combineIms with { PreferOnlyMsLevel = 1 });
        ctx.Run(combineIms with { PreferOnlyMsLevel = 2 });

        ctx.Check();
    }

    [TestMethod]
    public void Reader_Bruker_ThyroglobMRM000003()
    {
        // PASEF TDF fixture acquired with an MRM method.
        //
        // Runs exactly the configs C++ still runs for a TDF, and no others. Every narrowed config
        // here carries PeakPicking because Reader_Bruker_Test.cpp:131 sets config.peakPicking and
        // never clears it, so the only narrowed references C++ writes today are the -centroid
        // ones. Those six are also precisely the Thyroglob references that were force-added to
        // git; the rest of the data directory is gitignored (.gitignore:409).
        //
        // The archive additionally contains -ms1, -ms2, -combineIMS, -combineIMS-ms1 and
        // -combineIMS-ms2 references. Those are leftovers from an older revision of the C++ test
        // - nothing generates or checks them now, which is why C++ master stays green despite
        // their contents disagreeing with their own tracked siblings. Asserting against them
        // would be asserting our own output back at us, so they are deliberately not run.
        var ctx = SetUp("ThyroglobMRM000003.d");
        if (ctx is null) return;

        ctx.Run(new ReaderTestConfig());
        ctx.Run(new ReaderTestConfig { PreferOnlyMsLevel = 1, PeakPicking = true, DoublePrecision = true });
        ctx.Run(new ReaderTestConfig { PreferOnlyMsLevel = 2, PeakPicking = true, DoublePrecision = true });

        var combineIms = new ReaderTestConfig { CombineIonMobilitySpectra = true, PeakPicking = true, DoublePrecision = true };
        ctx.Run(combineIms);
        ctx.Run(combineIms with { PreferOnlyMsLevel = 1 });
        ctx.Run(combineIms with { PreferOnlyMsLevel = 2 });

        ctx.Check();
    }

    [TestMethod]
    public void Reader_Bruker_CsI_Pos_0_G1_000003()
    {
        // BAF fixture (analysis.baf), read through baf2sql rather than timsdata - the only
        // coverage of the Baf2SqlData path, and the only Bruker fixture that does not need
        // the timsdata native library.
        // Coverage: base. (No centroid reference mzMLs ship for this fixture.)
        var ctx = SetUp("CsI_Pos_0_G1_000003.d");
        if (ctx is null) return;

        ctx.Run(new ReaderTestConfig());

        ctx.Check();
    }

    [TestMethod]
    public void Reader_Bruker_Sample_1_A_1_01_985()
    {
        // YEP fixture (analysis.yep, HCTultra ion trap) - the only coverage of the CompassXtract
        // path for a single-analysis source. 62 spectra, profile data, no chromatogramList
        // (CompassXtract answers getTIC()/getBPC() with null pointers).
        // Coverage: base, plus vendor centroiding by ms level. (No centroid reference mzMLs ship
        // for this fixture.)
        var ctx = SetUp("Sample_1-A,1_01_985.d");
        if (ctx is null) return;

        ctx.Run(new ReaderTestConfig());

        ctx.Check();

        AssertVendorCentroidingFollowsMsLevel("Sample_1-A,1_01_985.d");
    }

    /// <summary>
    /// Vendor centroiding for one ms level must centroid exactly the spectra at that level: each
    /// spectrum read with ms1 only or ms2 and up must match the all-levels centroid read when its
    /// level is in the set, and the plain profile read when it is not. The point counts tell the
    /// two reads apart, so the fixture must have spectra at ms1 and ms2 whose counts differ.
    /// </summary>
    private static void AssertVendorCentroidingFollowsMsLevel(string fixtureFolderName)
    {
        string path = Path.Combine(FindTestDataRoot()!, fixtureFolderName);
        using var msd = new MSData();
        try { new Reader_Bruker().Read(path, msd); }
        catch (Pwiz.Data.MsData.Readers.VendorSupportNotEnabledException)
        {
            Assert.Inconclusive("Bruker SDK not compiled into this build.");
            return;
        }
        var list = (SpectrumList_Bruker)msd.Run.SpectrumList!;
        var allLevels = new IntegerSet(1, int.MaxValue);
        var levelSets = new[] { new IntegerSet(1), new IntegerSet(2, int.MaxValue) };
        var distinguishableLevels = new HashSet<int>();
        var problems = new List<string>();
        for (int i = 0; i < list.Count; i++)
        {
            var profile = list.GetSpectrum(i, DetailLevel.FullData);
            var centroid = list.GetCentroidSpectrum(i, DetailLevel.FullData, allLevels);
            int msLevel = profile.Params.CvParamValueOrDefault(CVID.MS_ms_level, 0);
            if (centroid.DefaultArrayLength != profile.DefaultArrayLength)
                distinguishableLevels.Add(msLevel);
            foreach (var levels in levelSets)
            {
                var expected = levels.Contains(msLevel) ? centroid : profile;
                var actual = list.GetCentroidSpectrum(i, DetailLevel.FullData, levels);
                if (actual.DefaultArrayLength != expected.DefaultArrayLength)
                {
                    problems.Add($"{profile.Id} (ms{msLevel}) centroiding [{levels}]: {actual.DefaultArrayLength} points, " +
                                 $"expected {expected.DefaultArrayLength}");
                }
                bool actualCentroid = actual.Params.HasCVParam(CVID.MS_centroid_spectrum);
                bool expectedCentroid = expected.Params.HasCVParam(CVID.MS_centroid_spectrum);
                if (actualCentroid != expectedCentroid)
                {
                    problems.Add($"{profile.Id} (ms{msLevel}) centroiding [{levels}]: centroid term {actualCentroid}, " +
                                 $"expected {expectedCentroid}");
                }
            }
        }
        Assert.IsTrue(distinguishableLevels.Contains(1) && distinguishableLevels.Contains(2),
            $"{fixtureFolderName} needs ms1 and ms2 spectra whose centroid and profile point counts differ; " +
            $"found them only at ms levels [{string.Join(",", distinguishableLevels)}]");
        Assert.AreEqual(0, problems.Count, string.Join("\n", problems.Take(10)));
    }

    [TestMethod]
    public void Reader_Bruker_100_fmol_BSA()
    {
        // FID fixture (flex-series MALDI): a TREE of single-spectrum acquisitions rather than a
        // .d, so the fixture folder has no extension, there is one sourceFile per fid, spectrum
        // ids are "file=<xml-id-encoded relative path>", and the run carries no
        // defaultSourceFileRef.
        // Coverage: base.
        var ctx = SetUp("100 fmol BSA");
        if (ctx is null) return;

        ctx.Run(new ReaderTestConfig());

        ctx.Check();
    }

    /// <summary>
    /// Locates the fixture and returns a per-test <see cref="FixtureRunContext"/>; records an
    /// Inconclusive on the test (and returns null) when the fixture isn't on disk.
    /// </summary>
    private static FixtureRunContext? SetUp(string fixtureFolderName)
    {
        string? root = FindTestDataRoot();
        if (root is null) { Assert.Inconclusive("Bruker test data tree not found."); return null; }
        if (!Directory.Exists(Path.Combine(root, fixtureFolderName)))
        {
            Assert.Inconclusive($"{fixtureFolderName} not present under test data.");
            return null;
        }
        return new FixtureRunContext(new Reader_Bruker(), root, new IsNamedRawFile(fixtureFolderName), fixtureFolderName);
    }

    /// <summary>
    /// Rewrites every Bruker reference mzML in this class from the current reader output.
    ///
    /// <para>The <c>[TestMethod]</c> attribute below is COMMENTED OUT deliberately. An
    /// undiscovered test cannot run in "Run All Tests", and MSTest has no attribute that
    /// excludes a test from a run-all while leaving it runnable on demand: <c>[Ignore]</c> is
    /// skipped even when selected explicitly, and a runsettings <c>TestCaseFilter</c> removes it
    /// from discovery altogether, so it never appears to click on. Commenting the attribute is
    /// the only mechanism that gives both.</para>
    ///
    /// <para>To regenerate: uncomment the attribute, run this one test, then comment it back.
    /// It ends in <c>Assert.Fail</c>, so a run that completes is never green and the message is
    /// the reminder. That is NOT a CI guard: if this vendor's data is absent, <c>SetUp</c> throws
    /// <c>Assert.Inconclusive</c>, which aborts before the <c>Assert.Fail</c> and reports Skipped -
    /// and <c>dotnet test</c> exits 0 on skips. Afterwards run the suite again WITHOUT it - a
    /// regenerated reference that
    /// does not then compare equal means the generate and compare paths disagree, which is the
    /// one failure this mode can hide.</para>
    /// </summary>
    //[TestMethod]
    public void Regenerate_Bruker_References()
    {
        VendorReaderTestHarness.GenerateReferences = true;
        try
        {
            Reader_Bruker_20percLaser_100fold_1_0_H6_MS();
            Reader_Bruker_timsTOF_autoMSMS_Urine_50s_neg();
            Reader_Bruker_Hela_QC_PASEF_Slot1_first_6_frames();
            Reader_Bruker_ThyroglobMRM000003();
            Reader_Bruker_CsI_Pos_0_G1_000003();
            Reader_Bruker_Sample_1_A_1_01_985();
            Reader_Bruker_100_fmol_BSA();
        }
        finally
        {
            VendorReaderTestHarness.GenerateReferences = false;
        }

        Assert.Fail("Reference mzMLs regenerated. Comment out this [TestMethod] and run the normal tests.");
    }
}
