using System.IO;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData.Mzml;
using Pwiz.Data.MsData.Readers;
using Pwiz.Data.MsData.Spectra;

namespace Pwiz.Data.MsData.Tests.Mzml;

/// <summary>
/// The lazy mzML list serves a caller walking forward from a window: the bytes of a run of
/// spectra read in one forward read, parsed from memory - one at a time on one thread, the
/// whole window at once on several. These tests hold that to the one thing it must do:
/// return exactly what parsing the file without it returns.
///
/// The reference is the EAGER parse (<c>new MzmlReader().Read(stream)</c>), which walks the
/// whole document with one XmlReader and shares none of the window, the index or the
/// threading. Comparing one thread against eight would not do: both read from the window, so
/// a fault in the slicing would be in both and they would agree.
/// </summary>
[TestClass]
public class MzmlWindowReadTests
{
    // More than two windows of 64, and not a multiple of 64, so the walk crosses window
    // boundaries and ends on a short window that includes the file's last spectrum.
    private const int SpectrumCount = 150;

    [TestMethod]
    public void Window_ForwardWalkMatchesEagerParse()
    {
        string path = WriteFixture();
        try
        {
            var expected = ReadEager(path);
            Assert.AreEqual(SpectrumCount, expected.Count);
            Assert.IsTrue(expected.Sum(s => s.Mz.Length + s.Integers.Length) > 0, "fixture carries no peaks");

            foreach (int threads in new[] { 1, 8 })
            {
                using var msd = new MSData();
                var list = OpenLazy(path, msd, threads);
                for (int i = 0; i < list.Count; i++)
                    AssertSame(expected[i], Snapshot(list.GetSpectrum(i, getBinaryData: true)), $"threads {threads}");

                // 150 spectra are three windows. Fewer means the walk left the window for
                // the original path, and the comparison above proved nothing about it.
                Assert.AreEqual(3, list.WindowsLoaded, $"threads {threads}: windows loaded");
                Assert.IsFalse(list.WindowUnusable, $"threads {threads}: the window was abandoned");
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// The window is for a forward walk that wants peaks. A metadata-only walk reads the head
    /// of each spectrum and must not read every byte of the file to do it; a backward walk
    /// must not read a window per spectrum.
    /// </summary>
    [TestMethod]
    public void Window_NotUsedForMetadataOrBackwardReads()
    {
        string path = WriteFixture();
        try
        {
            var expected = ReadEager(path);
            foreach (int threads in new[] { 1, 8 })
            {
                using (var msd = new MSData())
                {
                    var list = OpenLazy(path, msd, threads);
                    for (int i = 0; i < list.Count; i++)
                    {
                        var spectrum = list.GetSpectrum(i, getBinaryData: false);
                        Assert.AreEqual(expected[i].Id, spectrum.Id);
                        Assert.AreEqual(0, spectrum.GetMZArray()?.Data.Count ?? 0, "a metadata-only read returned peaks");
                    }
                    Assert.AreEqual(0, list.WindowsLoaded, $"threads {threads}: a metadata-only walk read windows");
                }

                using (var msd = new MSData())
                {
                    var list = OpenLazy(path, msd, threads);
                    for (int i = list.Count - 1; i >= 0; i--)
                        AssertSame(expected[i], Snapshot(list.GetSpectrum(i, getBinaryData: true)), $"backward, threads {threads}");
                    // The very first read cannot be told from the start of a forward walk.
                    Assert.IsTrue(list.WindowsLoaded <= 1, $"threads {threads}: a backward walk read {list.WindowsLoaded} windows");
                }
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// The index says where a spectrum starts, and a slice ends where the next one starts. An
    /// index whose offsets land a few bytes early - inside the previous spectrum's closing tag -
    /// still works on the original path, which reads on through the stream, but leaves each
    /// slice cut short. The list must notice, serve every spectrum correctly, and stop using
    /// the window.
    /// </summary>
    [TestMethod]
    public void Window_OffsetsThatCutSlicesShortFallBackToTheOriginalPath()
    {
        string path = WriteFixture();
        try
        {
            var expected = ReadEager(path);
            var index = MzmlIndexFooter.TryRead(path);
            Assert.IsNotNull(index);
            long[] early = (long[])index.Value.SpectrumOffsets.Clone();
            // Move each offset back to the "m>" that ends the previous "</spectrum>": harmless
            // text to a parse that starts there, a missing end tag to the slice that stops there.
            byte[] bytes = File.ReadAllBytes(path);
            for (int i = 1; i < early.Length; i++)
            {
                long close = early[i];
                while (bytes[close] != (byte)'>')
                    close--;
                early[i] = close - 1;
            }

            foreach (int threads in new[] { 1, 8 })
            {
                var context = new MzmlReader { LazyMode = true };
                using (var header = File.OpenRead(path))
                    context.Read(header);
                using var list = new SpectrumList_Mzml(
                    openStream: () => File.OpenRead(path), ownedResource: null, context: context,
                    ids: index.Value.SpectrumIds, offsets: early, dp: null, source: path,
                    decodeThreads: threads, endOfSpectrumList: index.Value.EndOfSpectrumListByteOffset);

                for (int i = 0; i < list.Count; i++)
                    AssertSame(expected[i], Snapshot(list.GetSpectrum(i, getBinaryData: true)), $"early offsets, threads {threads}");
                Assert.IsTrue(list.WindowUnusable, $"threads {threads}: short slices went unnoticed");
                Assert.AreEqual(1, list.WindowsLoaded, $"threads {threads}: the window was tried again after it failed");
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// A spectrum whose payload is corrupt must fail as it always has - a FormatException from
    /// that spectrum, not an AggregateException from a worker and not a window of spectra with
    /// no peaks - and the spectra around it must still read.
    /// </summary>
    [TestMethod]
    public void Window_CorruptSpectrumThrowsWhatASequentialReadThrows()
    {
        string path = WriteFixture();
        try
        {
            var expected = ReadEager(path);
            const int broken = 70; // in the second window, not at its edge
            CorruptBinaryOf(path, broken);

            foreach (int threads in new[] { 1, 8 })
            {
                using var msd = new MSData();
                var list = OpenLazy(path, msd, threads);
                for (int i = 0; i < list.Count; i++)
                {
                    if (i == broken)
                    {
                        Assert.ThrowsException<FormatException>(() => list.GetSpectrum(i, getBinaryData: true),
                            $"threads {threads}");
                        continue;
                    }
                    AssertSame(expected[i], Snapshot(list.GetSpectrum(i, getBinaryData: true)), $"around a corrupt spectrum, threads {threads}");
                }
                Assert.IsFalse(list.WindowUnusable,
                    $"threads {threads}: a corrupt spectrum is not a reason to stop using the window");
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static SpectrumList_Mzml OpenLazy(string path, MSData msd, int threads)
    {
        ReaderList.Default.Read(path, msd, 0, new ReaderConfig { MzmlDecodeThreads = threads });
        Assert.IsInstanceOfType<SpectrumList_Mzml>(msd.Run.SpectrumList, "expected the lazy indexed reader");
        var list = (SpectrumList_Mzml)msd.Run.SpectrumList!;
        Assert.AreEqual(Math.Min(threads, Environment.ProcessorCount), list.DecodeThreadsInEffect);
        return list;
    }

    private static List<SpectrumSnapshot> ReadEager(string path)
    {
        using var stream = File.OpenRead(path);
        var msd = new MzmlReader().Read(stream);
        var list = msd.Run.SpectrumList;
        Assert.IsNotNull(list);
        Assert.IsNotInstanceOfType<SpectrumList_Mzml>(list, "the reference must not be the lazy list");
        var result = new List<SpectrumSnapshot>();
        for (int i = 0; i < list.Count; i++)
            result.Add(Snapshot(list.GetSpectrum(i, getBinaryData: true)));
        return result;
    }

    private sealed record SpectrumSnapshot(string Id, int Index, int MsLevel, double PrecursorMz,
        double[] Mz, double[] Intensity, long[] Integers);

    private static SpectrumSnapshot Snapshot(Spectrum spectrum)
    {
        var integers = new List<long>();
        foreach (var array in spectrum.IntegerDataArrays)
            integers.AddRange(array.Data);
        double precursorMz = spectrum.Precursors.Count == 0 || spectrum.Precursors[0].SelectedIons.Count == 0
            ? 0
            : spectrum.Precursors[0].SelectedIons[0].CvParamValueOrDefault(CVID.MS_selected_ion_m_z, 0.0);
        return new SpectrumSnapshot(spectrum.Id, spectrum.Index,
            spectrum.Params.CvParamValueOrDefault(CVID.MS_ms_level, 0), precursorMz,
            spectrum.GetMZArray()?.Data.ToArray() ?? Array.Empty<double>(),
            spectrum.GetIntensityArray()?.Data.ToArray() ?? Array.Empty<double>(),
            integers.ToArray());
    }

    private static void AssertSame(SpectrumSnapshot expected, SpectrumSnapshot actual, string what)
    {
        string where = $"{what}, spectrum {expected.Index}";
        Assert.AreEqual(expected.Id, actual.Id, $"{where}: id");
        Assert.AreEqual(expected.Index, actual.Index, $"{where}: index");
        Assert.AreEqual(expected.MsLevel, actual.MsLevel, $"{where}: ms level");
        Assert.AreEqual(expected.PrecursorMz, actual.PrecursorMz, 0.0, $"{where}: precursor m/z");
        // Exact, not a tolerance: the bytes decoded are the same bytes.
        CollectionAssert.AreEqual(expected.Mz, actual.Mz, $"{where}: m/z");
        CollectionAssert.AreEqual(expected.Intensity, actual.Intensity, $"{where}: intensity");
        CollectionAssert.AreEqual(expected.Integers, actual.Integers, $"{where}: integers");
    }

    /// <summary>
    /// An indexed mzML of <see cref="SpectrumCount"/> spectra whose sizes differ - so slices
    /// differ in length - with an integer array on some, a precursor on the MS2 ones, and
    /// one spectrum with no peaks at all.
    /// </summary>
    private static string WriteFixture()
    {
        var msd = new MSData();
        var simple = new SpectrumListSimple();
        for (int i = 0; i < SpectrumCount; i++)
        {
            bool ms2 = i % 4 != 0;
            var spectrum = new Spectrum { Index = i, Id = $"scan={i + 1}" };
            spectrum.Params.Set(CVID.MS_ms_level, ms2 ? 2 : 1);
            if (ms2)
            {
                var precursor = new Precursor();
                var ion = new SelectedIon();
                ion.Set(CVID.MS_selected_ion_m_z, 400.0 + i, CVID.MS_m_z);
                precursor.SelectedIons.Add(ion);
                spectrum.Precursors.Add(precursor);
            }

            int peaks = i == 37 ? 0 : 5 + ((i * 37) % 400);
            var mz = new BinaryDataArray();
            mz.Params.Set(CVID.MS_m_z_array);
            var intensity = new BinaryDataArray();
            intensity.Params.Set(CVID.MS_intensity_array);
            for (int j = 0; j < peaks; j++)
            {
                mz.Data.Add(100.0 + i + (j * 0.37));
                intensity.Data.Add(1000.0 + ((i * 31 + j * 17) % 977));
            }
            spectrum.DefaultArrayLength = peaks;
            spectrum.BinaryDataArrays.Add(mz);
            spectrum.BinaryDataArrays.Add(intensity);
            if (i % 5 == 0 && peaks > 0)
            {
                var counts = new IntegerDataArray();
                counts.Params.Set(CVID.MS_non_standard_data_array, "drift bin");
                for (int j = 0; j < peaks; j++)
                    counts.Data.Add((i * 1000L) + j);
                spectrum.IntegerDataArrays.Add(counts);
            }
            simple.Spectra.Add(spectrum);
        }
        msd.Run.SpectrumList = simple;

        string path = Path.Combine(Path.GetTempPath(), $"pwiz-window-read-{Guid.NewGuid():N}.mzML");
        File.WriteAllText(path, new MzmlWriter().Write(msd));
        return path;
    }

    /// <summary>
    /// Overwrites the first base64 payload of one spectrum with characters that are not
    /// base64, in place, so every offset in the index still holds.
    /// </summary>
    private static void CorruptBinaryOf(string path, int spectrumIndex)
    {
        var index = MzmlIndexFooter.TryRead(path);
        Assert.IsNotNull(index);
        byte[] bytes = File.ReadAllBytes(path);
        int start = (int)index.Value.SpectrumOffsets[spectrumIndex];
        int open = IndexOf(bytes, System.Text.Encoding.ASCII.GetBytes("<binary>"), start) + "<binary>".Length;
        int close = IndexOf(bytes, System.Text.Encoding.ASCII.GetBytes("</binary>"), open);
        Assert.IsTrue(open > start && close > open + 8 && close < index.Value.SpectrumOffsets[spectrumIndex + 1],
            "did not find a payload inside the spectrum");
        for (int i = open; i < open + 8; i++)
            bytes[i] = (byte)'!';
        File.WriteAllBytes(path, bytes);
    }

    private static int IndexOf(byte[] haystack, byte[] needle, int from)
    {
        for (int i = from; i <= haystack.Length - needle.Length; i++)
        {
            int j = 0;
            while (j < needle.Length && haystack[i + j] == needle[j])
                j++;
            if (j == needle.Length)
                return i;
        }
        return -1;
    }
}
