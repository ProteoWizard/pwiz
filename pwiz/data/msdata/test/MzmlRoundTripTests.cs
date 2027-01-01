using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData.Diff;
using Pwiz.Data.MsData.Encoding;
using Pwiz.Data.MsData.Instruments;
using Pwiz.Data.MsData.Mzml;
using Pwiz.Data.MsData.Processing;
using Pwiz.Data.MsData.Samples;
using Pwiz.Data.MsData.Sources;
using Pwiz.Data.MsData.Readers;
using Pwiz.Data.MsData.Spectra;

namespace Pwiz.Data.MsData.Tests.Mzml;

[TestClass]
public class MzmlRoundTripTests
{
    private static MSData BuildSynthetic()
    {
        var msd = new MSData { Id = "roundtrip_doc" };
        msd.CVs.AddRange(MSData.DefaultCVList);

        msd.FileDescription.FileContent.Set(CVID.MS_MSn_spectrum);
        msd.FileDescription.SourceFiles.Add(new SourceFile("sf1", "data.raw", "file:///."));
        msd.FileDescription.SourceFiles[0].Set(CVID.MS_Thermo_RAW_format);

        msd.Samples.Add(new Sample("samp1", "sample-1"));

        var sw = new Software("pwiz-sharp") { Version = "0.1" };
        sw.Set(CVID.MS_pwiz);
        msd.Software.Add(sw);

        var ic = new InstrumentConfiguration("IC1");
        ic.ComponentList.Add(new Component(CVID.MS_electrospray_ionization, 1));
        ic.ComponentList.Add(new Component(CVID.MS_orbitrap, 2));
        ic.ComponentList.Add(new Component(CVID.MS_inductive_detector, 3));
        ic.Software = sw;
        msd.InstrumentConfigurations.Add(ic);

        var dp = new DataProcessing("dp1");
        dp.ProcessingMethods.Add(new ProcessingMethod { Order = 1, Software = sw });
        dp.ProcessingMethods[0].Set(CVID.MS_Conversion_to_mzML);
        msd.DataProcessings.Add(dp);

        var list = new SpectrumListSimple { Dp = dp };

        var spec = new Spectrum
        {
            Index = 0,
            Id = "controllerType=0 controllerNumber=1 scan=1",
            DefaultArrayLength = 4,
        };
        spec.Params.Set(CVID.MS_ms_level, 1);
        spec.Params.Set(CVID.MS_MSn_spectrum);
        spec.Params.Set(CVID.MS_positive_scan);

        var scan = new Scan { InstrumentConfiguration = ic };
        scan.Set(CVID.MS_scan_start_time, 1.5, CVID.UO_minute);
        scan.UserParams.Add(new Pwiz.Data.Common.Params.UserParam("comment", "round-trip test"));
        scan.ScanWindows.Add(new ScanWindow(100.0, 1000.0, CVID.MS_m_z));
        spec.ScanList.Scans.Add(scan);

        spec.SetMZIntensityArrays(
            new[] { 100.0, 200.0, 300.0, 400.0 },
            new[] { 50.0, 100.0, 150.0, 200.0 },
            CVID.MS_number_of_detector_counts);

        list.Spectra.Add(spec);
        msd.Run.Id = "run1";
        msd.Run.DefaultInstrumentConfiguration = ic;
        msd.Run.SpectrumList = list;

        return msd;
    }

    [TestMethod]
    public void RoundTrip_MetadataAndRefs()
    {
        // Round-trip both the top-level metadata (CVs, sources, software, IC, DP, samples) and
        // the cross-references (defaultInstrumentConfigurationRef, softwareRef inside IC and PM,
        // defaultDataProcessingRef on spectrumList, instrumentConfigurationRef on scan).
        var original = BuildSynthetic();
        var xml = new MzmlWriter().Write(original);

        // Sanity: the written XML is a well-formed mzML document with the expected envelope and
        // a known CV accession. Folded in here rather than its own MSTest entry — failure here
        // means RoundTrip below will also fail with a less localized message.
        StringAssert.Contains(xml, "<mzML", StringComparison.Ordinal);
        StringAssert.Contains(xml, "</mzML>", StringComparison.Ordinal);
        StringAssert.Contains(xml, "MS:1000511", StringComparison.Ordinal); // MS_ms_level accession

        var reparsed = new MzmlReader().Read(xml);

        Assert.AreEqual(original.Id, reparsed.Id);
        Assert.AreEqual(2, reparsed.CVs.Count, "CV list");
        Assert.AreEqual(1, reparsed.FileDescription.SourceFiles.Count);
        Assert.AreEqual("data.raw", reparsed.FileDescription.SourceFiles[0].Name);
        Assert.AreEqual(1, reparsed.Samples.Count);
        Assert.AreEqual(1, reparsed.Software.Count);
        Assert.AreEqual("0.1", reparsed.Software[0].Version);
        Assert.AreEqual(1, reparsed.InstrumentConfigurations.Count);
        Assert.AreEqual(3, reparsed.InstrumentConfigurations[0].ComponentList.Count);
        Assert.AreEqual(1, reparsed.DataProcessings.Count);

        // Cross-refs.
        Assert.IsNotNull(reparsed.Run.DefaultInstrumentConfiguration);
        Assert.AreEqual("IC1", reparsed.Run.DefaultInstrumentConfiguration!.Id);
        Assert.IsNotNull(reparsed.InstrumentConfigurations[0].Software);
        Assert.AreEqual("pwiz-sharp", reparsed.InstrumentConfigurations[0].Software!.Id);
        var pm = reparsed.DataProcessings[0].ProcessingMethods[0];
        Assert.IsNotNull(pm.Software);
        Assert.AreEqual("pwiz-sharp", pm.Software!.Id);
        Assert.IsNotNull(reparsed.Run.SpectrumList);
        Assert.IsNotNull(reparsed.Run.SpectrumList.DataProcessing);
        Assert.AreEqual("dp1", reparsed.Run.SpectrumList.DataProcessing!.Id);
        var spec = reparsed.Run.SpectrumList.GetSpectrum(0);
        Assert.IsNotNull(spec.ScanList.Scans[0].InstrumentConfiguration);
        Assert.AreEqual("IC1", spec.ScanList.Scans[0].InstrumentConfiguration!.Id);
    }

    [TestMethod]
    public void RoundTrip_SpectrumBinaryAndUserParamsAndUnits()
    {
        var xml = new MzmlWriter().Write(BuildSynthetic());
        var reparsed = new MzmlReader().Read(xml);
        var spec = reparsed.Run.SpectrumList!.GetSpectrum(0);

        // Binary arrays preserved bit-for-bit at default 64-bit precision.
        Assert.AreEqual(4, spec.DefaultArrayLength);
        Assert.AreEqual("controllerType=0 controllerNumber=1 scan=1", spec.Id);
        CollectionAssert.AreEqual(new[] { 100.0, 200.0, 300.0, 400.0 }, spec.GetMZArray()!.Data.ToArray());
        CollectionAssert.AreEqual(new[] { 50.0, 100.0, 150.0, 200.0 }, spec.GetIntensityArray()!.Data.ToArray());

        // UserParam round-trips through scan.
        var scan = spec.ScanList.Scans[0];
        Assert.AreEqual("round-trip test", scan.UserParam("comment").Value);

        // CV unit reference preserved (UO_minute) and TimeInSeconds applies the conversion.
        var rt = scan.CvParam(CVID.MS_scan_start_time);
        Assert.AreEqual(CVID.UO_minute, rt.Units);
        Assert.AreEqual(90.0, rt.TimeInSeconds(), 1e-9, "1.5 min * 60");

        // Terms newer than this build's CV (e.g. UO:0010069 "bar" on a pressure trace from a newer
        // msconvert) read as CVID_Unknown instead of aborting the import. Same-length swaps keep
        // any index offsets valid.
        const string countsUnit = "unitAccession=\"MS:1000131\"";   // number of detector counts
        const string positiveScan = "accession=\"MS:1000130\"";     // positive scan
        StringAssert.Contains(xml, countsUnit, StringComparison.Ordinal);
        StringAssert.Contains(xml, positiveScan, StringComparison.Ordinal);
        var newerXml = xml.Replace(countsUnit, "unitAccession=\"UO:9999999\"", StringComparison.Ordinal)
                          .Replace(positiveScan, "accession=\"MS:9999999\"", StringComparison.Ordinal);
        var newerSpec = new MzmlReader().Read(newerXml).Run.SpectrumList!.GetSpectrum(0);
        Assert.IsFalse(newerSpec.Params.HasCVParam(CVID.MS_positive_scan));
        Assert.IsTrue(newerSpec.Params.CVParams.Exists(p => p.Cvid == CVID.CVID_Unknown),
            "unknown term kept as a CVID_Unknown cvParam");
        var newerIntensity = newerSpec.GetIntensityArray()!;
        Assert.AreEqual(CVID.CVID_Unknown, newerIntensity.CvParam(CVID.MS_intensity_array).Units);
        CollectionAssert.AreEqual(new[] { 50.0, 100.0, 150.0, 200.0 }, newerIntensity.Data.ToArray());
    }

    [TestMethod]
    public void RoundTrip_BinaryEncodingVariants()
    {
        // Zlib: lossless, plus the zlib_compression CV is stamped on the binary array.
        var zlibXml = new MzmlWriter(new BinaryEncoderConfig { Compression = BinaryCompression.Zlib })
            .Write(BuildSynthetic());
        var zlibMz = new MzmlReader().Read(zlibXml).Run.SpectrumList!.GetSpectrum(0).GetMZArray()!;
        CollectionAssert.AreEqual(new[] { 100.0, 200.0, 300.0, 400.0 }, zlibMz.Data.ToArray(), "zlib lossless");
        Assert.IsTrue(zlibMz.HasCVParam(CVID.MS_zlib_compression), "zlib CV stamped");

        // 32-bit precision: lossy at ~1e-4 Da; MS_32_bit_float CV is stamped.
        var bits32Xml = new MzmlWriter(new BinaryEncoderConfig { Precision = BinaryPrecision.Bits32 })
            .Write(BuildSynthetic());
        var bits32Mz = new MzmlReader().Read(bits32Xml).Run.SpectrumList!.GetSpectrum(0).GetMZArray()!;
        Assert.AreEqual(4, bits32Mz.Data.Count);
        for (int i = 0; i < bits32Mz.Data.Count; i++)
            Assert.AreEqual(new[] { 100.0, 200.0, 300.0, 400.0 }[i], bits32Mz.Data[i], 1e-4);
        Assert.IsTrue(bits32Mz.HasCVParam(CVID.MS_32_bit_float));

        // Numpress Linear alone -> linear_prediction_compression CV.
        var numpressXml = new MzmlWriter(new BinaryEncoderConfig { Numpress = BinaryNumpress.Linear })
            .Write(BuildSynthetic());
        var numpressMz = new MzmlReader().Read(numpressXml).Run.SpectrumList!.GetSpectrum(0).GetMZArray()!;
        for (int i = 0; i < numpressMz.Data.Count; i++)
            Assert.AreEqual(new[] { 100.0, 200.0, 300.0, 400.0 }[i], numpressMz.Data[i], 5e-6);
        Assert.IsTrue(numpressMz.HasCVParam(CVID.MS_MS_Numpress_linear_prediction_compression));

        // Numpress Linear + zlib -> combined CV term.
        var combinedXml = new MzmlWriter(new BinaryEncoderConfig
        {
            Numpress = BinaryNumpress.Linear,
            Compression = BinaryCompression.Zlib,
        }).Write(BuildSynthetic());
        var combinedMz = new MzmlReader().Read(combinedXml).Run.SpectrumList!.GetSpectrum(0).GetMZArray()!;
        Assert.AreEqual(4, combinedMz.Data.Count);
        Assert.IsTrue(combinedMz.HasCVParam(CVID.MS_MS_Numpress_linear_prediction_compression_followed_by_zlib_compression));
    }

    /// <summary>
    /// An array that does not decode to its stated length is refused, for spectra and
    /// chromatograms, floating point and integer, and damaged zlib data is always reported as an
    /// InvalidDataException.
    /// </summary>
    [TestMethod]
    public void Read_ArrayOfWrongLengthOrDamagedZlibThrows()
    {
        var msd = BuildSynthetic();
        var charges = new IntegerDataArray();
        charges.Params.Set(CVID.MS_charge_array);
        charges.Data.AddRange(new long[] { 1, 2, 3 }); // States its own length, unlike m/z
        var spectra = ((SpectrumListSimple)msd.Run.SpectrumList!).Spectra;
        spectra[0].IntegerDataArrays.Add(charges);
        var intactSpectrum = new Spectrum { Index = 1, Id = "scan=2", DefaultArrayLength = 1 };
        intactSpectrum.SetMZIntensityArrays(new[] { 500.0 }, new[] { 10.0 }, CVID.MS_number_of_detector_counts);
        spectra.Add(intactSpectrum);
        var chromatogram = new Chromatogram { Index = 0, Id = "TIC", DefaultArrayLength = 2 };
        var times = new BinaryDataArray();
        times.Params.Set(CVID.MS_time_array);
        times.Data.AddRange(new[] { 1.0, 2.0 });
        chromatogram.BinaryDataArrays.Add(times);
        var chromatograms = new ChromatogramListSimple();
        chromatograms.Chromatograms.Add(chromatogram);
        var intact = new Chromatogram { Index = 1, Id = "SIC", DefaultArrayLength = 1 };
        var intactTimes = new BinaryDataArray();
        intactTimes.Params.Set(CVID.MS_time_array);
        intactTimes.Data.Add(7.0);
        intact.BinaryDataArrays.Add(intactTimes);
        chromatograms.Chromatograms.Add(intact);
        msd.Run.ChromatogramList = chromatograms;

        foreach (var compression in new[] { BinaryCompression.None, BinaryCompression.Zlib, BinaryCompression.Zstd })
        {
            string xml = new MzmlWriter(new BinaryEncoderConfig { Compression = compression }).Write(msd);
            var read = new MzmlReader().Read(xml);
            Assert.AreEqual(3, read.Run.SpectrumList!.GetSpectrum(0).IntegerDataArrays[0].Data.Count);

            foreach (var (stated, wrong) in new[]
                     {
                         ("defaultArrayLength=\"4\"", "defaultArrayLength=\"5\""), // Spectrum
                         (" arrayLength=\"3\"", " arrayLength=\"4\""),             // Integer array
                         (" arrayLength=\"3\"", " arrayLength=\"x\""),             // Not a number
                         (" arrayLength=\"3\"", " arrayLength=\"99999999999\""),   // Too large
                     })
            {
                StringAssert.Contains(xml, stated, StringComparison.Ordinal);
                // Without an index every spectrum is parsed while the file is opened, so a damaged
                // one must wait to be asked for, as it does in a file with an index.
                string what = $"{compression}: {wrong}";
                var damagedList = new MzmlReader().Read(xml.Replace(stated, wrong, StringComparison.Ordinal)).Run.SpectrumList!;
                var metadata = damagedList.GetSpectrum(0);
                Assert.AreEqual(spectra[0].Id, metadata.Id, what);
                Assert.IsTrue(metadata.BinaryDataArrays.All(a => a.Data.Count == 0), what); // Not only some of the arrays
                Assert.ThrowsException<InvalidDataException>(() => damagedList.GetSpectrum(0, getBinaryData: true), what);
                Assert.AreEqual(500.0, damagedList.GetSpectrum(1, getBinaryData: true).GetMZArray()!.Data[0], what);
            }

            // With an index, a spectrum's metadata is read without looking at its array lengths.
            WithMzmlFile(xml.Replace(" arrayLength=\"3\"", " arrayLength=\"x\"", StringComparison.Ordinal), msdIndexed =>
            {
                var indexedList = msdIndexed.Run.SpectrumList!;
                Assert.IsInstanceOfType<SpectrumList_Mzml>(indexedList);
                Assert.AreEqual(spectra[0].Id, indexedList.GetSpectrum(0).Id);
                Assert.ThrowsException<InvalidDataException>(() => indexedList.GetSpectrum(0, getBinaryData: true));
            });

            const string ticLength = "id=\"TIC\" defaultArrayLength=\"2\"";
            StringAssert.Contains(xml, ticLength, StringComparison.Ordinal);
            AssertOnlyTheDamagedChromatogramThrows(
                xml.Replace(ticLength, "id=\"TIC\" defaultArrayLength=\"3\"", StringComparison.Ordinal), $"{compression}: wrong length");

            // Cut the payload short. Spaces, which base64 ignores, keep the index offsets right.
            int open = xml.IndexOf("<binary>", xml.IndexOf(ticLength, StringComparison.Ordinal), StringComparison.Ordinal) + "<binary>".Length;
            int close = xml.IndexOf("</binary>", open, StringComparison.Ordinal);
            byte[] ticPayload = Convert.FromBase64String(xml.Substring(open, close - open));
            string cut = Convert.ToBase64String(ticPayload, 0, ticPayload.Length / 2).PadRight(close - open);
            AssertOnlyTheDamagedChromatogramThrows(
                string.Concat(xml.AsSpan(0, open), cut, xml.AsSpan(close)), $"{compression}: cut short");
        }

        // 78 BB asks for a preset dictionary, which ZLibStream reports as an IOException.
        var encoder = new BinaryDataEncoder(new BinaryEncoderConfig { Compression = BinaryCompression.Zlib });
        byte[] payload = Convert.FromBase64String(encoder.Encode(new[] { 1.0, 2.0, 3.0 }));
        payload[1] = 0xBB;
        string damaged = Convert.ToBase64String(payload);
        Assert.ThrowsException<InvalidDataException>(() => encoder.DecodeDoubles(damaged));
        Assert.ThrowsException<InvalidDataException>(() => encoder.DecodeDoubles(damaged.AsSpan()));
    }

    /// <summary>
    /// Chromatograms are parsed while the file is opened, so a damaged one must not stop the
    /// rest of the file from being read. It throws only when its data is asked for.
    /// </summary>
    private static void AssertOnlyTheDamagedChromatogramThrows(string xml, string what) =>
        WithMzmlFile(xml, msd =>
        {
            Assert.AreEqual(4, msd.Run.SpectrumList!.GetSpectrum(0, getBinaryData: true).BinaryDataArrays[0].Data.Count, what);
            var list = msd.Run.ChromatogramList!;
            Assert.AreEqual(2, list.Count, what);
            Assert.AreEqual("TIC", list.GetChromatogram(0).Id, what);
            Assert.ThrowsException<InvalidDataException>(() => list.GetChromatogram(0, getBinaryData: true), what);
            Assert.AreEqual(7.0, list.GetChromatogram(1, getBinaryData: true).BinaryDataArrays[0].Data[0], what);
        });

    private static void WithMzmlFile(string xml, Action<MSData> check)
    {
        string path = Path.Combine(Path.GetTempPath(), $"pwiz-damaged-{Guid.NewGuid():N}.mzML");
        try
        {
            File.WriteAllText(path, xml);
            using var msd = new MSData();
            ReaderList.Default.Read(path, msd);
            check(msd);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void IndexedMzml_EnvelopeOffsetsChecksum_AndPlainNoIndexFallback()
    {
        // No-index variant first: writer with Indexed=false skips the indexedmzML envelope and
        // emits a plain <mzML> document. Folded in here so the indexed-vs-not contrast is visible
        // on a single MSTest entry.
        var plainXml = new MzmlWriter { Indexed = false }.Write(BuildSynthetic());
        Assert.IsFalse(plainXml.Contains("<indexedmzML", StringComparison.Ordinal));
        Assert.IsFalse(plainXml.Contains("<fileChecksum>", StringComparison.Ordinal));
        Assert.IsTrue(plainXml.Contains("<mzML", StringComparison.Ordinal));

        var ms = new MemoryStream();
        new MzmlWriter { Indexed = true }.Write(BuildSynthetic(), ms);
        byte[] bytes = ms.ToArray();
        string xml = System.Text.Encoding.UTF8.GetString(bytes);

        // Envelope tags present.
        StringAssert.Contains(xml, "<indexedmzML", StringComparison.Ordinal);
        StringAssert.Contains(xml, "</indexedmzML>", StringComparison.Ordinal);
        StringAssert.Contains(xml, "<indexList", StringComparison.Ordinal);
        StringAssert.Contains(xml, "<indexListOffset>", StringComparison.Ordinal);
        StringAssert.Contains(xml, "<fileChecksum>", StringComparison.Ordinal);

        // First spectrum offset points at the start of <spectrum.
        int offsetStart = xml.IndexOf("<offset idRef=", StringComparison.Ordinal);
        int valueStart = xml.IndexOf('>', offsetStart) + 1;
        int valueEnd = xml.IndexOf('<', valueStart);
        long offset = long.Parse(xml.AsSpan(valueStart, valueEnd - valueStart),
            System.Globalization.CultureInfo.InvariantCulture);
        Assert.AreEqual((byte)'<', bytes[offset], "offset points at '<'");
        var slice = System.Text.Encoding.UTF8.GetString(bytes, (int)offset, Math.Min(10, bytes.Length - (int)offset));
        Assert.IsTrue(slice.StartsWith("<spectrum", StringComparison.Ordinal),
            $"offset {offset} does not point to <spectrum; saw '{slice}'");

        // indexListOffset points at the '<' of <indexList, not at the indent before it.
        int offsetValueStart = xml.IndexOf("<indexListOffset>", StringComparison.Ordinal) + "<indexListOffset>".Length;
        int offsetValueEnd = xml.IndexOf('<', offsetValueStart);
        long indexListOffset = long.Parse(xml.AsSpan(offsetValueStart, offsetValueEnd - offsetValueStart),
            System.Globalization.CultureInfo.InvariantCulture);
        Assert.AreEqual((long)xml.LastIndexOf("<indexList ", StringComparison.Ordinal), indexListOffset,
            "indexListOffset points at <indexList");

        // fileChecksum SHA-1 covers everything up to and including the open tag "<fileChecksum>",
        // its '>' too, as the mzML specification and native msconvert have it.
        int hashBoundary = xml.IndexOf("<fileChecksum>", StringComparison.Ordinal) + "<fileChecksum>".Length;
        int checksumStart = xml.IndexOf("<fileChecksum>", StringComparison.Ordinal) + "<fileChecksum>".Length;
        int checksumEnd = xml.IndexOf("</fileChecksum>", checksumStart, StringComparison.Ordinal);
        string digest = xml[checksumStart..checksumEnd];
#pragma warning disable CA5350 // SHA-1 is the digest the mzML indexedmzML spec mandates.
        byte[] expected = System.Security.Cryptography.SHA1.HashData(bytes.AsSpan(0, hashBoundary));
#pragma warning restore CA5350
        var sb = new System.Text.StringBuilder(expected.Length * 2);
        foreach (byte b in expected)
            sb.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
        Assert.AreEqual(sb.ToString(), digest, "fileChecksum SHA-1");
    }

    [TestMethod]
    public void RoundTrip_TinyExample_DiffIsEmpty()
    {
        // Examples.InitializeTiny is the canonical fixture cpp tests use as a write+read+diff
        // input (DiffTest / MSDataFileTest / Serializer_mzML_Test all call examples::initializeTiny).
        // Wire the same workflow here: write to mzML, read back, run MSData diff. Any diff
        // surfaces a regression in either the example builder or the round-trip.
        var original = new MSData();
        Examples.InitializeTiny(original);

        // Default writer config (64-bit, no compression) keeps the binary arrays bit-exact so
        // any difference is purely structural (CV terms / refs / order).
        var xml = new MzmlWriter().Write(original);
        var reparsed = new MzmlReader().Read(xml);

        string diff = MSDataDiff.Describe(original, reparsed);
        Assert.AreEqual(string.Empty, diff, $"InitializeTiny mzML round-trip should be empty diff. Got:\n{diff}");
    }
}
