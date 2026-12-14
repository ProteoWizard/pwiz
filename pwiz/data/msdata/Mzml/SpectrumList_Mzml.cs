using System.IO;
using System.Threading;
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
    // so when a caller is walking forward the list reads the bytes of a run of spectra at once,
    // through a second handle opened for sequential access so the operating system reads ahead
    // while the window is being parsed.
    //
    // What happens to a window depends on the thread count:
    //   * 1 (the default): the list reads a window of up to WindowSpectra spectra and parses
    //     each one from it when it is asked for. Only the window's bytes are held - the encoded
    //     XML, a few MB - never decoded spectra.
    //   * more than 1: that many worker threads read and parse ahead of the caller (ParseAhead,
    //     below). Each worker in turn reads the next small window, then parses and decodes its
    //     spectra while the next worker reads the one after; the caller takes the windows in
    //     order. Each parse has its own XmlReader over its own slice;
    //     MzmlReader.ReadOneSpectrum is safe to call concurrently (see its remarks).
    //
    // A caller that is not walking forward, or that wants metadata only (which reads just the
    // head of each spectrum), never touches a window and takes the original seek-and-parse
    // path. So does an mzMLb source, whose binary arrays come from HDF5 rather than the XML.
    //
    // A slice is trusted only as far as it parses. The index says where a spectrum starts, not
    // where it ends, so a slice ends where the next one starts; an index whose offsets are a
    // little off would leave a slice short where the seek-and-parse path, which reads on through
    // the stream, still works. Any failure parsing from a window is therefore retried on the
    // original path: if that succeeds windows are abandoned for this list, and if it fails
    // too, that is the exception the caller sees - the same one as before this existed.
    private readonly System.Func<Stream>? _openSequentialStream;
    private readonly long _endOfSpectrumList;
    private Stream? _windowStream;
    private byte[]? _window;
    private int _windowFirst;
    private int _windowCount;
    private readonly int[] _windowStarts = new int[WindowSpectra + 1];
    private bool _windowUnusable;
    private int _windowsLoaded;

    private const int WindowSpectra = 64;
    // No window is larger than this, and a single spectrum larger than this is read on the
    // original path. 64 spectra of centroided data are a few MB; this only bounds the rare run
    // of very large profile spectra.
    private const int MaxWindowBytes = 64 << 20;

    // Threads that parse ahead of the caller, from ReaderConfig.MzmlDecodeThreads; 1 for none.
    // Below 1 on the way in stands for ReaderConfig.DefaultMzmlDecodeThreads.
    private readonly int _decodeThreads;

    /// <summary>The thread count actually in effect, after clamping. Exposed so a test can
    /// prove the ReaderConfig value reached this far: comparing one-thread output against
    /// eight-thread output cannot tell a correctly wired setting apart from one that never
    /// arrived, since both would then read sequentially and agree.</summary>
    internal int DecodeThreadsInEffect => _decodeThreads;

    /// <summary>True once windows have been abandoned because a slice did not parse where the
    /// original path did. For tests.</summary>
    internal bool WindowUnusable => _windowUnusable;

    /// <summary>How many windows have been read from the file. For tests: proves a forward
    /// walk went through windows, and that another kind of read did not.</summary>
    internal int WindowsLoaded => Volatile.Read(ref _windowsLoaded);

    /// <summary>True while worker threads are parsing ahead. For tests.</summary>
    internal bool ParsingAhead => _ahead is { IsLive: true };

    // More than one thread: the workers, and the window the caller is currently being served
    // from. A slot is null once handed out (_batchTaken) or when its slice did not parse.
    private ParseAhead? _ahead;
    private Spectrum?[]? _batch;
    private int _batchFirst;
    private readonly bool[] _batchTaken = new bool[ParseAhead.SpectraPerWindow];

    // The index a caller walking forward through the peaks would ask for next (-1 until the
    // first such read), and how many reads in a row have gone forward from it. Reads without
    // binary data do not count either way: a caller that looks at each spectrum's metadata
    // before asking for its peaks is still walking forward. So is one that passes over a few
    // spectra it does not want - the MS1 scans, for a caller after MS2 peaks.
    private int _nextSequential = -1;
    private int _forwardRun;
    private const int MaxForwardSkip = 4;

    // A window is read on the second forward read in a row, and the workers start on the
    // third, so that a caller reading a spectrum here and there reads no more than it asks for.
    private const int ForwardRunToReadWindow = 2;
    private const int ForwardRunToParseAhead = 3;

    // Reads in a row that the workers could not serve. One read off the walk - a filter
    // looking back at an MS1 scan - is served on the original path and the workers carry on;
    // this many in a row and the caller has left the walk.
    private int _aheadMisses;
    private const int AheadMissesToStop = 4;

    // Times in a row the workers were started and could not produce their first window.
    private int _aheadFailedStarts;
    private const int AheadFailedStartsToGiveUp = 3;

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
        if (decodeThreads < 1)
            decodeThreads = Readers.ReaderConfig.DefaultMzmlDecodeThreads;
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
            if (getBinaryData)
            {
                bool forward = _nextSequential < 0 ||
                               (index >= _nextSequential && index - _nextSequential <= MaxForwardSkip);
                _forwardRun = forward ? _forwardRun + 1 : 0;
                _nextSequential = index + 1;
                if (!_windowUnusable && _context.ExternalBinarySource is null)
                {
                    // Parsing ahead needs a handle of its own: the workers read while the
                    // caller may be reading metadata through the other one.
                    spectrum = _decodeThreads > 1 && _openSequentialStream is not null
                        ? TakeAhead(index, forward)
                        : ReadFromWindow(index, forward);
                }
            }

            spectrum ??= ReadOne(index, getBinaryData);
            // Applied here, once per spectrum served, rather than inside ReadOne where cpp's
            // single equivalent call sits, so that a spectrum from the window gets it too.
            EnsureMzAscending(spectrum);
            return spectrum;
        }
    }

    /// <summary>The spectrum from the windows the workers have parsed ahead, starting the
    /// workers when a forward walk is under way and stopping them when the caller leaves it.
    /// Null when this index is to be read on the original path. Caller holds
    /// <see cref="_streamLock"/>.</summary>
    private Spectrum? TakeAhead(int index, bool forward)
    {
        if (_batch is null || index < _batchFirst || index >= _batchFirst + _batch.Length)
        {
            // Not in the window being served. The workers have the windows that follow it, in
            // order; a request for anything behind them or far beyond them is off the walk
            // they were started for. One such read is served on the original path and the
            // workers carry on. Several in a row - filters that read backward
            // (SpectrumList_PrecursorRefine), by permutation (SpectrumListSorter) or scattered
            // across the run (SpectrumListScanSummer) - and the workers are stopped.
            if (_ahead is not null)
            {
                if (_ahead.TryTake(index, out var taken, out int takenFirst))
                {
                    _batch = taken;
                    _batchFirst = takenFirst;
                    _aheadMisses = 0;
                    _aheadFailedStarts = 0;
                    System.Array.Clear(_batchTaken);
                }
                else if (_ahead.IsLive && ++_aheadMisses < AheadMissesToStop)
                    return null;
                else
                    StopParsingAhead();
            }

            if (_ahead is null)
            {
                if (!forward || _forwardRun < ForwardRunToParseAhead)
                    return null;

                _windowStream ??= _openSequentialStream!();
                _ahead = new ParseAhead(this, _windowStream, index, _decodeThreads);
                if (!_ahead.TryTake(index, out _batch, out _batchFirst))
                {
                    // The workers could not produce the very window they were started on: the
                    // index gives no usable byte range here (a spectrum too large for a
                    // window, say), or the read failed. This spectrum goes to the original
                    // path, which reports a failed read, and the next forward read starts
                    // the workers again after it - unless it keeps happening.
                    StopParsingAhead();
                    if (++_aheadFailedStarts >= AheadFailedStartsToGiveUp)
                        _windowUnusable = true;
                    return null;
                }
                _aheadMisses = 0;
                _aheadFailedStarts = 0;
                System.Array.Clear(_batchTaken);
            }
            if (_batch is null || index < _batchFirst || index >= _batchFirst + _batch.Length)
                return null;
        }

        int k = index - _batchFirst;
        // A second read of a spectrum already handed out gets a fresh parse, as it always did.
        if (_batchTaken[k])
            return null;
        _batchTaken[k] = true;
        // The caller is on the walk: reads off it count only when they come in a row.
        _aheadMisses = 0;
        var spectrum = _batch![k];
        _batch[k] = null;
        // A slice that did not parse was left out by the worker rather than allowed to fail
        // its window: the spectra around a broken one are good, and which exception the
        // broken one deserves is decided on the original path.
        return spectrum ?? ReadAfterWindowFailure(index);
    }

    /// <summary>Stops the workers and waits for them. Caller holds
    /// <see cref="_streamLock"/>.</summary>
    private void StopParsingAhead()
    {
        _ahead?.Stop();
        _ahead = null;
        _batch = null;
        _aheadMisses = 0;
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
        StopParsingAhead();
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
        if (!inWindow && (!forward || _forwardRun < ForwardRunToReadWindow || !LoadWindow(index)))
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

    /// <summary>Reads the next window for the one-thread path. False, with no window, when
    /// the index cannot give a usable byte range starting at <paramref name="first"/>. Caller
    /// holds <see cref="_streamLock"/>.</summary>
    private bool LoadWindow(int first)
    {
        // No window while the read is under way: it overwrites the buffer and the starts, and
        // if it throws, the previous window must not be left describing the new bytes.
        _windowCount = 0;
        _windowStream ??= _openSequentialStream?.Invoke() ?? (_stream ??= _openStream());
        _windowCount = ReadWindow(_windowStream, first, WindowSpectra, MaxWindowBytes, ref _window, _windowStarts);
        _windowFirst = first;
        return _windowCount > 0;
    }

    /// <summary>Reads into <paramref name="buffer"/>, in one read, the bytes of the spectra
    /// from <paramref name="first"/> on: up to <paramref name="maxSpectra"/> of them, stopping
    /// early once they pass <paramref name="preferredBytes"/> (one spectrum is always taken if
    /// it is no larger than <see cref="MaxWindowBytes"/>). Spectrum <c>first + k</c> occupies
    /// <c>starts[k]..starts[k + 1]</c> of the buffer. Returns how many spectra were read; 0
    /// when the index cannot give a usable byte range starting there, or the stream ends
    /// short. Touches no state of the list but the read count, so a worker may call it.</summary>
    private int ReadWindow(Stream stream, int first, int maxSpectra, int preferredBytes,
                           ref byte[]? buffer, int[] starts)
    {
        long start = _offsets[first];
        long end = start;
        int count = 0;
        while (count < maxSpectra && first + count < _offsets.Length)
        {
            int i = first + count;
            // A spectrum's bytes run to where the next one starts, and the last one's to the
            // end of the list. Offsets that do not ascend cannot be read as one range.
            long next = i + 1 < _offsets.Length ? _offsets[i + 1] : _endOfSpectrumList;
            if (next <= end || next - start > MaxWindowBytes)
                break;
            if (count > 0 && next - start > preferredBytes)
                break;
            starts[count] = (int)(end - start);
            end = next;
            count++;
        }
        if (count == 0)
            return 0;
        starts[count] = (int)(end - start);

        int length = (int)(end - start);
        if (buffer is null || buffer.Length < length)
            buffer = new byte[System.Math.Min(MaxWindowBytes, System.Math.Max(length, 2 * (buffer?.Length ?? 0)))];

        stream.Position = start;
        // Exactly the window: handed the whole buffer, an unbuffered stream would fill it,
        // and the surplus would be read again for the next window.
        if (stream.ReadAtLeast(buffer.AsSpan(0, length), length, throwOnEndOfStream: false) < length)
            return 0;

        Interlocked.Increment(ref _windowsLoaded);
        return count;
    }

    /// <summary>Parses one spectrum from its slice of the one-thread window. Caller holds
    /// <see cref="_streamLock"/>.</summary>
    private Spectrum ParseFromWindow(int index)
    {
        int k = index - _windowFirst;
        return ParseSlice(_window!, _windowStarts[k], _windowStarts[k + 1] - _windowStarts[k], index);
    }

    /// <summary>Parses the spectrum whose bytes are the given slice. Reads only its arguments
    /// and the index, so workers may call it concurrently.</summary>
    private Spectrum ParseSlice(byte[] bytes, int offset, int length, int index)
    {
        using var slice = new MemoryStream(bytes, offset, length, writable: false);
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
            // The workers use the window stream, so they stop before it is disposed. Spectra
            // parsed ahead are released with them: a window of profile MS1 spectra is large,
            // and would otherwise stay reachable from a disposed list for as long as anything
            // holds a reference to it.
            StopParsingAhead();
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

    /// <summary>
    /// Worker threads that read and parse the spectra ahead of a caller walking forward.
    /// </summary>
    /// <remarks>
    /// <para>The unit of work is a small window: a worker takes the read lock, reads the bytes
    /// of the next <see cref="SpectraPerWindow"/> spectra into its own buffer, releases the lock
    /// and parses them, while the next worker reads the window after. Reads therefore happen
    /// one at a time and in file order - one forward pass over the file - and the parsing, which
    /// is nearly all of the work, runs on every worker at once. The caller takes the windows in
    /// index order from <see cref="TryTake"/>.</para>
    /// <para>The workers stay within <see cref="_maxAheadSpectra"/> spectra and
    /// <see cref="MaxAheadBytes"/> encoded bytes of the caller, so what is held is bounded
    /// however slowly the caller consumes. They are background threads, and they stop when the
    /// list stops them (the caller left the walk, or disposed the list), when they reach the
    /// end of the spectra, or when the caller has taken no window for <see cref="IdleExitMs"/> -
    /// so a list that is abandoned without being disposed does not keep threads. The list
    /// starts a new set if the caller then resumes.</para>
    /// </remarks>
    private sealed class ParseAhead
    {
        /// <summary>Spectra per worker window. Small, so that the spectra a worker has parsed
        /// are taken soon after and the caller's wait for the first window is short.</summary>
        public const int SpectraPerWindow = 16;
        private const int PreferredWindowBytes = 4 << 20;
        private const int MaxAheadBytes = 32 << 20;
        private const int IdleExitMs = 5000;

        private readonly SpectrumList_Mzml _list;
        private readonly Stream _stream;
        private readonly Thread[] _workers;
        private readonly int _maxAheadSpectra;

        // Held for the claim and read of one window, so that reads are serial and in order.
        private readonly object _readLock = new();

        // Guards everything below. Pulsed when a window is ready, taken, or the workers stop.
        private readonly object _gate = new();
        private readonly System.Collections.Generic.Dictionary<int, (Spectrum?[] Spectra, int Bytes)> _ready = new();
        private int _claimNext;     // first spectrum no worker has claimed
        private int _takeNext;      // first spectrum the caller has not taken
        private long _aheadBytes;   // encoded bytes claimed and not yet taken
        private int _liveWorkers;
        private bool _stop;
        private bool _idle;         // stopped because the caller went quiet; nothing is kept

        public ParseAhead(SpectrumList_Mzml list, Stream stream, int first, int threads)
        {
            _list = list;
            _stream = stream;
            _claimNext = _takeNext = first;
            _maxAheadSpectra = 2 * threads * SpectraPerWindow;
            _liveWorkers = threads;
            _workers = new Thread[threads];
            for (int i = 0; i < threads; i++)
            {
                _workers[i] = new Thread(Work) { IsBackground = true, Name = "mzML parse ahead " + i };
                _workers[i].Start();
            }
        }

        /// <summary>False once every worker has exited.</summary>
        public bool IsLive
        {
            get { lock (_gate) return _liveWorkers > 0; }
        }

        /// <summary>The parsed window that holds <paramref name="index"/>, waiting for it if a
        /// worker is still on it, and <paramref name="first"/>, the index of its first
        /// spectrum. Windows before it that the caller skipped are dropped. False when the
        /// index is behind the walk or further ahead of it than the workers go (the caller has
        /// left the walk), or when no worker is going to produce the window.</summary>
        public bool TryTake(int index, out Spectrum?[]? spectra, out int first)
        {
            lock (_gate)
            {
                spectra = null;
                first = 0;
                if (index < _takeNext || index - _takeNext >= _maxAheadSpectra)
                    return false;
                while (true)
                {
                    if (_ready.Remove(_takeNext, out var window))
                    {
                        first = _takeNext;
                        _takeNext += window.Spectra.Length;
                        _aheadBytes -= window.Bytes;
                        Monitor.PulseAll(_gate);
                        if (index < _takeNext)
                        {
                            spectra = window.Spectra;
                            return true;
                        }
                        continue;
                    }
                    // A worker delivers the window it claimed before it exits (unless the
                    // workers went idle and let everything go), so with no worker left this
                    // window is not coming.
                    if (_liveWorkers == 0)
                        return false;
                    Monitor.Wait(_gate);
                }
            }
        }

        /// <summary>Stops the workers and waits until none is using the stream.</summary>
        public void Stop()
        {
            lock (_gate)
            {
                _stop = true;
                Monitor.PulseAll(_gate);
            }
            foreach (var worker in _workers)
                worker.Join();
        }

        private void Work()
        {
            byte[]? buffer = null;
            var starts = new int[SpectraPerWindow + 1];
            try
            {
                while (true)
                {
                    int first, count;
                    lock (_readLock)
                    {
                        lock (_gate)
                        {
                            // Wait while far enough ahead of the caller. One window is always
                            // allowed, however large.
                            while (!_stop && _claimNext < _list._offsets.Length && _claimNext > _takeNext &&
                                   (_claimNext - _takeNext >= _maxAheadSpectra || _aheadBytes >= MaxAheadBytes))
                            {
                                if (!Monitor.Wait(_gate, IdleExitMs))
                                {
                                    // The caller has taken nothing for a while and may never
                                    // come back: let go of the threads and of what was parsed.
                                    _stop = _idle = true;
                                    _ready.Clear();
                                }
                            }
                            if (_stop || _claimNext >= _list._offsets.Length)
                                return;
                            first = _claimNext;
                        }

                        count = _list.ReadWindow(_stream, first, SpectraPerWindow, PreferredWindowBytes, ref buffer, starts);
                        lock (_gate)
                        {
                            if (count == 0)
                            {
                                // No usable byte range here. The caller finds no window when it
                                // gets this far and reads on the original path.
                                _stop = true;
                                return;
                            }
                            _claimNext = first + count;
                            _aheadBytes += starts[count];
                        }
                    }

                    var parsed = new Spectrum?[count];
                    for (int k = 0; k < count; k++)
                    {
                        // A spectrum that cannot be parsed here, for whatever reason, is left
                        // null. The list then reads it on the original path, on the caller's
                        // thread, which is where its exception belongs.
#pragma warning disable CA1031 // Do not catch general exception types
                        try { parsed[k] = _list.ParseSlice(buffer!, starts[k], starts[k + 1] - starts[k], first + k); }
                        catch (System.Exception) { parsed[k] = null; }
#pragma warning restore CA1031
                    }

                    lock (_gate)
                    {
                        if (!_idle)
                            _ready[first] = (parsed, starts[count]);
                        Monitor.PulseAll(_gate);
                    }
                }
            }
#pragma warning disable CA1031 // Do not catch general exception types
            catch (System.Exception)
            {
                // A failed read, most likely. Nothing may escape a worker thread: an unhandled
                // exception there ends the process. The window is never delivered, so the
                // caller reads that spectrum on the original path and gets the error there.
                lock (_gate)
                    _stop = true;
            }
#pragma warning restore CA1031
            finally
            {
                lock (_gate)
                {
                    _liveWorkers--;
                    Monitor.PulseAll(_gate);
                }
            }
        }
    }
}
