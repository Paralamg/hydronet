using HydroNet.Models.Pipes;

namespace HydroNet.Projects.Description;

/// <summary>Профиль трассы. На него могут ссылаться несколько труб.</summary>
/// <param name="Id">Номер больше нуля, уникальный среди профилей.</param>
/// <param name="Points">
/// Не меньше двух точек по возрастанию координаты: положение на трассе и отметка, м. Первая координата не обязана быть нулём.
/// </param>
/// <param name="Name">Имя или <see langword="null"/>.</param>
public sealed record ProfileDescription(long Id, IReadOnlyList<ElevationPoint> Points, string? Name = null);
