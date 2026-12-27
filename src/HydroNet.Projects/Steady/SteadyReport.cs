using System.Globalization;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Diagnostics;
using HydroNet.Projects.Description;
using HydroNet.Projects.Validation;

namespace HydroNet.Projects.Steady;

/// <summary>Отчёты о стационарном режиме. Числа не зависят от языка системы.</summary>
public static class SteadyReport
{
    /// <summary>Отчёт для чтения: таблицы Markdown в инженерных единицах, давления избыточные.</summary>
    /// <param name="r">Результат расчёта.</param>
    public static string ToMarkdown(SteadyResult r)
    {
        Guard.IsNotNull(r);
        var text = new StringBuilder();
        text.Append($"# Стационарный режим «{Label.OneLine(r.Regime)}»\n\n");
        text.Append($"Давления избыточные, атмосферное — {Number(r.AtmosphericPressure, 0)} Па. Знак расхода: подача в узел и " +
                    "течение от начала к концу положительны.\n");

        Table(text, "Узлы", ["Id", "Узел", "Давление, МПа", "Температура, °C", "Внешний расход, т/ч"],
            r.Nodes.Select(node => new[]
            {
                $"{node.Id}", node.Name ?? "", Gauge(node.Pressure), Number(node.Temperature - 273.15, 1), TonnesPerHour(node.ExternalMassFlowRate)
            }));
        Table(text, "Трубы",
            ["Id", "Труба", "Расход, м³/ч", "Расход, т/ч", "Давление в начале, МПа", "Давление в конце, МПа",
                "Наименьшее давление, МПа", "Место наименьшего, км"],
            r.Pipes.Select(pipe => new[]
            {
                $"{pipe.Id}", pipe.Name ?? "", Number(pipe.WorkingVolumeFlowRate * 3600, 1), TonnesPerHour(pipe.MassFlowRate),
                Gauge(pipe.InletPressure), Gauge(pipe.OutletPressure), Gauge(pipe.MinPressure),
                Number(pipe.MinPressurePosition / 1000, 1)
            }));
        Table(text, "Оборудование", ["Id", "Объект", "Расход, т/ч", "Изменение давления, МПа", "Состояние"],
            r.Equipment.Select(equipment => new[]
            {
                $"{equipment.Id}", equipment.Name ?? "", TonnesPerHour(equipment.MassFlowRate), Number(equipment.PressureChange / 1e6, 3),
                equipment.IsClosed ? "остановлен или закрыт" : "в работе"
            }));
        Table(text, "Точки данных", ["Id", "Имя", "Величина", "Значение", "Единица"],
            r.DataPoints.Select(point => (string[])[$"{point.Id}", point.Name ?? "", .. Describe(point)]));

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
            Version = 1, r.Regime, r.AtmosphericPressure, r.Nodes, r.Pipes, r.Equipment, r.DataPoints, r.Notes
        }, ReportJson.Options);
    }

    private static string[] Describe(DataPointValue point) => point.Quantity switch
    {
        DataPointQuantity.GaugePressure => ["давление избыточное", Number(point.Value / 1e6, 3), "МПа"],
        DataPointQuantity.AbsolutePressure => ["давление абсолютное", Number(point.Value / 1e6, 3), "МПа"],
        DataPointQuantity.MassFlowRate => ["массовый расход", TonnesPerHour(point.Value), "т/ч"],
        DataPointQuantity.WorkingVolumeFlowRate => ["объёмный расход рабочий", Number(point.Value * 3600, 1), "м³/ч"],
        DataPointQuantity.StandardVolumeFlowRate => ["объёмный расход приведённый", Number(point.Value * 3600, 1), "м³/ч"],
        DataPointQuantity.Temperature => ["температура", Number(point.Value - 273.15, 1), "°C"],
        DataPointQuantity.Density => ["плотность", Number(point.Value, 1), "кг/м³"],
        DataPointQuantity.KinematicViscosity => ["вязкость", Number(point.Value * 1e6, 2), "сСт"],
        DataPointQuantity.Frequency => ["частота", Number(point.Value, 3), "доля"],
        DataPointQuantity.Opening => ["открытие", Number(point.Value, 3), "доля"],
        _ => throw new ArgumentOutOfRangeException(nameof(point))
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
        text.Append($"| {string.Join(" | ", cells.Select(cell => Label.OneLine(cell).Replace("|", "\\|")))} |\n");

    private static string TonnesPerHour(double massFlowRate) => Number(massFlowRate * 3.6, 1);

    // Adding zero turns the negative zero left by rounding into a plain one.
    private static string Number(double value, int digits) =>
        (Math.Round(value, digits) + 0.0).ToString("F" + digits, CultureInfo.InvariantCulture);
}
