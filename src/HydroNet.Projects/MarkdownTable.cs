using System.Text;
using HydroNet.Projects.Validation;

namespace HydroNet.Projects;

internal static class MarkdownTable
{
    /// <summary>Appends a section with a table, or nothing if there are no rows.</summary>
    public static void Append(StringBuilder text, string title, string[] header, IEnumerable<string[]> rows)
    {
        var lines = rows.ToArray();
        if (lines.Length == 0)
            return;
        text.Append($"\n## {title}\n\n");
        Row(text, header);
        Row(text, [.. header.Select(_ => "---")]);
        foreach (var line in lines)
            Row(text, line);
    }

    private static void Row(StringBuilder text, string[] cells) =>
        text.Append($"| {string.Join(" | ", cells.Select(cell => Label.OneLine(cell).Replace("|", "\\|")))} |\n");
}
