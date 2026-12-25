using HydroNet.Models.Pipes;

namespace HydroNet.Projects.Description;

/// <summary>Описание трубы постоянного диаметра.</summary>
/// <param name="Name">Имя трубы.</param>
/// <param name="From">Узел начала. Расход от начала к концу положителен.</param>
/// <param name="To">Узел конца.</param>
/// <param name="InnerDiameter">Внутренний диаметр, м.</param>
/// <param name="Roughness">Эквивалентная шероховатость, м; ноль — гладкая труба.</param>
/// <param name="Profile">
/// Точки профиля по возрастанию координаты. Координата — положение на трассе, м; первая не обязана быть нулём.
/// Длина трубы равна разности крайних координат.
/// </param>
/// <param name="GridStep">Наибольший шаг расчётной сетки, м.</param>
/// <param name="FrictionMultiplier">Безразмерный множитель коэффициента гидравлического сопротивления.</param>
public sealed record PipeDescription(
    string Name,
    string From,
    string To,
    double InnerDiameter,
    double Roughness,
    IReadOnlyList<ElevationPoint> Profile,
    double GridStep = 500,
    double FrictionMultiplier = 1);
