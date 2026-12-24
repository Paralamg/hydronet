using CommunityToolkit.Diagnostics;
using HydroNet.Solvers.Numerics;

namespace HydroNet.Solvers.Network;

/// <summary>
/// Опоры давления компонент расчётного представления после исключения закрытых арок: временные опоры отсечённых
/// групп без заданного давления и волновых труб.
/// </summary>
/// <remarks>
/// Компонента — связная часть расчётных узлов по активным аркам, включая одиночные узлы. Её давления определены,
/// если в ней есть узел с заданным давлением или, на шаге по времени, волновая труба
/// (<see cref="WaveTwoPort"/>): характеристики трубы задают давление каждого её конца. Компоненте без них,
/// отсечённой закрытой аркой (закрытая арка соединяет её с другой компонентой), на шаге по времени назначается
/// временная опора — узел графа с наименьшим Id, давление которого МГГ не меняет. Публичный тип границы и
/// заданный расход опоры сохраняются. Закрытая петля или закрытая арка, оба конца которой остались в одной
/// компоненте, ничего не отсекает. Компоненты, связанные закрытыми арками, вместе должны иметь хотя бы одну опору:
/// иначе в сети нет заданного давления. Остальные компоненты без опоры недопустимы. Опорой служит только
/// <see cref="WaveTwoPort"/>: другой двухполюсник с накоплением массы внутри отсечённой группы не освобождает её
/// от временной опоры и от проверки баланса заданных расходов (<see cref="ValidateSupplies"/>).
/// </remarks>
internal sealed class PressureComponents
{
    /// <summary>Наибольшее число Id узлов в сообщении об ошибке.</summary>
    private const int MaxListedNodes = 10;

    private readonly bool[] _isReference;
    private readonly int[] _order;
    private readonly (int Start, int End)[] _groups;

    private PressureComponents(bool[] isReference, int[] order, (int Start, int End)[] groups, int[] references)
    {
        _isReference = isReference;
        _order = order;
        _groups = groups;
        References = references;
    }

    /// <summary>Временные опоры в порядке возрастания индекса компоненты; одна на отсечённую группу.</summary>
    public int[] References { get; }

    /// <summary>Находит компоненты по активным аркам и назначает временные опоры.</summary>
    /// <param name="network">Расчётное представление.</param>
    /// <param name="active">Активные (незакрытые) арки представления.</param>
    /// <param name="closed">Индексы закрытых арок представления.</param>
    /// <param name="dynamicStep">
    /// Расчёт шага по времени: волновая труба служит опорой своих концов, а группе без опоры, отсечённой закрытой
    /// аркой, назначается временная. В стационарном расчёте каждая компонента обязана содержать узел с заданным
    /// давлением.
    /// </param>
    /// <param name="isolated">Перед исключением из-за недостающей опоры получает индексы узлов этой части сети.</param>
    /// <returns>Опоры компонент.</returns>
    /// <remarks>Затраты O(N + M + K) времени и памяти для N узлов, M активных и K закрытых арок.</remarks>
    /// <exception cref="ArgumentException">
    /// В представлении нет узлов, в компоненте нет заданного давления (на шаге по времени — также волновой трубы, и
    /// компонента не отсечена закрытой аркой), в компонентах, связанных только закрытыми арками, нет ни одной опоры,
    /// либо в отсечённой группе нет узла графа.
    /// </exception>
    public static PressureComponents Analyze(ComputationalNetwork network, Branch[] active, int[] closed,
        bool dynamicStep, List<int>? isolated = null)
    {
        Guard.IsNotNull(network);
        Guard.IsNotNull(active);
        Guard.IsNotNull(closed);
        var count = network.NodeCount;
        Guard.IsGreaterThan(count, 0);

        // Adjacency of the active arcs in CSR form; a loop adds nothing to the connectivity.
        var offsets = new int[count + 1];
        foreach (var arc in active)
            if (arc.Start != arc.End)
            {
                offsets[arc.Start + 1]++;
                offsets[arc.End + 1]++;
            }

        for (var i = 0; i < count; i++)
            offsets[i + 1] += offsets[i];
        var neighbors = new int[offsets[count]];
        var fill = offsets[..count];
        foreach (var arc in active)
            if (arc.Start != arc.End)
            {
                neighbors[fill[arc.Start]++] = arc.End;
                neighbors[fill[arc.End]++] = arc.Start;
            }

        // Breadth-first labelling: order lists the nodes of each component contiguously, starts[c] is its first slot.
        var component = new int[count];
        Array.Fill(component, -1);
        var order = new int[count];
        var starts = new List<int>();
        var tail = 0;
        for (var seed = 0; seed < count; seed++)
        {
            if (component[seed] >= 0)
                continue;
            component[seed] = starts.Count;
            starts.Add(tail);
            order[tail++] = seed;
            for (var head = starts[^1]; head < tail; head++)
            {
                var node = order[head];
                for (var k = offsets[node]; k < offsets[node + 1]; k++)
                {
                    var neighbor = neighbors[k];
                    if (component[neighbor] >= 0)
                        continue;
                    component[neighbor] = component[seed];
                    order[tail++] = neighbor;
                }
            }
        }

        starts.Add(count);
        var supported = new bool[starts.Count - 1];
        for (var i = 0; i < count; i++)
            if (network.IsPressureKnown(i))
                supported[component[i]] = true;
        if (dynamicStep)
            foreach (var arc in active)
                if (arc is TwoPortBranch { Element: WaveTwoPort })
                    supported[component[arc.Start]] = supported[component[arc.End]] = true;

        // Only a component cut off by a closed arc may get a temporary reference: the arc joins it to another one.
        // A closed loop or a closed arc parallel to open ones cuts nothing.
        // Components joined by closed arcs form a bundle that must hold a support: otherwise the network has no given
        // pressure at all and would fail only at the opening.
        var cut = new bool[supported.Length];
        var bundle = new int[supported.Length];
        for (var c = 0; c < bundle.Length; c++)
            bundle[c] = c;
        if (dynamicStep)
            foreach (var index in closed)
            {
                var arc = network.Branches[index];
                var (start, end) = (component[arc.Start], component[arc.End]);
                if (start == end)
                    continue;
                cut[start] = cut[end] = true;
                var (a, b) = (Find(bundle, start), Find(bundle, end));
                if (a != b)
                    bundle[Math.Max(a, b)] = Math.Min(a, b);
            }

        var bundleSupported = new bool[supported.Length];
        for (var c = 0; c < supported.Length; c++)
            if (supported[c])
                bundleSupported[Find(bundle, c)] = true;
        for (var c = 0; c < supported.Length; c++)
        {
            if (!cut[c] || bundleSupported[Find(bundle, c)])
                continue;
            var root = Find(bundle, c);
            var slots = new List<int>();
            for (var other = 0; other < supported.Length; other++)
                if (Find(bundle, other) == root)
                    for (var k = starts[other]; k < starts[other + 1]; k++)
                        slots.Add(order[k]);
            isolated?.AddRange(slots);
            var nodes = ListNodes(network, [.. slots], 0, slots.Count);
            throw new ArgumentException(
                $"В частях сети, связанных только закрытыми арками (узлы {nodes}), нет заданного давления.");
        }

        var isReference = new bool[count];
        var groups = new List<(int Start, int End)>();
        var references = new List<int>();
        for (var c = 0; c < supported.Length; c++)
        {
            if (supported[c])
                continue;
            var (start, end) = (starts[c], starts[c + 1]);
            // The first slot holds the lowest index of the component, a graph node if the component has one.
            if (!cut[c])
            {
                isolated?.AddRange(order[start..end]);
                var nodes = ListNodes(network, order, start, end);
                throw new ArgumentException(nodes.Length > 0
                    ? $"В компоненте (узлы {nodes}) нет заданного давления."
                    : $"В компоненте узла {NodeLabel(network, active, order[start])} нет заданного давления.");
            }

            var reference = -1;
            for (var k = start; k < end; k++)
                if (network.GraphNode(order[k]) is { } node &&
                    (reference < 0 || node.Id < network.GraphNode(reference)!.Id))
                    reference = order[k];
            if (reference < 0)
                throw new ArgumentException(
                    $"В отсечённой компоненте узла {NodeLabel(network, active, order[start])} нет узла графа для опоры давления.");

            isReference[reference] = true;
            groups.Add((start, end));
            references.Add(reference);
        }

        return new PressureComponents(isReference, order, [.. groups], [.. references]);
    }

    /// <summary>Корень множества компоненты в лесе непересекающихся множеств со сжатием пути.</summary>
    /// <param name="parent">Родители компонент; корень указывает сам на себя.</param>
    /// <param name="c">Индекс компоненты.</param>
    private static int Find(int[] parent, int c)
    {
        var root = c;
        while (parent[root] != root)
            root = parent[root];
        while (parent[c] != root)
            (parent[c], c) = (root, parent[c]);
        return root;
    }

    /// <summary>Показывает, что давление узла — временная опора отсечённой группы.</summary>
    /// <param name="node">Индекс расчётного узла.</param>
    public bool IsReference(int node) => _isReference[node];

    /// <summary>
    /// Проверяет совместимость внешних расходов каждой отсечённой группы: сумма заданных расходов с учётом знаков,
    /// кг/с, должна укладываться в допуск.
    /// </summary>
    /// <param name="network">Расчётное представление с текущими заданными расходами узлов.</param>
    /// <param name="tolerance">Абсолютный допуск дисбаланса, кг/с.</param>
    /// <param name="isolated">Перед исключением получает индексы узлов группы.</param>
    /// <remarks>
    /// Каждая группа проверяется отдельно, поэтому дисбалансы разных групп друг друга не компенсируют.
    /// Затраты O(N) по узлам отсечённых групп.
    /// </remarks>
    /// <exception cref="ArgumentException">Дисбаланс группы неконечен или превышает допуск.</exception>
    public void ValidateSupplies(ComputationalNetwork network, double tolerance, List<int>? isolated = null)
    {
        foreach (var (start, end) in _groups)
        {
            var sum = new CompensatedSum();
            for (var k = start; k < end; k++)
                sum.Add(network.ExternalFlow(_order[k]));
            var imbalance = sum.Value;
            if (Math.Abs(imbalance) <= tolerance)
                continue;

            isolated?.AddRange(_order[start..end]);
            var nodes = ListNodes(network, _order, start, end);
            throw new ArgumentException(
                $"Отсечённая часть сети без заданного давления и волновых труб (узлы {nodes}) имеет дисбаланс " +
                $"внешних расходов {imbalance:G6} кг/с.");
        }
    }

    /// <summary>
    /// Id узлов графа компоненты по возрастанию через запятую, не больше <see cref="MaxListedNodes"/>, с числом
    /// остальных; пустая строка, если узлов графа в компоненте нет.
    /// </summary>
    /// <param name="network">Расчётное представление.</param>
    /// <param name="order">Индексы расчётных узлов, сгруппированные по компонентам.</param>
    /// <param name="start">Первая позиция компоненты в <paramref name="order"/>.</param>
    /// <param name="end">Позиция после последней.</param>
    private static string ListNodes(ComputationalNetwork network, int[] order, int start, int end)
    {
        var ids = new List<long>(end - start);
        for (var k = start; k < end; k++)
            if (network.GraphNode(order[k]) is { } node)
                ids.Add(node.Id);
        ids.Sort();
        var listed = string.Join(", ", ids.Take(MaxListedNodes));
        if (ids.Count > MaxListedNodes)
            listed += $" и ещё {ids.Count - MaxListedNodes}";
        return listed;
    }

    /// <summary>Идентификатор узла графа или «#индекс (дуга id)» для дополнительного расчётного узла.</summary>
    /// <param name="network">Расчётное представление.</param>
    /// <param name="arcs">Арки, среди которых ищется владелец дополнительного узла.</param>
    /// <param name="index">Индекс расчётного узла.</param>
    public static string NodeLabel(ComputationalNetwork network, IReadOnlyList<Branch> arcs, int index)
    {
        if (network.GraphNode(index) is { } node)
            return node.Id.ToString();
        var owner = arcs.FirstOrDefault(arc => arc.Start == index || arc.End == index);
        return owner is null ? $"#{index}" : $"#{index} (дуга {owner.ArcId})";
    }
}
