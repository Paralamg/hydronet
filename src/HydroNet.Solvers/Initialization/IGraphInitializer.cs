using HydroNet.Network;

namespace HydroNet.Solvers.Initialization;

/// <summary>Подготавливает начальное состояние для стационарного расчёта сети.</summary>
public interface IGraphInitializer
{
    /// <summary>Общее заполнение, полученное при последнем успешном вызове <see cref="Initialize"/>.</summary>
    /// <exception cref="InvalidOperationException">Инициализация ещё не завершалась успешно.</exception>
    InitialFill Fill { get; }

    /// <summary>Заполняет расчётные состояния узлов и концов дуг перед первой итерацией.</summary>
    /// <param name="graph">Граф с расчётными моделями и исходными условиями поставщиков.</param>
    void Initialize(Graph graph);
}
