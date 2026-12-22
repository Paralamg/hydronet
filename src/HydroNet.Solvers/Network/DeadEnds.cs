using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Solvers.Hydraulic;

namespace HydroNet.Solvers.Network;

/// <summary>
/// Тупиковые ветви расчётного представления после исключения закрытых арок: узлы с точно нулевым расходом, которые
/// исключаются из узловой системы МГГ вместе со своими арками и получают давление после сходимости.
/// </summary>
/// <remarks>
/// <para>
/// Кандидат — узел без заданного давления, не временная опора (<see cref="PressureComponents.IsReference"/>), с
/// заданным расходом, точно равным нулю, и без активной петли. Кандидат-лист с одной активной аркой (петли не
/// считаются) отсекается, если эта арка допускает решение при нулевом расходе: арка с законом
/// (<see cref="LawBranch"/>) или стационарная сегментированная труба (<see cref="SegmentedTwoPort"/>). Отсечение
/// повторяется, пока появляются новые листья, поэтому висячее поддерево снимается целиком. Волновая труба
/// (<see cref="WaveTwoPort"/>) и другие двухполюсники с накоплением массы отсечение останавливают: их концы остаются
/// в системе.
/// </para>
/// <para>
/// Расход отсечённой арки точно ноль: у листа нет других арок и подачи, а балансы его потомков уже замкнуты нулём.
/// Узлы с заданным давлением и временные опоры не отсекаются, поэтому каждая компонента сохраняет свою опору.
/// </para>
/// </remarks>
internal sealed class DeadEnds
{
    private readonly bool[] _zeroFlow;

    private DeadEnds(bool[] zeroFlow, int[] nodes, int[] arcs)
    {
        _zeroFlow = zeroFlow;
        Nodes = nodes;
        Arcs = arcs;
    }

    /// <summary>Отсечённые узлы в порядке отсечения: от листьев к корню.</summary>
    public int[] Nodes { get; }

    /// <summary>
    /// Индекс арки в массиве активных арок <see cref="Analyze"/>, через которую отсечён узел <see cref="Nodes"/> с тем
    /// же номером; другой конец арки отсекается позже или остаётся в системе.
    /// </summary>
    public int[] Arcs { get; }

    /// <summary>Отсекает тупиковые ветви по активным аркам.</summary>
    /// <param name="network">Расчётное представление с текущими заданными расходами узлов.</param>
    /// <param name="active">Активные (незакрытые) арки представления.</param>
    /// <param name="components">Опоры компонент: временные опоры не отсекаются.</param>
    /// <returns>Отсечённые узлы и арки.</returns>
    /// <remarks>Затраты O(N + M) времени и памяти для N узлов и M активных арок.</remarks>
    public static DeadEnds Analyze(ComputationalNetwork network, Branch[] active, PressureComponents components)
    {
        Guard.IsNotNull(network);
        Guard.IsNotNull(active);
        Guard.IsNotNull(components);
        var count = network.NodeCount;

        var zeroFlow = new bool[count];
        var candidate = new bool[count];
        for (var i = 0; i < count; i++)
        {
            zeroFlow[i] = !network.IsPressureKnown(i) && network.ExternalFlow(i) == 0;
            candidate[i] = zeroFlow[i] && !components.IsReference(i);
        }

        // Incident arcs in CSR form; a loop blocks its node instead of counting towards its degree.
        var offsets = new int[count + 1];
        foreach (var arc in active)
            if (arc.Start == arc.End)
                candidate[arc.Start] = false;
            else
            {
                offsets[arc.Start + 1]++;
                offsets[arc.End + 1]++;
            }

        for (var i = 0; i < count; i++)
            offsets[i + 1] += offsets[i];
        var incident = new int[offsets[count]];
        var fill = offsets[..count];
        for (var k = 0; k < active.Length; k++)
        {
            var arc = active[k];
            if (arc.Start == arc.End)
                continue;
            incident[fill[arc.Start]++] = k;
            incident[fill[arc.End]++] = k;
        }

        var degree = new int[count];
        for (var i = 0; i < count; i++)
            degree[i] = offsets[i + 1] - offsets[i];

        var removed = new bool[active.Length];
        var queue = new Queue<int>();
        for (var i = 0; i < count; i++)
            if (candidate[i] && degree[i] == 1)
                queue.Enqueue(i);

        var nodes = new List<int>();
        var arcs = new List<int>();
        while (queue.TryDequeue(out var node))
        {
            if (degree[node] != 1)
                continue;
            var k = offsets[node];
            while (removed[incident[k]])
                k++;
            var index = incident[k];
            var arc = active[index];
            // A wave pipe anchors its ends; another two-port may store mass, so its end flows need not vanish.
            if (!IsPeelable(arc))
                continue;

            removed[index] = true;
            degree[node] = 0;
            nodes.Add(node);
            arcs.Add(index);
            var other = arc.Start == node ? arc.End : arc.Start;
            if (--degree[other] == 1 && candidate[other])
                queue.Enqueue(other);
        }

        return new DeadEnds(zeroFlow, [.. nodes], [.. arcs]);
    }

    /// <summary>Арка решается при нулевом расходе относительно давления одного конца.</summary>
    private static bool IsPeelable(Branch arc) =>
        arc is LawBranch or TwoPortBranch { Element: SegmentedTwoPort };

    /// <summary>
    /// Показывает, что нулевые заданные расходы узлов без заданного давления совпадают с теми, по которым построено
    /// отсечение; иначе его нужно построить заново.
    /// </summary>
    /// <param name="network">Расчётное представление того же числа узлов.</param>
    /// <remarks>Затраты O(N).</remarks>
    public bool Matches(ComputationalNetwork network)
    {
        Guard.IsNotNull(network);
        for (var i = 0; i < _zeroFlow.Length; i++)
            if ((!network.IsPressureKnown(i) && network.ExternalFlow(i) == 0) != _zeroFlow[i])
                return false;
        return true;
    }

    /// <summary>
    /// Решает закон арки при нулевом расходе относительно давления одного конца по давлению другого скалярным
    /// методом Ньютона.
    /// </summary>
    /// <typeparam name="TLaw">Закон арки при нулевом расходе.</typeparam>
    /// <param name="law">Закон арки при нулевом расходе.</param>
    /// <param name="known">Давление известного конца, Па; оно же начальное приближение неизвестного.</param>
    /// <param name="unknownIsOutlet">Неизвестно давление конца арки; иначе — начала.</param>
    /// <param name="options">
    /// Точность: |F| не больше <see cref="HydraulicOptions.PressureAccuracy"/>, поправка не больше
    /// <see cref="HydraulicOptions.PressureAccuracy"/> + <see cref="HydraulicOptions.RelativeAccuracy"/>·|p|; не больше
    /// <see cref="HydraulicOptions.MaxIterations"/> поправок.
    /// </param>
    /// <param name="arcId">Идентификатор дуги для сообщений.</param>
    /// <returns>Давление неизвестного конца, Па; закон последний раз вычислен именно при нём.</returns>
    /// <exception cref="InvalidOperationException">
    /// Неконечная невязка или производная, закон не зависит от давления неизвестного конца, недопустимое давление или
    /// точность не достигнута.
    /// </exception>
    public static double SolvePressure<TLaw>(TLaw law, double known, bool unknownIsOutlet, HydraulicOptions options,
        long arcId) where TLaw : IZeroFlowLaw
    {
        var pressure = known;
        for (var iteration = 0; ; iteration++)
        {
            var parameters = unknownIsOutlet ? law.Solve(known, pressure) : law.Solve(pressure, known);
            var derivative = unknownIsOutlet ? parameters.OutletPressureDerivative : parameters.InletPressureDerivative;
            if (!double.IsFinite(parameters.Factor) || !double.IsFinite(derivative))
                throw new InvalidOperationException($"У дуги {arcId} неконечная невязка или производная.");
            if (derivative == 0)
                throw new InvalidOperationException(
                    $"У дуги {arcId} закон при нулевом расходе не зависит от давления тупикового узла.");

            var step = -parameters.Factor / derivative;
            if (Math.Abs(parameters.Factor) <= options.PressureAccuracy &&
                Math.Abs(step) <= options.PressureAccuracy + options.RelativeAccuracy * Math.Abs(pressure))
                return pressure;
            if (iteration == options.MaxIterations)
                throw new InvalidOperationException(
                    $"Давление тупикового узла дуги {arcId} не найдено. Лимит итераций: {options.MaxIterations}.");

            pressure += step;
            if (!double.IsFinite(pressure) || pressure <= 0)
                throw new InvalidOperationException($"Поправка дала недопустимое давление тупикового узла дуги {arcId}.");
        }
    }
}

/// <summary>Закон арки F(p_нач, p_кон, 0) при нулевом расходе для <see cref="DeadEnds.SolvePressure{TLaw}"/>.</summary>
internal interface IZeroFlowLaw
{
    /// <summary>Невязка закона при нулевом расходе и её производные.</summary>
    /// <param name="startPressure">Давление в начале, Па.</param>
    /// <param name="endPressure">Давление в конце, Па.</param>
    ArcParameters Solve(double startPressure, double endPressure);
}

/// <summary>Закон арки <see cref="LawBranch"/> при нулевом расходе.</summary>
/// <param name="Arc">Арка.</param>
internal readonly record struct BranchAtZeroFlow(LawBranch Arc) : IZeroFlowLaw
{
    /// <inheritdoc/>
    public ArcParameters Solve(double startPressure, double endPressure) => Arc.Solve(startPressure, endPressure, 0);
}
