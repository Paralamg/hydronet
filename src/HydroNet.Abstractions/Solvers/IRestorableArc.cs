namespace HydroNet.Abstractions.Solvers;

/// <summary>
/// Двухполюсник, принятое состояние которого можно сохранить и восстановить. Шаг пользователя волнового расчёта
/// состоит из нескольких внутренних шагов и атомарен: при сбое на любом из них решатель возвращает принятое
/// состояние к началу шага. Поэтому <see cref="ITwoPortArc"/>-модель дуги в волновом расчёте обязана
/// реализовать этот интерфейс.
/// </summary>
public interface IRestorableArc
{
    /// <summary>Возвращает копию принятого состояния; рабочий слой не сохраняется.</summary>
    object SaveAcceptedState();

    /// <summary>Восстанавливает принятое состояние, полученное от <see cref="SaveAcceptedState"/> этой же дуги.</summary>
    /// <param name="state">Сохранённое состояние.</param>
    void RestoreAcceptedState(object state);
}
