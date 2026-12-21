using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Network;
using HydroNet.Solvers.Numerics;

namespace HydroNet.Solvers.Hydraulic;

/// <summary>Наибольшие невязки стационарного состояния графа: давления, Па, и массового баланса, кг/с.</summary>
internal readonly record struct HydraulicResiduals(double Pressure, double Mass)
{
    public bool Within(HydraulicOptions options) =>
        Pressure <= options.PressureAccuracy && Mass <= options.FlowRateAccuracy;

    public static HydraulicResiduals Measure(Graph graph)
    {
        Guard.IsGreaterThan(graph.Nodes.Count, 0);
        var rows = HydraulicSolver.IndexNodes(graph.Nodes);
        var balances = new CompensatedSum[graph.Nodes.Count];
        double pressure = 0, mass = 0;
        bool inconsistentMass = false;
        foreach (var arc in graph.Arcs)
        {
            var segmented = arc.Model is null ? null : PipeCalculations.For(arc.Model, CalculationKind.Steady) as ISegmentedArc;
            if (segmented is null && arc.Model is not IHydraulicSolver)
                throw new ArgumentException($"Модель дуги {arc.Id} не поддерживает стационарный расчёт.");

            var inlet = arc.Model!.InletFlow;
            var outlet = arc.Model.OutletFlow;
            HydraulicSolver.ValidateArcState(arc.Id, inlet, outlet);
            if (arc.Start.Model is null || arc.End.Model is null)
                throw new ArgumentException($"На конце дуги {arc.Id} отсутствует модель узла.");
            pressure = Math.Max(pressure, Math.Abs(inlet.Pressure - arc.Start.Model.CalcFlow.Pressure));
            pressure = Math.Max(pressure, Math.Abs(outlet.Pressure - arc.End.Model.CalcFlow.Pressure));

            // A closed arc has no law: it is consistent only with an exact zero at both ends.
            if (arc.Model is IClosableArc { IsClosed: true })
            {
                inconsistentMass |= inlet.MassFlowRate != 0 || outlet.MassFlowRate != 0;
                continue;
            }

            // Unequal or non-finite end rates make the mass residual infinite, while the remaining
            // arcs are still traversed so that the pressure diagnostics stay complete.
            if (inlet.MassFlowRate != outlet.MassFlowRate || !double.IsFinite(inlet.MassFlowRate))
            {
                inconsistentMass = true;
                continue;
            }

            if (segmented is null)
            {
                pressure = Math.Max(pressure, Math.Abs(((IHydraulicSolver)arc.Model).SolveHydraulic().Factor));
                HydraulicSolver.AddArcFlow(balances, rows, arc, inlet.MassFlowRate);
                continue;
            }

            var (segmentPressure, segmentMass, consistent) = MeasureSegments(segmented, inlet, outlet);
            pressure = Math.Max(pressure, segmentPressure);
            mass = Math.Max(mass, segmentMass);
            inconsistentMass |= !consistent;
            if (consistent && arc.Start != arc.End)
            {
                // Node balances see the flows of the first and the last segment, as in the nodal system.
                var count = segmented.SegmentCount;
                balances[rows[arc.Start]].Add(-(segmented.HasProfile ? segmented.GetSegmentMassFlowRate(0) : inlet.MassFlowRate));
                balances[rows[arc.End]].Add(segmented.HasProfile ? segmented.GetSegmentMassFlowRate(count - 1) : inlet.MassFlowRate);
            }
        }

        for (int i = 0; i < graph.Nodes.Count; i++)
        {
            var node = graph.Nodes[i];
            var model = node.Model ?? throw new ArgumentException($"У узла {node.Id} отсутствует модель.");
            if (model.BorderType == NodeBorderType.Pressure)
                pressure = Math.Max(pressure, Math.Abs(model.CalcFlow.Pressure - model.Flow.Pressure));
            else if (model.BorderType != NodeBorderType.MassFlowRate)
                throw new ArgumentException($"У узла {node.Id} неизвестный тип граничного условия.");
            balances[i].Add(model.BorderType == NodeBorderType.Pressure
                ? model.CalcFlow.MassFlowRate : model.Flow.MassFlowRate);
            mass = Math.Max(mass, Math.Abs(balances[i].Value));
        }
        return new(pressure, inconsistentMass ? double.PositiveInfinity : mass);
    }

    /// <summary>
    /// Проверяет сегменты трубы по профилю: невязки законов, совпадение крайних точек с концами трубы
    /// и баланс во внутренних точках.
    /// </summary>
    /// <returns>
    /// Невязки давления, Па, и массы во внутренних точках, кг/с, и признак согласованности расходов концов
    /// с расходами крайних сегментов. Без профиля труба из одного сегмента проверяется по концам,
    /// а многосегментная даёт бесконечную невязку давления.
    /// </returns>
    private static (double Pressure, double Mass, bool Consistent) MeasureSegments(ISegmentedArc pipe, Flow inlet, Flow outlet)
    {
        var count = pipe.SegmentCount;
        if (!pipe.HasProfile)
        {
            if (count != 1)
                return (double.PositiveInfinity, 0, true);
            return (Math.Abs(pipe.SolveSegment(0, inlet.Pressure, outlet.Pressure, inlet.MassFlowRate).Factor), 0, true);
        }

        double pressure = Math.Max(Math.Abs(pipe.GetPointPressure(0) - inlet.Pressure),
            Math.Abs(pipe.GetPointPressure(count) - outlet.Pressure));
        double mass = 0;
        var consistent = pipe.GetSegmentMassFlowRate(0) == inlet.MassFlowRate;
        for (var k = 0; k < count; k++)
        {
            var flow = pipe.GetSegmentMassFlowRate(k);
            if (!double.IsFinite(flow))
                consistent = false;
            pressure = Math.Max(pressure, Math.Abs(pipe.SolveSegment(k, pipe.GetPointPressure(k),
                pipe.GetPointPressure(k + 1), flow).Factor));
            if (k > 0)
                mass = Math.Max(mass, Math.Abs(pipe.GetSegmentMassFlowRate(k - 1) - flow));
        }

        return (pressure, mass, consistent);
    }
}
