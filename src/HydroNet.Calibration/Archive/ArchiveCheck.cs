using System.Runtime.InteropServices;
using CommunityToolkit.Diagnostics;
using HydroNet.Calibration.Measurements;
using HydroNet.Projects;
using HydroNet.Projects.Description;
using HydroNet.Projects.Validation;

namespace HydroNet.Calibration.Archive;

/// <summary>Проверка архива измерений: какие точки и периоды пригодны, сомнительны или исключены и почему.</summary>
public static class ArchiveCheck
{
    private const long ProgressStep = 1_000_000;

    // Windows are kept for the whole period, so one row dated 1970 would take gigabytes.
    private const int MaxPeriodDays = 3660;

    /// <summary>Проверяет архив за один проход. Исходные данные не исправляются и не заполняются.</summary>
    /// <param name="project">Проект с точками данных.</param>
    /// <param name="source">Источник измерений.</param>
    /// <param name="from">Начало периода UTC, включительно, или <see langword="null"/> — первое измерение.</param>
    /// <param name="to">Конец периода UTC, не включительно, или <see langword="null"/> — последнее измерение.</param>
    /// <param name="settings">Настройки или <see langword="null"/> — <see cref="ArchiveSettings.Default"/>.</param>
    /// <param name="progress">Получает ход работы раз в миллион измерений.</param>
    /// <param name="token">Токен отмены.</param>
    /// <remarks>
    /// Память зависит от числа точек, окон сводки и найденных интервалов, но не от числа измерений. Время пропорционально числу
    /// измерений.
    /// </remarks>
    /// <exception cref="ArgumentException">Начало периода не раньше конца, время задано не в UTC или пороги недопустимы.</exception>
    /// <exception cref="ProjectException">Настройки противоречивы или относятся к неизвестной точке данных.</exception>
    /// <exception cref="MeasurementException">Источник не читается, нарушает порядок времени, пуст за период или охватывает больше 10 лет.</exception>
    /// <exception cref="OperationCanceledException">Проверка отменена.</exception>
    public static async Task<ArchiveCheckResult> RunAsync(PipelineProject project, IMeasurementSource source, DateTime? from = null,
        DateTime? to = null, ArchiveSettings? settings = null, IProgress<ArchiveProgress>? progress = null, CancellationToken token = default)
    {
        Guard.IsNotNull(project);
        Guard.IsNotNull(source);
        settings ??= ArchiveSettings.Default;
        CheckArguments(project.Description, settings, from, to);

        var description = project.Description;
        DataPointDescription[] points = [.. description.DataPoints.OrderBy(point => point.Id)];
        var checks = new Dictionary<long, PointCheck>();
        var unknown = new Dictionary<long, long>();
        var (count, start, last) = (0L, from ?? default, DateTime.MinValue);
        await foreach (var sample in source.ReadAsync(from, to, token).WithCancellation(token).ConfigureAwait(false))
        {
            if (sample.Time.Kind != DateTimeKind.Utc)
                throw new MeasurementException("Источник измерений вернул время не в UTC.");
            if (sample.Time < last)
                throw new MeasurementException($"Источник измерений нарушил порядок времени: {sample.Time:O} после {last:O}.");
            if (sample.Time < from || sample.Time >= to)
                continue;
            if (count > 0 && IsTooLong(start, sample.Time))
                throw TooLong(start, sample.Time);
            last = sample.Time;
            if (count++ == 0)
            {
                start = from ?? sample.Time;
                TimeSpan? maxGap = description.DefaultMaxGap is { } gap ? PointCheck.ToTimeSpan(gap) : null;
                foreach (var point in points)
                    checks.Add(point.Id, new PointCheck(point, ValueRange.Of(point, description), settings, maxGap, start));
            }

            if (checks.TryGetValue(sample.DataPoint, out var check))
                check.Add(sample);
            else
                CollectionsMarshal.GetValueRefOrAddDefault(unknown, sample.DataPoint, out _)++;
            if (count % ProgressStep != 0)
                continue;
            token.ThrowIfCancellationRequested();
            progress?.Report(new ArchiveProgress(sample.Time, count));
        }

        token.ThrowIfCancellationRequested();
        if (count == 0)
            throw new MeasurementException("За период нет ни одного измерения.");
        var end = to ?? last;
        if (IsTooLong(start, end))
            throw TooLong(start, end);
        if (start >= end)
            throw new MeasurementException("Все измерения относятся к одному моменту: задайте границы периода.");

        foreach (var check in checks.Values)
            check.Complete(end);
        var neighbors = PointNeighbors.Find(description);
        PointCheckResult[] results = [.. points.Select(point => Conclude(point, neighbors[point.Id]))];
        var codes = CountCodes(checks.Values);
        return new ArchiveCheckResult(start, end, count, results, unknown, codes,
            [.. source.Warnings, .. Warnings(points, checks, unknown, settings.Quality is null ? codes : [])]);

        PointCheckResult Conclude(DataPointDescription point, IReadOnlyList<long> near)
        {
            var check = checks[point.Id];
            var descriptions = points.Where(item => near.Contains(item.Id));
            var stuck = StuckCheck.Find(point, check.ConstantRuns, [.. descriptions.Select(item => (item, checks[item.Id].Windows))],
                settings.Thresholds);
            StatusInterval[] findings = [.. check.Findings.Concat(stuck).OrderBy(item => item.From)];
            return new PointCheckResult(point,
                Timeline.Build(findings, settings.Overrides.Where(item => item.DataPoint == point.Id), start, end), findings,
                check.Windows, check.BadSamples, check.ConflictingDuplicates);
        }
    }

    private static bool IsTooLong(DateTime from, DateTime to) => (to - from).TotalDays > MaxPeriodDays;

    private static string DescribeLong(DateTime from, DateTime to) =>
        $"Период {from:yyyy-MM-dd} – {to:yyyy-MM-dd} длиннее 10 лет: проверьте даты в архиве или сузьте период.";

    private static MeasurementException TooLong(DateTime from, DateTime to) => new(DescribeLong(from, to));

    private static void CheckArguments(PipelineDescription description, ArchiveSettings settings, DateTime? from, DateTime? to)
    {
        if (from is { Kind: not DateTimeKind.Utc } || to is { Kind: not DateTimeKind.Utc })
            ThrowHelper.ThrowArgumentException("Границы периода задаются в UTC.");
        if (from >= to)
            ThrowHelper.ThrowArgumentException("Начало периода должно быть раньше конца.");
        if (from is { } first && to is { } last && IsTooLong(first, last))
            ThrowHelper.ThrowArgumentException(DescribeLong(first, last));
        var thresholds = settings.Thresholds;
        if (thresholds.Window <= TimeSpan.Zero || TimeSpan.TicksPerDay % thresholds.Window.Ticks != 0)
            ThrowHelper.ThrowArgumentException("Сутки должны делиться на окно сводки без остатка.");
        if (thresholds.DefaultMaxGap <= TimeSpan.Zero)
            ThrowHelper.ThrowArgumentException("Допустимое молчание должно быть больше нуля.");

        var known = description.DataPoints.Select(point => point.Id).ToHashSet();
        var errors = settings.FindErrors().Concat(settings.Overrides.Select(item => item.DataPoint).Distinct()
            .Where(id => !known.Contains(id)).Select(id => $"overrides: неизвестна {Label.DataPoint(id)}"));
        ProjectIssue[] issues = [.. errors.Select(error => new ProjectIssue(IssueSeverity.Error, error))];
        if (issues.Length > 0)
            throw new ProjectException(issues);
    }

    private static Dictionary<string, long> CountCodes(IEnumerable<PointCheck> checks)
    {
        var codes = new Dictionary<string, long>();
        foreach (var (code, count) in checks.SelectMany(check => check.QualityCounts))
            CollectionsMarshal.GetValueRefOrAddDefault(codes, code, out _) += count;
        return codes;
    }

    private static IEnumerable<string> Warnings(DataPointDescription[] points, Dictionary<long, PointCheck> checks,
        Dictionary<long, long> unknown, Dictionary<string, long> undescribedCodes)
    {
        foreach (var (id, count) in unknown.OrderBy(pair => pair.Key))
            yield return $"{Label.DataPoint(id)} не описана в проекте, пропущено измерений: {count}";
        if (undescribedCodes.Count > 0)
            yield return "коды качества не описаны и не учтены; опишите их в разделе quality файла archive.json";
        foreach (var point in points)
        {
            var (check, label) = (checks[point.Id], Label.DataPoint(point.Id, point.Name));
            if (check.SuggestedUnit is { } unit)
                yield return $"{label}: значения вне возможного диапазона, похоже на {unit} вместо СИ";
            if (check.ConflictingDuplicates > 0)
                yield return $"{label}: повторы времени с другим значением: {check.ConflictingDuplicates}, взято последнее";
        }
    }
}
