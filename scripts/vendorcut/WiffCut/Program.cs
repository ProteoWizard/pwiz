// Cuts a Sciex .wiff2 (an encrypted SQLite database) and its .wiff.scan down to a range of cycles,
// for test fixtures. See ../README.md.
//
//   WiffCut cut <in.wiff2> <out.wiff2> <firstCycle> <cycleCount>   also writes <out>.wiff.scan
//   WiffCut hashes <in.wiff2>     checks the database's scan sizes and hashes against .wiff.scan
//   WiffCut decrypt <in.wiff2> <out.sqlite>
//   WiffCut encrypt <in.sqlite> <out.wiff2>
//
// The database is decrypted and re-encrypted by Sciex's own SEE-capable System.Data.SQLite, with
// the password the SDK builds for itself at run time. The password is never printed or stored.
// The SDK comes from --sdk <dir>, WIFFCUT_SDK_DIR, or the newest ProteoWizard vendor SDK cache
// (%LOCALAPPDATA%\ProteoWizard\vendor\ABI-*): a folder holding SCIEX.Apis.Data.v1.dll and
// SQLite.Interop.dll.
using System.Buffers.Binary;
using System.Data.Common;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;

var argList = args.ToList();
string? sdkArg = null;
int sdkIndex = argList.IndexOf("--sdk");
if (sdkIndex >= 0 && sdkIndex + 1 < argList.Count)
{
    sdkArg = argList[sdkIndex + 1];
    argList.RemoveRange(sdkIndex, 2);
}
int minIntensity = 0;
bool stripMethod = argList.Remove("--strip-method");
bool stripScanData = argList.Remove("--strip-scan-data");
int minIntensityIndex = argList.IndexOf("--min-intensity");
if (minIntensityIndex >= 0 && minIntensityIndex + 1 < argList.Count)
{
    minIntensity = int.Parse(argList[minIntensityIndex + 1]);
    argList.RemoveRange(minIntensityIndex, 2);
}

try
{
    var sdk = new SciexSdk(SciexSdk.FindDirectory(sdkArg));
    var cutter = new WiffCutter(sdk);
    return argList.ToArray() switch
    {
        ["cut", var input, var output, var first, var count] => cutter.Cut(input, output, int.Parse(first), int.Parse(count), minIntensity, stripMethod, stripScanData),
        ["hashes", var input] => cutter.CheckHashes(input),
        ["decrypt", var input, var output] => cutter.Rekey(input, output, decrypt: true),
        ["encrypt", var input, var output] => cutter.Rekey(input, output, decrypt: false),
        _ => Usage(),
    };
}
catch (Exception e) when (e is InvalidDataException or NotSupportedException or DirectoryNotFoundException)
{
    Console.Error.WriteLine($"error: {e.Message}");
    return 1;
}

static int Usage()
{
    Console.Error.WriteLine("""
        usage: WiffCut [--sdk <dir>] cut <in.wiff2> <out.wiff2> <firstCycle> <cycleCount> [--min-intensity <counts>] [--strip-method] [--strip-scan-data]
               WiffCut [--sdk <dir>] hashes <in.wiff2>
               WiffCut [--sdk <dir>] decrypt <in.wiff2> <out.sqlite>
               WiffCut [--sdk <dir>] encrypt <in.sqlite> <out.wiff2>
        """);
    return 2;
}

/// <summary>
/// The pieces of the SCIEX wiff2 SDK this tool uses, loaded at run time: the SmartAssembly bundle
/// inside SCIEX.Apis.Data.v1.dll holds Sciex's System.Data.SQLite and the class that builds the
/// SDK's connection strings, and SQLite.Interop.dll beside it is the SEE-capable native SQLite.
/// </summary>
internal sealed class SciexSdk
{
    private readonly Dictionary<string, byte[]> _bundle = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _directory;
    private readonly MethodInfo _buildConnectionString;
    private readonly Type _connectionType;

    public SciexSdk(string directory)
    {
        _directory = directory;
        // The native SQLite, loaded by full path first so that System.Data.SQLite's own
        // [DllImport("SQLite.Interop.dll")] binds to it, and its own preload (which looks beside
        // an assembly that here has no location) is skipped.
        NativeLibrary.Load(Path.Combine(directory, "SQLite.Interop.dll"));
        Environment.SetEnvironmentVariable("No_PreLoadSQLite", "1");

        var api = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(directory, "SCIEX.Apis.Data.v1.dll"));
        var unzip = api.GetType("SmartAssembly.Zip.SimpleZip")?.GetMethod("Unzip", BindingFlags.Public | BindingFlags.Static)
            ?? throw new NotSupportedException("SCIEX.Apis.Data.v1.dll has no SmartAssembly bundle");
        foreach (string resource in api.GetManifestResourceNames())
        {
            using var stream = api.GetManifestResourceStream(resource)!;
            using var raw = new MemoryStream();
            stream.CopyTo(raw);
            byte[]? unpacked;
            try
            {
                unpacked = (byte[]?)unzip.Invoke(null, [raw.ToArray()]);
            }
            catch (TargetInvocationException)
            {
                continue;
            }
            if (unpacked is not { Length: > 64 } || unpacked[0] != 'M' || unpacked[1] != 'Z')
                continue;
            using var pe = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(unpacked));
            if (!pe.HasMetadata)
                continue;
            var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
            if (metadata.IsAssembly)
                _bundle[metadata.GetString(metadata.GetAssemblyDefinition().Name)] = unpacked;
        }
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            if (name.Name is not null && _bundle.TryGetValue(name.Name, out var bytes))
                return context.LoadFromStream(new MemoryStream(bytes));
            string file = Path.Combine(_directory, name.Name + ".dll");
            return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
        };

        var sqlite = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("System.Data.SQLite"));
        _connectionType = sqlite.GetType("System.Data.SQLite.SQLiteConnection", throwOnError: true)!;
        var reader = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("Clearcore2.RFLight.SampleDataProvider"));
        _buildConnectionString = reader.GetType("Clearcore2.RFLight.SampleDataProvider.DbReader.PersistenceFactory", throwOnError: true)!
            .GetMethod("BuildConnectionString", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(string)])
            ?? throw new NotSupportedException("PersistenceFactory.BuildConnectionString(string) not found");
    }

    public static string FindDirectory(string? given)
    {
        given ??= Environment.GetEnvironmentVariable("WIFFCUT_SDK_DIR");
        if (given is not null)
            return IsSdk(given) ? Path.GetFullPath(given) : throw new DirectoryNotFoundException($"{given} has no SCIEX.Apis.Data.v1.dll and SQLite.Interop.dll");
        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProteoWizard", "vendor");
        return (Directory.Exists(cache) ? Directory.GetDirectories(cache, "ABI-*") : [])
            .Where(IsSdk)
            .OrderByDescending(Directory.GetLastWriteTimeUtc)
            .FirstOrDefault()
            ?? throw new DirectoryNotFoundException($"no SCIEX SDK in {cache}; build pwiz-sharp with vendor support, or pass --sdk <dir>");
    }

    private static bool IsSdk(string directory) =>
        File.Exists(Path.Combine(directory, "SCIEX.Apis.Data.v1.dll")) && File.Exists(Path.Combine(directory, "SQLite.Interop.dll"));

    /// <summary>The SDK's own connection string for <paramref name="path"/>, made writable.</summary>
    public DbConnectionStringBuilder EncryptedConnection(string path)
    {
        var builder = new DbConnectionStringBuilder { ConnectionString = (string)_buildConnectionString.Invoke(null, [path])! };
        builder["Read Only"] = "False";
        return builder;
    }

    /// <summary>The same connection with no password, for a plain (decrypted) database.</summary>
    public string PlainConnection(string path)
    {
        var builder = EncryptedConnection(path);
        builder.Remove("Password");
        return builder.ConnectionString;
    }

    public DbConnection Open(string connectionString)
    {
        var connection = (DbConnection)Activator.CreateInstance(_connectionType, connectionString)!;
        connection.Open();
        return connection;
    }

    public void ChangePassword(DbConnection connection, string? password) =>
        _connectionType.GetMethod("ChangePassword", [typeof(string)])!.Invoke(connection, [password]);

    public void ClearAllPools() =>
        _connectionType.GetMethod("ClearAllPools", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
}

internal sealed class WiffCutter(SciexSdk sdk)
{
    // .wiff.scan begins with a 20-byte file header (format version, file length at byte 4) and the
    // sample's 24-byte header (0x11111111 at byte 20, payload length at byte 32); scanItems.offset
    // counts from the end of the two.
    private const int ScanHeaderLength = 44;

    public int Rekey(string input, string output, bool decrypt)
    {
        input = Path.GetFullPath(input);
        output = Path.GetFullPath(output);
        File.Copy(input, output, overwrite: true);
        var encrypted = sdk.EncryptedConnection(output);
        using (var connection = sdk.Open(decrypt ? encrypted.ConnectionString : sdk.PlainConnection(output)))
        {
            string? check = Scalar<string>(connection, "PRAGMA quick_check");
            if (check != "ok")
                throw new InvalidDataException($"quick_check on {input}: {check}");
            sdk.ChangePassword(connection, decrypt ? null : (string)encrypted["Password"]);
        }
        sdk.ClearAllPools();
        Console.WriteLine($"{(decrypt ? "decrypted" : "encrypted")} {input} -> {output}");
        return 0;
    }

    public int CheckHashes(string wiff2)
    {
        string plain = Path.Combine(Path.GetTempPath(), $"wiffcut-{Guid.NewGuid():N}.sqlite");
        Rekey(wiff2, plain, decrypt: true);
        try
        {
            string json;
            long size;
            using (var connection = sdk.Open(sdk.PlainConnection(plain)))
            {
                json = Scalar<string>(connection, "select scan_hash from header")!;
                size = Scalar<long>(connection, "select scan_size from header");
            }
            sdk.ClearAllPools();
            using var stream = File.OpenRead(Path.ChangeExtension(wiff2, ".wiff.scan"));
            bool ok = size == stream.Length;
            Console.WriteLine($"scan_size {size}, file {stream.Length}: {(ok ? "ok" : "MISMATCH")}");
            foreach (var (hash, length, start) in ParseHashes(json))
            {
                string actual = Crc32C(stream, start, length);
                Console.WriteLine($"  [{start}, +{length}) stored {hash} actual {actual}{(actual == hash ? "" : "  MISMATCH")}");
                ok &= actual == hash;
            }
            return ok ? 0 : 1;
        }
        finally
        {
            File.Delete(plain);
        }
    }

    /// <summary>
    /// Keeps cycles [<paramref name="firstCycle"/>, <paramref name="firstCycle"/> +
    /// <paramref name="cycleCount"/>): their scanItems rows, renumbered to start at cycle 0 and
    /// scan 0, and the .wiff.scan bytes they point at, with every size, hash and end marker that
    /// describes the run made to match. Retention times are kept as acquired. With
    /// <paramref name="minIntensity"/> above 0, each TOF scan keeps only the points at or above it
    /// (see <see cref="TofScanFilter"/>), and its size, offset, TIC and base peak follow.
    /// </summary>
    public int Cut(string input, string output, int firstCycle, int cycleCount, int minIntensity = 0, bool stripMethod = false, bool stripScanData = false)
    {
        input = Path.GetFullPath(input);
        output = Path.GetFullPath(output);
        string plain = output + ".plain.sqlite";
        Rekey(input, plain, decrypt: true);
        int endCycle = firstCycle + cycleCount;

        long payloadStart, payloadEnd;
        string oldHashes;
        using (var connection = sdk.Open(sdk.PlainConnection(plain)))
        {
            if (Scalar<long>(connection, "select count(*) from sample") != 1)
                throw new NotSupportedException("only single-sample files can be cut");
            if (Scalar<long>(connection, "select sample_scan_offset from sample") != 20)
                throw new NotSupportedException("unexpected sample_scan_offset");
            long firstScan = Scalar<long>(connection, "select min(scanIndex) from scanItems where cycleIndex >= @p0 and cycleIndex < @p1", firstCycle, endCycle);
            long lastScan = Scalar<long>(connection, "select max(scanIndex) from scanItems where cycleIndex >= @p0 and cycleIndex < @p1", firstCycle, endCycle);
            payloadStart = Scalar<long>(connection, "select min(offset) from scanItems where cycleIndex >= @p0 and cycleIndex < @p1", firstCycle, endCycle);
            payloadEnd = Scalar<long>(connection, "select max(offset + size) from scanItems where cycleIndex >= @p0 and cycleIndex < @p1", firstCycle, endCycle);
            // The kept scans must be exactly the scans stored between payloadStart and payloadEnd,
            // so one contiguous stretch of .wiff.scan holds them all and nothing else.
            long kept = Scalar<long>(connection, "select count(*) from scanItems where cycleIndex >= @p0 and cycleIndex < @p1", firstCycle, endCycle);
            long misplaced = Scalar<long>(connection,
                "select count(*) from scanItems where (cycleIndex >= @p0 and cycleIndex < @p1) <> (scanIndex between @p2 and @p3) " +
                "or ((cycleIndex >= @p0 and cycleIndex < @p1) and (offset < @p4 or offset + size > @p5)) " +
                "or (not (cycleIndex >= @p0 and cycleIndex < @p1) and offset < @p5 and offset + size > @p4)",
                firstCycle, endCycle, firstScan, lastScan, payloadStart, payloadEnd);
            if (kept == 0 || misplaced != 0 || kept != lastScan - firstScan + 1)
                throw new InvalidDataException($"cycles {firstCycle}-{endCycle - 1} are not one contiguous run of scans ({kept} kept, {misplaced} misplaced)");
            oldHashes = Scalar<string>(connection, "select scan_hash from header")!;

            using var transaction = connection.BeginTransaction();
            long deleted = Execute(connection, "delete from scanItems where cycleIndex < @p0 or cycleIndex >= @p1", firstCycle, endCycle);
            // Two steps, so no renumbered key ever collides with one not yet renumbered.
            Execute(connection, "update scanItems set scanIndex = scanIndex - @p0 + 1000000000", firstScan);
            Execute(connection, "update scanItems set scanIndex = scanIndex - 1000000000, cycleIndex = cycleIndex - @p0, offset = offset - @p1", firstCycle, payloadStart);
            Execute(connection, "update sample set end_scan_index = @p0", lastScan - firstScan);
            if (stripMethod)
                MethodStripper.StripExperimentParameters(connection);
            // Each scan's scanItem_Data (~94 bytes): nothing read back from data needs it.
            if (stripScanData)
                Console.WriteLine($"scan data cleared: {Execute(connection, "update scanItems set scanItem_Data = NULL")}");
            Execute(connection,
                "update experimentRunInfo set " +
                "start_cycle = (select min(cycleIndex) from scanItems s where s.experiment_index = experimentRunInfo.experiment_id), " +
                "stop_cycle = (select max(cycleIndex) from scanItems s where s.experiment_index = experimentRunInfo.experiment_id), " +
                "startTime = (select min(retentionTime) from scanItems s where s.experiment_index = experimentRunInfo.experiment_id), " +
                "stopTime = (select max(retentionTime) from scanItems s where s.experiment_index = experimentRunInfo.experiment_id)");
            transaction.Commit();
            Console.WriteLine($"kept cycles {firstCycle}-{endCycle - 1}: {kept} scans, {payloadEnd - payloadStart} payload bytes; deleted {deleted} scans");
        }
        sdk.ClearAllPools();

        string outScan = Path.ChangeExtension(output, ".wiff.scan");
        long payloadLength = payloadEnd - payloadStart;
        long fileLength;
        using (var source = File.OpenRead(Path.ChangeExtension(input, ".wiff.scan")))
        using (var target = new FileStream(outScan, FileMode.Create, FileAccess.ReadWrite))
        {
            var header = new byte[ScanHeaderLength];
            source.ReadExactly(header);
            if (BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(4)) != source.Length ||
                BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(20)) != 0x11111111 ||
                BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(32)) != source.Length - ScanHeaderLength)
                throw new InvalidDataException("unexpected .wiff.scan header layout");
            target.Write(header); // sizes rewritten below, once the payload length is known
            if (minIntensity > 0)
                payloadLength = WriteFilteredScans(plain, source, target, payloadStart, minIntensity);
            else
                CopyBytes(source, ScanHeaderLength + payloadStart, target, payloadLength);
            fileLength = ScanHeaderLength + payloadLength;
            BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(4), fileLength);
            BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(32), payloadLength);
            target.Position = 0;
            target.Write(header);
            target.Flush();

            // The original's hash regions, with the payload region resized.
            var hashes = ParseHashes(oldHashes)
                .Select(h => h.Start == ScanHeaderLength ? (h.Hash, Length: payloadLength, h.Start) : h)
                .Select(h => (Hash: Crc32C(target, h.Start, h.Length), h.Length, h.Start))
                .ToList();
            using var connection = sdk.Open(sdk.PlainConnection(plain));
            Execute(connection, "update header set scan_size = @p0, scan_hash = @p1", fileLength, FormatHashes(hashes));
            Execute(connection, "vacuum");
        }
        sdk.ClearAllPools();

        Rekey(plain, output, decrypt: false);
        File.Delete(plain);
        Console.WriteLine($"wrote {output} ({new FileInfo(output).Length:N0} bytes) and {outScan} ({fileLength:N0} bytes)");
        return 0;
    }

    private static void CopyBytes(Stream source, long position, Stream target, long length)
    {
        source.Position = position;
        var buffer = new byte[1 << 20];
        for (long left = length; left > 0;)
        {
            int n = source.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
            if (n == 0)
                throw new EndOfStreamException();
            target.Write(buffer, 0, n);
            left -= n;
        }
    }

    /// <summary>
    /// Writes the kept scans (already renumbered in <paramref name="plain"/>, offsets relative to
    /// <paramref name="payloadStart"/> in the source) one at a time through
    /// <see cref="TofScanFilter"/>, back to back from the target's current position, and points
    /// each scanItems row at its new bytes. Returns the payload length.
    /// </summary>
    private long WriteFilteredScans(string plain, Stream source, Stream target, long payloadStart, int minIntensity)
    {
        var scans = new List<(long ScanIndex, long Offset, int Size)>();
        using (var connection = sdk.Open(sdk.PlainConnection(plain)))
        {
            using var command = Command(connection, "select scanIndex, offset, size from scanItems order by scanIndex", []);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                scans.Add((reader.GetInt64(0), reader.GetInt64(1), reader.GetInt32(2)));
        }
        var updates = new List<(long ScanIndex, long Offset, int Size, double Tic, double Bpc)>(scans.Count);
        long written = 0, pointsBefore = 0, pointsAfter = 0;
        foreach (var (scanIndex, offset, size) in scans)
        {
            var record = new byte[size];
            source.Position = ScanHeaderLength + payloadStart + offset;
            source.ReadExactly(record);
            var (filtered, tic, bpc, before, after) = TofScanFilter.Filter(record, minIntensity);
            target.Write(filtered);
            // NaN: the scan lost nothing, so its stored TIC and base peak still hold (the SDK's
            // TIC is not exactly the sum of the stored values).
            updates.Add((scanIndex, written, filtered.Length, after == before ? double.NaN : tic, after == before ? double.NaN : bpc));
            written += filtered.Length;
            pointsBefore += before;
            pointsAfter += after;
        }
        using (var connection = sdk.Open(sdk.PlainConnection(plain)))
        {
            using var transaction = connection.BeginTransaction();
            foreach (var u in updates)
            {
                if (double.IsNaN(u.Tic))
                    Execute(connection, "update scanItems set offset = @p1, size = @p2 where scanIndex = @p0", u.ScanIndex, u.Offset, u.Size);
                else
                    Execute(connection, "update scanItems set offset = @p1, size = @p2, tic = @p3, bpc = @p4 where scanIndex = @p0",
                        u.ScanIndex, u.Offset, u.Size, u.Tic, u.Bpc);
            }
            transaction.Commit();
        }
        sdk.ClearAllPools();
        Console.WriteLine($"kept points >= {minIntensity}: {pointsAfter:N0} of {pointsBefore:N0}; payload {written:N0} bytes");
        return written;
    }

    private static T? Scalar<T>(DbConnection connection, string sql, params object[] args)
    {
        using var command = Command(connection, sql, args);
        object? value = command.ExecuteScalar();
        return value is null or DBNull ? default : (T)Convert.ChangeType(value, typeof(T));
    }

    private static long Execute(DbConnection connection, string sql, params object[] args)
    {
        using var command = Command(connection, sql, args);
        return command.ExecuteNonQuery();
    }

    private static DbCommand Command(DbConnection connection, string sql, object[] args)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        for (int i = 0; i < args.Length; i++)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = $"@p{i}";
            parameter.Value = args[i];
            command.Parameters.Add(parameter);
        }
        return command;
    }

    // header.scan_hash: [{"Hash":"<hex of the CRC32C's little-endian bytes>","Length":n,"Start":s}, ...]
    private static List<(string Hash, long Length, long Start)> ParseHashes(string json) =>
        JsonDocument.Parse(json).RootElement.EnumerateArray()
            .Select(e => (e.GetProperty("Hash").GetString()!, e.GetProperty("Length").GetInt64(), e.GetProperty("Start").GetInt64()))
            .ToList();

    private static string FormatHashes(IEnumerable<(string Hash, long Length, long Start)> hashes) =>
        "[" + string.Join(",", hashes.Select(h => $"{{\"Hash\":\"{h.Hash}\",\"Length\":{h.Length},\"Start\":{h.Start}}}")) + "]";

    // Standard CRC32C (Castagnoli, reflected, pre- and post-inverted): what the SDK's
    // CRC32CHashAlgorithm computes from an initial checksum of 0.
    private static string Crc32C(Stream stream, long start, long length)
    {
        uint crc = ~0u;
        var buffer = new byte[1 << 20];
        stream.Seek(start, SeekOrigin.Begin);
        for (long left = length; left > 0;)
        {
            int n = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
            if (n == 0)
                throw new EndOfStreamException();
            int i = 0;
            for (; i + 8 <= n; i += 8)
                crc = BitOperations.Crc32C(crc, BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(i)));
            for (; i < n; i++)
                crc = BitOperations.Crc32C(crc, buffer[i]);
            left -= n;
        }
        return Convert.ToHexString(BitConverter.GetBytes(~crc));
    }
}

/// <summary>
/// Drops the low points of one .wiff.scan TOF scan record (format 2100 and up). A record is a
/// protobuf ScanFileRecordHeader with a base-128 length prefix - field 1 the scan's TOF
/// calibration, field 2 a seek index of (time bin, offset into the stream) - then the compressed
/// stream the SDK's DecompressionAlgorithmTof reads: an optional fixed-bin marker (FF FF FF FF and
/// the starting time bin), then one entry per time bin step, each a value or, with the high bit
/// set, a run of empty steps (0-123 inline; 124, 125, 126 for a 1, 2 or 4 byte number after it),
/// ended by FF and padded to a multiple of 4 bytes. Values below the threshold become empty steps
/// (except the scan's base peak, kept so that no scan becomes empty),
/// neighbouring runs merge, and the seek index is left out (its offsets point into the old
/// stream; without it the SDK decodes the scan from the start).
/// </summary>
internal static class TofScanFilter
{
    public static (byte[] Record, double Tic, double Bpc, int PointsBefore, int PointsAfter) Filter(byte[] record, int minIntensity)
    {
        int pos = 0;
        int headerLength = checked((int)ReadVarint(record, ref pos));
        var header = record.AsSpan(pos, headerLength);
        var stream = record.AsSpan(pos + headerLength);

        var newHeader = new MemoryStream();
        for (int h = 0; h < header.Length;)
        {
            int start = h;
            ulong tag = ReadVarint(header, ref h);
            switch ((int)(tag & 7))
            {
                case 0: ReadVarint(header, ref h); break;
                case 1: h += 8; break;
                case 2:
                    int length = checked((int)ReadVarint(header, ref h));
                    h += length;
                    break;
                case 5: h += 4; break;
                default: throw new InvalidDataException($"unexpected protobuf wire type {tag & 7} in a scan header");
            }
            if (tag >> 3 != 2)
                newHeader.Write(header[start..h]);
        }

        var newStream = new MemoryStream(stream.Length);
        int j = 0;
        if (stream.Length >= 8 && stream[..4].SequenceEqual(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }))
        {
            newStream.Write(stream[..8]);
            j = 8;
        }
        // Decode every entry first: a scan's base peak is kept whatever the threshold, so that no
        // scan ends up empty and drops out of its cycle (a real sweep has every bin every cycle).
        var entries = new List<(bool Run, uint N)>();
        bool stopped = false;
        int basePeak = -1;
        while (j < stream.Length)
        {
            byte b = stream[j++];
            if (b == 0xFF)
            {
                stopped = true;
                break;
            }
            int code = b & 0x7F;
            uint n;
            switch (code)
            {
                case <= 123: n = (uint)code; break;
                case 124: n = stream[j]; j += 1; break;
                case 125: n = BinaryPrimitives.ReadUInt16LittleEndian(stream[j..]); j += 2; break;
                case 126: n = BinaryPrimitives.ReadUInt32LittleEndian(stream[j..]); j += 4; break;
                default: throw new InvalidDataException($"unexpected TOF stream byte 0x{b:X2}");
            }
            bool isRun = (b & 0x80) != 0;
            if (!isRun && n != 0 && (basePeak < 0 || n > entries[basePeak].N))
                basePeak = entries.Count;
            entries.Add((isRun, n));
        }
        if (!stopped)
            throw new InvalidDataException("TOF stream without its stop marker");

        ulong run = 0;
        double tic = 0, bpc = 0;
        int before = 0, after = 0;
        for (int e = 0; e < entries.Count; e++)
        {
            var (isRun, n) = entries[e];
            if (isRun)
            {
                run += n;
                continue;
            }
            if (n != 0)
                before++;
            if (n == 0 || (n < minIntensity && e != basePeak))
            {
                run += 1;
                continue;
            }
            if (run > 0)
            {
                WriteNumber(newStream, run, zeroRun: true);
                run = 0;
            }
            WriteNumber(newStream, n, zeroRun: false);
            tic += n;
            bpc = Math.Max(bpc, n);
            after++;
        }
        newStream.WriteByte(0xFF);
        while (newStream.Length % 4 != 0)
            newStream.WriteByte(0);

        var result = new MemoryStream();
        WriteVarint(result, (ulong)newHeader.Length);
        newHeader.WriteTo(result);
        newStream.WriteTo(result);
        return (result.ToArray(), tic, bpc, before, after);
    }

    private static void WriteNumber(Stream s, ulong n, bool zeroRun)
    {
        byte flag = zeroRun ? (byte)0x80 : (byte)0;
        // A run too long for one entry (never seen in practice) is written as several.
        for (; n > uint.MaxValue; n -= uint.MaxValue)
            WriteNumber(s, uint.MaxValue, zeroRun);
        Span<byte> buffer = stackalloc byte[4];
        if (n <= 123)
            s.WriteByte((byte)(flag | n));
        else if (n <= byte.MaxValue)
        {
            s.WriteByte((byte)(flag | 124));
            s.WriteByte((byte)n);
        }
        else if (n <= ushort.MaxValue)
        {
            s.WriteByte((byte)(flag | 125));
            BinaryPrimitives.WriteUInt16LittleEndian(buffer, (ushort)n);
            s.Write(buffer[..2]);
        }
        else
        {
            s.WriteByte((byte)(flag | 126));
            BinaryPrimitives.WriteUInt32LittleEndian(buffer, (uint)n);
            s.Write(buffer);
        }
    }

    private static ulong ReadVarint(ReadOnlySpan<byte> bytes, ref int pos)
    {
        ulong value = 0;
        for (int shift = 0; ; shift += 7)
        {
            byte b = bytes[pos++];
            value |= (ulong)(b & 0x7F) << shift;
            if (b < 0x80)
                return value;
        }
    }

    private static void WriteVarint(Stream s, ulong value)
    {
        for (; value >= 0x80; value >>= 7)
            s.WriteByte((byte)(value | 0x80));
        s.WriteByte((byte)value);
    }
}

/// <summary>
/// Shrinks a .wiff2's per-experiment method records (experimentRunInfo.experimentRun_info: gzipped
/// JSON, ~21 KB each, a ZT Scan run storing 430 nearly identical copies): every top-level field
/// stays, and of the ~210 parameters only <see cref="Kept"/>, the ones pwiz reads (ZT Scan
/// detection: the scan group and CE ramp). The SDK serves polarity, mass ranges, precursors and
/// isolation windows from the database's own columns, and the rest is instrument tuning (ion
/// optics, detector and digitizer, Zeno timing, ECD/EAD, source and gases) and bookkeeping. The
/// saved acquisition methods (device_method) are emptied too. Check a stripped file's conversion
/// against an unstripped one before relying on it.
/// </summary>
internal static class MethodStripper
{
    private static readonly HashSet<string> Kept = new(StringComparer.Ordinal)
    {
        "ScanGroupName", "CERampStart", "CERampStop",
    };

    public static void StripExperimentParameters(DbConnection connection)
    {
        var rows = new List<(long Id, byte[] Blob)>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "select experimentRunInfo_id, experimentRun_info from experimentRunInfo";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                rows.Add((reader.GetInt64(0), (byte[])reader.GetValue(1)));
        }
        long before = 0, after = 0;
        int kept = 0, dropped = 0;
        var options = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        foreach (var (id, blob) in rows)
        {
            using var gunzip = new System.IO.Compression.GZipStream(new MemoryStream(blob), System.IO.Compression.CompressionMode.Decompress);
            var json = System.Text.Json.Nodes.JsonNode.Parse(gunzip)!.AsObject();
            if (json["Parameters"] is System.Text.Json.Nodes.JsonArray parameters)
            {
                for (int i = parameters.Count - 1; i >= 0; i--)
                {
                    if (parameters[i]?["Key"]?.GetValue<string>() is { } key && !Kept.Contains(key))
                    {
                        parameters.RemoveAt(i);
                        dropped++;
                    }
                    else
                        kept++;
                }
            }
            var packed = new MemoryStream();
            using (var gzip = new System.IO.Compression.GZipStream(packed, System.IO.Compression.CompressionLevel.SmallestSize, leaveOpen: true))
                gzip.Write(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString(options)));
            using var update = connection.CreateCommand();
            update.CommandText = "update experimentRunInfo set experimentRun_info = @blob where experimentRunInfo_id = @id";
            var blobParameter = update.CreateParameter();
            blobParameter.ParameterName = "@blob";
            blobParameter.Value = packed.ToArray();
            update.Parameters.Add(blobParameter);
            var idParameter = update.CreateParameter();
            idParameter.ParameterName = "@id";
            idParameter.Value = id;
            update.Parameters.Add(idParameter);
            update.ExecuteNonQuery();
            before += blob.Length;
            after += packed.Length;
        }
        Console.WriteLine($"method records: {rows.Count} experiments, {dropped:N0} parameters dropped, {kept:N0} kept; {before:N0} -> {after:N0} bytes");

        // The acquisition methods as the instrument software saved them (MS method XML, LC
        // method): the SDK builds the method parameters it serves from the experiment records
        // above, so nothing reads these back from data.
        using var clear = connection.CreateCommand();
        clear.CommandText = "update device_method set method_value = ''";
        Console.WriteLine($"device methods cleared: {clear.ExecuteNonQuery()}");
    }
}
