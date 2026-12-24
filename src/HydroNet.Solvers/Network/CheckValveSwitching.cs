
namespace HydroNet.Solvers.Network;

/// <summary>Переключения обратных клапанов одного гидравлического расчёта.</summary>
/// <remarks>
/// Обычно за проход переключаются все клапаны, положение которых противоречит решению. Если набор положений
/// повторился или совместное закрытие отсекло часть сети, дальше за проход переключается один клапан с наименьшим Id
/// дуги. Число проходов ограничено 10 + 2K для K клапанов. Создаётся при первом переключении, затраты O(K) на проход.
/// </remarks>
internal sealed class CheckValveSwitching
{
    private readonly ComputationalNetwork _network;
    private readonly int _limit;
    private readonly HashSet<string> _seen;
    private readonly HashSet<int> _recovered = [];
    private int[] _lastClosed = [];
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
        var close = !IsClosed(switched[0]);
        Apply(switched, close);
        _lastClosed = close ? switched : [];
        if (!_seen.Add(Positions()))
            _oneByOne = true;
    }

    /// <summary>Меняет положения после отказа из-за части сети без опоры давления или с несовместимым балансом.</summary>
    /// <returns><see langword="false"/>, если других положений для проверки нет.</returns>
    /// <remarks>
    /// Если последним проходом закрылось несколько клапанов, закрытым остаётся один: узел между двумя клапанами подряд
    /// отсекает только их совместное закрытие. Иначе открываются остальные закрытые клапаны: через них часть сети
    /// может получить расход. Для каждого последним закрытого клапана это делается один раз.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Положения не установились за допустимое число проходов.</exception>
    public bool TryRecover()
    {
        int[] opened;
        if (_lastClosed.Length > 1)
        {
            var kept = _lastClosed.MinBy(ArcId);
            opened = [.. _lastClosed.Where(index => index != kept)];
            _lastClosed = [kept];
        }
        else
        {
            opened = [.. Enumerable.Range(0, _network.CheckValves.Count).Where(IsClosed).Except(_lastClosed)];
            if (opened.Length == 0 || !_recovered.Add(_lastClosed is [var last] ? last : -1))
                return false;
        }

        _oneByOne = true;
        Apply(opened, close: false);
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
