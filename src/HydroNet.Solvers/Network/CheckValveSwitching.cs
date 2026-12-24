using HydroNet.Solvers.Numerics;

namespace HydroNet.Solvers.Network;

/// <summary>Переключения обратных клапанов одного гидравлического расчёта.</summary>
/// <remarks>
/// Обычно за проход переключаются все клапаны, положение которых противоречит решению. Если набор положений
/// повторился, дальше за проход переключается один клапан с наименьшим Id дуги. Число проходов ограничено 10 + 2K для K клапанов. Создаётся при первом переключении, затраты O(K) на проход.
/// </remarks>
internal sealed class CheckValveSwitching
{
    private readonly ComputationalNetwork _network;
    private readonly int _limit;
    private readonly HashSet<string> _seen;
    private bool _oneByOne;
    private int _passes;

    /// <param name="network">Расчётное представление с клапанами в исходном положении.</param>
    public CheckValveSwitching(ComputationalNetwork network)
    {
        _network = network;
        _limit = 10 + 2 * network.CheckValves.Count;
        _seen = [Positions()];
    }

    /// <summary>Переключает клапаны, положение которых противоречит решению, и перечитывает режим закрытия.</summary>
    /// <param name="violators">
    /// Индексы в <see cref="ComputationalNetwork.CheckValves"/>: непустой список только открытых или только закрытых.
    /// </param>
    /// <exception cref="InvalidOperationException">Положения не установились за допустимое число проходов.</exception>
    public void Switch(List<int> violators)
    {
        int[] switched = _oneByOne ? [violators.MinBy(ArcId)] : [.. violators];
        Apply(switched, close: !IsClosed(switched[0]));
    }

    /// <summary>Открывает клапаны, через которые часть сети без опоры давления или баланса может получить расход.</summary>
    /// <param name="isolated">Индексы расчётных узлов этой части.</param>
    /// <param name="tolerance">Допуск суммы внешних расходов части, кг/с.</param>
    /// <returns><see langword="false"/>, если подходящих закрытых клапанов на границе части нет.</returns>
    /// <remarks>
    /// При нехватке нефти открываются клапаны внутрь части, при избытке — наружу. Если внешних расходов нет, подходит
    /// любое направление: открытый клапан только задаёт давление. Лишние из открытых закроет следующая проверка.
    /// Клапаны других частей не меняются. Затраты O(N + K) для N узлов сети.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Положения не установились за допустимое число проходов.</exception>
    public bool TryRecover(List<int> isolated, double tolerance)
    {
        var inside = new bool[_network.NodeCount];
        var supply = new CompensatedSum();
        foreach (var node in isolated)
        {
            inside[node] = true;
            supply.Add(_network.ExternalFlow(node));
        }

        var inward = new List<int>();
        var outward = new List<int>();
        for (var i = 0; i < _network.CheckValves.Count; i++)
        {
            var branch = _network.Branches[_network.CheckValves[i].Branch];
            if (IsClosed(i) && inside[branch.Start] != inside[branch.End])
                (inside[branch.End] ? inward : outward).Add(i);
        }

        var opened = supply.Value < -tolerance ? inward
            : supply.Value > tolerance ? outward
            : inward.Count > 0 ? inward : outward;
        if (opened.Count == 0)
            return false;

        Apply([.. opened], close: false);
        return true;
    }

    /// <summary>Id дуг закрытых клапанов по возрастанию через запятую.</summary>
    public string ClosedValves() => List(Enumerable.Range(0, _network.CheckValves.Count).Where(IsClosed));

    private void Apply(int[] valves, bool close)
    {
        if (++_passes > _limit)
            throw new InvalidOperationException(
                $"Положение обратных клапанов не установилось за {_limit} проходов. " +
                $"Переключаются клапаны: {List(valves)}.");

        foreach (var index in valves)
            _network.CheckValves[index].Arc.SetClosed(close);
        _network.RefreshClosures();
        if (!_seen.Add(Positions()))
            _oneByOne = true;
    }

    private bool IsClosed(int index) => _network.CheckValves[index].Arc.IsClosed;

    private long ArcId(int index) => _network.Branches[_network.CheckValves[index].Branch].ArcId;

    private string List(IEnumerable<int> valves) => string.Join(", ", valves.Select(ArcId).Order());

    private string Positions() =>
        string.Create(_network.CheckValves.Count, this, (text, self) =>
        {
            for (var i = 0; i < text.Length; i++)
                text[i] = self.IsClosed(i) ? '1' : '0';
        });
}
