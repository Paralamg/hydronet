namespace HydroNet.Projects.Description;

/// <summary>Неизменяемое описание трубопровода. Все величины в СИ, давления абсолютные.</summary>
/// <param name="Nodes">Имена узлов.</param>
/// <param name="Pipes">Трубы. Имена труб и оборудования не должны совпадать между собой.</param>
/// <param name="Equipment">Насосы, задвижки, обратные клапаны и местные сопротивления.</param>
/// <param name="Oils">Паспорта нефтей.</param>
/// <param name="Sensors">Датчики.</param>
/// <param name="AtmosphericPressure">Атмосферное давление, Па. Связывает избыточное давление с абсолютным.</param>
/// <remarks>Порядок объектов в списках не влияет на результат расчёта. Описание проверяет <see cref="PipelineProject"/>.</remarks>
public sealed record PipelineDescription(
    IReadOnlyList<string> Nodes,
    IReadOnlyList<PipeDescription> Pipes,
    IReadOnlyList<EquipmentDescription> Equipment,
    IReadOnlyList<OilDescription> Oils,
    IReadOnlyList<SensorDescription> Sensors,
    double AtmosphericPressure = 101325);
