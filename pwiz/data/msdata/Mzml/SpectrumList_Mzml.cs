using System.IO;
using System.Xml;
using Pwiz.Data.MsData.Processing;
using Pwiz.Data.MsData.Spectra;

namespace Pwiz.Data.MsData.Mzml;

/// <summary>
/// Lazy <see cref="ISpectrumList"/> backed by an indexed mzML stream. cpp's
/// <c>SpectrumList_mzML</c> uses the same approach: parse <c>&lt;indexList&gt;</c>
/// once at construction to learn each spectrum's byte offset, then seek + parse
/// one <c>&lt;spectrum&gt;</c> element on demand. Only the spectrum being read is
/// in memory at any one time, which is the difference between handling a 20 GB
/// mzML and OOMing on a 200 MB one.
/// </summary>
/// <remarks>
/// Constructed by <c>MzmlReaderAdapter</c> (for plain mzML files) or
/// <c>MzMlbReaderAdapter</c> (for the mzML stream embedded in an mzMLb HDF5
/// container — same XML, same indexList footer, just sourced from a different
/// underlying stream). The shared <see cref="MzmlReader"/> instance must outlive
/// this list — it holds the document-level ref maps (param groups, instrument
/// configurations, data processings, source files, samples) that per-spectrum
/// parses resolve against, plus the optional
/// <see cref="MzmlReader.ExternalBinarySource"/> for mzMLb's HDF5-backed
/// binary arrays.
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores",
    Justification = "Matches cpp pwiz::msdata::SpectrumList_mzML class name; pwiz-sharp convention preserves cpp class names verbatim.")]
public sealed class SpectrumList_Mzml : SpectrumListBase
{
    private readonly System.Func<Stream> _openStream;
    private readonly System.IDisposable? _ownedResource;
    private readonly MzmlReader _context;
    private readonly long[] _offsets;
    private readonly string[] _ids;
    private SpectrumIdentity[]? _identities;
    private System.Collections.Generic.Dictionary<string, int>? _idMap;
    private readonly DataProcessing? _dp;
    private readonly string _source;

    // Stream is created lazily on first read so an unused SpectrumList_Mzml doesn't
    // hold an OS / HDF5 file handle. A lock guards stream seeks across threads.
    private Stream? _stream;
    private readonly object _streamLock = new();
    private bool _disposed;

    // The window: the bytes of a run of consecutive <spectrum> elements, read from the file in
    // ONE forward read and parsed from memory.
    //
    // Every search engine, and Skyline's chromatogram extraction, walks the spectra in index
    // order asking for peaks. Served one spectrum at a time that is a seek plus a few small
    // reads per spectrum, which on a file that is not already in the operating system's cache
    // leaves the parse waiting for the disk. The index already says where each spectrum starts,
    // so when a caller is walking forward the list reads the next WindowSpectra spectra's bytes
    // at once, through a second handle opened for sequential access so the operating system
    // reads ahead while the window is being parsed.
    //
    // What happens to a loaded window depends on the thread count:
    //   * 1 (the default): each spectrum is parsed from the window when it is asked for. Only
    //     the window's bytes are held - the encoded XML, a few MB - never decoded spectra.
    //   * more than 1: the whole window is parsed and decoded on that many threads, one
    //     spectrum per work item, and the results are handed out from _batch. Each worker has
    //     its own XmlReader over its own slice; MzmlReader.ReadOneSpectrum is safe to call
    //     concurrently (see its remarks). A spectrum is keyed by its own index, so order needs
    //     nothing more.
    //
    // A caller that is not walking forward, or that wants metadata only (which reads just the
    // head of each spectrum), never touches the window and takes the original seek-and-parse
    // path. So does an mzMLb source, whose binary arrays come from HDF5 rather than the XML.
    //
    // A slice is trusted only as far as it parses. The index says where a spectrum starts, not
    // where it ends, so a slice ends where the next one starts; an index whose offsets are a
    // little off would leave a slice short where the seek-and-parse path, which reads on through
    // the stream, still works. Any failure parsing from the window is therefore retried on the
    // original path: if that succeeds the window is abandoned for this list, and if it fails
    // too, that is the exception the caller sees - the same one as before this existed.
    private readonly System.Func<Stream>? _openSequentialStream;
    private readonly long _endOfSpectrumList;
    private Stream? _windowStream;
    private byte[]? _window;
    private int _windowFirst;
    private int _windowCount;
    private readonly int[] _windowStarts = new int[WindowSpectra + 1];
    private bool _windowUnusable;

    private const int WindowSpectra = 64;
    // A window stops growing at this many bytes, and a single spectrum larger than this is read
    // on the original path. 64 spectra of centroided data are a few MB; this only bounds the
    // rare run of very large profile spectra.
    private const int MaxWindowBytes = 64 << 20;

    // Threads used to parse and decode a window, from ReaderConfig.MzmlDecodeThreads.
    private readonly int _decodeThreads;

    /// <summary>The thread count actually in effect, after clamping. Exposed so a test can
    /// prove the ReaderConfig value reached this far: comparing one-thread output against
    /// eight-thread output cannot tell a correctly wired setting apart from one that never
    /// arrived, since both would then read sequentially and agree.</summary>
    internal int DecodeThreadsInEffect => _decodeThreads;

    /// <summary>True once a window has been abandoned because a slice did not parse where the
    /// original path did. For tests.</summary>
    internal bool WindowUnusable => _windowUnusable;

    /// <summary>How many windows have been read from the file. For tests: proves a forward
    /// walk went through the window, and that another kind of read did not.</summary>
    internal int WindowsLoaded { get; private set; }

    // Spectra parsed ahead of the caller, when more than one thread is in use.
    private readonly System.Collections.Generic.Dictionary<int, Spectrum> _batch = new();

    // The index a forward-walking caller would ask for next; -1 until the first read.
    // The window only engages when the request matches, so a random-access caller pays
    // nothing beyond the original per-spectrum path.
    private int _nextSequential = -1;


    /// <summary>Constructs a lazy spectrum list backed by an arbitrary seekable stream.
    /// <paramref name="openStream"/> is invoked once on first access — for plain mzML
    /// it returns a new FileStream; for mzMLb it returns the mzML dataset stream from
    /// the HDF5 connection. <paramref name="ownedResource"/>, if non-null, is disposed
    /// alongside the spectrum list (used by mzMLb to keep the HDF5 connection alive
    /// for the list's lifetime). <paramref name="openSequentialStream"/> opens a second
    /// handle on the same bytes for the forward reads of a window; null uses
    /// <paramref name="openStream"/>'s for those too. <paramref name="endOfSpectrumList"/> is
    /// a byte offset at or after <c>&lt;/spectrumList&gt;</c>, which bounds the last
    /// spectrum's bytes; -1 when not known, and the last spectrum is then read on the
    /// original path.</summary>
    internal SpectrumList_Mzml(System.Func<Stream> openStream, System.IDisposable? ownedResource,
                                MzmlReader context, string[] ids, long[] offsets,
                                DataProcessing? dp, string source, int decodeThreads = 1,
                                System.Func<Stream>? openSequentialStream = null,
                                long endOfSpectrumList = -1)
    {
        _decodeThreads = System.Math.Max(1, System.Math.Min(decodeThreads, System.Environment.ProcessorCount));
        _openStream = openStream;
        _openSequentialStream = openSequentialStream;
        _endOfSpectrumList = endOfSpectrumList;
        _ownedResource = ownedResource;
        _context = context;
        _offsets = offsets;
        _ids = ids;
        _dp = dp;
        _source = source;
    }

    /// <summary>File-backed convenience overload used by <c>MzmlReaderAdapter</c>.</summary>
    internal SpectrumList_Mzml(string filename, MzmlReader context,
                                string[] ids, long[] offsets, DataProcessing? dp,
                                int decodeThreads = 1, long endOfSpectrumList = -1)
        : this(
              openStream: () => new FileStream(filename, FileMode.Open, FileAccess.Read, FileShare.Read,
                                                bufferSize: 1 << 16, FileOptions.RandomAccess),
              ownedResource: null,
              context: context, ids: ids, offsets: offsets, dp: dp, source: filename,
              decodeThreads: decodeThreads,
              // Each window is one large read into the list's own buffer, so FileStream's
              // buffer would only add a copy (bufferSize 0 turns it off). SequentialScan is
              // what lets the operating system read ahead of the parse; RandomAccess, right
              // for the handle above, turns that off.
              openSequentialStream: () => new FileStream(filename, FileMode.Open, FileAccess.Read, FileShare.Read,
                                                          bufferSize: 0, FileOptions.SequentialScan),
              endOfSpectrumList: endOfSpectrumList)
    { }

    /// <inheritdoc/>
    public override int Count => _offsets.Length;

    /// <inheritdoc/>
    public override DataProcessing? DataProcessing => _dp;

    /// <inheritdoc/>
    public override SpectrumIdentity SpectrumIdentity(int index)
    {
        if ((uint)index >= (uint)_offsets.Length)
            throw new System.ArgumentOutOfRangeException(nameof(index));
        // Identities array is materialized on first access. The construction cost is
        // ~250 ns/entry; up to a few-hundred-thousand-spectrum file it stays comfortably
        // under a tenth of a second amortized over a full enumeration.
        var ids = _identities;
        if (ids is null)
        {
            ids = new SpectrumIdentity[_ids.Length];
            for (int i = 0; i < _ids.Length; i++)
                ids[i] = new SpectrumIdentity { Id = _ids[i], Index = i };
            _identities = ids;
        }
        return ids[index];
    }

    /// <inheritdoc/>
    public override int Find(string id)
    {
        System.ArgumentNullException.ThrowIfNull(id);
        var map = _idMap;
        if (map is null)
        {
            map = new System.Collections.Generic.Dictionary<string, int>(_ids.Length, System.StringComparer.Ordinal);
            for (int i = 0; i < _ids.Length; i++) map[_ids[i]] = i;
            _idMap = map;
        }
        return map.TryGetValue(id, out int idx) ? idx : _offsets.Length;
    }

    /// <inheritdoc/>
    public override Spectrum GetSpectrum(int index, bool getBinaryData = false)
    {
        if ((uint)index >= (uint)_offsets.Length)
            throw new System.ArgumentOutOfRangeException(nameof(index));

        lock (_streamLock)
        {
            System.ObjectDisposedException.ThrowIf(_disposed, this);

            // The window is for callers that want peaks. A metadata-only read takes the head
            // of each spectrum and skips its binary arrays, which the original path does
            // with far less I/O than reading every byte. mzMLb keeps its arrays in HDF5.
            Spectrum? spectrum = null;
            if (getBinaryData && !_windowUnusable && _context.ExternalBinarySource is null)
            {
                bool forward = index == _nextSequential || _nextSequential < 0;
                spectrum = _decodeThreads > 1
                    ? TakeFromBatch(index, forward)
                    : ReadFromWindow(index, forward);
            }

            _nextSequential = index + 1;
            spectrum ??= ReadOne(index, getBinaryData);
            // Applied here, once per spectrum served, rather than inside ReadOne where cpp's
            // single equivalent call sits, so that a spectrum from the window gets it too.
            EnsureMzAscending(spectrum);
            return spectrum;
        }
    }

    /// <summary>The spectrum from the batch parsed ahead, filling the batch from a new window
    /// when a forward walk has run past it. Null when the window cannot serve this index.
    /// Caller holds <see cref="_streamLock"/>.</summary>
    private Spectrum? TakeFromBatch(int index, bool forward)
    {
        if (_batch.Remove(index, out var cached))
            return cached;

        // Only read ahead when the caller is actually walking forward. Filters that read
        // backward (SpectrumList_PrecursorRefine), by permutation (SpectrumListSorter) or
        // scattered across the run (SpectrumListScanSummer) would otherwise read, parse and
        // decode a fresh window for every single spectrum served.
        if (!forward || !LoadWindow(index))
            return null;

        _batch.Clear();
        int first = _windowFirst;
        int count = _windowCount;
        var parsed = new Spectrum?[count];
        System.Threading.Tasks.Parallel.For(0, count,
            new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = _decodeThreads },
            k =>
            {
                // A slice that does not parse is left out, not allowed to fail the window:
                // the spectra around a broken one are good, and which exception the broken
                // one deserves is decided below, on the original path, when it is asked for.
                try { parsed[k] = ParseFromWindow(first + k); }
                catch (System.Exception ex) when (IsParseFailure(ex)) { }
            });
        // The parsed spectra now hold everything; the bytes are not needed again.
        _windowCount = 0;

        for (int k = 0; k < count; k++)
        {
            if (parsed[k] is { } spectrum && first + k != index)
                _batch[first + k] = spectrum;
        }
        // A spectrum left out above is asked for later as the first of a window of its own,
        // and lands here.
        return parsed[0] ?? ReadAfterWindowFailure(index);
    }

    /// <summary>Reads on the original path a spectrum whose slice of the window did not
    /// parse. If this throws, the spectrum is broken and that is the caller's exception - the
    /// one a sequential read always threw. If it reads, the index and the slices disagree, and
    /// the window is not used again for this list. Caller holds <see cref="_streamLock"/>.</summary>
    private Spectrum ReadAfterWindowFailure(int index)
    {
        var spectrum = ReadOne(index, getBinaryData: true);
        _windowUnusable = true;
        _windowCount = 0;
        _batch.Clear();
        return spectrum;
    }

    private static bool IsParseFailure(System.Exception ex) =>
        ex is XmlException or InvalidDataException or System.FormatException;

    /// <summary>The spectrum parsed from the window's bytes, loading a new window when a
    /// forward walk has run past the current one. Null when the window cannot serve this
    /// index. Caller holds <see cref="_streamLock"/>.</summary>
    private Spectrum? ReadFromWindow(int index, bool forward)
    {
        bool inWindow = index >= _windowFirst && index < _windowFirst + _windowCount;
        if (!inWindow && (!forward || !LoadWindow(index)))
            return null;

        try
        {
            return ParseFromWindow(index);
        }
        catch (System.Exception ex) when (IsParseFailure(ex))
        {
            return ReadAfterWindowFailure(index);
        }
    }

    /// <summary>Reads the bytes of the spectra from <paramref name="first"/> on - up to
    /// <see cref="WindowSpectra"/> of them and <see cref="MaxWindowBytes"/> - in one read.
    /// False, with no window, when the index cannot give a usable byte range starting there.
    /// Caller holds <see cref="_streamLock"/>.</summary>
    private bool LoadWindow(int first)
    {
        _windowCount = 0;
        long start = _offsets[first];
        long end = start;
        int count = 0;
        while (count < WindowSpectra && first + count < _offsets.Length)
        {
            int i = first + count;
            // A spectrum's bytes run to where the next one starts, and the last one's to the
            // end of the list. Offsets that do not ascend cannot be read as one range.
            long next = i + 1 < _offsets.Length ? _offsets[i + 1] : _endOfSpectrumList;
            if (next <= end || next - start > MaxWindowBytes)
                break;
            _windowStarts[count] = (int)(end - start);
            end = next;
            count++;
        }
        if (count == 0)
            return false;
        _windowStarts[count] = (int)(end - start);

        int length = (int)(end - start);
        if (_window is null || _window.Length < length)
            _window = new byte[System.Math.Min(MaxWindowBytes, System.Math.Max(length, 2 * (_window?.Length ?? 0)))];

        _windowStream ??= _openSequentialStream?.Invoke() ?? (_stream ??= _openStream());
        _windowStream.Position = start;
        if (_windowStream.ReadAtLeast(_window, length, throwOnEndOfStream: false) < length)
            return false;

        _windowFirst = first;
        _windowCount = count;
        WindowsLoaded++;
        return true;
    }

    /// <summary>Parses one spectrum from its slice of the window. Reads only the window and
    /// the index, so several threads may call it at once while the caller holds
    /// <see cref="_streamLock"/>.</summary>
    private Spectrum ParseFromWindow(int index)
    {
        int k = index - _windowFirst;
        using var slice = new MemoryStream(_window!, _windowStarts[k], _windowStarts[k + 1] - _windowStarts[k], writable: false);
        return ParseSpectrum(slice, index, getBinaryData: true);
    }

    /// <summary>The original single-spectrum read. Caller holds <see cref="_streamLock"/>.</summary>
    private Spectrum ReadOne(int index, bool getBinaryData)
    {
        _stream ??= _openStream();
        _stream.Position = _offsets[index];
        return ParseSpectrum(_stream, index, getBinaryData);
    }

    /// <summary>Parses the <c>&lt;spectrum&gt;</c> element that <paramref name="stream"/> is
    /// positioned at.</summary>
    private Spectrum ParseSpectrum(Stream stream, int index, bool getBinaryData)
    {
        // Fragment conformance lets XmlReader start mid-document on the next
        // <spectrum> element; CloseInput=false keeps our underlying stream alive
        // across calls. The reader is short-lived (one spectrum) — the cost
        // of recreating it is negligible vs the seek + parse work.
        var settings = new XmlReaderSettings
        {
            IgnoreWhitespace = true,
            CloseInput = false,
            ConformanceLevel = ConformanceLevel.Fragment,
        };
        using var xr = XmlReader.Create(stream, settings);
        if (!xr.ReadToFollowing("spectrum"))
            throw new InvalidDataException($"No <spectrum> element at offset {_offsets[index]} in {_source}");

        var spec = _context.ReadOneSpectrum(xr, getBinaryData);
        // Belt-and-suspenders: index/id may diverge from the spectrum's own
        // attributes if the indexList was edited; normalize to our identity.
        spec.Index = index;
        spec.Id = _ids[index];
        return spec;
    }

    /// <inheritdoc/>
    protected override void DisposeCore()
    {
        lock (_streamLock)
        {
            if (_disposed) return;
            _disposed = true;
            // A batch of profile MS1 spectra is gigabytes; without this they stay reachable
            // from a disposed list for as long as anything holds a reference to it.
            _batch.Clear();
            _window = null;
            _windowCount = 0;
            if (!ReferenceEquals(_windowStream, _stream))
                _windowStream?.Dispose();
            _windowStream = null;
            _stream?.Dispose();
            _stream = null;
            _ownedResource?.Dispose();
        }
    }
}
