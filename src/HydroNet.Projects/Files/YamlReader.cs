using System.Text;
using HydroNet.Projects.Validation;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace HydroNet.Projects.Files;

/// <summary>Node of a YAML file with its line, counted from 1. Texts are in Unicode form C.</summary>
internal abstract record YamlItem(int Line);

internal sealed record YamlText(string Value, int Line) : YamlItem(Line);

internal sealed record YamlList(IReadOnlyList<YamlItem> Items, int Line) : YamlItem(Line);

internal sealed record YamlMap(IReadOnlyList<(YamlText Key, YamlItem Value)> Entries, int Line) : YamlItem(Line);

/// <summary>Builds a tree of one YAML document.</summary>
/// <remarks>
/// Works on parser events: YamlStream stops at the first duplicate key and loses the line of an unclosed bracket.
/// </remarks>
internal sealed class YamlReader
{
    private const int MaxDepth = 20;

    private readonly string _file;
    private readonly IParser _parser;
    private readonly List<ProjectIssue> _issues;
    private int _line = 1;

    private YamlReader(string file, string text, List<ProjectIssue> issues)
    {
        _file = file;
        _parser = new Parser(new StringReader(text));
        _issues = issues;
    }

    /// <summary>Reads the root map. Returns null after a syntax error; duplicate keys are reported and skipped.</summary>
    public static YamlMap? Read(string file, string text, List<ProjectIssue> issues)
    {
        var reader = new YamlReader(file, text, issues);
        try
        {
            return reader.ReadDocument();
        }
        catch (YamlFormatException error)
        {
            reader.Report(error.Message, error.Line);
        }
        catch (YamlException error)
        {
            // Some scanner errors point at the beginning of the file.
            reader.Report($"не удалось разобрать YAML, проверьте скобки, кавычки, отступы и двоеточия ({error.Message})",
                Math.Max(reader._line, (int)error.Start.Line));
        }
        catch (InvalidOperationException)
        {
            // The parser throws it when the file ends inside brackets.
            reader.Report("не удалось разобрать YAML: вероятно, не закрыта скобка", reader._line);
        }

        return null;
    }

    private YamlMap? ReadDocument()
    {
        Next<StreamStart>();
        if (Next() is not DocumentStart)
            throw new YamlFormatException("файл пуст", 1);
        var root = ReadItem(0);
        Next<DocumentEnd>();
        if (Next() is not StreamEnd)
            throw new YamlFormatException("в файле больше одного документа YAML", _line);
        return root as YamlMap ?? throw new YamlFormatException("ожидаются строки вида «ключ: значение»", root.Line);
    }

    private YamlItem ReadItem(int depth) => ReadItem(Next(), depth);

    private YamlItem ReadItem(ParsingEvent current, int depth)
    {
        var line = (int)current.Start.Line;
        if (depth > MaxDepth)
            throw new YamlFormatException("слишком глубокая вложенность", line);
        if (current is NodeEvent { Anchor.IsEmpty: false } or AnchorAlias)
            throw new YamlFormatException("ссылки YAML (& и *) не поддерживаются; текст с этими знаками возьмите в кавычки", line);

        switch (current)
        {
            case Scalar scalar:
                return new YamlText(scalar.Value.Normalize(NormalizationForm.FormC), line);
            case SequenceStart:
                var items = new List<YamlItem>();
                for (var next = Next(); next is not SequenceEnd; next = Next())
                    items.Add(ReadItem(next, depth + 1));
                return new YamlList(items, line);
            case MappingStart:
                var entries = new List<(YamlText Key, YamlItem Value)>();
                var keys = new HashSet<string>();
                for (var next = Next(); next is not MappingEnd; next = Next())
                {
                    if (ReadItem(next, depth + 1) is not YamlText key)
                        throw new YamlFormatException("ключ должен быть текстом", (int)next.Start.Line);
                    var value = ReadItem(depth + 1);
                    if (keys.Add(key.Value))
                        entries.Add((key, value));
                    else
                        Report($"ключ «{key.Value}» повторяется", key.Line);
                }

                return new YamlMap(entries, line);
            default:
                throw new YamlFormatException("неожиданная разметка YAML", line);
        }
    }

    private void Next<T>() where T : ParsingEvent
    {
        if (Next() is not T)
            throw new YamlFormatException("неожиданная разметка YAML", _line);
    }

    private ParsingEvent Next()
    {
        if (!_parser.MoveNext() || _parser.Current is not { } current)
            throw new YamlFormatException("файл неожиданно закончился", _line);
        _line = Math.Max(_line, (int)current.Start.Line);
        return current;
    }

    private void Report(string message, int line) =>
        _issues.Add(new ProjectIssue(IssueSeverity.Error, message, null, _file, line));

    private sealed class YamlFormatException(string message, int line) : Exception(message)
    {
        public int Line { get; } = line;
    }
}
