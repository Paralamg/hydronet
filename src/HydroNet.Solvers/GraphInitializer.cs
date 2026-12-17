using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Network;

namespace HydroNet.Solvers;

/// <summary>Заполняет всю сеть смесью равных масс от каждого поставщика.</summary>
public sealed class GraphInitializer : IGraphInitializer
{
    private const double StandardPressure = 101_325;
    private const double FractionSumTolerance = 1e-12;

    private readonly IFluidPropertiesModel _model;
    private InitialFill? _fill;

    /// <summary>Задаёт единую модель свойств среды сети.</summary>
    /// <param name="model">Модель для проверки составов и расчёта энтальпии и температуры.</param>
    public GraphInitializer(IFluidPropertiesModel model)
    {
        Guard.IsNotNull(model);
        _model = model;
    }

    /// <inheritdoc />
    public InitialFill Fill => _fill ?? throw new InvalidOperationException("Начальное заполнение ещё не рассчитано.");

    /// <inheritdoc />
    /// <remarks>
    /// Время и дополнительная память пропорциональны числу узлов, дуг и долей у поставщиков
    /// при линейном расчёте свойств смеси. Если в узле с заданным расходом отсутствует начальное
    /// абсолютное давление, используется первое заданное давление в порядке узлов графа.
    /// Массовый расход в кг/с положителен при подаче в сеть или от начала дуги к концу.
    /// Доли поставщика с суммой в пределах 1 ± 10⁻¹² нормируются для смешения и расчёта его энтальпии.
    /// </remarks>
    /// <exception cref="ArgumentException">Отсутствует модель или некорректны исходные данные поставщика.</exception>
    /// <exception cref="InvalidOperationException">В графе нет поставщиков.</exception>
    public void Initialize(Graph graph)
    {
        Guard.IsNotNull(graph);
        var models = graph.Nodes.ToDictionary(node => node, node => node.Model ??
            throw new ArgumentException($"У узла {node.Id} отсутствует расчётная модель.", nameof(graph)));
        var supplies = models.Values.Where(model => model.IsProducer).Select(ReadSupply).ToArray();
        if (supplies.Length == 0)
            throw new InvalidOperationException("В графе отсутствуют поставщики начального заполнения.");

        var fill = MixSupplies(supplies);
        var referencePressure = graph.Nodes.Select(node => models[node])
            .FirstOrDefault(model => model.BorderType == NodeBorderType.Pressure)?.Flow.Pressure ?? 0;
        var nodeFlows = models.ToDictionary(pair => pair.Key,
            pair => CreateNodeFlow(pair.Value, referencePressure, fill));
        var arcFlows = graph.Arcs.Select(arc =>
        {
            var model = arc.Model ??
                throw new ArgumentException($"У дуги {arc.Id} отсутствует расчётная модель.", nameof(graph));
            var flowRate = 0.5 * model.InletFlow.MassFlowRate + 0.5 * model.OutletFlow.MassFlowRate;
            if (!double.IsFinite(flowRate))
                throw new ArgumentException($"У дуги {arc.Id} задан неконечный начальный расход.", nameof(graph));

            var inlet = CreateFlow(nodeFlows[arc.Start].Pressure, flowRate, fill);
            var outlet = CreateFlow(nodeFlows[arc.End].Pressure, flowRate, fill);
            return (Model: model, Inlet: inlet, Outlet: outlet);
        }).ToArray();

        foreach (var (node, flow) in nodeFlows)
            models[node].CalcFlow = flow;
        foreach (var (model, inlet, outlet) in arcFlows)
        {
            model.InletFlow = inlet;
            model.OutletFlow = outlet;
        }

        _fill = fill;
    }

    private (IFluidMixture Mixture, double Enthalpy) ReadSupply(INodeModel producer)
    {
        var flow = producer.Flow;
        if (flow.Mixture is not { } mixture || !double.IsFinite(flow.Temperature) || flow.Temperature <= 0)
            throw new ArgumentException($"У поставщика {producer.Id} требуется состав и положительная конечная температура.");

        try
        {
            _model.Validate(mixture);
            var sourceFractions = mixture.Fractions;
            var fractions = NormalizeFractions(sourceFractions);
            var normalized = ReferenceEquals(fractions, sourceFractions) ? mixture : _model.CreateMixture(fractions);
            // Энтальпия задана без поправки на давление и доступна также для поставщика без заданного давления.
            var enthalpy = _model.CreateState(normalized, StandardPressure, flow.Temperature).SpecificEnthalpy;
            Guard.IsTrue(double.IsFinite(enthalpy), nameof(enthalpy), "Удельная энтальпия должна быть конечной.");
            return (normalized, enthalpy);
        }
        catch (ArgumentException error)
        {
            throw new ArgumentException($"Недопустимые данные поставщика {producer.Id}. {error.Message}", error);
        }
    }

    private InitialFill MixSupplies((IFluidMixture Mixture, double Enthalpy)[] supplies)
    {
        var totals = new Dictionary<long, CompensatedSum>();
        var enthalpy = new CompensatedSum();
        foreach (var (mixture, supplyEnthalpy) in supplies)
        {
            enthalpy.Add(supplyEnthalpy / supplies.Length);
            foreach (var (id, fraction) in mixture.Fractions)
            {
                var total = totals.GetValueOrDefault(id);
                total.Add(fraction);
                totals[id] = total;
            }
        }

        var fractions = totals.ToDictionary(pair => pair.Key, pair => pair.Value.Value / supplies.Length);
        var fill = _model.CreateMixture(NormalizeFractions(fractions));
        var temperature = _model.Temperature(fill, enthalpy.Value);
        Guard.IsTrue(double.IsFinite(temperature) && temperature > 0, nameof(temperature));
        return new InitialFill(fill, temperature);
    }

    private static IReadOnlyDictionary<long, double> NormalizeFractions(IReadOnlyDictionary<long, double> fractions)
    {
        var sum = new CompensatedSum();
        foreach (var fraction in fractions.Values)
        {
            Guard.IsTrue(double.IsFinite(fraction) && fraction >= 0, nameof(fractions),
                "Массовые доли должны быть конечными и неотрицательными.");
            sum.Add(fraction);
        }

        var total = sum.Value;
        Guard.IsTrue(total >= 1 - FractionSumTolerance && total <= 1 + FractionSumTolerance,
            nameof(fractions), "Сумма массовых долей должна находиться в пределах 1 ± 10⁻¹².");
        return total == 1 ? fractions : fractions.ToDictionary(pair => pair.Key, pair => pair.Value / total);
    }

    private Flow CreateNodeFlow(INodeModel model, double referencePressure, InitialFill fill)
    {
        var conditions = model.Flow;
        var pressure = conditions.Pressure;
        if (model.BorderType == NodeBorderType.MassFlowRate)
        {
            var guess = model.CalcFlow.Pressure;
            if (guess != 0)
                pressure = guess;
            else if (pressure == 0)
                pressure = referencePressure;
        }

        return CreateFlow(pressure, conditions.MassFlowRate, fill);
    }

    private Flow CreateFlow(double pressure, double flowRate, InitialFill fill) =>
        new Flow(pressure, flowRate, fill.Temperature, fill.Mixture).Bind(_model);

    private struct CompensatedSum
    {
        private double _correction;

        public double Value { get; private set; }

        public void Add(double value)
        {
            var corrected = value - _correction;
            var next = Value + corrected;
            _correction = (next - Value) - corrected;
            Value = next;
        }
    }
}
