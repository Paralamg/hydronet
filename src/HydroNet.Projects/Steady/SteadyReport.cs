using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Diagnostics;
using HydroNet.Projects.Description;

namespace HydroNet.Projects.Steady;

/// <summary>Отчёты о стационарном режиме. Числа не зависят от языка системы.</summary>
public static class SteadyReport
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>Отчёт для чтения: таблицы Markdown в инженерных единицах, давления избыточные.</summary>
    /// <param name="r">Результат расчёта.</param>
    public static string ToMarkdown(SteadyResult r)
    {
        Guard.IsNotNull(r);
        var text = new StringBuilder();
        text.Append($"# Стационарный режим «{r.Regime}»\n\n");
        text.Append($"Давления избыточные, атмосферное — {Number(r.AtmosphericPressure, 0)} Па. Знак расхода: подача в узел и " +
                    "течение от начала к концу положительны.\n");

        Table(text, "Узлы", ["Узел", "Давление, МПа", "Температура, °C", "Внешний расход, т/ч"],
            r.Nodes.Select(node => new[]
            {
                node.Name, Gauge(node.Pressure), Number(node.Temperature - 273.15, 1), TonnesPerHour(node.ExternalMassFlowRate)
            }));
        Table(text, "Трубы",
            ["Труба", "Расход, м³/ч", "Расход, т/ч", "Давление в начале, МПа", "Давление в конце, МПа",
                "Наименьшее давление, МПа", "Место наименьшего, км"],
            r.Pipes.Select(pipe => new[]
            {
                pipe.Name, Number(pipe.WorkingVolumeFlowRate * 3600, 1), TonnesPerHour(pipe.MassFlowRate),
                Gauge(pipe.InletPressure), Gauge(pipe.OutletPressure), Gauge(pipe.MinPressure),
                Number(pipe.MinPressurePosition / 1000, 1)
            }));
        Table(text, "Оборудование", ["Объект", "Расход, т/ч", "Изменение давления, МПа", "Состояние"],
            r.Equipment.Select(equipment => new[]
            {
                equipment.Name, TonnesPerHour(equipment.MassFlowRate), Number(equipment.PressureChange / 1e6, 3),
                equipment.IsClosed ? "остановлен или закрыт" : "в работе"
            }));
        Table(text, "Датчики", ["Тег", "Величина", "Значение", "Единица"],
            r.Sensors.Select(sensor => new[] { sensor.Tag }.Concat(Describe(sensor)).ToArray()));

        if (r.Notes.Count > 0)
        {
            text.Append("\n## Примечания\n\n");
            foreach (var note in r.Notes)
                text.Append($"- {note}\n");
        }

        return text.ToString();

        string Gauge(double pressure) => Number((pressure - r.AtmosphericPressure) / 1e6, 3);
    }

    /// <summary>
    /// Отчёт для программ: JSON с номером версии формата <c>version</c>, поля <see cref="SteadyResult"/> в СИ без округления.
    /// </summary>
    /// <param name="r">Результат расчёта.</param>
    public static string ToJson(SteadyResult r)
    {
        Guard.IsNotNull(r);
        return JsonSerializer.Serialize(new
        {
            Version = 1, r.Regime, r.AtmosphericPressure, r.Nodes, r.Pipes, r.Equipment, r.Sensors, r.Notes
        }, JsonOptions);
    }

    private static string[] Describe(SensorValue sensor) => sensor.Quantity switch
    {
        SensorQuantity.GaugePressure => ["давление избыточное", Number(sensor.Value / 1e6, 3), "МПа"],
        SensorQuantity.AbsolutePressure => ["давление абсолютное", Number(sensor.Value / 1e6, 3), "МПа"],
        SensorQuantity.MassFlowRate => ["массовый расход", TonnesPerHour(sensor.Value), "т/ч"],
        SensorQuantity.WorkingVolumeFlowRate => ["объёмный расход рабочий", Number(sensor.Value * 3600, 1), "м³/ч"],
        SensorQuantity.StandardVolumeFlowRate => ["объёмный расход приведённый", Number(sensor.Value * 3600, 1), "м³/ч"],
        SensorQuantity.Temperature => ["температура", Number(sensor.Value - 273.15, 1), "°C"],
        SensorQuantity.Density => ["плотность", Number(sensor.Value, 1), "кг/м³"],
        SensorQuantity.KinematicViscosity => ["вязкость", Number(sensor.Value * 1e6, 2), "сСт"],
        _ => throw new ArgumentOutOfRangeException(nameof(sensor))
    };

    private static void Table(StringBuilder text, string title, string[] header, IEnumerable<string[]> rows)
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
        text.Append($"| {string.Join(" | ", cells.Select(cell => cell.Replace("|", "\\|")))} |\n");

    private static string TonnesPerHour(double massFlowRate) => Number(massFlowRate * 3.6, 1);

    // Adding zero turns the negative zero left by rounding into a plain one.
    private static string Number(double value, int digits) =>
        (Math.Round(value, digits) + 0.0).ToString("F" + digits, CultureInfo.InvariantCulture);
}
