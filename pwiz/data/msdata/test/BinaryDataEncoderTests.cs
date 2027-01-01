using Pwiz.Data.MsData.Encoding;

namespace Pwiz.Data.MsData.Tests.Encoding;

/// <summary>
/// Round-trip and byte-shape tests for <see cref="BinaryDataEncoder"/>. Tests are grouped
/// by encoding pathway (uncompressed vs compressed vs numpress vs error/overload surface)
/// rather than per-input — each method exercises several inputs that share the pathway.
/// </summary>
[TestClass]
public class BinaryDataEncoderTests
{
    [TestMethod]
    public void DoubleEncoding_64bitAnd32bit_RoundTripsAtAppropriatePrecision()
    {
        // 64-bit: bit-exact round-trip across mixed magnitudes, empty array, large array.
        var enc64 = new BinaryDataEncoder();
        double[] mixed = { 1.0, 2.5, -3.14159, 1e-20, 1e20 };
        CollectionAssert.AreEqual(mixed, enc64.DecodeDoubles(enc64.Encode(mixed)));
        Assert.AreEqual(0, enc64.DecodeDoubles(enc64.Encode(Array.Empty<double>())).Length);
        double[] large = Enumerable.Range(0, 10_000).Select(i => i * 0.123456789).ToArray();
        CollectionAssert.AreEqual(large, enc64.DecodeDoubles(enc64.Encode(large)));

        // 32-bit: round-trip at float precision (1e-5 absolute).
        var enc32 = new BinaryDataEncoder(new BinaryEncoderConfig { Precision = BinaryPrecision.Bits32 });
        double[] input = { 1.0, 2.5, 3.14159f, 1000.0 };
        double[] output = enc32.DecodeDoubles(enc32.Encode(input));
        Assert.AreEqual(input.Length, output.Length);
        for (int i = 0; i < input.Length; i++)
            Assert.AreEqual(input[i], output[i], 1e-5, $"index {i}");
    }

    [TestMethod]
    public void DoubleEncoding_Zlib_RoundTripsAndCompressesRepetitiveData()
    {
        var zipped = new BinaryDataEncoder(new BinaryEncoderConfig { Compression = BinaryCompression.Zlib });

        // Round-trip a 1k-element ramp.
        double[] ramp = Enumerable.Range(0, 1000).Select(i => (double)i).ToArray();
        CollectionAssert.AreEqual(ramp, zipped.DecodeDoubles(zipped.Encode(ramp)));

        // Repetitive data (1000 copies of 42.0) compresses smaller than uncompressed.
        double[] repetitive = new double[1000];
        Array.Fill(repetitive, 42.0);
        var plain = new BinaryDataEncoder();
        plain.Encode(repetitive, out int plainBytes);
        zipped.Encode(repetitive, out int zippedBytes);
        Assert.IsTrue(zippedBytes < plainBytes,
            $"zlib bytes ({zippedBytes}) should be smaller than uncompressed ({plainBytes})");
    }

    /// <summary>
    /// The char-span overloads are the mzML reader's path. They rent their intermediate
    /// buffers instead of allocating them, and must return exactly what the string overloads
    /// return for every encoding - including data that inflates to many times its compressed
    /// size, which makes the rented inflate buffer grow.
    /// </summary>
    [TestMethod]
    public void DecodeFromCharSpan_MatchesDecodeFromString()
    {
        double[] zeros = new double[200_000];
        double[] ramp = Enumerable.Range(0, 5000).Select(i => 100 + (i * 0.37)).ToArray();
        double[] one = { 445.12 };
        foreach (var compression in new[] { BinaryCompression.None, BinaryCompression.Zlib, BinaryCompression.Zstd })
        foreach (var precision in new[] { BinaryPrecision.Bits64, BinaryPrecision.Bits32 })
        foreach (var order in new[] { BinaryByteOrder.LittleEndian, BinaryByteOrder.BigEndian })
        {
            var encoder = new BinaryDataEncoder(new BinaryEncoderConfig
                { Compression = compression, Precision = precision, ByteOrder = order });
            foreach (var data in new[] { zeros, ramp, one })
            {
                string what = $"{compression}, {precision}, {order}, {data.Length} values";
                string encoded = encoder.Encode(data);
                double[] fromString = encoder.DecodeDoubles(encoded);
                CollectionAssert.AreEqual(fromString, encoder.DecodeDoubles(encoded.AsSpan()), what);
                if (precision == BinaryPrecision.Bits64)
                    CollectionAssert.AreEqual(data, fromString, what);
            }
        }

        var numpress = new BinaryDataEncoder(new BinaryEncoderConfig
            { Numpress = BinaryNumpress.Linear, Compression = BinaryCompression.Zlib });
        string pressed = numpress.Encode(ramp);
        CollectionAssert.AreEqual(numpress.DecodeDoubles(pressed), numpress.DecodeDoubles(pressed.AsSpan()), "numpress");

        long[] counts = Enumerable.Range(0, 3000).Select(i => (long)i * 7).ToArray();
        foreach (var compression in new[] { BinaryCompression.None, BinaryCompression.Zlib })
        {
            var encoder = new BinaryDataEncoder(new BinaryEncoderConfig { Compression = compression });
            string encoded = encoder.EncodeInt64(counts);
            CollectionAssert.AreEqual(counts, encoder.DecodeIntegers(encoded.AsSpan()), $"integers, {compression}");
        }

        // The failures are the string overload's failures.
        var plain = new BinaryDataEncoder();
        Assert.ThrowsException<FormatException>(() => plain.DecodeDoubles("!!!!!!!!"));
        Assert.ThrowsException<FormatException>(() => plain.DecodeDoubles("!!!!!!!!".AsSpan()));
        var zipped = new BinaryDataEncoder(new BinaryEncoderConfig { Compression = BinaryCompression.Zlib });
        string notZlib = plain.Encode(ramp);
        Assert.ThrowsException<InvalidDataException>(() => zipped.DecodeDoubles(notZlib));
        Assert.ThrowsException<InvalidDataException>(() => zipped.DecodeDoubles(notZlib.AsSpan()));
    }

    [TestMethod]
    public void IntegerEncoding_RoundTripsUncompressedAndZlib()
    {
        // 64-bit integers: full int64 range round-trips uncompressed.
        var plain = new BinaryDataEncoder();
        long[] mixedInts = { 0, 1, -1, long.MaxValue, long.MinValue, 42 };
        CollectionAssert.AreEqual(mixedInts, plain.DecodeInt64(plain.EncodeInt64(mixedInts)));

        // Same path under zlib.
        var zipped = new BinaryDataEncoder(new BinaryEncoderConfig { Compression = BinaryCompression.Zlib });
        long[] near = { 1_000_000, 1_000_001, 1_000_002, 1_000_003 };
        CollectionAssert.AreEqual(near, zipped.DecodeInt64(zipped.EncodeInt64(near)));
    }

    [TestMethod]
    public void ByteShape_EndianessAndByteStableEncoding()
    {
        // Big-endian wire bytes differ from little-endian for the same input, but BE round-trips
        // through its own decoder.
        var le = new BinaryDataEncoder();
        var be = new BinaryDataEncoder(new BinaryEncoderConfig { ByteOrder = BinaryByteOrder.BigEndian });
        double[] input = { 1.0, 2.0 };
        Assert.AreNotEqual(le.Encode(input), be.Encode(input));
        CollectionAssert.AreEqual(input, be.DecodeDoubles(be.Encode(input)));

        // Byte-stable check: 1.0 (double, little-endian) = 00 00 00 00 00 00 F0 3F → base64
        // "AAAAAAAA8D8=". This is the canonical mzML wire encoding; if it ever changes, every
        // mzML reference fixture in the world will diverge from us.
        Assert.AreEqual("AAAAAAAA8D8=", le.Encode(new[] { 1.0 }), "encode 1.0");
        CollectionAssert.AreEqual(new[] { 1.0 }, le.DecodeDoubles("AAAAAAAA8D8="));
    }

    [TestMethod]
    public void DecodeOverloadsAndErrorPaths()
    {
        var enc = new BinaryDataEncoder();

        // Span overload of DecodeDoubles works the same as the string overload.
        string text = enc.Encode(new[] { 1.0, 2.0 });
        CollectionAssert.AreEqual(new[] { 1.0, 2.0 }, enc.DecodeDoubles(text.AsSpan()));

        // Malformed input (3 bytes after base64 decode is not a multiple of 8) → InvalidDataException.
        Assert.ThrowsException<InvalidDataException>(() => enc.DecodeDoubles("AAAB"));
    }

    /// <summary>
    /// A reader skips or defers an array it cannot decode by catching InvalidDataException, so
    /// that must be the only thing damaged data throws, whichever codec finds the damage. A cut
    /// that still decodes is allowed: the reader compares the length.
    /// </summary>
    [TestMethod]
    public void Decode_DamagedDataThrowsOnlyInvalidDataException()
    {
        var values = Enumerable.Range(0, 200).Select(i => 100.0 + (i * 1.37) + (i % 7)).ToArray();
        foreach (var config in new[]
                 {
                     new BinaryEncoderConfig { Compression = BinaryCompression.Zlib },
                     new BinaryEncoderConfig { Compression = BinaryCompression.Zstd },
                     new BinaryEncoderConfig { Compression = BinaryCompression.ByteShuffleZstd },
                     new BinaryEncoderConfig { Compression = BinaryCompression.DictZstd },
                     new BinaryEncoderConfig { Numpress = BinaryNumpress.Linear },
                     new BinaryEncoderConfig { Numpress = BinaryNumpress.Pic },
                     new BinaryEncoderConfig { Numpress = BinaryNumpress.Slof },
                 })
        {
            string what = $"{config.Compression} {config.Numpress}";
            var encoder = new BinaryDataEncoder(config);
            string encoded = encoder.Encode(values);
            byte[] payload = Convert.FromBase64String(encoded);
            int refused = 0;
            for (int length = 1; length < payload.Length; length++)
            {
                try
                {
                    encoder.DecodeDoubles(Convert.ToBase64String(payload, 0, length));
                }
                catch (InvalidDataException)
                {
                    refused++;
                }
                catch (Exception ex)
                {
                    Assert.Fail($"{what}: cut to {length} of {payload.Length} bytes threw {ex.GetType().Name}: {ex.Message}");
                }
            }
            Assert.IsTrue(refused > 0, what);

            if (config.Compression != BinaryCompression.None)
            {
                byte[] badHeader = (byte[])payload.Clone();
                badHeader[0] ^= 0xFF;
                Assert.ThrowsException<InvalidDataException>(() => encoder.DecodeDoubles(Convert.ToBase64String(badHeader)), what);
            }
            Assert.AreEqual(values.Length, encoder.DecodeDoubles(encoded).Length, $"{what}: intact data after damaged data");
        }
    }

    [TestMethod]
    public void Numpress_Linear_RoundTripsAndChainsWithZlib()
    {
        // Linear: lossy compression for monotonic m/z arrays at ~5e-6 precision.
        var linear = new BinaryDataEncoder(new BinaryEncoderConfig { Numpress = BinaryNumpress.Linear });

        double[] mz = { 100.1234, 200.5678, 300.9012, 401.2345, 500.5678 };
        double[] decodedMz = linear.DecodeDoubles(linear.Encode(mz));
        Assert.AreEqual(mz.Length, decodedMz.Length);
        for (int i = 0; i < mz.Length; i++)
            Assert.AreEqual(mz[i], decodedMz[i], 5e-6, $"mz[{i}]");

        // Edge cases: empty + single element.
        Assert.AreEqual(0, linear.DecodeDoubles(linear.Encode(Array.Empty<double>())).Length);
        var single = linear.DecodeDoubles(linear.Encode(new[] { 123.456 }));
        Assert.AreEqual(1, single.Length);
        Assert.AreEqual(123.456, single[0], 5e-6);

        // Numpress Linear chained with zlib (typical config for compressed mzML).
        var chained = new BinaryDataEncoder(new BinaryEncoderConfig
        {
            Numpress = BinaryNumpress.Linear,
            Compression = BinaryCompression.Zlib,
        });
        double[] decodedChained = chained.DecodeDoubles(chained.Encode(mz));
        for (int i = 0; i < mz.Length; i++)
            Assert.AreEqual(mz[i], decodedChained[i], 5e-6, $"linear+zlib mz[{i}]");
    }

    [TestMethod]
    public void Numpress_Linear_AbsoluteMassAccuracy()
    {
        var random = new Random(7);
        double[] mz = new double[500];
        mz[0] = 400;
        for (int i = 1; i < mz.Length; i++)
            mz[i] = mz[i - 1] + random.NextDouble() * 2;

        // A coarser absolute accuracy gives a smaller encoding that still meets it.
        var maximal = new BinaryDataEncoder(new BinaryEncoderConfig { Numpress = BinaryNumpress.Linear, NumpressLinearErrorTolerance = 0 });
        var coarse = new BinaryDataEncoder(new BinaryEncoderConfig
        {
            Numpress = BinaryNumpress.Linear,
            NumpressLinearErrorTolerance = 0,
            NumpressLinearAbsMassAcc = 1e-4,
        });
        byte[] maximalBytes = maximal.EncodeToBytes(mz, out _);
        byte[] coarseBytes = coarse.EncodeToBytes(mz, out var coarseNumpress);
        Assert.AreEqual(BinaryNumpress.Linear, coarseNumpress);
        Assert.IsTrue(coarseBytes.Length < maximalBytes.Length, $"{coarseBytes.Length} >= {maximalBytes.Length}");
        double[] decoded = MsNumpress.DecodeLinear(coarseBytes);
        for (int i = 0; i < mz.Length; i++)
            Assert.AreEqual(mz[i], decoded[i], 1e-4, $"mz[{i}]");

        // An accuracy the fixed point cannot reach leaves the array uncompressed.
        var unreachable = new BinaryDataEncoder(new BinaryEncoderConfig { Numpress = BinaryNumpress.Linear, NumpressLinearAbsMassAcc = 1e-15 });
        unreachable.EncodeToBytes(mz, out var unreachableNumpress);
        Assert.AreEqual(BinaryNumpress.None, unreachableNumpress);
    }

    [TestMethod]
    public void Numpress_PicAndSlof_RoundTripsAtAppropriatePrecision()
    {
        // Pic rounds to nearest int on encode, so exact equality holds for integer inputs.
        var pic = new BinaryDataEncoder(new BinaryEncoderConfig { Numpress = BinaryNumpress.Pic });
        double[] picData = { 0, 15, 123, 9999, 42, 0, 1, 1_000_000 };
        CollectionAssert.AreEqual(picData, pic.DecodeDoubles(pic.Encode(picData)));

        // Slof is lossy in log space — ~0.04% relative precision is the documented target.
        var slof = new BinaryDataEncoder(new BinaryEncoderConfig { Numpress = BinaryNumpress.Slof });
        double[] slofData = { 0.0, 100.0, 10_000.0, 1_000_000.0, 42.5 };
        double[] slofDecoded = slof.DecodeDoubles(slof.Encode(slofData));
        Assert.AreEqual(slofData.Length, slofDecoded.Length);
        for (int i = 0; i < slofData.Length; i++)
            Assert.AreEqual(slofData[i], slofDecoded[i], Math.Max(1e-6, slofData[i] * 5e-4), $"slof[{i}]");
    }
}
