// Port of pwiz_tools/BiblioSpec/src/ProgressIndicator.h
//
// Percentage-based progress reporter for library builds and filtering. Skyline reads the
// percentages from stderr to move its progress bar.

using System.Globalization;

namespace Pwiz.Tools.BiblioSpec;

/// <summary>
/// Reports percentage progress as work items are processed. A nested indicator counts the
/// work of one item of its parent, so "file 3 of 17, 42% through that file" is reported as a
/// single percentage.
/// </summary>
/// <remarks>
/// An indicator and all those nested in it share their output: the percentage printed only ever
/// goes up, at most one line is printed per second, and 100% is left to
/// <see cref="Complete"/>.
/// </remarks>
public sealed class ProgressIndicator
{
    private readonly long _total;
    private readonly double _start;
    private readonly double _end;
    private readonly Output _output;
    private long _current;

    /// <summary>Construct an indicator that counts up to <paramref name="total"/> units.</summary>
    public ProgressIndicator(long total)
        : this(total, TimeSpan.FromSeconds(1), Console.Error.WriteLine)
    {
    }

    /// <summary>
    /// Construct an indicator that passes its lines to <paramref name="writeLine"/>, at least
    /// <paramref name="minInterval"/> apart.
    /// </summary>
    internal ProgressIndicator(long total, TimeSpan minInterval, Action<string> writeLine)
        : this(total, 0, 1, new Output(minInterval, writeLine))
    {
    }

    private ProgressIndicator(long total, double start, double end, Output output)
    {
        _total = Math.Max(1, total);
        _start = start;
        _end = end;
        _output = output;
    }

    /// <summary>Total units this indicator will count up to.</summary>
    public long Total => _total;

    /// <summary>Units currently processed.</summary>
    public long Processed => _current;

    /// <summary>
    /// Create an indicator for the work within this indicator's next <paramref name="units"/>,
    /// which still have to be counted here when that work is done.
    /// </summary>
    public ProgressIndicator NewNestedIndicator(long innerTotal, long units = 1)
    {
        return new ProgressIndicator(innerTotal, FractionAt(_current), FractionAt(_current + units), _output);
    }

    /// <summary>Add 1 unit of progress.</summary>
    public void Increment() => Add(1);

    /// <summary>Add <paramref name="n"/> units of progress and print the percentage if it is due.</summary>
    public void Add(long n)
    {
        _current += n;
        _output.Report(FractionAt(_current));
    }

    /// <summary>
    /// Advance to <paramref name="processed"/> units, such as a position in the file being read.
    /// Does nothing if that many have been processed already.
    /// </summary>
    public void AdvanceTo(long processed)
    {
        if (processed > _current)
            Add(processed - _current);
    }

    /// <summary>
    /// Set processed = total, for work that finished without counting up to it.
    /// </summary>
    public void Finish()
    {
        _current = _total;
    }

    /// <summary>
    /// Print the final "100%" if this indicator counted all the way up to <see cref="Total"/>.
    /// Only for the outermost indicator.
    /// </summary>
    public void Complete()
    {
        if (_current == _total)
            _output.WriteLine(100);
    }

    // How far through the outermost indicator's work this indicator is after processed units
    private double FractionAt(long processed)
    {
        return _start + (_end - _start) * Math.Min(processed, _total) / _total;
    }

    private sealed class Output
    {
        private readonly TimeSpan _minInterval;
        private readonly Action<string> _writeLine;
        private int _percent;
        private DateTime _lastOutput = DateTime.UtcNow;

        public Output(TimeSpan minInterval, Action<string> writeLine)
        {
            _minInterval = minInterval;
            _writeLine = writeLine;
        }

        public void Report(double fraction)
        {
            var percent = (int)Math.Min(99, 100 * fraction);
            if (percent <= _percent)
                return;
            var now = DateTime.UtcNow;
            if (now - _lastOutput < _minInterval)
                return;
            _percent = percent;
            _lastOutput = now;
            WriteLine(percent);
        }

        public void WriteLine(int percent)
        {
            _writeLine(percent.ToString(CultureInfo.InvariantCulture) + "%");
        }
    }
}
