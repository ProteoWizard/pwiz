using System.IO;
using System.IO.Compression;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData.Encoding;
using Pwiz.Data.MsData.Mzml;
using Pwiz.Data.MsData.Readers;
using Pwiz.Data.MsData.Spectra;

namespace Pwiz.Data.MsData.Tests.Mzml;

/// <summary>
/// The lazy mzML list serves a caller walking forward from windows: the bytes of a run of
/// spectra read in one forward read and parsed from memory - by the caller as each is asked
/// for on one thread, by worker threads ahead of the caller on several. These tests hold that
/// to the one thing it must do: return exactly what parsing the file without it returns.
///
/// The reference is the EAGER parse (<c>new MzmlReader().Read(stream)</c>), which walks the
/// whole document with one XmlReader and shares none of the windows, the index or the
/// threading. Comparing one thread against eight would not do: both read from windows, so
/// a fault in the slicing would be in both and they would agree.
/// </summary>
[TestClass]
public class MzmlWindowReadTests
{
    // More than two windows of 64 (one thread) and nine of 16 (several), and a multiple of
    // neither, so the walk crosses window boundaries and ends on a short window that includes
    // the file's last spectrum.
    private const int SpectrumCount = 150;

    // A window is read on the second forward read in a row, and the workers start on the third.
    private const int ReadsBeforeWindow = 1;
    private const int ReadsBeforeParseAhead = 2;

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

                // On one thread 150 spectra are three windows of 64; on several, the 148 the
                // workers are started for are ten of 16. Fewer means the walk left the windows
                // for the original path, and the comparison above proved nothing about them.
                int windows = list.DecodeThreadsInEffect == 1
                    ? (SpectrumCount - ReadsBeforeWindow + 63) / 64
                    : (SpectrumCount - ReadsBeforeParseAhead + 15) / 16;
                Assert.AreEqual(windows, list.WindowsLoaded, $"threads {threads}: windows loaded");
                Assert.IsFalse(list.WindowUnusable, $"threads {threads}: the window was abandoned");
                // Workers that reach the end of the spectra exit; they do not wait for Dispose.
                Assert.IsTrue(SpinWait.SpinUntil(() => !list.ParsingAhead, TimeSpan.FromSeconds(10)),
                    $"threads {threads}: workers still running after the last spectrum");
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
    /// What callers other than a plain forward walk do must leave the results right and the
    /// workers in step: looking at each spectrum's metadata before asking for its peaks,
    /// skipping the spectra they do not want, asking for one twice, and going back.
    /// </summary>
    [TestMethod]
    public void ParseAhead_FollowsAWalkThatSkipsAndStopsWhenTheCallerLeavesIt()
    {
        string path = WriteFixture();
        try
        {
            var expected = ReadEager(path);
            if (Environment.ProcessorCount < 2)
                Assert.Inconclusive("needs two processors: the thread count is clamped to the processor count");
            using var msd = new MSData();
            // Two workers stay within 64 spectra of the caller, so partway through this file
            // they are still running, which is what the checks below need.
            var list = OpenLazy(path, msd, threads: 2);

            // A caller that wants MS2 peaks only: metadata for every spectrum, peaks for most.
            const int firstLeg = 40;
            for (int i = 0; i < firstLeg; i++)
            {
                var head = list.GetSpectrum(i, getBinaryData: false);
                if (head.Params.CvParamValueOrDefault(CVID.MS_ms_level, 0) != 2)
                    continue;
                AssertSame(expected[i], Snapshot(list.GetSpectrum(i, getBinaryData: true)), "MS2 only");
            }
            Assert.IsTrue(list.ParsingAhead, "the workers did not follow a walk that skips MS1 spectra");
            int windowsForFirstLeg = list.WindowsLoaded;
            Assert.IsTrue(windowsForFirstLeg >= 2, $"only {windowsForFirstLeg} windows for {firstLeg} spectra");

            // The same spectrum again: a fresh object, as a second read has always returned.
            var once = list.GetSpectrum(firstLeg + 1, getBinaryData: true);
            var twice = list.GetSpectrum(firstLeg + 1, getBinaryData: true);
            Assert.AreNotSame(once, twice);
            AssertSame(expected[firstLeg + 1], Snapshot(once), "first read");
            AssertSame(expected[firstLeg + 1], Snapshot(twice), "second read");
            Assert.IsTrue(list.ParsingAhead, "a repeated read stopped the workers");

            // One look back - a filter fetching an earlier MS1 scan - is served and the workers
            // carry on with the walk.
            AssertSame(expected[4], Snapshot(list.GetSpectrum(4, getBinaryData: true)), "look back");
            Assert.IsTrue(list.ParsingAhead, "one read off the walk stopped the workers");
            AssertSame(expected[firstLeg + 2], Snapshot(list.GetSpectrum(firstLeg + 2, getBinaryData: true)), "after looking back");
            Assert.IsTrue(list.ParsingAhead);

            // So are look-backs that keep coming, as long as the walk goes on between them:
            // only reads off the walk in a row count against it.
            for (int i = firstLeg + 3; i < firstLeg + 11; i++)
            {
                AssertSame(expected[i - firstLeg], Snapshot(list.GetSpectrum(i - firstLeg, getBinaryData: true)), "repeated look back");
                AssertSame(expected[i], Snapshot(list.GetSpectrum(i, getBinaryData: true)), "between look backs");
                Assert.IsTrue(list.ParsingAhead, "look-backs between forward reads stopped the workers");
            }

            // Going back and staying there leaves the walk: the workers stop.
            foreach (int i in new[] { 20, 12, 5, 30 })
                AssertSame(expected[i], Snapshot(list.GetSpectrum(i, getBinaryData: true)), "scattered");
            Assert.IsFalse(list.ParsingAhead, "the workers kept running after the caller left the walk");

            // And a new forward walk starts them again.
            for (int i = 6; i < list.Count; i++)
                AssertSame(expected[i], Snapshot(list.GetSpectrum(i, getBinaryData: true)), "second walk");
            Assert.IsTrue(list.WindowsLoaded >= windowsForFirstLeg + 8, "the workers did not restart for the second walk");
            Assert.IsFalse(list.WindowUnusable);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Spectra of several megabytes each - profile data - are more than a worker's preferred
    /// window, so each is read as a window of its own, and the walk still returns what the
    /// eager parse returns.
    /// </summary>
    [TestMethod]
    public void Window_LargeSpectraAreReadOnePerWorkerWindow()
    {
        const int count = 12;
        string path = WriteFixture(count, peaksPerSpectrum: 150_000);
        try
        {
            Assert.IsTrue(new FileInfo(path).Length > count * (3L << 20), "fixture spectra are not large");
            Assert.IsTrue(new FileInfo(path).Length < 64L << 20, "fixture no longer fits one single-thread window");
            var expected = ReadEager(path);
            foreach (int threads in new[] { 1, 8 })
            {
                using var msd = new MSData();
                var list = OpenLazy(path, msd, threads);
                for (int i = 0; i < list.Count; i++)
                    AssertSame(expected[i], Snapshot(list.GetSpectrum(i, getBinaryData: true)), $"large, threads {threads}");
                Assert.AreEqual(list.DecodeThreadsInEffect == 1 ? 1 : count - ReadsBeforeParseAhead, list.WindowsLoaded,
                    $"threads {threads}: windows loaded");
                Assert.IsFalse(list.WindowUnusable);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Disposing in the middle of a walk stops the workers and closes both handles: the file
    /// can be deleted straight away.
    /// </summary>
    [TestMethod]
    public void ParseAhead_DisposeMidWalkReleasesTheFile()
    {
        string path = WriteFixture();
        try
        {
            if (Environment.ProcessorCount < 2)
                Assert.Inconclusive("needs two processors: the thread count is clamped to the processor count");
            using (var msd = new MSData())
            {
                var list = OpenLazy(path, msd, threads: 2);
                for (int i = 0; i < 20; i++)
                    list.GetSpectrum(i, getBinaryData: true);
                Assert.IsTrue(list.ParsingAhead);
            }
            File.Delete(path);
            Assert.IsFalse(File.Exists(path));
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
                    decodeThreads: threads, openSequentialStream: () => File.OpenRead(path),
                    endOfSpectrumList: index.Value.EndOfSpectrumListByteOffset);

                for (int i = 0; i < list.Count; i++)
                    AssertSame(expected[i], Snapshot(list.GetSpectrum(i, getBinaryData: true)), $"early offsets, threads {threads}");
                Assert.IsTrue(list.WindowUnusable, $"threads {threads}: short slices went unnoticed");
                Assert.IsFalse(list.ParsingAhead, $"threads {threads}: workers left running");
                // One window on one thread. Workers may have read several before the first bad
                // slice was asked for, but none after.
                Assert.IsTrue(list.DecodeThreadsInEffect == 1 ? list.WindowsLoaded == 1 : list.WindowsLoaded >= 1,
                    $"threads {threads}: {list.WindowsLoaded} windows read");
                int windows = list.WindowsLoaded;
                for (int i = 0; i < list.Count; i++)
                    AssertSame(expected[i], Snapshot(list.GetSpectrum(i, getBinaryData: true)), $"early offsets again, threads {threads}");
                Assert.AreEqual(windows, list.WindowsLoaded, $"threads {threads}: windows were tried again after they failed");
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
                        Assert.ThrowsException<FormatException>(() => list.GetSpectrum(broken, getBinaryData: true),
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

    /// <summary>
    /// A zlib stream that stops early inflates without an exception to the values before the
    /// break. When those end on a whole value, only the array length the file states shows that
    /// peaks are missing, so the reader must compare the two and refuse the spectrum.
    /// </summary>
    [TestMethod]
    public void Window_TruncatedZlibArrayThrows()
    {
        string path = WriteFixture(config: new BinaryEncoderConfig { Compression = BinaryCompression.Zlib });
        try
        {
            var expected = ReadEager(path);
            const int broken = 70; // In the second window, not at its edge
            TruncateZlibBinaryOf(path, broken, expected[broken].Mz.Length);

            Assert.ThrowsException<InvalidDataException>(() => ReadEager(path), "eager");
            foreach (int threads in new[] { 1, 8 })
            {
                using var msd = new MSData();
                var list = OpenLazy(path, msd, threads);
                for (int i = 0; i < list.Count; i++)
                {
                    if (i == broken)
                    {
                        Assert.ThrowsException<InvalidDataException>(() => list.GetSpectrum(broken, getBinaryData: true),
                            $"threads {threads}");
                        continue;
                    }
                    AssertSame(expected[i], Snapshot(list.GetSpectrum(i, getBinaryData: true)), $"around a truncated array, threads {threads}");
                }
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Left alone, the setting chooses a thread count for the machine, and a null config means
    /// the same; a count that is asked for is the count used.
    /// </summary>
    [TestMethod]
    public void DecodeThreads_DefaultIsChosenForTheMachine()
    {
        string path = WriteFixture();
        try
        {
            int expectedDefault = Math.Max(1, Math.Min(8, Environment.ProcessorCount / 2));
            Assert.AreEqual(expectedDefault, ReaderConfig.DefaultMzmlDecodeThreads);
            Assert.AreEqual(0, new ReaderConfig().MzmlDecodeThreads);
            var expected = ReadEager(path);
            foreach (var config in new[] { new ReaderConfig(), null, new ReaderConfig { MzmlDecodeThreads = -3 } })
            {
                using var msd = new MSData();
                ReaderList.Default.Read(path, msd, 0, config);
                var list = (SpectrumList_Mzml)msd.Run.SpectrumList!;
                Assert.AreEqual(expectedDefault, list.DecodeThreadsInEffect);
                for (int i = 0; i < list.Count; i++)
                    AssertSame(expected[i], Snapshot(list.GetSpectrum(i, getBinaryData: true)), "default threads");
            }
            using var msdOne = new MSData();
            Assert.AreEqual(1, OpenLazy(path, msdOne, threads: 1).DecodeThreadsInEffect);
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
    private static string WriteFixture(int spectrumCount = SpectrumCount, int peaksPerSpectrum = 0,
        BinaryEncoderConfig? config = null)
    {
        var msd = new MSData();
        var simple = new SpectrumListSimple();
        for (int i = 0; i < spectrumCount; i++)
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

            int peaks = peaksPerSpectrum > 0 ? peaksPerSpectrum : i == 37 ? 0 : 5 + ((i * 37) % 400);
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
        File.WriteAllText(path, new MzmlWriter(config).Write(msd));
        return path;
    }

    /// <summary>
    /// Overwrites the first base64 payload of one spectrum with characters that are not
    /// base64, in place, so every offset in the index still holds.
    /// </summary>
    private static void CorruptBinaryOf(string path, int spectrumIndex)
    {
        byte[] bytes = FindFirstBinaryOf(path, spectrumIndex, out int open, out _);
        for (int i = open; i < open + 8; i++)
            bytes[i] = (byte)'!';
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>
    /// Cuts short the zlib stream of one spectrum's first array (64-bit m/z), at a point that
    /// leaves some of its values, whole. Spaces, which base64 ignores, fill the rest of the
    /// element, so every offset in the index still holds.
    /// </summary>
    private static void TruncateZlibBinaryOf(string path, int spectrumIndex, int valueCount)
    {
        byte[] bytes = FindFirstBinaryOf(path, spectrumIndex, out int open, out int close);
        byte[] payload = Convert.FromBase64String(System.Text.Encoding.ASCII.GetString(bytes, open, close - open));
        int cut = payload.Length - 1;
        while (cut > 0 && !LeavesWholeValues(payload, cut, valueCount))
            cut--;
        Assert.IsTrue(cut > 0, "no cut leaves a whole number of values");
        string truncated = Convert.ToBase64String(payload, 0, cut).PadRight(close - open);
        System.Text.Encoding.ASCII.GetBytes(truncated).CopyTo(bytes, open);
        File.WriteAllBytes(path, bytes);
    }

    private static bool LeavesWholeValues(byte[] payload, int length, int valueCount)
    {
        using var zlib = new ZLibStream(new MemoryStream(payload, 0, length), CompressionMode.Decompress);
        using var inflated = new MemoryStream();
        zlib.CopyTo(inflated);
        return inflated.Length > 0 && inflated.Length < valueCount * sizeof(double) && inflated.Length % sizeof(double) == 0;
    }

    /// <summary>Reads the file and finds the text of one spectrum's first &lt;binary&gt; element:
    /// bytes <paramref name="open"/> up to <paramref name="close"/>.</summary>
    private static byte[] FindFirstBinaryOf(string path, int spectrumIndex, out int open, out int close)
    {
        var index = MzmlIndexFooter.TryRead(path);
        Assert.IsNotNull(index);
        byte[] bytes = File.ReadAllBytes(path);
        int start = (int)index.Value.SpectrumOffsets[spectrumIndex];
        open = IndexOf(bytes, System.Text.Encoding.ASCII.GetBytes("<binary>"), start) + "<binary>".Length;
        close = IndexOf(bytes, System.Text.Encoding.ASCII.GetBytes("</binary>"), open);
        Assert.IsTrue(open > start && close > open + 8 && close < index.Value.SpectrumOffsets[spectrumIndex + 1],
            "did not find a payload inside the spectrum");
        return bytes;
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
