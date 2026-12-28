namespace HydroNet.Calibration.Archive;

/// <summary>Splits values of one point into windows by the time they act. Values must come in order of time.</summary>
internal sealed class WindowBuilder(long from, long window)
{
    private static readonly int ReasonCount = Enum.GetValues<StatusReason>().Length;

    private readonly List<(double Value, long Ticks)> _values = [];
    private readonly long[] _reasonTicks = new long[ReasonCount];
    private long _start = from - from % window;
    private int _count, _badCount;

    public List<WindowSummary> Windows { get; } = [];

    /// <summary>Windows where unfit values act for more than half of the time; neighbours with one reason are merged.</summary>
    public List<StatusInterval> Intervals { get; } = [];

    /// <summary>Adds a value that acts from one moment to another; the interval is empty for the very last sample.</summary>
    public void Add(double value, StatusReason reason, long start, long end)
    {
        MoveTo(start);
        var isBad = StatusOf(reason) == DataStatus.Excluded;
        _count++;
        if (isBad)
            _badCount++;
        while (start < end)
        {
            MoveTo(start);
            var part = Math.Min(end, _start + window) - start;
            if (!isBad)
                _values.Add((value, part));
            _reasonTicks[(int)reason] += part;
            start += part;
        }
    }

    public void Complete(long to)
    {
        while (_start < to)
            Close(to);
    }

    public static DataStatus StatusOf(StatusReason reason) => reason switch
    {
        StatusReason.None => DataStatus.Good,
        StatusReason.UncertainQuality or StatusReason.UnknownQuality => DataStatus.Doubtful,
        _ => DataStatus.Excluded
    };

    private void MoveTo(long time)
    {
        while (time >= _start + window)
            Close(long.MaxValue);
    }

    private void Close(long to)
    {
        var (median, min, max) = Summarize();
        Windows.Add(new WindowSummary(Utc(_start), median, min, max, _count, _badCount));
        AddInterval(Math.Max(_start, from), Math.Min(_start + window, to));
        _values.Clear();
        Array.Clear(_reasonTicks);
        (_count, _badCount) = (0, 0);
        _start += window;
    }

    private (double Median, double Min, double Max) Summarize()
    {
        if (_values.Count == 0)
            return (double.NaN, double.NaN, double.NaN);
        _values.Sort(static (left, right) => left.Value.CompareTo(right.Value));
        var total = 0L;
        foreach (var (_, ticks) in _values)
            total += ticks;
        var (passed, index) = (_values[0].Ticks, 0);
        while (2 * passed < total)
            passed += _values[++index].Ticks;
        return (_values[index].Value, _values[0].Value, _values[^1].Value);
    }

    private void AddInterval(long start, long end)
    {
        var (excluded, doubtful) = (0L, 0L);
        var (mainExcluded, mainDoubtful) = (StatusReason.None, StatusReason.None);
        for (var i = 1; i < _reasonTicks.Length; i++)
        {
            var (reason, ticks) = ((StatusReason)i, _reasonTicks[i]);
            if (ticks == 0)
                continue;
            if (StatusOf(reason) == DataStatus.Excluded)
                Count(ref excluded, ref mainExcluded);
            else
                Count(ref doubtful, ref mainDoubtful);

            void Count(ref long sum, ref StatusReason main)
            {
                sum += ticks;
                if (main == StatusReason.None || ticks > _reasonTicks[(int)main])
                    main = reason;
            }
        }

        var found = 2 * excluded > end - start ? mainExcluded
            : doubtful > 0 && 2 * (excluded + doubtful) > end - start ? mainDoubtful : StatusReason.None;
        if (found == StatusReason.None)
            return;
        if (Intervals.Count > 0 && Intervals[^1] is var last && last.Reason == found && last.To.Ticks == start)
            Intervals[^1] = last with { To = Utc(end) };
        else
            Intervals.Add(new StatusInterval(Utc(start), Utc(end), StatusOf(found), found, []));
    }

    private static DateTime Utc(long ticks) => new(ticks, DateTimeKind.Utc);
}
