using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Solvers.Initialization;

namespace HydroNet.Solvers.Transport;

/// <summary>Собирает притоки от волновых труб и границ до переноса по обычным дугам.</summary>
internal sealed class DynamicMixing(IFluidPropertiesModel model, InitialFill? initial = null)
{
    private readonly TransportSolver _solver = new(model);

    public void Solve(FlowOrientation orientation, Flow?[] startExits, Flow?[] endExits,
        double tolerance, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var graph = orientation.Graph;
        Guard.IsEqualTo(startExits.Length, graph.Arcs.Count);
        Guard.IsEqualTo(endExits.Length, graph.Arcs.Count);
        var indices = graph.Nodes.Select((node, i) => (node, i)).ToDictionary(x => x.node, x => x.i);
        var inputs = new List<Flow>?[graph.Nodes.Count];
        for (int a = 0; a < graph.Arcs.Count; a++)
        {
            token.ThrowIfCancellationRequested();
            if (startExits[a] is { } start)
                Add(indices[graph.Arcs[a].Start], start);
            if (endExits[a] is { } end)
                Add(indices[graph.Arcs[a].End], end);
        }

        var supplies = new Flow?[inputs.Length];
        var fill = initial;
        for (int i = 0; i < inputs.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var node = graph.Nodes[i].Model!;
            var current = node.CalcFlow;
            if (orientation.ExternalFlows[i] > 0)
            {
                var source = node.IsProducer || node.Flow.Mixture != null ? node.Flow : current;
                Add(i, source with { Pressure = current.Pressure, MassFlowRate = orientation.ExternalFlows[i] });
            }

            if (inputs[i] is { } flows)
            {
                var blend = Combine(model, flows);
                supplies[i] = new Flow(current.Pressure, orientation.SupplyRates[i],
                    blend.Temperature, blend.Mixture).Bind(model);
                fill ??= blend;
            }
            if (current.Mixture != null)
                fill ??= new InitialFill(current.Mixture, current.Temperature);
        }

        if (fill != null)
            _solver.SolveOriented(orientation, supplies, fill, tolerance, true, token);

        void Add(int i, Flow input)
        {
            Guard.IsNotNull(input.Mixture);
            Guard.IsTrue(double.IsFinite(input.Temperature) && input.Temperature > 0, nameof(input));
            Guard.IsTrue(double.IsFinite(input.MassFlowRate) && input.MassFlowRate > 0, nameof(input));
            var mixture = NodeMixing.Normalize(model, input.Mixture);
            (inputs[i] ??= []).Add((input with { Mixture = mixture }).Bind(model));
        }
    }

    internal static InitialFill Combine(IFluidPropertiesModel model, List<Flow> flows)
    {
        var first = flows[0];
        if (flows.TrueForAll(flow => SameFluid(first, flow)))
            return new InitialFill(first.Mixture!, first.Temperature);

        return new NodeMixing(model).Combine(flows.Select(f => (Math.Abs(f.MassFlowRate), f.State, f.Mixture!)));
    }

    internal static bool SameFluid(Flow first, Flow other) =>
        first.Temperature == other.Temperature && TransportSolver.SameComposition(first.Mixture!, other.Mixture!);
}
