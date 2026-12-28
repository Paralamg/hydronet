using HydroNet.Calibration.Measurements;
using HydroNet.Projects.Files;
using HydroNet.Projects.Validation;

namespace HydroNet.Calibration.Archive;

/// <summary>Reads archive.json of a project folder.</summary>
internal static class ArchiveSettingsReader
{
    public static ArchiveSettings Read(string directory)
    {
        if (!File.Exists(Path.Combine(directory, ProjectFiles.Archive)))
            return ArchiveSettings.Default;

        var issues = new List<ProjectIssue>();
        var document = DocumentReader.Read<ArchiveDocument>(directory, ProjectFiles.Archive, Fail);
        var settings = ArchiveSettings.Default;
        if (document is not null)
        {
            var quality = document.Quality is { } codes ? new QualityCodes(Set(codes.Good), Set(codes.Uncertain), Set(codes.Bad)) : null;
            var overrides = (document.Overrides ?? []).Select((item, index) => Override(item, $"overrides[{index}]")).ToArray();
            settings = settings with { Quality = quality, Overrides = overrides };
        }

        // Missing fields would repeat themselves as contradictions.
        if (issues.Count == 0)
            foreach (var error in settings.FindErrors())
                Fail(error);
        return issues.Count == 0 ? settings : throw new ProjectException(issues);

        void Fail(string message, int? line = null) =>
            issues.Add(new ProjectIssue(IssueSeverity.Error, message, null, ProjectFiles.Archive, line));

        static IReadOnlySet<string> Set(IReadOnlyList<string>? codes) => (codes ?? []).ToHashSet();

        StatusOverride Override(OverrideEntry? item, string place)
        {
            if (item?.DataPoint is null)
                Fail($"{place}: не задано поле data_point");
            if (item?.Status is null)
                Fail($"{place}: не задано поле status");
            return new StatusOverride(item?.DataPoint ?? 0, Time(item?.From, $"{place}.from"), Time(item?.To, $"{place}.to"),
                item?.Status ?? default, item?.Comment);
        }

        DateTime Time(string? text, string place)
        {
            if (!UtcTime.TryParse(text, out var time))
                Fail($"{place}: требуется время со смещением, например 2026-08-01T00:00:00Z");
            return time;
        }
    }

    private sealed record ArchiveDocument : Document
    {
        public QualityEntry? Quality { get; init; }
        public IReadOnlyList<OverrideEntry?>? Overrides { get; init; }
    }

    private sealed record QualityEntry
    {
        public IReadOnlyList<string>? Good { get; init; }
        public IReadOnlyList<string>? Uncertain { get; init; }
        public IReadOnlyList<string>? Bad { get; init; }
    }

    private sealed record OverrideEntry
    {
        public long? DataPoint { get; init; }
        public string? From { get; init; }
        public string? To { get; init; }
        public DataStatus? Status { get; init; }
        public string? Comment { get; init; }
    }
}
