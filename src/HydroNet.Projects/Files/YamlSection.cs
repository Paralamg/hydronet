using HydroNet.Projects.Units;
using HydroNet.Projects.Validation;

namespace HydroNet.Projects.Files;

/// <summary>Reads the keys of one object and collects its errors. Keys are compared with ё equal to е.</summary>
internal sealed class YamlSection(YamlMap map, string file, string? name, List<ProjectIssue> issues)
{
    private readonly HashSet<string> _known = [];
    private readonly List<string> _allowed = [];

    /// <summary>At least one error was reported, so the object must be dropped.</summary>
    public bool Failed { get; private set; }

    public int Line => map.Line;

    public static string Canonical(string text) => text.Trim().Replace('ё', 'е').Replace('Ё', 'Е');

    public void Fail(string message, int line)
    {
        Failed = true;
        issues.Add(new ProjectIssue(IssueSeverity.Error, message, name, file, line));
    }

    /// <summary>Drops the object after an error reported elsewhere, for example in its profile.</summary>
    public void Drop() => Failed = true;

    public bool Has(string key) => map.Entries.Any(entry => Canonical(entry.Key.Value) == Canonical(key));

    /// <summary>Value of a key; an empty value counts as absent. Reports a missing required key.</summary>
    public YamlItem? Item(string key, bool required = true)
    {
        var canonical = Canonical(key);
        if (_known.Add(canonical))
            _allowed.Add(key);
        var line = map.Line;
        foreach (var (candidate, value) in map.Entries)
        {
            if (Canonical(candidate.Value) != canonical)
                continue;
            if (value is not YamlText { Value: "" })
                return value;
            line = candidate.Line;
        }

        if (required)
            Fail($"не задано «{key}»", line);
        return null;
    }

    /// <summary>A key without a value is an unfinished entry, so a default must not replace it silently.</summary>
    public YamlText? Text(string key, bool required = true)
    {
        switch (Item(key, required || Has(key)))
        {
            case YamlText text:
                return text;
            case { } other:
                Fail($"«{key}»: ожидается одно значение", other.Line);
                return null;
            default:
                return null;
        }
    }

    public double? Quantity(string key, Dimension dimension, bool required = true)
    {
        if (Text(key, required) is not { } text)
            return null;
        if (UnitParser.TryParse(text.Value, dimension, out var value, out var error))
            return value;
        Fail($"«{key}»: {error}", text.Line);
        return null;
    }

    public double? Number(string key, bool required = true)
    {
        if (Text(key, required) is not { } text)
            return null;
        if (UnitParser.TryParseNumber(text.Value, out var value))
            return value;
        Fail($"«{key}»: «{text.Value}» — не число", text.Line);
        return null;
    }

    /// <summary>Entries of a nested map, or an empty list when the key is absent.</summary>
    public IReadOnlyList<(YamlText Key, YamlItem Value)>? Entries(string key, bool required)
    {
        switch (Item(key, required))
        {
            case null:
                return required ? null : [];
            case YamlMap nested:
                return nested.Entries;
            case { } other:
                Fail($"«{key}»: ожидаются строки вида «имя: описание»", other.Line);
                return null;
        }
    }

    /// <summary>Reports keys that no reading method has asked for.</summary>
    public void RejectUnknownKeys()
    {
        foreach (var (key, value) in map.Entries)
        {
            if (_known.Contains(Canonical(key.Value)))
                continue;
            var hint = value is YamlText { Value: "" } && key.Value.Length > 0 && char.IsDigit(key.Value[0])
                ? "; запятая внутри { } разделяет элементы: дробь пишите с точкой или берите значение в кавычки"
                : $"; допустимы: {string.Join(", ", _allowed)}";
            Fail($"неизвестный ключ «{key.Value}»{hint}", key.Line);
        }
    }
}
