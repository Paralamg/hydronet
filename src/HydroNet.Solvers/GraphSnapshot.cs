using HydroNet.Abstractions.Models;
using HydroNet.Network;

namespace HydroNet.Solvers;

/// <summary>Значения и привязки расчётных состояний графа без кешей свойств среды.</summary>
internal sealed class GraphSnapshot
{
    private readonly Flow[] _nodes;
    private readonly (Flow Inlet, Flow Outlet)[] _arcs;

    private GraphSnapshot(Graph graph)
    {
        _nodes = new Flow[graph.Nodes.Count];
        for (int i = 0; i < _nodes.Length; i++)
        {
            var node = graph.Nodes[i];
            var model = node.Model ?? throw new ArgumentException($"У узла {node.Id} отсутствует модель.", nameof(graph));
            _nodes[i] = model.CalcFlow.Copy();
        }

        _arcs = new (Flow, Flow)[graph.Arcs.Count];
        for (int i = 0; i < _arcs.Length; i++)
        {
            var arc = graph.Arcs[i];
            var model = arc.Model ?? throw new ArgumentException($"У дуги {arc.Id} отсутствует модель.", nameof(graph));
            _arcs[i] = (model.InletFlow.Copy(), model.OutletFlow.Copy());
        }
    }

    /// <summary>Снимает копию за время и память, линейные по числу узлов и дуг.</summary>
    public static GraphSnapshot Capture(Graph graph) => new(graph);

    /// <summary>Возвращает исходные состояния узлов и концов дуг при неизменной топологии.</summary>
    public void Restore(Graph graph)
    {
        for (int i = 0; i < _nodes.Length; i++)
            graph.Nodes[i].Model!.CalcFlow = _nodes[i].Copy();
        for (int i = 0; i < _arcs.Length; i++)
        {
            var model = graph.Arcs[i].Model!;
            model.InletFlow = _arcs[i].Inlet.Copy();
            model.OutletFlow = _arcs[i].Outlet.Copy();
        }
    }

    /// <summary>Сравнивает все состояния за один обход с учётом долей в обеих смесях.</summary>
    public (double Pressure, double Mass, double Temperature, double Fraction) MaxChanges(Graph graph)
    {
        double pressure = 0, mass = 0, temperature = 0, fraction = 0;
        for (int i = 0; i < _nodes.Length; i++)
            Compare(_nodes[i], graph.Nodes[i].Model!.CalcFlow);
        for (int i = 0; i < _arcs.Length; i++)
        {
            var model = graph.Arcs[i].Model!;
            Compare(_arcs[i].Inlet, model.InletFlow);
            Compare(_arcs[i].Outlet, model.OutletFlow);
        }

        return (pressure, mass, temperature, fraction);

        void Compare(Flow previous, Flow current)
        {
            pressure = Math.Max(pressure, Math.Abs(previous.Pressure - current.Pressure));
            mass = Math.Max(mass, Math.Abs(previous.MassFlowRate - current.MassFlowRate));
            temperature = Math.Max(temperature, Math.Abs(previous.Temperature - current.Temperature));
            if (ReferenceEquals(previous.Mixture, current.Mixture))
                return;

            var before = previous.Mixture?.Fractions;
            var after = current.Mixture?.Fractions;
            if (before is not null)
                foreach (var (id, value) in before)
                    fraction = Math.Max(fraction, Math.Abs(value - (after?.GetValueOrDefault(id) ?? 0)));
            if (after is not null)
                foreach (var (id, value) in after)
                    if (before is null || !before.ContainsKey(id))
                        fraction = Math.Max(fraction, Math.Abs(value));
        }
    }
}
