using Pwiz.Data.MsData;
using Pwiz.Data.MsData.Readers;
using Pwiz.Data.MsData.Spectra;
using Pwiz.TestHarness;

namespace Pwiz.Vendor.Sciex.Tests;

/// <summary>
/// A .wiff2 experiment read in cycle order is served from one SDK request over the rest of the run;
/// any other order reads each spectrum with a request of its own. Every order must give the same
/// spectra.
/// </summary>
[TestClass]
public class SpectrumListSciexWiff2ReadOrderTests
{
    private static readonly string[] FILES =
    {
        "7600ZenoTOFMSMS_EAD_TestData.wiff2",
        "ACO-CE-DKTGKN_2-332-Positive-2026-10-21-10-20-43.wiff2",
        "swath.api.wiff2",
        "ZTScan_3cycles.wiff2",
    };

    [TestMethod]
    public void Sciex_Wiff2_SpectraMatchInAnyReadOrder()
    {
        int checkedFiles = 0;
        foreach (string file in FILES)
        {
            string path = PwizSharpPaths.CppVendorTestData("Sciex", file);
            if (!File.Exists(path))
                continue;
            foreach (bool ignoreZeros in new[] { false, true })
            {
                // Backwards: no request follows the one before it, so each spectrum is read on its own.
                var reference = ReadInOrder(path, ignoreZeros, count => Enumerable.Range(0, count).Reverse());
                string label = $"{file} (ignoreZeros {ignoreZeros})";
                Assert.IsTrue(reference.Count > 0, label);
                // In order (the readers step forward), every other spectrum (they skip one), and every
                // seventh (a jump the readers do not skip ahead over).
                AssertSame(reference, ReadInOrder(path, ignoreZeros, count => Enumerable.Range(0, count)), label + ", in order");
                AssertSame(reference, ReadInOrder(path, ignoreZeros, count => Enumerable.Range(0, count).Where(i => i % 2 == 0)), label + ", every 2nd");
                AssertSame(reference, ReadInOrder(path, ignoreZeros, count => Enumerable.Range(0, count).Where(i => i % 7 == 0)), label + ", every 7th");
            }
            checkedFiles++;
        }
        if (checkedFiles == 0)
            Assert.Inconclusive("no .wiff2 test data present");
    }

    private static Dictionary<int, (string Id, double[] Mz, double[] Intensity)> ReadInOrder(
        string path, bool ignoreZeros, Func<int, IEnumerable<int>> order)
    {
        var msd = new MSData();
        new Reader_Sciex().Read(path, msd, new ReaderConfig { IgnoreZeroIntensityPoints = ignoreZeros });
        var list = msd.Run.SpectrumList!;
        var spectra = new Dictionary<int, (string, double[], double[])>();
        foreach (int i in order(list.Count))
        {
            var spectrum = list.GetSpectrum(i, getBinaryData: true);
            spectra[i] = (spectrum.Id, spectrum.GetMZArray()?.Data.ToArray() ?? Array.Empty<double>(),
                spectrum.GetIntensityArray()?.Data.ToArray() ?? Array.Empty<double>());
        }
        return spectra;
    }

    private static void AssertSame(Dictionary<int, (string Id, double[] Mz, double[] Intensity)> reference,
        Dictionary<int, (string Id, double[] Mz, double[] Intensity)> read, string label)
    {
        foreach (var (index, (id, mz, intensity)) in read)
        {
            var expected = reference[index];
            Assert.AreEqual(expected.Id, id, label);
            CollectionAssert.AreEqual(expected.Mz, mz, $"{label}: {id} m/z");
            CollectionAssert.AreEqual(expected.Intensity, intensity, $"{label}: {id} intensity");
        }
    }
}
