using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Arcs;

public class ValveModelTests
{
    private static readonly TestOil Oil = new(8e-7);

    // Коэффициент, диаметр и плотность взяты из LocalResistance.DerivativeAtZeroflowIsDefined.
    // Перепады получены из calc_pressure_loss_for_local_resistance.
    [TestCase(0.1, 16535.617170429527)]
    [TestCase(-0.1, -16535.617170429527)]
    [TestCase(0.0, 0.0)]
    public void PressureLossMatchesYuzhaninAndDerivativeMatchesCentralDifference(double flowRate, double expectedDrop)
    {
        const double pressure = 100_000;
        flowRate *= 850;
        var valve = new ValveModel(id: 1, diameter: 0.5, resistanceCoefficient: 150)
        {
            InletFlow = Oil.At(pressure, flowRate),
            OutletFlow = Oil.At(pressure, flowRate)
        };

        var equation = valve.SolveHydraulic();

        Assert.That(-equation.Factor, Is.EqualTo(expectedDrop).Within(1e-10));
        Assert.That(equation.InletPressureDerivative, Is.EqualTo(1));
        Assert.That(equation.OutletPressureDerivative, Is.EqualTo(-1));
        if (flowRate == 0)
        {
            Assert.That(equation.FlowRateDerivative, Is.Zero);
            return;
        }

        const double step = 850 * 1e-6;
        valve.InletFlow = Oil.At(pressure, flowRate + step);
        var plus = valve.SolveHydraulic().Factor;
        valve.InletFlow = Oil.At(pressure, flowRate - step);
        var minus = valve.SolveHydraulic().Factor;

        Assert.That(equation.FlowRateDerivative, Is.EqualTo((plus - minus) / (2 * step)).Within(1e-5 / 850));
    }

    [Test]
    public void FlowDerivativeAtEqualPressuresMatchesYuzhaninNumericalReference()
    {
        const double pressure = 100_000;
        const double step = pressure * 1e-6;
        const double expectedDerivative = 850 * 0.0024591770405372991;
        var solver = new HydraulicSolver();

        // LocalResistance.DerivativeAtZeroflowIsDefined берёт двустороннюю разность по входному давлению.
        var plus = SolveFlow(pressure + step, 0.001);
        var minus = SolveFlow(pressure - step, -0.001);
        var derivative = (plus - minus) / (2 * step);

        Assert.That(SolveFlow(pressure, 0), Is.Zero);
        Assert.That(derivative, Is.EqualTo(expectedDerivative).Within(1e-11));

        double SolveFlow(double inletPressure, double initialFlow)
        {
            var graph = new Graph();
            graph.AddNode(ProducerModel.FromPressure(1, inletPressure, Oil.Mixture, 300));
            graph.AddNode(ConsumerModel.FromPressure(2, pressure));
            var valve = new ValveModel(id: 3, diameter: 0.5, resistanceCoefficient: 150)
            {
                InletFlow = new Flow(inletPressure, 850 * initialFlow),
                OutletFlow = new Flow(pressure, 850 * initialFlow)
            };
            graph.AddArc(valve, 1, 2);

            Oil.Fill(graph);
            solver.Solve(graph, new HydraulicOptions { PressureAccuracy = 1e-11 });
            return valve.InletFlow.MassFlowRate;
        }
    }

    [TestCase(0.1)]
    [TestCase(0.0)]
    public void StaticSolverMatchesHydroPipeTestWithUniformDensity(double initialFlow)
    {
        // Геометрия и границы давления из hydro_pipe_test, плотность по всей схеме 850 кг/м³.
        const double supplyPressure = 110_000;
        const double demandPressure = 100_000;
        const double expectedFlow = 850 * 0.091232686067593854;
        const double expectedJunctionPressure = 109892.47452681191;

        var graph = new Graph();
        var producer = ProducerModel.FromPressure(1, supplyPressure, Oil.Mixture, 300);
        var junction = new JunctionModel(2);
        var consumer = ConsumerModel.FromPressure(3, demandPressure);
        graph.AddNode(producer);
        graph.AddNode(junction);
        graph.AddNode(consumer);

        var valve = new ValveModel(id: 4, diameter: 0.2, resistanceCoefficient: 0.03)
        {
            InletFlow = new Flow(supplyPressure, 850 * initialFlow),
            OutletFlow = new Flow(supplyPressure, 850 * initialFlow)
        };
        var pipe = new PipeModel(id: 5, length: 100_000, diameter: 1, equivalentRoughness: 0.125e-3,
            elevationDifference: 0)
        {
            InletFlow = new Flow(supplyPressure, 850 * initialFlow),
            OutletFlow = new Flow(demandPressure, 850 * initialFlow)
        };
        graph.AddArc(valve, producer.Id, junction.Id);
        graph.AddArc(pipe, junction.Id, consumer.Id);

        Oil.Fill(graph);
        new HydraulicSolver().Solve(graph, new HydraulicOptions { PressureAccuracy = 1e-8, FlowRateAccuracy = 1e-12 });

        Assert.That(junction.CalcFlow.Pressure, Is.EqualTo(expectedJunctionPressure).Within(1e-8));
        Assert.That(valve.InletFlow.MassFlowRate, Is.EqualTo(expectedFlow).Within(1e-12));
        Assert.That(pipe.OutletFlow.MassFlowRate, Is.EqualTo(expectedFlow).Within(1e-12));
        Assert.That(producer.CalcFlow.MassFlowRate, Is.EqualTo(expectedFlow).Within(1e-12));
        Assert.That(consumer.CalcFlow.MassFlowRate, Is.EqualTo(-expectedFlow).Within(1e-12));
    }

    [Test]
    public void ResistanceChangesResidual()
    {
        const double pressure = 300_000;
        var flow = 850 * 0.02;
        var changed = new ValveModel(1, diameter: 0.2, resistanceCoefficient: 0.03)
        {
            InletFlow = Oil.At(pressure, flow),
            OutletFlow = Oil.At(pressure - 1000, flow)
        };
        var fresh = new ValveModel(2, diameter: 0.2, resistanceCoefficient: 0.5)
        {
            InletFlow = changed.InletFlow,
            OutletFlow = changed.OutletFlow
        };

        changed.ResistanceCoefficient = 0.5;

        Assert.That(changed.ResistanceCoefficient, Is.EqualTo(0.5));
        Assert.That(changed.SolveHydraulic(), Is.EqualTo(fresh.SolveHydraulic()));
        Assert.Catch<ArgumentException>(() => changed.ResistanceCoefficient = 0);
        Assert.Catch<ArgumentException>(() => changed.ResistanceCoefficient = double.NaN);
        Assert.That(changed.ResistanceCoefficient, Is.EqualTo(0.5));
    }

    [Test]
    public void ClosedValvePreservesStateAndCoefficient()
    {
        const double pressure = 300_000;
        var flow = 850 * 0.02;
        var valve = new ValveModel(1, diameter: 0.2, resistanceCoefficient: 100)
        {
            InletFlow = Oil.At(pressure, flow),
            OutletFlow = Oil.At(pressure - 1000, flow)
        };
        Assert.That(valve.IsClosed, Is.False);

        valve.IsClosed = true;
        valve.ResistanceCoefficient = 400;

        Assert.That(valve.IsClosed, Is.True);
        Assert.That(valve, Is.InstanceOf<IClosableArc>());
        Assert.That(((IClosableArc)valve).IsClosed, Is.True);
        Assert.That(valve.InletFlow.MassFlowRate, Is.EqualTo(flow));
        Assert.That(valve.OutletFlow.MassFlowRate, Is.EqualTo(flow));
        Assert.That(valve.ResistanceCoefficient, Is.EqualTo(400));
        Assert.Throws<InvalidOperationException>(() => valve.SolveHydraulic());

        valve.IsClosed = false;
        var fresh = new ValveModel(2, diameter: 0.2, resistanceCoefficient: 400)
        {
            InletFlow = valve.InletFlow,
            OutletFlow = valve.OutletFlow
        };
        Assert.That(valve.SolveHydraulic(), Is.EqualTo(fresh.SolveHydraulic()));
    }
}
