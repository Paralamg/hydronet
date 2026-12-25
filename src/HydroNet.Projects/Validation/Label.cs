using HydroNet.Projects.Description;

namespace HydroNet.Projects.Validation;

/// <summary>Names of objects in messages: the id and the optional name.</summary>
internal static class Label
{
    public static string Node(long id, string? name = null) => With("узел", id, name);

    public static string Arc(long id, string? name = null) => With("дуга", id, name);

    public static string Profile(long id, string? name = null) => With("профиль", id, name);

    public static string Oil(long id, string? name = null) => With("нефть", id, name);

    public static string DataPoint(long id, string? name = null) => With("точка данных", id, name);

    public static string Regime(string name) => $"режим «{OneLine(name)}»";

    public static string Numbered(long id, string? name) => string.IsNullOrWhiteSpace(name) ? $"{id}" : $"{id} «{OneLine(name)}»";

    /// <summary>Replaces line breaks and other control characters, which would break messages and tables.</summary>
    public static string OneLine(string text) => text.Any(char.IsControl)
        ? string.Join(' ', text.Split([.. text.Where(char.IsControl)], StringSplitOptions.RemoveEmptyEntries))
        : text;

    private static string With(string kind, long id, string? name) => $"{kind} {Numbered(id, name)}";
}
