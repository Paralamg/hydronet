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

    public static string Regime(string name) => $"режим «{name}»";

    public static string Numbered(long id, string? name) => string.IsNullOrWhiteSpace(name) ? $"{id}" : $"{id} «{name}»";

    private static string With(string kind, long id, string? name) => $"{kind} {Numbered(id, name)}";
}
