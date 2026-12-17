using HydroNet.Abstractions.Models;
using HydroNet.Network;
using HydroNet.Solvers;
using NUnit.Framework;

namespace HydroNet.Models.Tests;

public class ValveModelTests
{
    // Коэффициент, диаметр и плотность взяты из LocalResistance.DerivativeAtZeroflowIsDefined.
    // Перепады получены из calc_pressure_loss_for_local_resistance.
    [TestCase(0.1, 16535.617170429527)]
    [TestCase(-0.1, -16535.617170429527)]
    [TestCase(0.0, 0.0)]
    public void PressureLossMatchesYuzhaninAndDerivativeMatchesCentralDifference(double flowRate, double expectedDrop)
    {
        const double pressure = 100_000;
        var valve = new ValveModel(id: 1, diameter: 0.5, resistanceCoefficient: 150, density: 850)
        {
            InletFlow = new HydraulicFlow(pressure, flowRate),
            OutletFlow = new HydraulicFlow(pressure, flowRate)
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

        const double step = 1e-6;
        valve.InletFlow = new HydraulicFlow(pressure, flowRate + step);
        var plus = valve.SolveHydraulic().Factor;
        valve.InletFlow = new HydraulicFlow(pressure, flowRate - step);
        var minus = valve.SolveHydraulic().Factor;

        Assert.That(equation.FlowRateDerivative, Is.EqualTo((plus - minus) / (2 * step)).Within(1e-5));
    }

    [Test]
    public void FlowDerivativeAtEqualPressuresMatchesYuzhaninNumericalReference()
    {
        const double pressure = 100_000;
        const double step = pressure * 1e-6;
        const double expectedDerivative = 0.0024591770405372991;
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
            graph.AddNode(ProducerModel.FromPressure(1, inletPressure));
            graph.AddNode(ConsumerModel.FromPressure(2, pressure));
            var valve = new ValveModel(id: 3, diameter: 0.5, resistanceCoefficient: 150, density: 850)
            {
                InletFlow = new HydraulicFlow(inletPressure, initialFlow),
                OutletFlow = new HydraulicFlow(pressure, initialFlow)
            };
            graph.AddArc(valve, 1, 2);

            solver.Solve(graph, new HydraulicOptions { PressureAccuracy = 1e-11 });
            return valve.InletFlow.StandardVolumetricFlowRate;
        }
    }

    [TestCase(0.1)]
    [TestCase(0.0)]
    public void StaticSolverMatchesHydroPipeTestWithUniformDensity(double initialFlow)
    {
        // Геометрия и границы давления из hydro_pipe_test, плотность по всей схеме 850 кг/м³.
        const double supplyPressure = 110_000;
        const double demandPressure = 100_000;
        const double expectedFlow = 0.091232686067593854;
        const double expectedJunctionPressure = 109892.47452681191;

        var graph = new Graph();
        var producer = ProducerModel.FromPressure(1, supplyPressure);
        var junction = new NodeModel(2);
        var consumer = ConsumerModel.FromPressure(3, demandPressure);
        graph.AddNode(producer);
        graph.AddNode(junction);
        graph.AddNode(consumer);

        var valve = new ValveModel(id: 4, diameter: 0.2, resistanceCoefficient: 0.03, density: 850)
        {
            InletFlow = new HydraulicFlow(supplyPressure, initialFlow),
            OutletFlow = new HydraulicFlow(supplyPressure, initialFlow)
        };
        var pipe = new PipeModel(id: 5, length: 100_000, diameter: 1, equivalentRoughness: 0.125e-3,
            elevationDifference: 0, density: 850, kinematicViscosity: 8e-7)
        {
            InletFlow = new HydraulicFlow(supplyPressure, initialFlow),
            OutletFlow = new HydraulicFlow(demandPressure, initialFlow)
        };
        graph.AddArc(valve, producer.Id, junction.Id);
        graph.AddArc(pipe, junction.Id, consumer.Id);

        new HydraulicSolver().Solve(graph, new HydraulicOptions { PressureAccuracy = 1e-8, FlowRateAccuracy = 1e-12 });

        Assert.That(junction.CalcFlow.Pressure, Is.EqualTo(expectedJunctionPressure).Within(1e-8));
        Assert.That(valve.InletFlow.StandardVolumetricFlowRate, Is.EqualTo(expectedFlow).Within(1e-12));
        Assert.That(pipe.OutletFlow.StandardVolumetricFlowRate, Is.EqualTo(expectedFlow).Within(1e-12));
        Assert.That(producer.CalcFlow.StandardVolumetricFlowRate, Is.EqualTo(expectedFlow).Within(1e-12));
        Assert.That(consumer.CalcFlow.StandardVolumetricFlowRate, Is.EqualTo(-expectedFlow).Within(1e-12));
    }
}
