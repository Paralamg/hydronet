using System.Runtime.InteropServices;
using HydroNet.Calibration.Measurements;
using HydroNet.Projects.Description;

namespace HydroNet.Calibration.Archive;

/// <summary>A stretch of time when a point repeated one value.</summary>
/// <param name="From">Time of the first equal value.</param>
/// <param name="To">Time of the next other value, or the end of the allowed silence.</param>
/// <param name="Value">The value.</param>
/// <param name="AnswerDelay">Time at the end when the sensor may have had no chance yet to show a new regime.</param>
internal readonly record struct ConstantRun(DateTime From, DateTime To, double Value, TimeSpan AnswerDelay = default);

/// <summary>
/// Checks one point while its samples are read. Memory depends on the number of windows and findings, not of samples.
/// </summary>
/// <remarks>
/// A sample is judged with a delay: a spike shows itself only next to two later samples, and the last one of them may still be
/// replaced by a duplicate with the same time.
/// </remarks>
internal sealed class PointCheck
{
    private const int Side = 2, Capacity = 2 * Side + 1;

    private readonly CheckThresholds _thresholds;
    private readonly DataPointDescription _point;
    private readonly ValueRange _range;
    private readonly QualityCodes? _codes;
    private readonly bool _isPosition;
    private readonly long _from, _maxGap;
    private readonly WindowBuilder _windows;
    private readonly List<StatusInterval> _gaps = [];
    private readonly IReadOnlyList<(string Name, double Factor, double Offset)> _units;
    private readonly long[] _unitHits;

    // The last samples: up to two judged ones, then those that wait. A new sample always finds a free place.
    private readonly Entry[] _recent = new Entry[Capacity];
    private int _count, _next;

    private (double Value, long Start, long Last, long MaxStep)? _run;
    private string? _code;
    private StatusReason _codeReason;
    private long _codeCount, _valueCount, _outOfRange;

    public PointCheck(DataPointDescription point, ValueRange range, ArchiveSettings settings, TimeSpan? defaultMaxGap, DateTime from)
    {
        (_point, _range, _thresholds, _codes, _from) = (point, range, settings.Thresholds, settings.Quality, from.Ticks);
        _isPosition = point.Quantity.IsPosition();
        // Positions are recorded when they change, so that their silence means nothing by default.
        _maxGap = point.MaxGap is { } gap ? ToTimeSpan(gap).Ticks
            : _isPosition ? long.MaxValue : (defaultMaxGap ?? _thresholds.DefaultMaxGap).Ticks;
        _windows = new WindowBuilder(_from, _thresholds.Window.Ticks);
        _units = ValueRange.OtherUnits(point.Quantity);
        _unitHits = new long[_units.Count];
    }

    public IReadOnlyList<WindowSummary> Windows => _windows.Windows;

    /// <summary>Gaps and windows of unfit values in order of time; they may overlap.</summary>
    public IReadOnlyList<StatusInterval> Findings { get; private set; } = [];

    /// <summary>Stretches without a change longer than the threshold.</summary>
    public List<ConstantRun> ConstantRuns { get; } = [];

    /// <summary>Unfit and doubtful samples by reason.</summary>
    public Dictionary<StatusReason, long> BadSamples { get; } = [];

    public Dictionary<string, long> QualityCounts { get; } = [];

    /// <summary>Repeated times with different values.</summary>
    public long ConflictingDuplicates { get; private set; }

    /// <summary>Unit that explains most values out of range, or null.</summary>
    public string? SuggestedUnit { get; private set; }

    /// <summary>Adds a sample. The caller guarantees the order of time.</summary>
    public void Add(in Sample sample)
    {
        CountCode(sample.Quality);
        var entry = new Entry(sample.Time.Ticks, sample.Value, Classify(sample));
        if (_count > 0 && _recent[_count - 1].Time == entry.Time)
        {
            if (!_recent[_count - 1].Value.Equals(entry.Value))
                ConflictingDuplicates++;
            _recent[_count - 1] = entry;
            return;
        }

        if (_count == 0)
            AddFirstGap(entry.Time);
        if (_count - _next > Side)
            Judge(_recent[_next + 1].Time);
        if (_next > Side)
        {
            _recent.AsSpan(1, _count - 1).CopyTo(_recent);
            _count--;
            _next--;
        }

        _recent[_count++] = entry;
    }

    /// <summary>Finishes the series at the end of the period.</summary>
    public void Complete(DateTime to)
    {
        var end = to.Ticks;
        FlushCode();
        if (_count == 0)
        {
            _windows.Complete(end);
            Findings = [Excluded(_from, end, StatusReason.NoData)];
            return;
        }

        while (_next < _count)
            Judge(_next + 1 < _count ? _recent[_next + 1].Time : end);
        CloseRun(end);
        _windows.Complete(end);
        Findings = [.. _gaps.Concat(_windows.Intervals).OrderBy(item => item.From)];
        SuggestedUnit = SuggestUnit();
    }

    private void AddFirstGap(long first)
    {
        // The previous value may lie just before the period, but a long allowed silence is no reason to assume it for hours.
        // A position must be known exactly.
        if (first > _from && (_isPosition || first - _from > Math.Min(_maxGap, _thresholds.DefaultMaxGap.Ticks)))
            _gaps.Add(Excluded(_from, first, StatusReason.Gap));
    }

    /// <summary>Takes the decision on the sample that waits longest.</summary>
    private void Judge(long nextTime)
    {
        ref var entry = ref _recent[_next];
        if (WindowBuilder.StatusOf(entry.Reason) != DataStatus.Excluded && IsSpike(_next))
            entry.Reason = StatusReason.Spike;
        _next++;

        _valueCount++;
        if (entry.Reason != StatusReason.None)
            CollectionsMarshal.GetValueRefOrAddDefault(BadSamples, entry.Reason, out _)++;
        if (entry.Reason == StatusReason.OutOfRange)
            CountUnits(entry.Value);

        var silence = nextTime - entry.Time;
        var end = silence > _maxGap ? entry.Time + _maxGap : nextTime;
        _windows.Add(entry.Value, entry.Reason, entry.Time, end);
        if (end < nextTime)
            _gaps.Add(Excluded(end, nextTime, StatusReason.Gap));
        ContinueRun(entry);
    }

    private bool IsSpike(int index)
    {
        if (_isPosition || index == 0 || index + 1 >= _count ||
            _recent[index + 1].Time - _recent[index].Time > _thresholds.SpikeDuration.Ticks)
            return false;

        Span<double> values = stackalloc double[Capacity];
        var count = 0;
        for (var i = Math.Max(0, index - Side); i <= Math.Min(_count - 1, index + Side); i++)
            if (WindowBuilder.StatusOf(_recent[i].Reason) != DataStatus.Excluded)
                values[count++] = _recent[i].Value;
        if (count < 3)
            return false;
        values = values[..count];
        values.Sort();
        var median = values[count / 2];
        var value = _recent[index].Value;
        var tolerance = Tolerance(_point, median, _thresholds.SpikeErrors, _thresholds);
        // Next to the ends the median may belong to the other side of a real step, but a step has an equal neighbour.
        return Differs(median) && Differs(_recent[index - 1].Value) && Differs(_recent[index + 1].Value);

        bool Differs(double other) => !(Math.Abs(value - other) <= tolerance);
    }

    /// <summary>Several errors of the point near a value; flows have a floor, because near zero a relative error vanishes.</summary>
    public static double Tolerance(DataPointDescription point, double value, double errors, CheckThresholds thresholds)
    {
        var tolerance = errors * (point.IsErrorRelative ? point.Error * Math.Abs(value) : point.Error);
        return point.Quantity switch
        {
            DataPointQuantity.MassFlowRate => Math.Max(tolerance, thresholds.MinMassFlowTolerance),
            DataPointQuantity.WorkingVolumeFlowRate or DataPointQuantity.StandardVolumeFlowRate =>
                Math.Max(tolerance, thresholds.MinVolumeFlowTolerance),
            _ => tolerance
        };
    }

    private void ContinueRun(in Entry entry)
    {
        // Failed readings say nothing about the value, while an impossible one or a spike shows that it changes.
        if (entry.Reason is StatusReason.MissingValue or StatusReason.BadQuality)
            return;
        if (_run is { } run && run.Value.Equals(entry.Value) && entry.Time - run.Last <= _maxGap)
        {
            _run = run with { Last = entry.Time, MaxStep = Math.Max(run.MaxStep, entry.Time - run.Last) };
            return;
        }

        CloseRun(entry.Time);
        _run = entry.Reason is StatusReason.OutOfRange or StatusReason.Spike ? null : (entry.Value, entry.Time, entry.Time, 0);
    }

    private void CloseRun(long time)
    {
        if (_run is not { } run)
            return;
        var end = time - run.Last > _maxGap ? run.Last + _maxGap : time;
        if (end - run.Start <= _thresholds.StuckDuration.Ticks)
            return;
        // A polled sensor answers at the next poll. One recorded on change may be silent for days, but answers soon.
        var delay = Math.Min(end - run.Last, Math.Max(_thresholds.DefaultMaxGap.Ticks, run.MaxStep));
        ConstantRuns.Add(new ConstantRun(Utc(run.Start), Utc(end), run.Value, TimeSpan.FromTicks(delay)));
    }

    private StatusReason Classify(in Sample sample)
    {
        if (double.IsNaN(sample.Value))
            return StatusReason.MissingValue;
        if (_codeReason == StatusReason.BadQuality)
            return StatusReason.BadQuality;
        return _range.Contains(sample.Value) ? _codeReason : StatusReason.OutOfRange;
    }

    private void CountCode(string? code)
    {
        if (!ReferenceEquals(code, _code) && !string.Equals(code, _code))
        {
            FlushCode();
            _codeReason = code is null || _codes is null || _codes.Good.Contains(code) ? StatusReason.None
                : _codes.Bad.Contains(code) ? StatusReason.BadQuality
                : _codes.Uncertain.Contains(code) ? StatusReason.UncertainQuality : StatusReason.UnknownQuality;
        }

        _code = code;
        _codeCount++;
    }

    private void FlushCode()
    {
        if (_code is not null)
            CollectionsMarshal.GetValueRefOrAddDefault(QualityCounts, _code, out _) += _codeCount;
        _codeCount = 0;
    }

    private void CountUnits(double value)
    {
        _outOfRange++;
        for (var i = 0; i < _unitHits.Length; i++)
            if (_range.Contains(value * _units[i].Factor + _units[i].Offset))
                _unitHits[i]++;
    }

    private string? SuggestUnit()
    {
        if (2 * _outOfRange <= _valueCount)
            return null;
        var index = Array.FindIndex(_unitHits, hits => hits >= 0.9 * _outOfRange);
        return index < 0 ? null : _units[index].Name;
    }

    private static StatusInterval Excluded(long from, long to, StatusReason reason) =>
        new(Utc(from), Utc(to), DataStatus.Excluded, reason, []);

    /// <summary>Converts seconds; a value too large for the type means no limit.</summary>
    public static TimeSpan ToTimeSpan(double seconds) =>
        seconds < TimeSpan.MaxValue.TotalSeconds ? TimeSpan.FromSeconds(seconds) : TimeSpan.MaxValue;

    private static DateTime Utc(long ticks) => new(ticks, DateTimeKind.Utc);

    private record struct Entry(long Time, double Value, StatusReason Reason);
}
