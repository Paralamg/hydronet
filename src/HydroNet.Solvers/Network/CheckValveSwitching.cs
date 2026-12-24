using HydroNet.Abstractions.Hydraulics;

namespace HydroNet.Solvers.Network;

/// <summary>Переключения обратных клапанов одного гидравлического расчёта.</summary>
/// <param name="network">Расчётное представление с клапанами.</param>
/// <remarks>Создаётся при первом переключении. Затраты O(K) на проход для K клапанов.</remarks>
internal sealed class CheckValveSwitching(ComputationalNetwork network)
{
    private readonly int _limit = 10 + 2 * network.CheckValves.Count;
    private int _passes;

    /// <summary>Меняет положение клапанов и перечитывает режим закрытия представления.</summary>
    /// <param name="violators">Индексы клапанов в <see cref="ComputationalNetwork.CheckValves"/>, не пустой список.</param>
    /// <exception cref="InvalidOperationException">Положения не установились за 10 + 2K проходов.</exception>
    public void Switch(List<int> violators)
    {
        if (++_passes > _limit)
            throw new InvalidOperationException(
                $"Положение обратных клапанов не установилось за {_limit} проходов. " +
                $"Переключаются клапаны: {string.Join(", ", violators.Select(ArcId).Order())}.");

        foreach (var index in violators)
            Toggle(index);
        network.RefreshClosures();
    }

    private long ArcId(int index) => network.Branches[network.CheckValves[index].Branch].ArcId;

    private void Toggle(int index)
    {
        var valve = network.CheckValves[index].Arc;
        valve.SetClosed(!valve.IsClosed);
    }
}
