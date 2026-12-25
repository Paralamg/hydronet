using HydroNet.Models.Pipes;
using HydroNet.Projects.Units;
using HydroNet.Projects.Validation;

namespace HydroNet.Projects.Files;

/// <summary>Reads a pipe profile: lines <c>kilometre;height</c>, an optional header, a decimal point or comma.</summary>
internal static class ProfileReader
{
    private const int MaxErrors = 10;

    /// <summary>Points with coordinates in metres, or null after reported errors.</summary>
    public static IReadOnlyList<ElevationPoint>? Read(string file, string text, string pipe, List<ProjectIssue> issues)
    {
        var points = new List<ElevationPoint>();
        var reader = new StringReader(text);
        var (number, errors, isFirst) = (0, 0, true);
        while (reader.ReadLine() is { } line)
        {
            number++;
            if (string.IsNullOrWhiteSpace(line))
                continue;
            var fields = line.Split(';');
            var (kilometre, height) = (0.0, 0.0);
            var hasKilometre = UnitParser.TryParseNumber(fields[0], out kilometre);
            var hasHeight = fields.Length > 1 && UnitParser.TryParseNumber(fields[1], out height);
            var isHeader = isFirst && fields.Length == 2 && fields.All(IsTitle);
            isFirst = false;
            if (isHeader)
                continue;
            if (hasKilometre && hasHeight && fields.Length == 2)
            {
                points.Add(new ElevationPoint(kilometre * 1000, height));
                continue;
            }

            if (++errors > MaxErrors)
            {
                Report("показаны не все ошибки файла");
                break;
            }

            Report($"«{line}»: ожидаются два числа «километр;отметка»");
        }

        return errors == 0 ? points : null;

        // A field like "0 км" is a spoilt number, not a title.
        static bool IsTitle(string field) => field.Trim() is [var first, ..] && !char.IsDigit(first) && !"+-−.,".Contains(first);

        void Report(string message) =>
            issues.Add(new ProjectIssue(IssueSeverity.Error, message, pipe, file, number));
    }
}
