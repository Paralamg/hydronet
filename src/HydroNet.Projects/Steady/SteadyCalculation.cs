using System.Globalization;
using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Projects.Description;
using HydroNet.Projects.Network;
using HydroNet.Projects.Validation;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Initialization;
using HydroNet.Solvers.Transport;

namespace HydroNet.Projects.Steady;

/// <summary>Стационарный расчёт режима.</summary>
public static class SteadyCalculation
{
    private const double FlowAccuracy = 1e-8;
    private const int MaxRepeats = 20;
    private const double Gravity = 9.81; // the value used by the pipe law

    // Residual flows of the solver are far below this value.
    private const double MinReverseFlow = 1e-3;

    /// <summary>Рассчитывает установившийся режим и значения в точках данных.</summary>
    /// <param name="project">Проверенное описание трубопровода.</param>
    /// <param name="regime">Имя режима.</param>
    /// <param name="options">Допуски решателя.</param>
    /// <param name="token">Токен отмены.</param>
    /// <remarks>
    /// Массовый расход границы с объёмным расходом зависит от найденных давления и состава, поэтому сеть решается
    /// повторно, пока он меняется больше чем на 1e-8 своей величины, но не больше 20 раз. Для подачи берётся плотность
    /// подаваемой нефти, для отбора — плотность смеси в узле.
    /// Режим, в котором узел отбора подаёт нефть в сеть или работающий насос пропускает её назад, считается
    /// неосуществимым: состав такой нефти не задан, а обратного хода модель насоса не описывает.
    /// </remarks>
    /// <exception cref="ArgumentException">Режима нет в проекте.</exception>
    /// <exception cref="SteadyCalculationException">Режим неосуществим или расчёт не сошёлся.</exception>
    /// <exception cref="OperationCanceledException">Расчёт отменён.</exception>
    public static SteadyResult Run(PipelineProject project, string regime, StaticOptions? options = null,
        CancellationToken token = default)
    {
        Guard.IsNotNull(project);
        token.ThrowIfCancellationRequested();
        var network = PipelineNetwork.Build(project, regime);
        try
        {
            Solve(network, options, token);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            throw new SteadyCalculationException($"Режим «{network.Regime.Name}» не рассчитан. " +
                network.AddNames(GuardMessage.Clean(error.Message)), error);
        }

        var result = CreateResult(project, network);
        RejectImpossibleFlows(result, project.Description, network.Regime);
        return result;
    }

    private static void RejectImpossibleFlows(SteadyResult result, PipelineDescription description, OperatingRegime regime)
    {
        var pumps = description.Equipment.OfType<PumpDescription>().Select(pump => pump.Id).ToHashSet();
        var problems = result.Nodes
            .Where(node => node.ExternalMassFlowRate > MinReverseFlow && regime.Boundaries[node.Id].Supply is null)
            .Select(node => $"узел {Label.Numbered(node.Id, node.Name)} задан как отбор, но при таком давлении подаёт в сеть " +
                            $"{TonnesPerHour(node.ExternalMassFlowRate)} т/ч")
            .Concat(result.Equipment
                .Where(equipment => equipment.MassFlowRate < -MinReverseFlow && pumps.Contains(equipment.Id))
                .Select(pump => $"через работающий насос {Label.Numbered(pump.Id, pump.Name)} идёт обратный поток " +
                                $"{TonnesPerHour(-pump.MassFlowRate)} т/ч"))
            .ToArray();
        if (problems.Length > 0)
            throw new SteadyCalculationException($"Режим «{regime.Name}» неосуществим: {string.Join("; ", problems)}.");
    }

    private static string TonnesPerHour(double massFlowRate) =>
        (massFlowRate * 3.6).ToString("0.###", CultureInfo.InvariantCulture);

    private static void Solve(PipelineNetwork network, StaticOptions? options, CancellationToken token)
    {
        var solver = new StaticSolver(new GraphInitializer(network.Properties), new HydraulicSolver(),
            new TransportSolver(network.Properties));
        var volumes = network.Regime.Boundaries
            .Where(pair => pair.Value.Quantity is BoundaryQuantity.WorkingVolumeFlowRate or BoundaryQuantity.StandardVolumeFlowRate)
            .Select(pair => (Boundary: pair.Value, Model: network.Graph.GetNode(pair.Key).Model!))
            .ToArray();

        for (var repeat = 0; repeat < MaxRepeats; repeat++)
        {
            solver.Solve(network.Graph, options, token);
            var isSettled = true;
            foreach (var (boundary, model) in volumes)
            {
                var massFlow = boundary.Value * Density(network, boundary, model);
                if (Math.Abs(massFlow - Math.Abs(model.Flow.MassFlowRate)) <= FlowAccuracy * massFlow)
                    continue;
                isSettled = false;
                if (model is ProducerModel producer)
                    producer.SetBoundary(massFlow);
                else
                    ((ConsumerModel)model).SetBoundary(massFlow);
            }

            if (isSettled)
                return;
        }

        throw new InvalidOperationException(
            $"Массовый расход границ с объёмным расходом не установился за {MaxRepeats} повторов.");
    }

    private static double Density(PipelineNetwork network, BoundaryCondition boundary, INodeModel model)
    {
        var node = model.CalcFlow;
        var (mixture, temperature) = boundary.Supply is { } supply
            ? (network.Oil(supply.Oil), supply.Temperature)
            : (node.Mixture!, node.Temperature);
        return boundary.Quantity == BoundaryQuantity.StandardVolumeFlowRate
            ? network.StandardDensity(mixture)
            : network.Properties.EvaluateDensity(mixture, node.Pressure, temperature).Value;
    }

    private static SteadyResult CreateResult(PipelineProject project, PipelineNetwork network)
    {
        var (description, graph) = (project.Description, network.Graph);
        var profiles = description.Profiles.ToDictionary(profile => profile.Id, profile => profile.Points);
        return new SteadyResult(network.Regime.Name, description.AtmosphericPressure,
            [.. description.Nodes.OrderBy(node => node.Id).Select(node =>
            {
                var flow = graph.GetNode(node.Id).Model!.CalcFlow;
                return new NodeState(node.Id, node.Name, flow.Pressure, flow.Temperature, flow.MassFlowRate);
            })],
            [.. description.Pipes.OrderBy(pipe => pipe.Id).Select(pipe =>
                PipeOf(pipe, pipe.Cut(profiles[pipe.Profile]), network))],
            [.. description.Equipment.OrderBy(equipment => equipment.Id).Select(equipment =>
            {
                var model = graph.GetArc(equipment.Id).Model!;
                return new EquipmentState(equipment.Id, equipment.Name, model.InletFlow.MassFlowRate,
                    model.OutletFlow.Pressure - model.InletFlow.Pressure,
                    model is IClosableArc { IsClosed: true } or CheckValveModel { IsClosed: true });
            })],
            [.. description.DataPoints.OrderBy(point => point.Id).Select(point => new DataPointValue(point.Id, point.Name,
                point.Quantity, Measure(point, network, description.AtmosphericPressure)))],
            ["теплообмен с грунтом не учтён, температура вдоль труб не меняется", "противотурбулентная присадка не учтена",
                .. ReceivingSupplies(network, description), .. project.Warnings.Select(warning => warning.ToString())]);
    }

    private static IEnumerable<string> ReceivingSupplies(PipelineNetwork network, PipelineDescription description) =>
        description.Nodes
            .Where(node => node.Type == NodeType.Supply)
            .OrderBy(node => node.Id)
            .Select(node => (Node: node, Flow: network.Graph.GetNode(node.Id).Model!.CalcFlow.MassFlowRate))
            .Where(supply => supply.Flow < -MinReverseFlow)
            .Select(supply => $"узел {Label.Numbered(supply.Node.Id, supply.Node.Name)} задан как подача, но принимает из сети " +
                              $"{TonnesPerHour(-supply.Flow)} т/ч");

    private static PipeState PipeOf(PipeDescription pipe, List<ElevationPoint> profile, PipelineNetwork network)
    {
        var model = (PipeModel)network.Graph.GetArc(pipe.Id).Model!;
        var (inlet, outlet) = (model.InletFlow, model.OutletFlow);
        var (coordinates, pressures, heights) = (model.ProfileCoordinates, model.Pressures, model.Heights);
        var (minPressure, minPosition) = (double.PositiveInfinity, 0.0);
        var start = profile[0].Coordinate;
        var next = 0;
        for (var i = 0; i < pressures.Count; i++)
        {
            Consider(pressures[i], start + coordinates[i]);
            if (i + 1 == pressures.Count)
                break;

            // The solver samples heights at grid points only. Between them the friction loss is linear, so the
            // pressure at a skipped profile point follows from its height.
            var (left, right) = (start + coordinates[i], start + coordinates[i + 1]);
            while (next < profile.Count && profile[next].Coordinate <= left)
                next++;
            for (; next < profile.Count && profile[next].Coordinate < right; next++)
            {
                var (position, height) = profile[next];
                var share = (position - left) / (right - left);
                var density = inlet.DensityAt((pressures[i] + pressures[i + 1]) / 2).Value;
                var gridHeight = heights[i] + share * (heights[i + 1] - heights[i]);
                Consider(pressures[i] + share * (pressures[i + 1] - pressures[i]) + density * Gravity * (gridHeight - height),
                    position);
            }
        }

        if (minPressure <= 0)
            throw new SteadyCalculationException($"Режим «{network.Regime.Name}» неосуществим: в трубе " +
                $"{Label.Numbered(pipe.Id, pipe.Name)} на километре " +
                $"{(minPosition / 1000).ToString("0.###", CultureInfo.InvariantCulture)} абсолютное давление не больше нуля.");

        return new PipeState(pipe.Id, pipe.Name, inlet.MassFlowRate, inlet.MassFlowRate / inlet.DensityAt(inlet.Pressure).Value,
            inlet.Pressure, outlet.Pressure, minPressure, minPosition);

        void Consider(double pressure, double position)
        {
            if (pressure < minPressure)
                (minPressure, minPosition) = (pressure, position);
        }
    }

    private static Flow FlowAt(DataPointLocation location, PipelineNetwork network) => location switch
    {
        DataPointLocation.AtNode { Node: var node } => network.Graph.GetNode(node).Model!.CalcFlow,
        DataPointLocation.OnArc { Arc: var arc } => network.Graph.GetArc(arc).Model!.InletFlow,
        _ => throw new ArgumentOutOfRangeException(nameof(location))
    };

    private static double Measure(DataPointDescription point, PipelineNetwork network, double atmosphericPressure) =>
        point.Quantity.IsPosition() && point.Location is DataPointLocation.OnArc { Arc: var arc }
            ? network.Regime.EquipmentPositions.GetValueOrDefault(arc, 1)
            : Measure(point.Quantity, FlowAt(point.Location, network), atmosphericPressure);

    private static double Measure(DataPointQuantity quantity, Flow flow, double atmosphericPressure) => quantity switch
    {
        DataPointQuantity.GaugePressure => flow.Pressure - atmosphericPressure,
        DataPointQuantity.AbsolutePressure => flow.Pressure,
        DataPointQuantity.MassFlowRate => flow.MassFlowRate,
        DataPointQuantity.WorkingVolumeFlowRate => flow.MassFlowRate / flow.State.Density,
        DataPointQuantity.StandardVolumeFlowRate => flow.MassFlowRate / flow.State.StandardDensity,
        DataPointQuantity.Temperature => flow.Temperature,
        DataPointQuantity.Density => flow.State.Density,
        DataPointQuantity.KinematicViscosity => flow.State.KinematicViscosity,
        _ => throw new ArgumentOutOfRangeException(nameof(quantity))
    };
}
