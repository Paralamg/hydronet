using HydroNet.Projects.Description;

namespace HydroNet.Calibration.Archive;

/// <summary>Tells a stuck sensor from a steady regime by the neighbours of the point.</summary>
internal static class StuckCheck
{
    // One neighbour is not a proof: a regulator may hold the pressure of the point.
    private const int Proof = 2;

    public static List<StatusInterval> Find(DataPointDescription point, IEnumerable<ConstantRun> runs,
        IReadOnlyList<(DataPointDescription Point, IReadOnlyList<WindowSummary> Windows)> neighbors, CheckThresholds thresholds)
    {
        var found = new List<StatusInterval>();
        if (point.Quantity.IsPosition())
            return found;

        foreach (var run in runs)
        {
            var hasWitness = false;
            var shifted = new List<long>();
            foreach (var (neighbor, windows) in neighbors)
                if (HasShifted(neighbor, windows, run, thresholds) is { } isShifted)
                {
                    hasWitness = true;
                    if (isShifted)
                        shifted.Add(neighbor.Id);
                }

            if (hasWitness && shifted.Count == 0)
                continue;
            var status = shifted.Count >= Proof && CanBeProven(point.Quantity, run.Value, thresholds) ? DataStatus.Excluded : DataStatus.Doubtful;
            found.Add(new StatusInterval(run.From, run.To, status, StatusReason.Stuck, shifted));
        }

        return found;
    }

    // Zero flow, perhaps with an offset of the meter, is right in a stopped pipeline. Other quantities follow batches, not the regime.
    private static bool CanBeProven(DataPointQuantity quantity, double value, CheckThresholds thresholds) => quantity switch
    {
        DataPointQuantity.GaugePressure or DataPointQuantity.AbsolutePressure => true,
        DataPointQuantity.MassFlowRate => Math.Abs(value) > thresholds.MinMassFlowTolerance,
        DataPointQuantity.WorkingVolumeFlowRate or DataPointQuantity.StandardVolumeFlowRate =>
            Math.Abs(value) > thresholds.MinVolumeFlowTolerance,
        _ => false
    };

    /// <summary>Compares medians of windows inside the run. Null, if there are fewer than two of them.</summary>
    private static bool? HasShifted(DataPointDescription neighbor, IReadOnlyList<WindowSummary> windows, ConstantRun run,
        CheckThresholds thresholds)
    {
        if (windows.Count == 0)
            return null;
        var (min, max, count) = (double.PositiveInfinity, double.NegativeInfinity, 0);
        // Windows follow each other without breaks, so the first one inside the run is found directly.
        var skipped = (run.From - windows[0].Start).Ticks;
        var first = skipped <= 0 ? 0 : (skipped + thresholds.Window.Ticks - 1) / thresholds.Window.Ticks;
        // Neighbours may show a new regime before the next value of the point: the last window at least is not a proof.
        var end = run.To - (run.AnswerDelay > thresholds.Window ? run.AnswerDelay : thresholds.Window);
        for (var i = (int)Math.Min(first, windows.Count); i < windows.Count && windows[i].Start + thresholds.Window <= end; i++)
        {
            var median = windows[i].Median;
            if (double.IsNaN(median))
                continue;
            (min, max) = (Math.Min(min, median), Math.Max(max, median));
            count++;
        }

        return count < 2
            ? null
            : max - min > PointCheck.Tolerance(neighbor, Math.Max(Math.Abs(min), Math.Abs(max)), thresholds.ShiftErrors, thresholds);
    }
}
