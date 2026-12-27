using System.Text.Json;

namespace HydroNet.Projects.Files;

/// <summary>Reads one JSON file of a project folder.</summary>
internal static class DocumentReader
{
    private static readonly byte[] ByteOrderMark = [0xEF, 0xBB, 0xBF];

    /// <param name="directory">Project folder.</param>
    /// <param name="file">File name relative to the folder.</param>
    /// <param name="fail">Receives the reason and the line number, if the file cannot be read.</param>
    /// <returns>The document or null after a call of <paramref name="fail"/>.</returns>
    public static T? Read<T>(string directory, string file, Action<string, int?> fail) where T : Document
    {
        ReadOnlySpan<byte> bytes = [];
        try
        {
            bytes = File.ReadAllBytes(Path.Combine(directory, file));
            if (bytes.StartsWith(ByteOrderMark))
                bytes = bytes[ByteOrderMark.Length..];
            if (JsonSerializer.Deserialize<T>(bytes, ProjectJson.Options) is not { } document)
                fail("файл пуст", null);
            else if (document.Version is not { } version)
                fail("не задано поле version", null);
            else if (version != Document.CurrentVersion)
                FailVersion(version);
            else
                return document;
        }
        catch (JsonException error)
        {
            // Another version may have other fields, so an unknown field would be a misleading reason.
            if (FindVersion(bytes) is { } version and not Document.CurrentVersion)
                FailVersion(version);
            else
                fail(Explain(error), (int?)error.LineNumber + 1);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            fail("файл не найден", null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            fail($"файл не читается: {error.Message}", null);
        }

        return null;

        void FailVersion(int version) => fail($"version {version} не поддерживается, требуется {Document.CurrentVersion}", null);
    }

    /// <summary>Finds the version in a file that does not match the format.</summary>
    private static int? FindVersion(ReadOnlySpan<byte> json)
    {
        try
        {
            var reader = new Utf8JsonReader(json);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var isVersion = reader.ValueTextEquals("version"u8);
                reader.Read();
                if (isVersion)
                    return reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var version) ? version : null;
                reader.Skip();
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            // Broken before the version: the original error is the best explanation.
        }

        return null;
    }

    private static string Explain(JsonException error)
    {
        var place = error.Path is { Length: > 2 } path ? $" в {path[2..]}" : ""; // without "$."
        if (error.InnerException is JsonException)
            return $"ошибка в записи JSON{place}";
        if (error.Message.Contains("could not be mapped"))
            return $"неизвестное поле{place}";
        return error.Message.Contains("Duplicate property") ? $"повторяется поле{place}" : $"недопустимое значение{place}";
    }
}
