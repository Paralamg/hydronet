using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Models.Tests.Laws;
using HydroNet.Network;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Arcs;

public class PumpModelTests
{
    private static readonly TestOil Oil = new(8e-7);

    // Коэффициенты из pump_json_data::default_values и pump_data.json.
    private static readonly double[] NominalHead = [250.739, -0.013956, -2.1523e-6, -2.6927e-10];
    private static readonly double[] AlternativeHead = [303.703928, -0.03989472, 0, 0];

    [Test]
    public void ScaledThresholdUsesAlternativeSlopeStartingAtTheThreshold()
    {
        const double threshold = 0.09 * 0.8;
        var pump = new PumpModel(1, [100, -0.01], relativeFrequency: 0.8,
            switchingFlowRate: 0.09, alternativeHeadCharacteristic: [103.24, -0.02]);

        double Slope(double flow)
        {
            pump.InletFlow = pump.OutletFlow = Oil.At(500_000, 850 * flow);
            return pump.SolveHydraulic().FlowRateDerivative;
        }

        Assert.That(Slope(Math.BitDecrement(threshold)), Is.EqualTo(-240148.8 / 850).Within(1e-8));
        Assert.That(Slope(threshold), Is.EqualTo(-480297.6 / 850).Within(1e-8));
        Assert.That(Slope(Math.BitIncrement(threshold)), Is.EqualTo(-480297.6 / 850).Within(1e-8));
    }

    [TestCase(0.049)]
    [TestCase(0.037)]
    public void SwitchesExactlyAtRepresentableMassThreshold(double threshold)
    {
        var pump = new PumpModel(1, [100, -1], switchingFlowRate: threshold,
            alternativeHeadCharacteristic: [200, -2]);
        var mass = 850 * threshold;

        double Slope(double g)
        {
            pump.InletFlow = pump.OutletFlow = Oil.At(500_000, g);
            return pump.SolveHydraulic().FlowRateDerivative;
        }

        Assert.That(Slope(Math.BitDecrement(mass)), Is.EqualTo(-9.81 * 3600).Within(1e-9));
        Assert.That(Slope(mass), Is.EqualTo(-2 * 9.81 * 3600).Within(1e-9));
        Assert.That(Slope(Math.BitIncrement(mass)), Is.EqualTo(-2 * 9.81 * 3600).Within(1e-9));
    }

    // Эталонные прибавки давления рассчитаны методом get_head_increment Южанина; сглаживание у нуля меняет их не
    // больше чем на SmoothedLaws.Smoothing.
    [TestCase(0.1, 1.0, 0.0, 10.0, 2046462.5110747709)]
    [TestCase(0.1, 0.9, 0.05, 1.0, 1490149.8951118002)]
    [TestCase(1.0, 0.9, 0.05, 1.0, 827339.43099999882)]
    public void PressureRiseAndDerivativeMatchReference(double flowRate, double relativeFrequency,
        double impellerReduction, double switchingFlowRate, double expectedPressureRise)
    {
        const double pressure = 300_000;
        flowRate *= 850;
        var pump = new PumpModel(id: 1, headCharacteristic: NominalHead,
            relativeFrequency: relativeFrequency, impellerReduction: impellerReduction,
            switchingFlowRate: switchingFlowRate, alternativeHeadCharacteristic: AlternativeHead)
        {
            InletFlow = Oil.At(pressure, flowRate),
            OutletFlow = Oil.At(pressure, flowRate)
        };

        var equation = pump.SolveHydraulic();

        Assert.That(equation.Factor, Is.EqualTo(expectedPressureRise).Within(SmoothedLaws.Smoothing + 1e-8));
        Assert.That(equation.InletPressureDerivative, Is.EqualTo(1));
        Assert.That(equation.OutletPressureDerivative, Is.EqualTo(-1));

        const double step = 850 * 1e-5;
        pump.InletFlow = Oil.At(pressure, flowRate + step);
        var plus = pump.SolveHydraulic().Factor;
        pump.InletFlow = Oil.At(pressure, flowRate - step);
        var minus = pump.SolveHydraulic().Factor;
        var numericalDerivative = (plus - minus) / (2 * step);

        Assert.That(equation.FlowRateDerivative, Is.EqualTo(numericalDerivative).Within(0.01 / 850));
    }

    [TestCase(new[] { 260, 0, -1.1e-6 })]
    [TestCase(new[] { 250.739, -0.013956, -2.1523e-6, -2.6927e-10 })]
    [TestCase(new[] { 260, 0, 0, -1e-9 })]
    public void FallingHeadKeepsFallingThroughZeroFlow(double[] head)
    {
        const double step = 1e-3;
        foreach (var g in Enumerable.Range(-100, 201).Select(i => 10.0 * i).Concat([1e-6, -1e-6]))
        {
            var slope = Equation(head, g).FlowRateDerivative;
            var difference = (Equation(head, g + step).Factor - Equation(head, g - step).Factor) / (2 * step);
            Assert.That(slope, Is.Negative, $"G = {g}");
            Assert.That(slope, Is.EqualTo(difference).Within(1e-4 * Math.Abs(slope) + 1e-5), $"G = {g}");
            if (g < 0)
                continue;

            var volume = g / 850 * 3600;
            var rise = 850 * 9.81 * head.Select((c, n) => c * Math.Pow(volume, n)).Sum();
            Assert.That(Equation(head, g).Factor, Is.EqualTo(rise).Within(SmoothedLaws.Smoothing + 1e-8), $"G = {g}");
        }
    }

    [TestCase(new[] { 260, 0, -1.1e-6 })]
    [TestCase(new[] { 250.739, -0.013956, -2.1523e-6, -2.6927e-10 })]
    [TestCase(new[] { 260, 0, 0, -1e-9 })]
    public void HeadIsOddAboutShutoffHead(double[] head)
    {
        var shutoff = Equation(head, 0).Factor;
        Assert.That(shutoff, Is.EqualTo(850 * 9.81 * head[0]).Within(1e-8));
        foreach (var g in new[] { 1e-3, 1, 100, 1000 })
            Assert.That(Equation(head, g).Factor + Equation(head, -g).Factor, Is.EqualTo(2 * shutoff).Within(1e-8));
    }

    [TestCase(0.0)]
    [TestCase(850.0)]
    public void ConstantHeadPumpReportsMissingSlope(double flow)
    {
        var graph = PumpAndPipe([100], flow);

        var error = Assert.Throws<InvalidOperationException>(() => new HydraulicSolver().Solve(graph));

        Assert.That(error!.Message, Does.Contain("нельзя обратить производную по расходу"));
    }

    [Test]
    public void CubicOnlyPumpStartsFromRest()
    {
        var graph = PumpAndPipe([260, 0, 0, -1e-9], 0);
        var solver = new HydraulicSolver();

        solver.Solve(graph);

        Assert.That(graph.Arcs[0].Model!.InletFlow.MassFlowRate, Is.GreaterThan(1));
        Assert.That(solver.CheckResiduals(graph, new HydraulicOptions()), Is.True);
    }

    private static ArcParameters Equation(double[] head, double massFlow) =>
        new PumpModel(1, head)
        {
            InletFlow = Oil.At(500_000, massFlow),
            OutletFlow = Oil.At(500_000, massFlow)
        }.SolveHydraulic();

    private static Graph PumpAndPipe(double[] head, double initialFlow)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, 300_000, Oil.Mixture, 300));
        graph.AddNode(new JunctionModel(2));
        graph.AddNode(ConsumerModel.FromPressure(3, 500_000));
        graph.AddArc(new PumpModel(4, head)
        {
            InletFlow = new Flow(300_000, initialFlow),
            OutletFlow = new Flow(300_000, initialFlow)
        }, 1, 2);
        graph.AddArc(new PipeModel(5, 10_000, 0.7, 0.125e-3, 0)
        {
            InletFlow = new Flow(300_000, initialFlow),
            OutletFlow = new Flow(300_000, initialFlow)
        }, 2, 3);
        Oil.Fill(graph);
        return graph;
    }

    [TestCase(1000.0)]
    [TestCase(0.0)]
    public void SteadySolveConvergesWithPumpInDeadEnd(double initialFlow)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, 800_000, Oil.Mixture, 300));
        graph.AddNode(new JunctionModel(2));
        graph.AddNode(new JunctionModel(3));
        graph.AddNode(ConsumerModel.FromPressure(4, 500_000));
        var supply = new ValveModel(1, 1, 0.15);
        var delivery = new ValveModel(2, 1, 20);
        var pump = new PumpModel(3, [260, 0, -1.1e-6])
        {
            InletFlow = new Flow(800_000, initialFlow),
            OutletFlow = new Flow(800_000, initialFlow)
        };
        var closed = new ValveModel(4, 0.7, 0.15) { IsClosed = true };
        graph.AddArc(supply, 1, 2);
        graph.AddArc(delivery, 2, 4);
        graph.AddArc(pump, 2, 3);
        graph.AddArc(closed, 3, 4);
        Oil.Fill(graph);

        new HydraulicSolver().Solve(graph, new HydraulicOptions { MaxIterations = 200 });

        Assert.That(pump.InletFlow.MassFlowRate, Is.Zero.Within(1e-6));
        Assert.That(closed.InletFlow.MassFlowRate, Is.Zero);
        Assert.That(supply.InletFlow.MassFlowRate, Is.Positive);
        Assert.That(pump.OutletFlow.Pressure - pump.InletFlow.Pressure,
            Is.EqualTo(850 * 9.81 * 260).Within(1));
    }

    [TestCase(0.3)]
    [TestCase(0.0)]
    public void StaticSolverMatchesPumpAndPipeReference(double initialFlow)
    {
        // Упрощённая цепочка из main_pump_station_with_line_pipe:
        // давления на границах PP, насос PNS1_P2, секция LU1.1.1.
        const double supplyPressure = 300_000;
        const double demandPressure = 2_000_000;
        const double expectedFlow = 850 * 0.47035267261467884;
        const double expectedPressureAfterPump = 2131380.2795528672;
        // The smoothed pump loses up to 0.01 Pa of the 1.3e5 Pa that drive the pipe, 1e-7 of the flow at most.
        const double flowTolerance = 1e-7 * expectedFlow;

        var graph = new Graph();
        var producer = ProducerModel.FromPressure(1, supplyPressure, Oil.Mixture, 300);
        var junction = new JunctionModel(2, demandPressure);
        var consumer = ConsumerModel.FromPressure(3, demandPressure);
        graph.AddNode(producer);
        graph.AddNode(junction);
        graph.AddNode(consumer);

        var pump = new PumpModel(id: 4, headCharacteristic: NominalHead,
            switchingFlowRate: 10, alternativeHeadCharacteristic: AlternativeHead)
        {
            InletFlow = new Flow(supplyPressure, 850 * initialFlow),
            OutletFlow = new Flow(demandPressure, 850 * initialFlow)
        };
        var pipe = new PipeModel(id: 5, length: 10_000, diameter: 0.7, equivalentRoughness: 0.125e-3,
            elevationDifference: 0)
        {
            InletFlow = new Flow(demandPressure, 850 * initialFlow),
            OutletFlow = new Flow(demandPressure, 850 * initialFlow)
        };
        graph.AddArc(pump, producer.Id, junction.Id);
        graph.AddArc(pipe, junction.Id, consumer.Id);

        Oil.Fill(graph);
        new HydraulicSolver().Solve(graph, new HydraulicOptions { PressureAccuracy = 1e-7, FlowRateAccuracy = 1e-12 });

        Assert.That(junction.CalcFlow.Pressure, Is.EqualTo(expectedPressureAfterPump).Within(SmoothedLaws.Smoothing));
        Assert.That(pump.OutletFlow.Pressure, Is.GreaterThan(pump.InletFlow.Pressure));
        Assert.That(pump.OutletFlow.MassFlowRate, Is.EqualTo(expectedFlow).Within(flowTolerance));
        Assert.That(pipe.OutletFlow.MassFlowRate, Is.EqualTo(expectedFlow).Within(flowTolerance));
        Assert.That(consumer.CalcFlow.MassFlowRate, Is.EqualTo(-expectedFlow).Within(flowTolerance));
    }

    // Рабочий порог переключения: 0,09·f·0,95, то есть 0,0855 при f = 1 и 0,07695 при f = 0,9.
    // Расход 0,08 м³/с лежит между ними, поэтому устаревший порог выбрал бы другую характеристику.
    [TestCase(0.05)]
    [TestCase(0.08)]
    [TestCase(0.1)]
    public void FrequencyChangesResidual(double volumeFlow)
    {
        var mass = 850 * volumeFlow;
        var changed = new PumpModel(1, NominalHead, relativeFrequency: 1.0, impellerReduction: 0.05,
            switchingFlowRate: 0.09, alternativeHeadCharacteristic: AlternativeHead)
        {
            InletFlow = Oil.At(300_000, mass),
            OutletFlow = Oil.At(300_000, mass)
        };
        var fresh = new PumpModel(2, NominalHead, relativeFrequency: 0.9, impellerReduction: 0.05,
            switchingFlowRate: 0.09, alternativeHeadCharacteristic: AlternativeHead)
        {
            InletFlow = changed.InletFlow,
            OutletFlow = changed.OutletFlow
        };

        changed.RelativeFrequency = 0.9;

        Assert.That(changed.RelativeFrequency, Is.EqualTo(0.9));
        Assert.That(changed.SolveHydraulic(), Is.EqualTo(fresh.SolveHydraulic()));
        Assert.Catch<ArgumentException>(() => changed.RelativeFrequency = 0);
        Assert.Catch<ArgumentException>(() => changed.RelativeFrequency = double.PositiveInfinity);
        Assert.That(changed.RelativeFrequency, Is.EqualTo(0.9));
    }
}
