using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Network;
using HydroNet.Solvers.Initialization;

namespace HydroNet.Solvers.Transport;

/// <summary>Собирает притоки от волновых труб и границ до переноса по обычным дугам.</summary>
internal sealed class DynamicMixing(IFluidPropertiesModel model, InitialFill? initial = null)
{
    private readonly TransportSolver _solver = new(model);
    private TransportBuffers? _buffers;
    private List<Flow>?[] _inputs = [];
    private Flow?[] _supplies = [];

    public void Solve(FlowOrientation orientation, Flow?[] startExits, Flow?[] endExits,
        double tolerance, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var graph = orientation.Graph;
        Guard.IsEqualTo(startExits.Length, graph.Arcs.Count);
        Guard.IsEqualTo(endExits.Length, graph.Arcs.Count);
        var buffers = Prepare(graph);
        var inputs = _inputs;
        for (int a = 0; a < graph.Arcs.Count; a++)
        {
            token.ThrowIfCancellationRequested();
            if (startExits[a] is { } start)
                Add(orientation.Starts[a], start);
            if (endExits[a] is { } end)
                Add(orientation.Ends[a], end);
        }

        var supplies = _supplies;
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

            if (inputs[i] is { Count: > 0 } flows)
            {
                var blend = Combine(model, flows, buffers);
                supplies[i] = new Flow(current.Pressure, orientation.SupplyRates[i],
                    blend.Temperature, blend.Mixture).Bind(model);
                fill ??= blend;
            }
            if (current.Mixture != null)
                fill ??= new InitialFill(current.Mixture, current.Temperature);
        }

        if (fill != null)
            _solver.SolveOriented(orientation, supplies, fill, tolerance, true, token, buffers);

        void Add(int i, Flow input)
        {
            Guard.IsNotNull(input.Mixture);
            Guard.IsTrue(double.IsFinite(input.Temperature) && input.Temperature > 0, nameof(input));
            Guard.IsTrue(double.IsFinite(input.MassFlowRate) && input.MassFlowRate > 0, nameof(input));
            var mixture = buffers.Normalize(model, input.Mixture);
            (inputs[i] ??= []).Add((input with { Mixture = mixture }).Bind(model));
        }
    }

    private TransportBuffers Prepare(Graph graph)
    {
        if (!ReferenceEquals(_buffers?.Graph, graph))
        {
            _buffers = new TransportBuffers(graph);
            _inputs = new List<Flow>?[graph.Nodes.Count];
            _supplies = new Flow?[graph.Nodes.Count];
            return _buffers;
        }

        _buffers.Clear();
        Array.Clear(_supplies);
        foreach (var flows in _inputs)
            flows?.Clear();
        return _buffers;
    }

    internal static InitialFill Combine(IFluidPropertiesModel model, List<Flow> flows, TransportBuffers buffers)
    {
        var first = flows[0];
        foreach (var flow in flows)
            if (!SameFluid(first, flow))
                return new NodeMixing(model).Combine(flows.Select(f => (Math.Abs(f.MassFlowRate), f.State, f.Mixture!)));
        return buffers.Fill(first.Mixture!, first.Temperature);
    }

    internal static bool SameFluid(Flow first, Flow other) =>
        first.Temperature == other.Temperature && TransportSolver.SameComposition(first.Mixture!, other.Mixture!);
}
