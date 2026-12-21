namespace HydroNet.Abstractions.Solvers;

/// <summary>Положение партии в волновой трубе.</summary>
/// <param name="Batch">Партия, занимающая интервал.</param>
/// <param name="Start">Координата начала партии от начала трубы, м.</param>
/// <param name="End">Координата конца партии от начала трубы, м.</param>
public sealed record WaveBatchPosition(WaveBatch Batch, double Start, double End);

/// <summary>Снимок положения партий и запасов волновой трубы.</summary>
/// <param name="Batches">Партии в порядке координат от начала трубы. Построение снимка занимает O(числа ячеек + числа партий).</param>
/// <param name="HydraulicMass">Запас по плотностям гидравлических ячеек, кг.</param>
/// <param name="RelativeMassError">Модуль разности запасов транспорта и гидравлики, делённый на гидравлический запас.</param>
public sealed record WaveBatchProfile(
    IReadOnlyList<WaveBatchPosition> Batches,
    double HydraulicMass,
    double RelativeMassError);
