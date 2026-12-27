namespace HydroNet.Calibration.Archive;

/// <summary>Reduces overlapping findings and decisions to one status at every moment.</summary>
internal static class Timeline
{
    /// <param name="findings">Findings within the period in order of start.</param>
    /// <param name="overrides">Decisions about the point, which do not overlap.</param>
    /// <param name="from">Start of the period.</param>
    /// <param name="to">End of the period.</param>
    /// <returns>Intervals that cover the period without breaks.</returns>
    public static List<StatusInterval> Build(IReadOnlyList<StatusInterval> findings, IEnumerable<StatusOverride> overrides,
        DateTime from, DateTime to)
    {
        StatusInterval[] items =
        [
            .. findings.Concat(overrides.Where(item => item.From < to && item.To > from).Select(item => new StatusInterval(
                    Max(item.From, from), Min(item.To, to), item.Status, StatusReason.Override, [], item.Comment)))
                .OrderBy(item => item.From)
        ];
        var result = new List<StatusInterval>();
        var active = new List<StatusInterval>();
        var next = 0;
        for (var time = from; time < to;)
        {
            active.RemoveAll(item => item.To <= time);
            while (next < items.Length && items[next].From <= time)
                active.Add(items[next++]);
            var end = next < items.Length ? Min(items[next].From, to) : to;
            StatusInterval? main = null;
            foreach (var item in active)
            {
                end = Min(end, item.To);
                if (main is null || IsStronger(item, main))
                    main = item;
            }

            Append(main is null ? new StatusInterval(time, end, DataStatus.Good, StatusReason.None, []) : main with { From = time, To = end });
            time = end;
        }

        return result;

        void Append(StatusInterval item)
        {
            if (result.Count > 0 && result[^1] is var last && (last.Status, last.Reason, last.Comment) == (item.Status, item.Reason, item.Comment) &&
                last.Evidence.SequenceEqual(item.Evidence))
                result[^1] = last with { To = item.To };
            else
                result.Add(item);
        }
    }

    private static bool IsStronger(StatusInterval item, StatusInterval other)
    {
        if (item.Reason == StatusReason.Override || other.Reason == StatusReason.Override)
            return item.Reason == StatusReason.Override;
        return item.Status != other.Status ? item.Status > other.Status : item.Reason < other.Reason;
    }

    private static DateTime Min(DateTime left, DateTime right) => left < right ? left : right;

    private static DateTime Max(DateTime left, DateTime right) => left > right ? left : right;
}
