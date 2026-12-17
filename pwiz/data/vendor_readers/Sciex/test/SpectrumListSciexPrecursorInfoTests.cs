using Pwiz.TestHarness;

namespace Pwiz.Vendor.Sciex.Tests;

/// <summary>
/// <see cref="AbstractWiffExperiment.GetHasPrecursorInfoByCycle"/>, which
/// <see cref="SpectrumList_Sciex"/> builds its acceptZeroLengthSpectra index from, agrees with the
/// per-cycle spectrum reads it replaces. Skyline opens every file with acceptZeroLengthSpectra,
/// so a disagreement would add or drop product spectra there.
/// </summary>
[TestClass]
public class SpectrumListSciexPrecursorInfoTests
{
    [TestMethod]
    public void Sciex_Wiff2PrecursorInfoByCycle_MatchesSpectrumReads()
    {
        int productExperiments = 0, withPrecursor = 0;
        foreach (string fixture in new[]
                 {
                     "7600ZenoTOFMSMS_EAD_TestData.wiff2",
                     "swath.api.wiff2",
                     "ACO-CE-DKTGKN_2-332-Positive-2026-10-21-10-20-43.wiff2",
                 })
        {
            using var wiff = AbstractWiffFile.Open(RequireFixture(fixture));
            for (int e = 0; e < wiff.ExperimentCount; e++)
            {
                var exp = wiff.GetExperiment(e);
                if (exp.ExperimentType != WiffExperimentType.Product)
                    continue;
                productExperiments++;
                var flags = exp.GetHasPrecursorInfoByCycle();
                Assert.IsNotNull(flags, $"{fixture} experiment {e}");
                Assert.AreEqual(exp.CycleCount, flags.Length, $"{fixture} experiment {e} cycle count");
                for (int cycle = 1; cycle <= flags.Length; cycle++)
                {
                    bool expected = exp.GetSpectrum(cycle, addZeros: false, centroid: false)?.HasPrecursorInfo == true;
                    Assert.AreEqual(expected, flags[cycle - 1], $"{fixture} experiment {e} cycle {cycle}");
                    if (expected)
                        withPrecursor++;
                }
            }
        }
        // Without these the comparisons above could all be trivially false.
        Assert.IsTrue(productExperiments > 0, "fixtures should have product experiments");
        Assert.IsTrue(withPrecursor > 0, "fixtures should have cycles with precursor info");
    }

    private static string RequireFixture(string fileName)
    {
        string path = PwizSharpPaths.CppVendorTestData("Sciex", fileName);
        if (!File.Exists(path))
            Assert.Inconclusive($"{fileName} not present under {Path.GetDirectoryName(path)}");
        return path;
    }
}
