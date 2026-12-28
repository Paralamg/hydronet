using System.Globalization;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Diagnostics;
using HydroNet.Projects;
using HydroNet.Projects.Validation;

namespace HydroNet.Calibration.Archive;

/// <summary>Отчёты о проверке архива. Содержат имена и даты, то есть не обезличены.</summary>
public static class ArchiveReport
{
    private const int MaxIntervals = 50;

    /// <summary>Итог одной строкой.</summary>
    /// <param name="r">Результат <see cref="ArchiveCheck.RunAsync"/>.</param>
    public static string Summary(ArchiveCheckResult r)
    {
        Guard.IsNotNull(r);
        var good = r.Points.Count(point => point.Intervals.All(item => item.Status == DataStatus.Good));
        var empty = r.Points.Count(point => point.Findings.Any(item => item.Reason == StatusReason.NoData));
        return $"Прочитаны измерения: {r.SampleCount}; точки данных: {r.Points.Count}, из них пригодны весь период: {good}, " +
               $"без данных: {empty}; предупреждения: {r.Warnings.Count}.";
    }

    /// <summary>
    /// Отчёт для чтения: Markdown с долями времени, непригодными интервалами и предупреждениями. У точки перечисляется не больше
    /// 50 интервалов, полный список — в <see cref="ToJson"/>.
    /// </summary>
    /// <param name="r">Результат <see cref="ArchiveCheck.RunAsync"/>.</param>
    public static string ToMarkdown(ArchiveCheckResult r)
    {
        Guard.IsNotNull(r);
        var text = new StringBuilder($"# Проверка архива\n\nПериод: {Period(r.From, r.To)} UTC.\n\n{Summary(r)}\n\n" +
                                     "Отчёт содержит имена и даты и не обезличен.\n");
        if (r.Warnings.Count > 0)
            text.Append($"\n## Предупреждения\n\n{string.Concat(r.Warnings.Select(warning => $"- {Label.OneLine(warning)}\n"))}");

        MarkdownTable.Append(text, "Точки данных", ["id", "Имя", "Пригоден", "Сомнителен", "Исключён", "Главная причина"],
            r.Points.Select(point => (string[])[Id(point.Point.Id), point.Point.Name ?? "", .. Shares(point, r), MainReason(point)]));
        MarkdownTable.Append(text, "Непригодные измерения", ["id", "Причина", "Число"], r.Points.SelectMany(point =>
            point.BadSamples.OrderBy(pair => pair.Key).Select(pair => (string[])[Id(point.Point.Id), Describe(pair.Key), Id(pair.Value)])));
        MarkdownTable.Append(text, "Коды качества", ["Код", "Число"],
            r.QualityCodes.OrderByDescending(pair => pair.Value).Select(pair => (string[])[pair.Key, Id(pair.Value)]));

        foreach (var point in r.Points)
        {
            var listed = point.Intervals.Where(item => item.Status != DataStatus.Good || item.Reason == StatusReason.Override).ToArray();
            if (listed.Length == 0)
                continue;
            text.Append($"\n## Точка {Label.Numbered(point.Point.Id, point.Point.Name)}\n\n");
            foreach (var item in listed.Take(MaxIntervals))
                text.Append($"- {Period(item.From, item.To)}: {Describe(item, point)}\n");
            if (listed.Length > MaxIntervals)
                text.Append($"- ещё {listed.Length - MaxIntervals}, полный список в archive-report.json\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Отчёт для программ: JSON с номером версии формата <c>version</c>, интервалами и счётчиками. Время UTC. Сводка по окнам не
    /// входит, она доступна в <see cref="PointCheckResult.Windows"/>.
    /// </summary>
    /// <param name="r">Результат <see cref="ArchiveCheck.RunAsync"/>.</param>
    public static string ToJson(ArchiveCheckResult r)
    {
        Guard.IsNotNull(r);
        return JsonSerializer.Serialize(new
        {
            Version = 1, r.From, r.To, r.SampleCount, r.Warnings,
            Points = r.Points.Select(point => new
            {
                point.Point.Id, point.Point.Name, point.Point.Quantity, point.Intervals, point.Findings,
                BadSamples = point.BadSamples.OrderBy(pair => pair.Key).Select(pair => new { Reason = pair.Key, Count = pair.Value }),
                point.ConflictingDuplicates
            }),
            UnknownDataPoints = r.UnknownDataPoints.OrderBy(pair => pair.Key).Select(pair => new { Id = pair.Key, Count = pair.Value }),
            QualityCodes = r.QualityCodes.OrderByDescending(pair => pair.Value).Select(pair => new { Code = pair.Key, Count = pair.Value })
        }, ReportJson.Options);
    }

    /// <summary>Shares of the statuses in tenths of a percent; the first one takes the rounding error, so that the sum is 100.</summary>
    private static string[] Shares(PointCheckResult point, ArchiveCheckResult r)
    {
        var total = (r.To - r.From).Ticks;
        var doubtful = Share(DataStatus.Doubtful);
        var excluded = Share(DataStatus.Excluded);
        return [.. new[] { 1000 - doubtful - excluded, doubtful, excluded }.Select(share =>
            (share / 10m).ToString("F1", CultureInfo.InvariantCulture) + " %")];

        long Share(DataStatus status) => (long)Math.Round(1000.0 * point.Intervals.Where(item => item.Status == status)
            .Sum(item => (item.To - item.From).Ticks) / total);
    }

    private static string MainReason(PointCheckResult point) => point.Intervals.Where(item => item.Status != DataStatus.Good)
        .GroupBy(item => item.Reason)
        .OrderByDescending(group => group.Sum(item => (item.To - item.From).Ticks)).ThenBy(group => group.Key)
        .Select(group => Describe(group.Key)).FirstOrDefault("—");

    private static string Describe(StatusInterval item, PointCheckResult point)
    {
        var text = $"{Describe(item.Status)}, {Describe(item.Reason)}";
        if (item.Evidence.Count > 0)
            text += $", {(item.Evidence.Count == 1 ? "сдвинулась точка" : "сдвинулись точки")} {string.Join(", ", item.Evidence)}";
        if (!string.IsNullOrWhiteSpace(item.Comment))
            text += $" «{Label.OneLine(item.Comment)}»";
        if (item.Reason != StatusReason.Override)
            return text;
        var found = point.Findings.Where(finding => finding.From < item.To && finding.To > item.From)
            .Select(finding => finding.Reason).Distinct().Order().Select(Describe).ToArray();
        return $"{text}; найдено: {(found.Length == 0 ? "замечаний нет" : string.Join(", ", found))}";
    }

    private static string Describe(DataStatus status) => status switch
    {
        DataStatus.Good => "пригоден",
        DataStatus.Doubtful => "сомнителен",
        DataStatus.Excluded => "исключён",
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };

    private static string Describe(StatusReason reason) => reason switch
    {
        StatusReason.None => "—",
        StatusReason.NoData => "нет данных",
        StatusReason.Gap => "пропуск",
        StatusReason.Stuck => "застывание",
        StatusReason.MissingValue => "нет значения",
        StatusReason.BadQuality => "плохое качество SCADA",
        StatusReason.OutOfRange => "невозможное значение",
        StatusReason.Spike => "скачок",
        StatusReason.UncertainQuality => "сомнительное качество SCADA",
        StatusReason.UnknownQuality => "неизвестный код качества",
        StatusReason.Override => "решение инженера",
        _ => throw new ArgumentOutOfRangeException(nameof(reason))
    };

    private static string Period(DateTime from, DateTime to) => $"{Format(from)} – {Format(to)}";

    private static string Format(DateTime time) => time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Id(long value) => value.ToString(CultureInfo.InvariantCulture);
}
