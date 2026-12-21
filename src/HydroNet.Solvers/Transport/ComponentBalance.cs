using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Network;
using HydroNet.Numerics;
using HydroNet.Solvers.Initialization;
using HydroNet.Solvers.Numerics;
using MathNet.Numerics.LinearAlgebra;
using MathNet.Numerics.LinearAlgebra.Double;

namespace HydroNet.Solvers.Transport;

/// <summary>Локальные балансы партий и энтальпии в одной сильно связанной компоненте.</summary>
internal sealed class ComponentBalance(IFluidPropertiesModel model, Flow?[] supplies, Flow[] exits, bool dynamicMode = false)
{
    private const double MinFractionTolerance = 1e-12;
    private const double MaxFractionTolerance = 1e-9;
    private const double RoundingFactor = 64;
    private readonly Dictionary<Node, int> _rows = [];
    private double _fractionTolerance = MinFractionTolerance;

    /// <summary>У рассчитанной компоненты нет внешних притоков.</summary>
    public bool IsUnfed { get; private set; }

    /// <summary>Проверяет принадлежность узла рассчитанной компоненте.</summary>
    public bool Contains(Node node) => _rows.ContainsKey(node);

    /// <summary>
    /// Возвращает состав и температуру в К в порядке <paramref name="nodes"/>.
    /// Для s узлов и k партий на входах решение плотной системы требует
    /// O(s³ + s²(k + 1)) операций, O(s²) памяти для факторов и O(sk) для долей.
    /// </summary>
    public InitialFill[] Solve(int[] nodes, FlowOrientation graph, InitialFill fill, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int size = nodes.Length;
        _rows.Clear();
        for (int i = 0; i < size; i++)
            _rows.Add(graph.Graph.Nodes[nodes[i]], i);

        IsUnfed = !nodes.Any(index => supplies[index].HasValue ||
            graph.Incoming[index].Any(a => !Contains(Source(a))));
        if (IsUnfed && dynamicMode)
        {
            // Без подпитки неоднородная циркуляция сохраняет локальные состояния.
            var previous = nodes.Select(index => graph.Graph.Nodes[index].Model!.CalcFlow).ToArray();
            foreach (var flow in previous)
            {
                Guard.IsNotNull(flow.Mixture);
                model.Validate(flow.Mixture);
            }
            var first = graph.Graph.Nodes[nodes.Min()].Model!.CalcFlow;
            if (previous.All(flow => DynamicMixing.SameFluid(first, flow)))
                return Enumerable.Repeat(new InitialFill(first.Mixture!, first.Temperature), size).ToArray();
            return previous.Select(flow => new InitialFill(flow.Mixture!, flow.Temperature)).ToArray();
        }
        if (IsUnfed)
            return Enumerable.Repeat(fill, size).ToArray();

        Flow? firstFeed = null;
        bool uniform = dynamicMode;
        var matrix = new DenseMatrix(size, size);
        var row = new CompensatedSum[size];
        var masses = new Dictionary<long, CompensatedSum[]>();
        var energy = new CompensatedSum[size];
        var fed = new CompensatedSum();
        var throughput = new CompensatedSum();
        for (int i = 0; i < size; i++)
        {
            token.ThrowIfCancellationRequested();
            Array.Clear(row);
            int index = nodes[i];
            if (supplies[index] is { } supply)
                AddFeed(i, supply);

            foreach (int a in graph.Incoming[index])
            {
                token.ThrowIfCancellationRequested();
                if (!_rows.TryGetValue(Source(a), out int j))
                {
                    AddFeed(i, exits[a]);
                    continue;
                }

                // Самопетля сокращается до суммирования, даже если циркуляция намного больше подачи.
                if (i == j)
                    continue;
                double mass = Math.Abs(graph.ArcRates[a]);
                row[i].Add(mass);
                row[j].Add(-mass);
            }

            for (int j = 0; j < size; j++)
                matrix[i, j] = row[j].Value;
            throughput.Add(row[i].Value);
        }

        if (uniform && firstFeed is { } common)
            return Enumerable.Repeat(new InitialFill(common.Mixture!, common.Temperature), size).ToArray();

        _fractionTolerance = FractionTolerance(size, throughput.Value / fed.Value);

        token.ThrowIfCancellationRequested();
        var (fractions, enthalpies) = SolveColumns(MatrixSolver.FactorLU(matrix), masses, energy, token);
        var result = new InitialFill[size];
        for (int i = 0; i < size; i++)
        {
            token.ThrowIfCancellationRequested();
            var mixture = RestoreMixture(graph.Graph.Nodes[nodes[i]].Id, fractions[i]);
            double temperature = model.Temperature(mixture, enthalpies[i]);
            Guard.IsTrue(double.IsFinite(temperature) && temperature > 0, nameof(temperature));
            result[i] = new InitialFill(mixture, temperature);
        }
        return result;

        Node Source(int a) => graph.Signs[a] > 0 ? graph.Graph.Arcs[a].Start : graph.Graph.Arcs[a].End;

        void AddFeed(int i, Flow input)
        {
            firstFeed ??= input;
            uniform = uniform && DynamicMixing.SameFluid(firstFeed.Value, input);
            double mass = Math.Abs(input.MassFlowRate);
            row[i].Add(mass);
            fed.Add(mass);
            energy[i].Add(mass * input.State.SpecificEnthalpy);
            foreach (var (id, fraction) in input.Mixture!.Fractions)
            {
                if (!masses.TryGetValue(id, out var column))
                    masses.Add(id, column = new CompensatedSum[size]);
                column[i].Add(mass * fraction);
            }
        }
    }

    private static (Dictionary<long, double>[], Vector<double>) SolveColumns(LuFactors factors,
        Dictionary<long, CompensatedSum[]> masses, CompensatedSum[] energy, CancellationToken token)
    {
        int size = energy.Length;
        var rhs = new DenseVector(size);
        var fractions = new Dictionary<long, double>[size];
        for (int i = 0; i < size; i++)
            fractions[i] = new Dictionary<long, double>(masses.Count);

        foreach (var (id, column) in masses)
        {
            var weights = SolveColumn(column);
            for (int i = 0; i < size; i++)
                fractions[i].Add(id, weights[i]);
        }

        return (fractions, SolveColumn(energy));

        Vector<double> SolveColumn(CompensatedSum[] column)
        {
            token.ThrowIfCancellationRequested();
            for (int i = 0; i < size; i++)
                rhs[i] = column[i].Value;
            return factors.Solve(rhs);
        }
    }

    /// <summary>
    /// Допуск долей по оценке обусловленности цикла. Число обусловленности матрицы баланса растёт как
    /// кратность рециркуляции, то есть отношение суммарного прохода через узлы компоненты к внешней подаче.
    /// </summary>
    private static double FractionTolerance(int size, double recirculation)
    {
        // Math.ScaleB(1, -52) is the machine epsilon of double; double.Epsilon is the smallest subnormal.
        double rounding = RoundingFactor * Math.ScaleB(1, -52) * size * recirculation;
        return double.IsFinite(rounding) ? Math.Clamp(rounding, MinFractionTolerance, MaxFractionTolerance) : MaxFractionTolerance;
    }

    private string ConditioningHint =>
        $" Допуск долей {_fractionTolerance:G3} растёт с кратностью рециркуляции цикла от 10⁻¹² до 10⁻⁹. " +
        "Превышение означает ошибку данных либо обусловленность цикла, при которой доли теряют точность в double.";

    private IFluidMixture RestoreMixture(long nodeId, Dictionary<long, double> fractions)
    {
        var sum = new CompensatedSum();
        foreach (var (id, value) in fractions)
        {
            if (!(value >= -_fractionTolerance && value <= 1 + _fractionTolerance))
                throw new InvalidOperationException(
                    $"Недопустимая доля партии {id} в узле {nodeId}: {value:G17}." + ConditioningHint);
            sum.Add(value);
        }

        if (!(sum.Value >= 1 - _fractionTolerance && sum.Value <= 1 + _fractionTolerance))
            throw new InvalidOperationException($"Сумма долей в узле {nodeId} равна {sum.Value:G17}." + ConditioningHint);

        // The scaled tolerance may exceed the generic 1e-12 check, so rescale the accepted rounding error first.
        var clamped = new CompensatedSum();
        foreach (var (id, value) in fractions)
        {
            fractions[id] = Math.Clamp(value, 0, 1);
            clamped.Add(fractions[id]);
        }
        foreach (var (id, value) in fractions)
            fractions[id] = value / clamped.Value;
        return model.CreateMixture(NodeMixing.NormalizeFractions(fractions));
    }
}
