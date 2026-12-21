namespace HydroNet.Abstractions.Hydraulics;

/// <summary>Дуга, которую можно полностью закрыть, например задвижка.</summary>
/// <remarks>
/// Закрытая дуга не участвует в уравнениях гидравлического расчёта: массовый расход на обоих её концах
/// равен точно 0 кг/с при любом перепаде давления, а каждый конец имеет абсолютное давление своего узла, Па.
/// Открытая дуга подчиняется собственному закону <see cref="IHydraulicSolver.SolveHydraulic"/>.
/// </remarks>
public interface IClosableArc
{
    /// <summary>Показывает, что дуга полностью закрыта.</summary>
    bool IsClosed { get; }
}
