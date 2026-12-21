using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;
using HydroNet.Network;

namespace HydroNet.Solvers.Transport;

/// <summary>Согласует выходы труб и смешение в узлах за один внутренний шаг.</summary>
internal sealed class WaveTransport
{
    private readonly StepFlows _flows;
    private readonly (int Index, IWaveBatchArc Wave)[] _waves;
    private readonly Flow?[] _start;
    private readonly Flow?[] _end;
    private readonly DynamicMixing _mixing;

    public WaveTransport(Graph graph, IReadOnlyDictionary<long, IWaveBatchArc> waves)
    {
        _flows = new StepFlows(graph, waves.Keys.ToHashSet());
        _waves = graph.Arcs.Select((arc, i) => (i, arc.Id)).Where(x => waves.ContainsKey(x.Id))
            .Select(x => (x.i, waves[x.Id])).ToArray();
        _start = new Flow?[graph.Arcs.Count];
        _end = new Flow?[graph.Arcs.Count];
        var first = _waves[0];
        var model = graph.Arcs[first.Index].Model!.InletFlow.PropertiesModel!;
        var fluid = first.Wave.GetBatchProfile().Batches[0].Batch.Fluid;
        _mixing = new DynamicMixing(model, new InitialFill(fluid.Mixture, fluid.Temperature));
    }

    public void Capture() => _flows.Capture();

    public void Complete(double dt, double tolerance, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _flows.Complete(dt);
        if (IsUniform())
        {
            foreach (var (index, pipe) in _waves)
            {
                token.ThrowIfCancellationRequested();
                pipe.AdvanceUniform(_flows.StartMass[index], _flows.EndMass[index]);
            }
            return;
        }
        var graph = _flows.Graph;
        foreach (var (i, wave) in _waves)
        {
            token.ThrowIfCancellationRequested();
            var (left, right) = wave.Withdraw(_flows.StartMass[i], _flows.EndMass[i]);
            var model = graph.Arcs[i].Model!;
            _start[i] = Exit(left, model.InletFlow, -_flows.StartMass[i] / dt);
            _end[i] = Exit(right, model.OutletFlow, _flows.EndMass[i] / dt);
        }

        token.ThrowIfCancellationRequested();
        var orientation = FlowOrientation.BuildDynamic(graph, _flows, dt, tolerance);
        _mixing.Solve(orientation, _start, _end, tolerance, token);
        foreach (var (i, wave) in _waves)
        {
            token.ThrowIfCancellationRequested();
            var arc = graph.Arcs[i];
            if (_flows.StartMass[i] > 0)
                _start[i] = arc.Start.Model!.CalcFlow;
            if (_flows.EndMass[i] < 0)
                _end[i] = arc.End.Model!.CalcFlow;
            wave.Inject(_flows.StartMass[i], _flows.EndMass[i],
                _flows.StartMass[i] > 0 ? Fluid(_start[i]!.Value) : null,
                _flows.EndMass[i] < 0 ? Fluid(_end[i]!.Value) : null);
        }

        foreach (var (_, wave) in _waves)
        {
            token.ThrowIfCancellationRequested();
            wave.RefreshBatchCells();
        }

        foreach (var (i, _) in _waves)
        {
            token.ThrowIfCancellationRequested();
            var model = graph.Arcs[i].Model!;
            if (_start[i] is { } start)
                model.InletFlow = model.InletFlow with { Mixture = start.Mixture, Temperature = start.Temperature };
            if (_end[i] is { } end)
                model.OutletFlow = model.OutletFlow with { Mixture = end.Mixture, Temperature = end.Temperature };
        }
    }

    // Равенство на каждой дуге достаточно: независимые компоненты могут перекачивать разную нефть.
    // Разные объекты даже с одинаковыми долями направляем на полную проверку каталогов.
    private bool IsUniform()
    {
        var graph = _flows.Graph;
        for (int i = 0; i < graph.Nodes.Count; i++)
        {
            var node = graph.Nodes[i].Model!;
            if (_flows.ExternalMass[i] > 0 && (node.IsProducer || node.Flow.Mixture != null) &&
                !Matches(node.CalcFlow, node.Flow))
                return false;
        }

        int waveIndex = 0;
        for (int i = 0; i < graph.Arcs.Count; i++)
        {
            var arc = graph.Arcs[i];
            var model = arc.Model!;
            var inlet = model.InletFlow;
            if (inlet.Mixture is null || !Matches(inlet, model.OutletFlow) ||
                !Matches(inlet, arc.Start.Model!.CalcFlow) || !Matches(inlet, arc.End.Model!.CalcFlow))
                return false;
            if (_flows.IsWave(i))
            {
                if (_waves[waveIndex++].Wave.UniformFluid is not { } fluid ||
                    fluid.Temperature != inlet.Temperature || !ReferenceEquals(fluid.Mixture, inlet.Mixture))
                    return false;
            }
            else if ((_flows.StartMass[i] != 0 || _flows.EndMass[i] != 0) &&
                (model.GetOutletTemperature(inlet.Temperature) != inlet.Temperature ||
                 !ReferenceEquals(inlet.Mixture, model.GetOutletMixture(inlet.Mixture))))
                return false;
        }
        return true;

        static bool Matches(Flow a, Flow b) =>
            a.Temperature == b.Temperature && ReferenceEquals(a.Mixture, b.Mixture);
    }

    private static Flow? Exit(WaveFluid? fluid, Flow port, double rate) => fluid is null ? null :
        port with { Mixture = fluid.Mixture, Temperature = fluid.Temperature, MassFlowRate = rate };

    private static WaveFluid Fluid(Flow flow) => new(flow.Mixture!, flow.Temperature);
}
