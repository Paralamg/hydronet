namespace HydroNet.Models.Arcs;

/// <summary>Управление насоса: текущая относительная частота и её незавершённый линейный ход.</summary>
/// <param name="Frequency">Текущая относительная частота, 0 — остановлен.</param>
/// <param name="From">Частота в начале хода.</param>
/// <param name="Target">Частота в конце хода.</param>
/// <param name="Duration">Длительность хода, с.</param>
/// <param name="Elapsed">Время от начала хода, с.</param>
/// <param name="IsChanging">Ход не закончен; иначе параметры хода равны нулю.</param>
internal readonly record struct PumpControl(double Frequency, double From = 0, double Target = 0, double Duration = 0,
    double Elapsed = 0, bool IsChanging = false);
