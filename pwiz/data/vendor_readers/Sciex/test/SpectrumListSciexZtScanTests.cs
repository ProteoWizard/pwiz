using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData;
using Pwiz.Data.MsData.Readers;
using Pwiz.Data.MsData.Spectra;
using Pwiz.TestHarness;

namespace Pwiz.Vendor.Sciex.Tests;

/// <summary>
/// A ZT Scan .wiff2 opened as Skyline opens it (combineIonMobilitySpectra + reportSonarBins)
/// presents each cycle's quadrupole bins as SONAR-style bin spectra: every bin of a cycle at the
/// cycle's time, with the whole sweep as its precursor and its bin number as its ion mobility, so
/// Skyline reads a cycle's bins as one group and binary-searches the bins that transmit a precursor.
/// </summary>
/// <remarks>
/// ZTScan_3cycles.wiff2 is cycles 0-2 of a 430-experiment ZT Scan run (TOF MS + 429 Q1 bins), cut
/// by ai/scripts/VendorCut/WiffCut with --min-intensity 1200 --strip-method --strip-scan-data: each
/// scan keeps its points of 1200 counts or more and its base peak, so every bin is in every cycle.
/// </remarks>
[TestClass]
public class SpectrumListSciexZtScanTests
{
    private const string FIXTURE = "ZTScan_3cycles.wiff2";
    private const string BIN_PARAM = "scanning quadrupole bin";

    [TestMethod]
    public void Sciex_ZtScan_BinSpectraGroupEachCycle()
    {
        string path = RequireFixture();
        var plain = Read(path, combine: false, sonarBins: false);
        var skyline = Read(path, combine: true, sonarBins: true);
        var plainList = plain.Run.SpectrumList!;
        var list = skyline.Run.SpectrumList!;

        var sonar = list as IIonMobilitySpectrumList;
        Assert.IsNotNull(sonar, "the list reports ion mobility");
        Assert.IsTrue(sonar.IsWatersSonar);
        Assert.AreEqual(IonMobilityUnits.WatersSonar, sonar.IonMobilityUnits);
        Assert.IsFalse(sonar.HasCombinedIonMobility);

        // Same spectra, same peaks; only the bins' metadata differs from a plain read.
        Assert.AreEqual(plainList.Count, list.Count);
        var plainById = Enumerable.Range(0, plainList.Count).ToDictionary(i => plainList.SpectrumIdentity(i).Id);

        var cycleTimes = new List<double>();
        double? groupTime = null;
        int lastBin = -1, bins = 0, ms1 = 0;
        for (int i = 0; i < list.Count; i++)
        {
            var spectrum = list.GetSpectrum(i, getBinaryData: true);
            var reference = plainList.GetSpectrum(plainById[spectrum.Id], getBinaryData: true);
            CollectionAssert.AreEqual(reference.GetMZArray()!.Data.ToArray(), spectrum.GetMZArray()!.Data.ToArray(), spectrum.Id);
            CollectionAssert.AreEqual(reference.GetIntensityArray()!.Data.ToArray(), spectrum.GetIntensityArray()!.Data.ToArray(), spectrum.Id);

            var scan = spectrum.ScanList.Scans[0];
            double time = scan.CvParam(CVID.MS_scan_start_time);
            if ((int)spectrum.CvParam(CVID.MS_ms_level) == 1)
            {
                // A cycle's MS1 comes before its bins, so a reader grouping the bins by their time
                // never steps over it.
                Assert.AreNotEqual(groupTime, time, spectrum.Id);
                groupTime = null;
                ms1++;
                continue;
            }

            int bin = scan.UserParam(BIN_PARAM);
            Assert.IsFalse(scan.UserParam(BIN_PARAM).IsEmpty, spectrum.Id);
            if (time != groupTime)
            {
                cycleTimes.Add(time);
                groupTime = time;
                lastBin = -1;
            }
            Assert.IsTrue(bin > lastBin, $"{spectrum.Id}: bin {bin} after {lastBin}");
            lastBin = bin;
            bins++;

            // Every bin carries the whole sweep, 392.76-899.78, as its precursor.
            var window = spectrum.Precursors[0].IsolationWindow;
            double target = window.CvParam(CVID.MS_isolation_window_target_m_z);
            Assert.AreEqual(392.76, target - (double)window.CvParam(CVID.MS_isolation_window_lower_offset), 0.01, spectrum.Id);
            Assert.AreEqual(899.78, target + (double)window.CvParam(CVID.MS_isolation_window_upper_offset), 0.01, spectrum.Id);

            // ...and is otherwise the plain read's spectrum, at the cycle's first-bin time.
            Assert.AreEqual(reference.ScanList.Scans[0].CvParam(CVID.MS_preset_scan_configuration).Value,
                scan.CvParam(CVID.MS_preset_scan_configuration).Value, spectrum.Id);
        }
        Assert.AreEqual(3, ms1, "MS1 spectra");
        Assert.AreEqual(3, cycleTimes.Count, "cycles of bins");
        Assert.AreEqual(3 * 429, bins, "bin spectra");
    }

    [TestMethod]
    public void Sciex_ZtScan_SonarBinRangeCoversTransmission()
    {
        var list = (IWatersSonarSpectrumList)Read(RequireFixture(), combine: true, sonarBins: true).Run.SpectrumList!;

        // The quadrupole transmits ~10 bins' width (1.18 Da bins), so a precursor appears in the
        // bins within half of that of their centres.
        var (start, end) = list.SonarMzToBinRange(600, 0.01);
        Assert.IsTrue(start >= 0 && end > start, $"({start}, {end})");
        Assert.AreEqual(10, end - start, 1, $"({start}, {end})");
        Assert.IsTrue(list.SonarBinToPrecursorMz(start) < 600 && list.SonarBinToPrecursorMz(end) > 600);
        Assert.AreEqual((-1, -1), list.SonarMzToBinRange(300, 0.01), "below the sweep");
        Assert.AreEqual((-1, -1), list.SonarMzToBinRange(1000, 0.01), "above the sweep");
    }

    [TestMethod]
    public void Sciex_ZtScan_CombineAloneLeavesBinsPlain()
    {
        // msconvert's --combineIonMobilitySpectra without SONAR bins: the bins stay ordinary spectra.
        string path = RequireFixture();
        var plainList = Read(path, combine: false, sonarBins: false).Run.SpectrumList!;
        var list = Read(path, combine: true, sonarBins: false).Run.SpectrumList!;
        Assert.IsFalse(((IIonMobilitySpectrumList)list).IsWatersSonar);
        Assert.AreEqual(plainList.Count, list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            var spectrum = list.GetSpectrum(i, getBinaryData: false);
            var reference = plainList.GetSpectrum(i, getBinaryData: false);
            Assert.AreEqual(reference.Id, spectrum.Id);
            Assert.AreEqual((double)reference.ScanList.Scans[0].CvParam(CVID.MS_scan_start_time),
                (double)spectrum.ScanList.Scans[0].CvParam(CVID.MS_scan_start_time), spectrum.Id);
            Assert.IsTrue(spectrum.ScanList.Scans[0].UserParam(BIN_PARAM).IsEmpty, spectrum.Id);
        }
    }

    private static MSData Read(string path, bool combine, bool sonarBins)
    {
        var msd = new MSData();
        new Reader_Sciex().Read(path, msd, new ReaderConfig
        {
            // As Skyline opens a file (MsDataFileImpl / OpenMsDataFileParams).
            SimAsSpectra = true,
            AcceptZeroLengthSpectra = true,
            IgnoreZeroIntensityPoints = true,
            CombineIonMobilitySpectra = combine,
            ReportSonarBins = sonarBins,
        });
        return msd;
    }

    private static string RequireFixture()
    {
        string path = PwizSharpPaths.CppVendorTestData("Sciex", FIXTURE);
        if (!File.Exists(path))
            Assert.Inconclusive($"{FIXTURE} not present under {Path.GetDirectoryName(path)}");
        return path;
    }
}
