namespace HydroNet.Projects.Description;

/// <summary>Режим работы: граничные условия и положение оборудования.</summary>
/// <param name="Name">Имя режима.</param>
/// <param name="Boundaries">
/// Условия по именам узлов. Узел без условия внутренний: внешнего расхода у него нет.
/// Нужны хотя бы одна подача и хотя бы одно заданное давление.
/// </param>
/// <param name="EquipmentPositions">
/// Относительная частота насоса (0 — остановлен, 1 — номинальная) или степень открытия задвижки от 0 до 1.
/// Для оборудования, которого нет в словаре, принимается 1.
/// </param>
public sealed record OperatingRegime(
    string Name,
    IReadOnlyDictionary<string, BoundaryCondition> Boundaries,
    IReadOnlyDictionary<string, double> EquipmentPositions);
