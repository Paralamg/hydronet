namespace HydroNet.Solvers.Dynamic;

/// <summary>
/// Скорость волны трубы при среднем давлении принятого слоя отличается от замороженной больше допуска
/// <see cref="WaveOptions.WaveSpeedTolerance"/>: сетка трубы построена под устаревшую c. Расчёт продолжается; чтобы
/// перестроить сетку, выполните стационарный расчёт и повторный <see cref="DynamicSolver.Initialize(HydroNet.Network.Graph, WaveOptions, double)"/>.
/// </summary>
/// <param name="ArcId">Id дуги трубы.</param>
/// <param name="FrozenWaveSpeed">Замороженная скорость волны, по которой построена сетка, м/с.</param>
/// <param name="CurrentWaveSpeed">Скорость волны при среднем давлении принятого слоя, м/с.</param>
public sealed record WaveSpeedWarning(long ArcId, double FrozenWaveSpeed, double CurrentWaveSpeed);
