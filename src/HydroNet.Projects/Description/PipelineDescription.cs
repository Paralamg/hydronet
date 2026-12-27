namespace HydroNet.Projects.Description;

/// <summary>Неизменяемое описание трубопровода. Все величины в СИ, давления абсолютные.</summary>
/// <param name="Nodes">Узлы.</param>
/// <param name="Pipes">Трубы. Номера труб и оборудования не должны совпадать между собой; с номерами узлов могут.</param>
/// <param name="Equipment">Насосы, задвижки, обратные клапаны и местные сопротивления.</param>
/// <param name="Profiles">Профили трасс.</param>
/// <param name="Oils">Паспорта нефтей.</param>
/// <param name="DataPoints">Точки данных.</param>
/// <param name="AtmosphericPressure">Атмосферное давление, Па. Связывает избыточное давление с абсолютным.</param>
/// <param name="DefaultMaxGap">
/// Допустимое молчание точек данных без своего <see cref="DataPointDescription.MaxGap"/>, с. На положение оборудования не
/// действует. <see langword="null"/> — значение проверки архива.
/// </param>
/// <remarks>Порядок объектов в списках не влияет на результат расчёта. Описание проверяет <see cref="PipelineProject"/>.</remarks>
public sealed record PipelineDescription(
    IReadOnlyList<NodeDescription> Nodes,
    IReadOnlyList<PipeDescription> Pipes,
    IReadOnlyList<EquipmentDescription> Equipment,
    IReadOnlyList<ProfileDescription> Profiles,
    IReadOnlyList<OilDescription> Oils,
    IReadOnlyList<DataPointDescription> DataPoints,
    double AtmosphericPressure = 101325,
    double? DefaultMaxGap = null);
