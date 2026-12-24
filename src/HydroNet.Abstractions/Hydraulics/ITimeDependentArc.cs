namespace HydroNet.Abstractions.Hydraulics;

/// <summary>Дуга, управление которой само меняется во времени, например насос во время пуска или останова.</summary>
/// <remarks>
/// Нестационарный решатель продвигает её в начале каждого внутреннего шага, поэтому гидравлика шага использует
/// управление на его конец. При отказе шага пользователя решатель возвращает сохранённое состояние. Стационарный
/// расчёт время не продвигает. Методы не должны выделять память.
/// </remarks>
public interface ITimeDependentArc
{
    /// <summary>Продвигает управление на внутренний шаг.</summary>
    /// <param name="timeStep">Положительная длительность шага, с.</param>
    void Advance(double timeStep);

    /// <summary>Запоминает управление в самой модели; прежняя копия теряется.</summary>
    void SaveTimeState();

    /// <summary>Возвращает управление последнего <see cref="SaveTimeState"/>.</summary>
    void RestoreTimeState();
}
