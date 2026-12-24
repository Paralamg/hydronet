using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Pipes;
using HydroNet.Abstractions.Waves;
using HydroNet.Network;
using HydroNet.Solvers.Network;

namespace HydroNet.Solvers.Dynamic;

/// <summary>
/// Значения и привязки расчётных состояний графа, а также стационарные профили
/// описаний труб <see cref="IPipeArc"/> и дуг <see cref="ISegmentedArc"/> (или их отсутствие) и положение обратных
/// клапанов <see cref="ICheckValveArc"/>.
/// </summary>
/// <remarks>
/// При стационарной записи сохраняется также источник волнового профиля, если стационарная расчётная
/// труба реализует <see cref="IRestorableArc"/>. На шаге по времени слои сохраняет сам решатель.
/// </remarks>
internal sealed class GraphSnapshot
{
    private readonly Flow[] _nodes;
    private readonly (Flow Inlet, Flow Outlet)[] _arcs;
    private readonly Action?[] _restoreProfiles;
    private readonly bool _includeWaveSources;
    private readonly int[] _profileArcs;
    private readonly int[] _checkValves;
    private readonly bool[] _closed;

    private GraphSnapshot(Graph graph, bool includeWaveSources)
    {
        _includeWaveSources = includeWaveSources;
        _nodes = new Flow[graph.Nodes.Count];
        for (int i = 0; i < _nodes.Length; i++)
            _nodes[i] = NodeModel(graph, i).CalcFlow;

        _arcs = new (Flow, Flow)[graph.Arcs.Count];
        for (int i = 0; i < _arcs.Length; i++)
        {
            var model = ArcModel(graph, i);
            _arcs[i] = (model.InletFlow, model.OutletFlow);
        }

        _restoreProfiles = new Action?[graph.Arcs.Count];
        var profiles = new List<int>();
        for (int i = 0; i < _restoreProfiles.Length; i++)
        {
            _restoreProfiles[i] = CaptureRestore(graph.Arcs[i].Model!, includeWaveSources);
            if (_restoreProfiles[i] is not null)
                profiles.Add(i);
        }
        _profileArcs = [.. profiles];
        _checkValves = [.. Enumerable.Range(0, _arcs.Length).Where(i => graph.Arcs[i].Model is ICheckValveArc)];
        _closed = new bool[_checkValves.Length];
        CaptureCheckValves(graph);
    }

    private void CaptureCheckValves(Graph graph)
    {
        for (int i = 0; i < _closed.Length; i++)
            _closed[i] = ((ICheckValveArc)graph.Arcs[_checkValves[i]].Model!).IsClosed;
    }

    /// <summary>Снимает копию за время и память, линейные по числу узлов, дуг и точек профилей.</summary>
    public static GraphSnapshot Capture(Graph graph, bool includeWaveSources = false) => new(graph, includeWaveSources);

    /// <summary>
    /// Снимает граф заново в массивы этого снимка: тот же граф с неизменными моделями и топологией, что при
    /// <see cref="Capture"/>. Профили снимаются у тех же дуг, что тогда.
    /// </summary>
    /// <remarks>
    /// Состояния хранятся как значения с привязкой к модели среды. Время O(N + M + S), память — только на профили.
    /// </remarks>
    public void Recapture(Graph graph)
    {
        for (int i = 0; i < _nodes.Length; i++)
            _nodes[i] = NodeModel(graph, i).CalcFlow;
        for (int i = 0; i < _arcs.Length; i++)
        {
            var model = ArcModel(graph, i);
            _arcs[i] = (model.InletFlow, model.OutletFlow);
        }
        foreach (var i in _profileArcs)
            _restoreProfiles[i] = CaptureRestore(graph.Arcs[i].Model!, _includeWaveSources);
        CaptureCheckValves(graph);
    }

    private static INodeModel NodeModel(Graph graph, int index)
    {
        var node = graph.Nodes[index];
        return node.Model ?? throw new ArgumentException($"У узла {node.Id} отсутствует модель.", nameof(graph));
    }

    private static IArcModel ArcModel(Graph graph, int index)
    {
        var arc = graph.Arcs[index];
        return arc.Model ?? throw new ArgumentException($"У дуги {arc.Id} отсутствует модель.", nameof(graph));
    }

    private static Action? CaptureRestore(IArcModel model, bool includeWaveSources)
    {
        var active = model is IPipeArc { HasWaveProfile: true };
        if ((active && !includeWaveSources) || model is IWaveArc { IsFrozen: true })
            return null;
        if (PipeCalculations.For(model, CalculationKind.Steady) is not ISegmentedArc pipe)
            return null;
        if (model is IPipeArc && pipe is IRestorableArc restorable)
            return CaptureAcceptedState(restorable);
        return active ? null : CaptureProfile(pipe);
    }

    /// <summary>Возвращает исходные состояния узлов, концов дуг, профили и положение обратных клапанов при неизменной топологии.</summary>
    public void Restore(Graph graph)
    {
        for (int i = 0; i < _nodes.Length; i++)
            graph.Nodes[i].Model!.CalcFlow = _nodes[i];
        for (int i = 0; i < _arcs.Length; i++)
        {
            var model = graph.Arcs[i].Model!;
            model.InletFlow = _arcs[i].Inlet;
            model.OutletFlow = _arcs[i].Outlet;
            _restoreProfiles[i]?.Invoke();
        }
        for (int i = 0; i < _closed.Length; i++)
            ((ICheckValveArc)graph.Arcs[_checkValves[i]].Model!).SetClosed(_closed[i]);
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

    private static Action CaptureAcceptedState(IRestorableArc pipe)
    {
        var state = pipe.SaveAcceptedState();
        return () => pipe.RestoreAcceptedState(state);
    }

    private static Action CaptureProfile(ISegmentedArc pipe)
    {
        if (!pipe.HasProfile)
            return pipe.ClearProfile;

        var count = pipe.SegmentCount;
        var pressures = new double[count + 1];
        var flows = new double[count];
        for (int k = 0; k <= count; k++)
            pressures[k] = pipe.GetPointPressure(k);
        for (int k = 0; k < count; k++)
            flows[k] = pipe.GetSegmentMassFlowRate(k);
        return () => pipe.SetSteadyProfile(pressures, flows);
    }
}
