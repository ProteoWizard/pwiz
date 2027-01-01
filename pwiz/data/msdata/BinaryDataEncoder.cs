using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Pwiz.Data.Common.Cv;

namespace Pwiz.Data.MsData.Encoding;

/// <summary>Precision of a binary data array on disk.</summary>
public enum BinaryPrecision
{
    /// <summary>32-bit IEEE-754 float per value.</summary>
    Bits32,
    /// <summary>64-bit IEEE-754 double per value.</summary>
    Bits64,
}

/// <summary>Byte-order choice. mzML requires little-endian; big-endian is here for completeness.</summary>
public enum BinaryByteOrder
{
    /// <summary>Little-endian (x86/ARM/etc.). mzML default.</summary>
    LittleEndian,
    /// <summary>Big-endian.</summary>
    BigEndian,
}

/// <summary>Compression applied to the raw binary bytes before base64.</summary>
public enum BinaryCompression
{
    /// <summary>No compression — raw bytes go straight into base64.</summary>
    None,
    /// <summary>zlib format (deflate + zlib header + adler32). mzML's <c>MS:1000574</c>.</summary>
    Zlib,
    /// <summary>Zstandard (<c>MS:1003780</c>). Combines with numpress.</summary>
    Zstd,
    /// <summary>Byte shuffle followed by Zstandard (<c>MS:1003781</c>). Does not combine with numpress.</summary>
    ByteShuffleZstd,
    /// <summary>Dictionary encoding followed by Zstandard (<c>MS:1003782</c>). Does not combine with numpress.</summary>
    DictZstd,
}

/// <summary>Properties of <see cref="BinaryCompression"/> values that more than one reader or
/// writer has to agree on.</summary>
public static class BinaryCompressionExtensions
{
    /// <summary>True for the three Zstandard codecs, whose payload is little-endian whatever
    /// byte order the config asks for.</summary>
    public static bool IsZstd(this BinaryCompression compression) =>
        compression is BinaryCompression.Zstd or BinaryCompression.ByteShuffleZstd or BinaryCompression.DictZstd;

    /// <summary>
    /// True for the codecs that transform whole values (byte shuffling, dictionary encoding)
    /// rather than an opaque byte stream. They cannot follow numpress, whose output is not made
    /// of values, nor apply in mzMLb, where HDF5 stores the values as typed datasets; cpp
    /// rejects both combinations.
    /// </summary>
    public static bool IsValueWise(this BinaryCompression compression) =>
        compression is BinaryCompression.ByteShuffleZstd or BinaryCompression.DictZstd;
}

/// <summary>Lossy "numpress" numerical compressions. See <see cref="MsNumpress"/> for algorithm details.</summary>
public enum BinaryNumpress
{
    /// <summary>No numpress; use normal <see cref="BinaryPrecision"/> + <see cref="BinaryCompression"/>.</summary>
    None,
    /// <summary>Numpress linear (MS:1002312): fixed-point + linear-prediction residuals. For m/z / retention time.</summary>
    Linear,
    /// <summary>Numpress positive-integer (MS:1002313): nearest-integer with variable-width encoding. For ion counts.</summary>
    Pic,
    /// <summary>Numpress short-logged-float (MS:1002314): 16-bit log-scaled fixed-point. For ion counts with wide range.</summary>
    Slof,
}

/// <summary>Configuration for <see cref="BinaryDataEncoder"/>.</summary>
public sealed class BinaryEncoderConfig
{
    /// <summary>Precision. Defaults to 64-bit.</summary>
    public BinaryPrecision Precision { get; set; } = BinaryPrecision.Bits64;

    /// <summary>Byte order. Defaults to little-endian (mzML requirement).</summary>
    public BinaryByteOrder ByteOrder { get; set; } = BinaryByteOrder.LittleEndian;

    /// <summary>Compression algorithm. Defaults to none.</summary>
    public BinaryCompression Compression { get; set; } = BinaryCompression.None;

    /// <summary>Numpress algorithm. Defaults to none.</summary>
    public BinaryNumpress Numpress { get; set; } = BinaryNumpress.None;

    /// <summary>
    /// Mantissa-truncation amount applied to each array value before encoding (mzMLb only —
    /// regular mzML's BinaryDataEncoder ignores this, matching cpp). 0 = no truncation
    /// (default). Positive N = zero out the bottom N bits of the float / double mantissa.
    /// -1 = round to the nearest integer. Used together with <see cref="Prediction"/> to
    /// make adjacent values more similar before zlib compression.
    /// </summary>
    public int Truncation { get; set; }

    /// <summary>
    /// Prediction transformation applied to each array value before encoding (mzMLb only).
    /// Each value gets replaced by its residual against a predicted value, so a smoothly-
    /// changing array (m/z, time) compresses to near-zero deltas. Default: no prediction.
    /// </summary>
    public BinaryPrediction Prediction { get; set; } = BinaryPrediction.None;

    /// <summary>
    /// Fixed-point multiplier for numpress Linear/Slof. 0 means "choose automatically via
    /// <see cref="MsNumpress.OptimalLinearFixedPoint"/> or <see cref="MsNumpress.OptimalSlofFixedPoint"/>".
    /// Ignored for <see cref="BinaryNumpress.Pic"/>.
    /// </summary>
    public double NumpressFixedPoint { get; set; }

    /// <summary>
    /// Relative tolerance for numpress Linear (default 2e-9). If any round-tripped value exceeds
    /// this bound, the encoder falls back to <see cref="BinaryNumpress.None"/> for that array.
    /// 0 disables the tolerance check.
    /// </summary>
    public double NumpressLinearErrorTolerance { get; set; } = 2e-9;

    /// <summary>
    /// Relative tolerance for numpress Slof (default 2e-4). If any round-tripped value exceeds
    /// this bound, the encoder falls back to <see cref="BinaryNumpress.None"/> for that array.
    /// 0 disables the tolerance check.
    /// </summary>
    public double NumpressSlofErrorTolerance { get; set; } = 2e-4;

    /// <summary>
    /// Absolute m/z accuracy for numpress Linear (e.g. 1e-4 for 0.2 ppm at 500 m/z); 0 or less
    /// (default -1) means none. When set, the fixed-point multiplier is chosen to meet it, and an
    /// array for which it cannot be met is not numpressed.
    /// </summary>
    public double NumpressLinearAbsMassAcc { get; set; } = -1;

    /// <summary>Per-CVID overrides for <see cref="Compression"/>. Lets callers use zlib for m/z but none for intensity, etc.</summary>
    public Dictionary<CVID, BinaryCompression> CompressionOverrides { get; } = new();

    /// <summary>Per-CVID overrides for <see cref="Precision"/> (e.g. 32-bit for intensity).</summary>
    public Dictionary<CVID, BinaryPrecision> PrecisionOverrides { get; } = new();

    /// <summary>Per-CVID overrides for <see cref="Numpress"/>.</summary>
    public Dictionary<CVID, BinaryNumpress> NumpressOverrides { get; } = new();

    /// <summary>Per-CVID overrides for <see cref="Truncation"/> (e.g. trim only m/z, not intensity).</summary>
    public Dictionary<CVID, int> TruncationOverrides { get; } = new();

    /// <summary>Per-CVID overrides for <see cref="Prediction"/>.</summary>
    public Dictionary<CVID, BinaryPrediction> PredictionOverrides { get; } = new();

    /// <summary>Deep-copy constructor so callers can tweak without mutating the shared instance.</summary>
    public BinaryEncoderConfig Clone()
    {
        var c = new BinaryEncoderConfig
        {
            Precision = Precision,
            ByteOrder = ByteOrder,
            Compression = Compression,
            Numpress = Numpress,
            NumpressFixedPoint = NumpressFixedPoint,
            NumpressLinearErrorTolerance = NumpressLinearErrorTolerance,
            NumpressSlofErrorTolerance = NumpressSlofErrorTolerance,
            NumpressLinearAbsMassAcc = NumpressLinearAbsMassAcc,
            Truncation = Truncation,
            Prediction = Prediction,
        };
        foreach (var kv in CompressionOverrides) c.CompressionOverrides[kv.Key] = kv.Value;
        foreach (var kv in PrecisionOverrides) c.PrecisionOverrides[kv.Key] = kv.Value;
        foreach (var kv in NumpressOverrides) c.NumpressOverrides[kv.Key] = kv.Value;
        foreach (var kv in TruncationOverrides) c.TruncationOverrides[kv.Key] = kv.Value;
        foreach (var kv in PredictionOverrides) c.PredictionOverrides[kv.Key] = kv.Value;
        return c;
    }
}

/// <summary>
/// Prediction transformation applied before encoding to make adjacent array values more
/// similar (and hence more compressible). Mirrors cpp
/// <c>BinaryDataEncoder::Config::Prediction</c>.
/// </summary>
public enum BinaryPrediction
{
    /// <summary>No prediction; values are encoded as-is.</summary>
    None,

    /// <summary>First-order delta prediction: each value replaced by
    /// <c>data[i] - data[i-1]</c>. The first sample stays unchanged.</summary>
    Delta,

    /// <summary>Linear (second-order) prediction: each value replaced by
    /// <c>data[i] - (2*data[i-1] - data[i-2])</c>. The first two samples stay unchanged.</summary>
    Linear,
}

/// <summary>
/// Encodes/decodes mzML <c>&lt;binaryDataArray&gt;</c> payloads.
/// Port of pwiz::msdata::BinaryDataEncoder.
/// </summary>
/// <remarks>
/// Pipeline (encode): <c>double[] -> optional numpress -> little-endian bytes (32 or 64 bit) -> optional zlib or zstd (see <see cref="ZstdCodec"/>) -> base64 -> string</c>.
/// Pipeline (decode): inverse.
/// Numpress compression variants (Linear/Pic/Slof) are stubs — <see cref="BinaryNumpress"/> handling
/// throws <see cref="NotImplementedException"/>. File the follow-up task to finish.
/// </remarks>
public sealed class BinaryDataEncoder
{
    private readonly BinaryEncoderConfig _config;

    /// <summary>Creates an encoder with the given config (copied; safe to mutate the original afterwards).</summary>
    public BinaryDataEncoder(BinaryEncoderConfig? config = null)
    {
        _config = (config ?? new BinaryEncoderConfig()).Clone();
    }

    /// <summary>Returns the effective configuration (the in-use copy).</summary>
    public BinaryEncoderConfig Config => _config;

    // ---------- encode (double) ----------

    /// <summary>Encodes a doubles array to a base64 string per the configured pipeline.</summary>
    public string Encode(ReadOnlySpan<double> data) => Encode(data, out _);

    /// <summary>Encodes a doubles array; <paramref name="binaryByteCount"/> is the size of the raw (post-compression) bytes before base64.</summary>
    public string Encode(ReadOnlySpan<double> data, out int binaryByteCount)
        => Encode(data, out binaryByteCount, out _);

    /// <summary>
    /// Encodes a doubles array. <paramref name="actualNumpress"/> reports the numpress variant the
    /// encoder settled on — it may be <see cref="BinaryNumpress.None"/> even if the config requested
    /// numpress, when the configured tolerance would have been exceeded.
    /// </summary>
    public string Encode(ReadOnlySpan<double> data, out int binaryByteCount, out BinaryNumpress actualNumpress)
    {
        byte[] bytes = EncodeToBytes(data, out actualNumpress);
        binaryByteCount = bytes.Length;
        return Convert.ToBase64String(bytes);
    }

    /// <summary>
    /// Encodes a doubles array to the raw byte buffer (post-numpress, post-compression) without
    /// the trailing base64 step. Used by mzMLb where the encoded bytes are written to an opaque
    /// HDF5 dataset rather than spliced as base64 into the mzML XML.
    /// </summary>
    public byte[] EncodeToBytes(ReadOnlySpan<double> data, out BinaryNumpress actualNumpress)
    {
        ThrowIfNumpressWithShuffleOrDict();
        actualNumpress = _config.Numpress;
        byte[] bytes;
        switch (_config.Numpress)
        {
            case BinaryNumpress.None:
                bytes = EncodeRaw(data);
                break;
            case BinaryNumpress.Linear:
                double fixedPoint = _config.NumpressFixedPoint;
                if (_config.NumpressLinearAbsMassAcc > 0)
                    fixedPoint = MsNumpress.OptimalLinearFixedPointMass(data, _config.NumpressLinearAbsMassAcc);
                if (fixedPoint < 0) // the absolute accuracy cannot be met
                {
                    actualNumpress = BinaryNumpress.None;
                    bytes = EncodeRaw(data);
                    break;
                }
                bytes = MsNumpress.EncodeLinear(data.ToArray(), fixedPoint);
                if (_config.NumpressLinearErrorTolerance > 0
                    && !WithinTolerance(data, MsNumpress.DecodeLinear(bytes), _config.NumpressLinearErrorTolerance))
                {
                    actualNumpress = BinaryNumpress.None;
                    bytes = EncodeRaw(data);
                }
                break;
            case BinaryNumpress.Pic:
                bytes = MsNumpress.EncodePic(data.ToArray());
                // Pic quantizes to integers, so the tolerance is fixed at +/- 0.5. Still check
                // for overflow-induced NaNs.
                if (!WithinToleranceAbsolute(data, MsNumpress.DecodePic(bytes), 1.0))
                {
                    actualNumpress = BinaryNumpress.None;
                    bytes = EncodeRaw(data);
                }
                break;
            case BinaryNumpress.Slof:
                bytes = MsNumpress.EncodeSlof(data.ToArray(), _config.NumpressFixedPoint);
                if (_config.NumpressSlofErrorTolerance > 0
                    && !WithinTolerance(data, MsNumpress.DecodeSlof(bytes), _config.NumpressSlofErrorTolerance))
                {
                    actualNumpress = BinaryNumpress.None;
                    bytes = EncodeRaw(data);
                }
                break;
            default:
                throw new InvalidOperationException($"Unsupported numpress: {_config.Numpress}");
        }
        return Compress(bytes, DoubleValueSize);
    }

    private byte[] EncodeRaw(ReadOnlySpan<double> data) =>
        _config.Precision == BinaryPrecision.Bits64
            ? WriteDoubles64(data, StoredByteOrder)
            : WriteDoubles32(data, StoredByteOrder);

    /// <summary>
    /// Byte order of the uncompressed values. The zstd codecs define their payload as
    /// little-endian, so cpp skips its endian swap for them and the configured order applies
    /// only to no compression and zlib.
    /// </summary>
    private BinaryByteOrder StoredByteOrder => _config.Compression.IsZstd() ? BinaryByteOrder.LittleEndian : _config.ByteOrder;

    /// <summary>Width of one value in a doubles array, which byte shuffling and dictionary
    /// encoding work in.</summary>
    private int DoubleValueSize => _config.Precision == BinaryPrecision.Bits64 ? 8 : 4;

    private void ThrowIfNumpressWithShuffleOrDict()
    {
        if (_config.Numpress != BinaryNumpress.None && _config.Compression.IsValueWise())
        {
            throw new InvalidOperationException($"{_config.Compression} compression cannot be combined with numpress ({_config.Numpress}).");
        }
    }

    /// <summary>Relative-error tolerance check mirroring pwiz BinaryDataEncoder.cpp.</summary>
    private static bool WithinTolerance(ReadOnlySpan<double> original, ReadOnlySpan<double> decoded, double tolerance)
    {
        if (original.Length != decoded.Length) return false;
        for (int i = 0; i < original.Length; i++)
        {
            double o = original[i], d = decoded[i];
            if (!double.IsFinite(o) || !double.IsFinite(d)) return false;
            if (o == 0) { if (Math.Abs(d) > tolerance) return false; }
            else if (d == 0) { if (Math.Abs(o) > tolerance) return false; }
            else if (Math.Abs(1.0 - o / d) > tolerance) return false;
        }
        return true;
    }

    private static bool WithinToleranceAbsolute(ReadOnlySpan<double> original, ReadOnlySpan<double> decoded, double tolerance)
    {
        if (original.Length != decoded.Length) return false;
        for (int i = 0; i < original.Length; i++)
        {
            if (!double.IsFinite(decoded[i]) || Math.Abs(original[i] - decoded[i]) >= tolerance) return false;
        }
        return true;
    }

    // ---------- encode (int64) ----------

    /// <summary>Encodes an int64 array to a base64 string. int64 is always 64-bit precision (<see cref="BinaryPrecision"/> is ignored).</summary>
    public string EncodeInt64(ReadOnlySpan<long> data) => EncodeInt64(data, out _);

    /// <summary>Encodes an int64 array; reports the raw byte count.</summary>
    public string EncodeInt64(ReadOnlySpan<long> data, out int binaryByteCount)
    {
        if (_config.Numpress != BinaryNumpress.None)
            throw new NotImplementedException("Numpress encoding of int64 is not defined. Use doubles for numpress.");

        byte[] bytes = WriteInt64(data, StoredByteOrder);
        bytes = Compress(bytes, 8);
        binaryByteCount = bytes.Length;
        return Convert.ToBase64String(bytes);
    }

    // ---------- decode (double) ----------

    /// <summary>Decodes a base64 string into a doubles array per the configured pipeline.</summary>
    public double[] DecodeDoubles(string encoded)
    {
        ArgumentNullException.ThrowIfNull(encoded);
        byte[] bytes = Convert.FromBase64String(encoded);
        return DecodeDoublesFromBytes(bytes);
    }

    /// <summary>Decodes a base64 character slice. Useful for streaming readers that want to avoid a string copy.</summary>
    /// <remarks>
    /// This is the mzML reader's path, once per array per spectrum, so for the common encodings
    /// (no numpress; uncompressed or zlib) the intermediate buffers are rented rather than
    /// allocated: the only array made is the one returned.
    /// </remarks>
    public double[] DecodeDoubles(ReadOnlySpan<char> encoded)
    {
        byte[] bytes = ArrayPool<byte>.Shared.Rent(MaxBase64DecodedLength(encoded.Length));
        try
        {
            if (!Convert.TryFromBase64Chars(encoded, bytes, out int length))
                throw new FormatException("Input is not valid base64.");

            if (_config.Numpress == BinaryNumpress.None)
            {
                if (_config.Compression == BinaryCompression.None)
                    return ReadDoubles(bytes.AsSpan(0, length));
                if (_config.Compression == BinaryCompression.Zlib)
                {
                    byte[] raw = ZlibDecompressPooled(bytes, length, out int rawLength);
                    try
                    {
                        return ReadDoubles(raw.AsSpan(0, rawLength));
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(raw);
                    }
                }
            }
            return DecodeDoublesFromBytes(bytes.AsSpan(0, length).ToArray());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    private double[] ReadDoubles(ReadOnlySpan<byte> bytes) =>
        _config.Precision == BinaryPrecision.Bits64
            ? ReadDoubles64(bytes, StoredByteOrder)
            : ReadDoubles32(bytes, StoredByteOrder);

    /// <summary>Decodes raw (post-zlib, post-numpress-payload) bytes into a doubles array.
    /// Counterpart to <see cref="EncodeToBytes"/>; used by mzMLb where the encoded bytes come
    /// from an opaque HDF5 dataset rather than the base64 in a <c>&lt;binary&gt;</c> element.</summary>
    public double[] DecodeDoublesFromRawBytes(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return DecodeDoublesFromBytes(bytes);
    }

    private double[] DecodeDoublesFromBytes(byte[] bytes)
    {
        ThrowIfNumpressWithShuffleOrDict();
        bytes = Decompress(bytes, DoubleValueSize);

        return _config.Numpress switch
        {
            BinaryNumpress.None => ReadDoubles(bytes),
            BinaryNumpress.Linear => MsNumpress.DecodeLinear(bytes),
            BinaryNumpress.Pic => MsNumpress.DecodePic(bytes),
            BinaryNumpress.Slof => MsNumpress.DecodeSlof(bytes),
            _ => throw new InvalidOperationException($"Unsupported numpress: {_config.Numpress}"),
        };
    }

    // ---------- decode (int64) ----------

    /// <summary>Decodes a base64 string into an int64 array.</summary>
    public long[] DecodeInt64(string encoded)
    {
        ArgumentNullException.ThrowIfNull(encoded);
        byte[] bytes = Convert.FromBase64String(encoded);
        return DecodeInt64FromBytes(bytes);
    }

    /// <summary>Decodes a base64 character slice into an int64 array.</summary>
    public long[] DecodeInt64(ReadOnlySpan<char> encoded)
    {
        byte[] bytes = FromBase64(encoded);
        return DecodeInt64FromBytes(bytes);
    }

    private long[] DecodeInt64FromBytes(byte[] bytes)
    {
        if (_config.Numpress != BinaryNumpress.None)
            throw new NotImplementedException("Numpress decoding of int64 is not defined.");

        bytes = Decompress(bytes, 8);
        return ReadInt64(bytes, StoredByteOrder);
    }

    /// <summary>
    /// Decodes integer data, picking int32 or int64 based on <see cref="BinaryEncoderConfig.Precision"/>.
    /// 32-bit values are widened to <see cref="long"/> so callers have a single code path.
    /// </summary>
    public long[] DecodeIntegers(string encoded)
    {
        ArgumentNullException.ThrowIfNull(encoded);
        return DecodeIntegersFromBytes(Convert.FromBase64String(encoded));
    }

    /// <summary>Decodes a base64 character slice as <see cref="DecodeIntegers(string)"/> does.</summary>
    public long[] DecodeIntegers(ReadOnlySpan<char> encoded) => DecodeIntegersFromBytes(FromBase64(encoded));

    private long[] DecodeIntegersFromBytes(byte[] bytes)
    {
        if (_config.Numpress != BinaryNumpress.None)
            throw new NotImplementedException("Numpress decoding of integer arrays is not defined.");
        if (_config.Precision == BinaryPrecision.Bits32)
            return ReadInt32AsInt64(Decompress(bytes, 4), StoredByteOrder);
        return ReadInt64(Decompress(bytes, 8), StoredByteOrder);
    }

    private static long[] ReadInt32AsInt64(byte[] bytes, BinaryByteOrder order)
    {
        if (bytes.Length % 4 != 0)
            throw new InvalidDataException($"Byte count {bytes.Length} is not a multiple of 4 (expected 32-bit ints).");
        int count = bytes.Length / 4;
        var result = new long[count];
        var span = bytes.AsSpan();
        if (order == BinaryByteOrder.LittleEndian)
        {
            for (int i = 0; i < count; i++)
                result[i] = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(i * 4, 4));
        }
        else
        {
            for (int i = 0; i < count; i++)
                result[i] = BinaryPrimitives.ReadInt32BigEndian(span.Slice(i * 4, 4));
        }
        return result;
    }

    // ---------- raw-bytes helpers ----------

    private static byte[] WriteDoubles64(ReadOnlySpan<double> data, BinaryByteOrder order)
    {
        byte[] buf = new byte[data.Length * 8];
        var span = buf.AsSpan();
        if (order == BinaryByteOrder.LittleEndian)
        {
            for (int i = 0; i < data.Length; i++)
                BinaryPrimitives.WriteDoubleLittleEndian(span.Slice(i * 8, 8), data[i]);
        }
        else
        {
            for (int i = 0; i < data.Length; i++)
                BinaryPrimitives.WriteDoubleBigEndian(span.Slice(i * 8, 8), data[i]);
        }
        return buf;
    }

    private static byte[] WriteDoubles32(ReadOnlySpan<double> data, BinaryByteOrder order)
    {
        byte[] buf = new byte[data.Length * 4];
        var span = buf.AsSpan();
        if (order == BinaryByteOrder.LittleEndian)
        {
            for (int i = 0; i < data.Length; i++)
                BinaryPrimitives.WriteSingleLittleEndian(span.Slice(i * 4, 4), (float)data[i]);
        }
        else
        {
            for (int i = 0; i < data.Length; i++)
                BinaryPrimitives.WriteSingleBigEndian(span.Slice(i * 4, 4), (float)data[i]);
        }
        return buf;
    }

    private static byte[] WriteInt64(ReadOnlySpan<long> data, BinaryByteOrder order)
    {
        byte[] buf = new byte[data.Length * 8];
        var span = buf.AsSpan();
        if (order == BinaryByteOrder.LittleEndian)
        {
            for (int i = 0; i < data.Length; i++)
                BinaryPrimitives.WriteInt64LittleEndian(span.Slice(i * 8, 8), data[i]);
        }
        else
        {
            for (int i = 0; i < data.Length; i++)
                BinaryPrimitives.WriteInt64BigEndian(span.Slice(i * 8, 8), data[i]);
        }
        return buf;
    }

    private static double[] ReadDoubles64(ReadOnlySpan<byte> span, BinaryByteOrder order)
    {
        if (span.Length % 8 != 0)
            throw new InvalidDataException($"Byte count {span.Length} is not a multiple of 8 (expected 64-bit doubles).");
        int count = span.Length / 8;
        var result = new double[count];
        if (order == BinaryByteOrder.LittleEndian && BitConverter.IsLittleEndian)
        {
            // The stored bytes are the array's own representation: one block copy.
            span.CopyTo(MemoryMarshal.AsBytes(result.AsSpan()));
        }
        else if (order == BinaryByteOrder.LittleEndian)
        {
            for (int i = 0; i < count; i++)
                result[i] = BinaryPrimitives.ReadDoubleLittleEndian(span.Slice(i * 8, 8));
        }
        else
        {
            for (int i = 0; i < count; i++)
                result[i] = BinaryPrimitives.ReadDoubleBigEndian(span.Slice(i * 8, 8));
        }
        return result;
    }

    private static double[] ReadDoubles32(ReadOnlySpan<byte> span, BinaryByteOrder order)
    {
        if (span.Length % 4 != 0)
            throw new InvalidDataException($"Byte count {span.Length} is not a multiple of 4 (expected 32-bit floats).");
        int count = span.Length / 4;
        var result = new double[count];
        if (order == BinaryByteOrder.LittleEndian)
        {
            for (int i = 0; i < count; i++)
                result[i] = BinaryPrimitives.ReadSingleLittleEndian(span.Slice(i * 4, 4));
        }
        else
        {
            for (int i = 0; i < count; i++)
                result[i] = BinaryPrimitives.ReadSingleBigEndian(span.Slice(i * 4, 4));
        }
        return result;
    }

    private static long[] ReadInt64(byte[] bytes, BinaryByteOrder order)
    {
        if (bytes.Length % 8 != 0)
            throw new InvalidDataException($"Byte count {bytes.Length} is not a multiple of 8 (expected 64-bit ints).");
        int count = bytes.Length / 8;
        var result = new long[count];
        var span = bytes.AsSpan();
        if (order == BinaryByteOrder.LittleEndian)
        {
            for (int i = 0; i < count; i++)
                result[i] = BinaryPrimitives.ReadInt64LittleEndian(span.Slice(i * 8, 8));
        }
        else
        {
            for (int i = 0; i < count; i++)
                result[i] = BinaryPrimitives.ReadInt64BigEndian(span.Slice(i * 8, 8));
        }
        return result;
    }

    // ---------- compression ----------

    /// <summary>Compresses <paramref name="raw"/>, an array of <paramref name="valueSize"/>-byte
    /// values (or numpress output, which only plain zlib / zstd see).</summary>
    private byte[] Compress(byte[] raw, int valueSize) => _config.Compression switch
    {
        BinaryCompression.None => raw,
        BinaryCompression.Zlib => ZlibCompress(raw),
        BinaryCompression.Zstd => ZstdCodec.Compress(raw),
        BinaryCompression.ByteShuffleZstd => ZstdCodec.ByteShuffleCompress(raw, valueSize),
        BinaryCompression.DictZstd => ZstdCodec.DictCompress(raw, valueSize),
        _ => throw new InvalidOperationException($"Unsupported compression: {_config.Compression}"),
    };

    private byte[] Decompress(byte[] compressed, int valueSize) => _config.Compression switch
    {
        BinaryCompression.None => compressed,
        BinaryCompression.Zlib => ZlibDecompress(compressed),
        BinaryCompression.Zstd => ZstdCodec.Decompress(compressed),
        BinaryCompression.ByteShuffleZstd => ZstdCodec.ByteShuffleDecompress(compressed, valueSize),
        BinaryCompression.DictZstd => ZstdCodec.DictDecompress(compressed, valueSize),
        _ => throw new InvalidOperationException($"Unsupported compression: {_config.Compression}"),
    };

    private static byte[] ZlibCompress(byte[] raw)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            z.Write(raw);
        }
        return output.ToArray();
    }

    private static byte[] ZlibDecompress(byte[] compressed)
    {
        byte[] raw = ZlibDecompressPooled(compressed, compressed.Length, out int rawLength);
        try
        {
            return raw.AsSpan(0, rawLength).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(raw);
        }
    }

    /// <summary>Inflates the first <paramref name="length"/> bytes of
    /// <paramref name="compressed"/> into a buffer rented from <see cref="ArrayPool{T}.Shared"/>,
    /// which the caller returns. The first <paramref name="rawLength"/> bytes of it are the
    /// data. A stream that stops early is not an error here: it gives the bytes before the
    /// break, so a caller that knows the expected length must check it.</summary>
    private static byte[] ZlibDecompressPooled(byte[] compressed, int length, out int rawLength)
    {
        using var input = new MemoryStream(compressed, 0, length, writable: false);
        using var z = new ZLibStream(input, CompressionMode.Decompress);
        byte[] output = ArrayPool<byte>.Shared.Rent((int)Math.Clamp(4L * length, 4096, 1 << 30));
        int total = 0;
        try
        {
            while (true)
            {
                if (total == output.Length)
                {
                    if (output.Length >= Array.MaxLength)
                        throw new InvalidDataException("A compressed binary data array is too large to read into memory.");
                    byte[] bigger = ArrayPool<byte>.Shared.Rent((int)Math.Min(2L * output.Length, Array.MaxLength));
                    Buffer.BlockCopy(output, 0, bigger, 0, total);
                    ArrayPool<byte>.Shared.Return(output);
                    output = bigger;
                }
                int n = ReadZlib(z, output.AsSpan(total));
                if (n == 0)
                    break;
                total += n;
            }
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(output);
            throw;
        }
        rawLength = total;
        return output;
    }

    /// <summary>Reads from <paramref name="z"/>, reporting damaged data as an
    /// <see cref="InvalidDataException"/> that says so. ZLibStream itself throws
    /// an <see cref="IOException"/> for some damage (a header asking for a preset dictionary),
    /// and for the rest a message about archive entries. The streams read here are in memory,
    /// so an IOException can only be about the data.</summary>
    private static int ReadZlib(ZLibStream z, Span<byte> buffer)
    {
        try
        {
            return z.Read(buffer);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            throw new InvalidDataException("A zlib-compressed binary data array is damaged and cannot be decompressed.", ex);
        }
    }

    // ---------- base64 from char span ----------

    private static int MaxBase64DecodedLength(int chars) => (int)((long)chars * 3 / 4) + 4;

    private static byte[] FromBase64(ReadOnlySpan<char> encoded)
    {
        // System.Convert doesn't expose a ReadOnlySpan<char> overload that allocates;
        // we use the TryFromBase64Chars API with a pooled buffer.
        int maxLen = MaxBase64DecodedLength(encoded.Length);
        byte[] rented = ArrayPool<byte>.Shared.Rent(maxLen);
        try
        {
            if (!Convert.TryFromBase64Chars(encoded, rented, out int written))
                throw new FormatException("Input is not valid base64.");
            byte[] result = new byte[written];
            Array.Copy(rented, result, written);
            return result;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }
}
