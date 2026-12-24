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

public class ValveModelTests
{
    private static readonly TestOil Oil = new(8e-7);

    // Коэффициент, диаметр и плотность взяты из LocalResistance.DerivativeAtZeroflowIsDefined.
    // Перепады получены из calc_pressure_loss_for_local_resistance; закон задвижки сглажен у нуля и превышает их не
    // больше чем на SmoothedLaws.Smoothing.
    [TestCase(0.1, 16535.617170429527)]
    [TestCase(-0.1, -16535.617170429527)]
    [TestCase(0.0, 0.0)]
    public void PressureLossMatchesYuzhaninAndDerivativeMatchesCentralDifference(double flowRate, double expectedDrop)
    {
        const double pressure = 100_000;
        flowRate *= 850;
        var valve = new ValveModel(id: 1, diameter: 0.5, openResistanceCoefficient: 150)
        {
            InletFlow = Oil.At(pressure, flowRate),
            OutletFlow = Oil.At(pressure, flowRate)
        };

        var equation = valve.SolveHydraulic();

        Assert.That(-equation.Factor, Is.EqualTo(expectedDrop).Within(SmoothedLaws.Smoothing + 1e-8));
        Assert.That(equation.InletPressureDerivative, Is.EqualTo(1));
        Assert.That(equation.OutletPressureDerivative, Is.EqualTo(-1));
        if (flowRate == 0)
        {
            Assert.That(equation.Factor, Is.Zero);
            Assert.That(equation.FlowRateDerivative, Is.EqualTo(-0.213947037).Within(1e-8));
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
    public void FlowDerivativeAtEqualPressuresFollowsSmoothedLaw()
    {
        const double pressure = 100_000;
        const double step = pressure * 1e-6;
        // The purely quadratic law of the reference gives 850 * 0.0024591770405372991 = 2.0903 at this step of 0.1 Pa.
        var expectedDerivative =
            SmoothedLaws.ValveFlow(step, SmoothedLaws.ValveCoefficient(150, 0.5, 850)) / step;
        var solver = new HydraulicSolver();

        // LocalResistance.DerivativeAtZeroflowIsDefined берёт двустороннюю разность по входному давлению.
        var plus = SolveFlow(pressure + step, 0.001);
        var minus = SolveFlow(pressure - step, -0.001);
        var derivative = (plus - minus) / (2 * step);

        Assert.That(SolveFlow(pressure, 0), Is.Zero);
        Assert.That(derivative, Is.EqualTo(expectedDerivative).Within(1e-9));

        double SolveFlow(double inletPressure, double initialFlow)
        {
            var graph = new Graph();
            graph.AddNode(ProducerModel.FromPressure(1, inletPressure, Oil.Mixture, 300));
            graph.AddNode(ConsumerModel.FromPressure(2, pressure));
            var valve = new ValveModel(id: 3, diameter: 0.5, openResistanceCoefficient: 150)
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
        // The smoothed valve loses up to 0.01 Pa more of the 1e4 Pa between the boundaries, 1e-6 of the flow at most.
        const double flowTolerance = 1e-6 * expectedFlow;

        var graph = new Graph();
        var producer = ProducerModel.FromPressure(1, supplyPressure, Oil.Mixture, 300);
        var junction = new JunctionModel(2);
        var consumer = ConsumerModel.FromPressure(3, demandPressure);
        graph.AddNode(producer);
        graph.AddNode(junction);
        graph.AddNode(consumer);

        var valve = new ValveModel(id: 4, diameter: 0.2, openResistanceCoefficient: 0.03)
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

        Assert.That(junction.CalcFlow.Pressure, Is.EqualTo(expectedJunctionPressure).Within(SmoothedLaws.Smoothing + 1e-8));
        Assert.That(valve.InletFlow.MassFlowRate, Is.EqualTo(expectedFlow).Within(flowTolerance));
        Assert.That(pipe.OutletFlow.MassFlowRate, Is.EqualTo(expectedFlow).Within(flowTolerance));
        Assert.That(producer.CalcFlow.MassFlowRate, Is.EqualTo(expectedFlow).Within(flowTolerance));
        Assert.That(consumer.CalcFlow.MassFlowRate, Is.EqualTo(-expectedFlow).Within(flowTolerance));
    }

    [TestCase(0.75, 0.3709046574)]
    [TestCase(0.5, 2.291349986)]
    [TestCase(0.25, 16.71114112)]
    [TestCase(0.1, 139.4966161)]
    public void OpeningSetsResistance(double opening, double expected)
    {
        var valve = new ValveModel(1, 0.5) { Opening = opening };

        Assert.That(valve.ResistanceCoefficient, Is.EqualTo(expected).Within(1e-8 * expected));
    }

    [TestCase(0.03)]
    [TestCase(0.05)]
    [TestCase(0.15)]
    [TestCase(3000)]
    public void OpenValveKeepsPassportResistanceExactly(double resistance)
    {
        var valve = new ValveModel(1, 0.5, resistance);

        Assert.That(valve.Opening, Is.EqualTo(1));
        Assert.That(valve.ResistanceCoefficient, Is.EqualTo(resistance));
        valve.Opening = 0.5;
        valve.Opening = 1;
        Assert.That(valve.ResistanceCoefficient, Is.EqualTo(resistance));
    }

    [Test]
    public void DefaultOpenResistance() => Assert.That(new ValveModel(1, 0.5).ResistanceCoefficient, Is.EqualTo(0.05));

    [TestCase(-0.1)]
    [TestCase(1.1)]
    [TestCase(double.NaN)]
    public void RejectedOpeningKeepsPosition(double opening)
    {
        var valve = new ValveModel(1, 0.5) { Opening = 0.4 };
        var resistance = valve.ResistanceCoefficient;

        Assert.Catch<ArgumentException>(() => valve.Opening = opening);

        Assert.That((valve.Opening, valve.ResistanceCoefficient), Is.EqualTo((0.4, resistance)));
    }

    [TestCase(1e-160)]
    [TestCase(1.4e-16)]
    [TestCase(9e-10)]
    public void VanishingOpeningClosesValve(double opening)
    {
        var valve = new ValveModel(1, 0.5) { Opening = opening };

        Assert.That((valve.Opening, valve.IsClosed), Is.EqualTo((0.0, true)));
        Assert.That(valve.ResistanceCoefficient, Is.EqualTo(double.PositiveInfinity));
    }

    [Test]
    public void SmallestOpeningKeepsValveOpen()
    {
        var valve = new ValveModel(1, 0.5) { Opening = 1e-9 };

        Assert.That((valve.Opening, valve.IsClosed), Is.EqualTo((1e-9, false)));
        Assert.That(valve.ResistanceCoefficient, Is.GreaterThan(1e17).And.LessThan(1e19));
    }

    [TestCase(0)]
    [TestCase(-1)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    public void RejectedOpenResistance(double resistance) =>
        Assert.Catch<ArgumentException>(() => new ValveModel(1, 0.5, resistance));

    [Test]
    public void ResistanceStrictlyDecreasesWithOpening()
    {
        var valve = new ValveModel(1, 0.5);
        var previous = double.PositiveInfinity;
        for (var i = 1; i <= 1000; i++)
        {
            valve.Opening = i / 1000.0;
            Assert.That(valve.ResistanceCoefficient, Is.LessThan(previous), $"opening {valve.Opening}");
            previous = valve.ResistanceCoefficient;
        }
    }

    // Handbook table of a gate valve in a round pipe; its argument there is the closed share 1 − h/d.
    [TestCase(0.125, 97.8)]
    [TestCase(0.25, 17.0)]
    [TestCase(0.375, 5.52)]
    [TestCase(0.5, 2.06)]
    [TestCase(0.625, 0.81)]
    public void ResistanceFollowsHandbookTable(double opening, double expected)
    {
        var valve = new ValveModel(1, 0.5) { Opening = opening };

        Assert.That(valve.ResistanceCoefficient, Is.EqualTo(expected).Within(20).Percent);
    }

    [Test]
    public void ClosedValveHasInfiniteResistance()
    {
        const double pressure = 300_000;
        var flow = 850 * 0.02;
        var valve = new ValveModel(1, diameter: 0.2, openResistanceCoefficient: 100)
        {
            InletFlow = Oil.At(pressure, flow),
            OutletFlow = Oil.At(pressure - 1000, flow)
        };
        var fresh = new ValveModel(2, diameter: 0.2, openResistanceCoefficient: 100)
        {
            InletFlow = valve.InletFlow,
            OutletFlow = valve.OutletFlow
        };
        Assert.That(valve.IsClosed, Is.False);

        valve.Opening = 0;

        Assert.That(valve.IsClosed, Is.True);
        Assert.That(((IClosableArc)valve).IsClosed, Is.True);
        Assert.That(valve.ResistanceCoefficient, Is.EqualTo(double.PositiveInfinity));
        Assert.That(valve.InletFlow.MassFlowRate, Is.EqualTo(flow));
        Assert.That(valve.OutletFlow.MassFlowRate, Is.EqualTo(flow));
        Assert.Throws<InvalidOperationException>(() => valve.SolveHydraulic());

        valve.Opening = 1;
        Assert.That(valve.IsClosed, Is.False);
        Assert.That(valve.SolveHydraulic(), Is.EqualTo(fresh.SolveHydraulic()));
    }
}
