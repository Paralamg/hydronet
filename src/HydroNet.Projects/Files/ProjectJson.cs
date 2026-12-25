using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using HydroNet.Models.Pipes;

namespace HydroNet.Projects.Files;

/// <summary>Strict snake_case JSON of the project files.</summary>
internal static class ProjectJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        Converters =
        {
            new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false), new PointsConverter(),
            new FiniteNumberConverter()
        }
    };

    /// <summary>Rejects numbers beyond the range of double, which would otherwise turn into infinity.</summary>
    private sealed class FiniteNumberConverter : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Number && reader.GetDouble() is var value && double.IsFinite(value)
                ? value
                : throw new JsonException();

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(value);
    }

    /// <summary>Profile points as <c>[position, elevation]</c>, one per line: profiles are the largest part of a project.</summary>
    private sealed class PointsConverter : JsonConverter<IReadOnlyList<ElevationPoint>>
    {
        public override IReadOnlyList<ElevationPoint> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var points = new List<ElevationPoint>();
            Expect(reader.TokenType == JsonTokenType.StartArray);
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                Expect(reader.TokenType == JsonTokenType.StartArray);
                points.Add(new ElevationPoint(Number(ref reader), Number(ref reader)));
                Expect(reader.Read() && reader.TokenType == JsonTokenType.EndArray);
            }

            return points;
        }

        public override void Write(Utf8JsonWriter writer, IReadOnlyList<ElevationPoint> value, JsonSerializerOptions options)
        {
            var indent = "\n" + new string(' ', 2 * writer.CurrentDepth);
            var points = value.Select(point =>
                string.Create(CultureInfo.InvariantCulture, $"{indent}  [{point.Coordinate:R}, {point.Height:R}]"));
            writer.WriteRawValue($"[{string.Join(",", points)}{indent}]");
        }

        private static double Number(ref Utf8JsonReader reader)
        {
            Expect(reader.Read() && reader.TokenType == JsonTokenType.Number);
            var value = reader.GetDouble();
            Expect(double.IsFinite(value));
            return value;
        }

        private static void Expect(bool condition)
        {
            if (!condition)
                throw new JsonException();
        }
    }
}
