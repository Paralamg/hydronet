using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;
using HydroNet.Fluids.Oil;
using HydroNet.Network;
using HydroNet.Solvers;
using NUnit.Framework;

namespace HydroNet.Models.Tests;

public class WavePipeTests
{
    private const double Diameter = 0.5, Roughness = 1e-4, Viscosity = 1e-5, Density = 850, BulkModulus = 1.5e9;
    private const double ReferencePressure = 101325, Temperature = 300;
    private static readonly PipeWall Wall = new(0.008, 2e11, 0.28);
    private static readonly OilPassport Oil = new(1, 1, Density, ReferencePressure, BulkModulus,
        new ViscosityData.Constant(Viscosity), 2000, 260, 100);
    private static readonly OilPassport RigidOil = Oil with { BulkModulus = null };

    // The steady profile is solved to 1e-6 Pa; equilibrium must hold to ten times that.
    private static readonly HydraulicOptions Tight = new()
    {
        PressureAccuracy = 1e-6, FlowRateAccuracy = 1e-12, RelativeAccuracy = 0, MaxIterations = 100
    };
    private const double PressureTolerance = 10 * 1e-6;

    [Test]
    public void WaveSpeedFormula()
    {
        var model = new OilPropertiesModel([Oil]);
        var state = model.CreateState(new OilMixture([(Oil, 1)]), ReferencePressure, Temperature);

        // At the reference pressure ρ = 850 and β_ρ = 1/K exactly.
        var betaWall = 0.5 * (1 - 0.28 * 0.28) / (2e11 * 0.008);
        var expected = 1 / Math.Sqrt(850 * (1 / 1.5e9 + betaWall));

        Assert.That(WaveSpeed.Compute(state, Diameter, Wall), Is.EqualTo(expected).Within(1e-9).Percent);
        Assert.That(expected, Is.EqualTo(1110).Within(5));
        Assert.That(WaveSpeed.Compute(state, Diameter, null),
            Is.EqualTo(Math.Sqrt(1.5e9 / 850)).Within(1e-9).Percent);
    }

    [Test]
    public void WaveRequiresWallOrCompressibility()
    {
        var rigid = new OilPropertiesModel([RigidOil]).CreateState(new OilMixture([(RigidOil, 1)]), 1e6, Temperature);
        Assert.Throws<InvalidOperationException>(() => WaveSpeed.Compute(rigid, Diameter, null));
        Assert.That(WaveSpeed.Compute(rigid, Diameter, Wall), Is.GreaterThan(0));

        var (_, pipe) = Steady(Horizontal(1000, 100), 50, RigidOil, wall: null);
        Assert.Throws<InvalidOperationException>(pipe.FreezeProperties);
        Assert.That(pipe.IsFrozen, Is.False);
    }

    [Test]
    public void FreezeRequiresProfile()
    {
        var pipe = new PipeModel(7, Horizontal(1000, 100), PipeMode.Wave, Wall);
        Assert.That(pipe.IsWave, Is.True);
        Assert.Throws<InvalidOperationException>(pipe.FreezeProperties);
        Assert.Throws<InvalidOperationException>(() => pipe.GetMaxTimeStep());
        Assert.Throws<InvalidOperationException>(() => pipe.PrepareStep(0.01));

        var (_, steady) = Steady(Horizontal(1000, 100), 50, Oil, Wall, PipeMode.QuasiSteady);
        Assert.That(steady.IsWave, Is.False);
        Assert.Throws<InvalidOperationException>(steady.FreezeProperties);
    }

    [Test]
    public void FreezeAndUnfreeze()
    {
        var (_, pipe) = Steady(Horizontal(1000, 100), 50, Oil, Wall);
        pipe.FreezeProperties();
        Assert.That(pipe.IsFrozen, Is.True);
        Assert.That(pipe.HasProfile, Is.True);
        pipe.FreezeProperties();
        Assert.That(pipe.IsFrozen, Is.True);

        var pressures = pipe.Pressures.ToArray();
        var flows = Enumerable.Range(0, pipe.SegmentCount).Select(pipe.GetSegmentMassFlowRate).ToArray();
        pipe.SetSteadyProfile(pressures, flows);
        Assert.That(pipe.IsFrozen, Is.False);
        Assert.Throws<InvalidOperationException>(() => pipe.GetMaxTimeStep());

        pipe.FreezeProperties();
        pipe.ClearProfile();
        Assert.That(pipe.IsFrozen, Is.False);
    }

    [TestCase(1.0)]
    [TestCase(0.6)]
    public void EquilibriumHorizontalWithFlow(double courant) =>
        AssertEquilibrium(Steady(Horizontal(10_000, 1000), 300, Oil, Wall).Pipe, courant);

    [Test]
    public void EquilibriumInclinedAtRest()
    {
        var geometry = new PipeGeometry(5000, Diameter, Roughness, 500,
            [new ElevationPoint(0, 0), new ElevationPoint(5000, 80)]);
        var (_, pipe) = Steady(geometry, 0, Oil, Wall);
        Assert.That(pipe.MassFlowRates, Is.All.EqualTo(0).Within(1e-10));
        AssertEquilibrium(pipe, 1.0);
    }

    [TestCase(1.0)]
    [TestCase(0.7)]
    public void EquilibriumUnevenSlopes(double courant)
    {
        var geometry = new PipeGeometry(10_000, Diameter, Roughness, 700,
        [
            new ElevationPoint(0, 0), new ElevationPoint(2300, 40), new ElevationPoint(5100, -25),
            new ElevationPoint(8000, 10), new ElevationPoint(10_000, 5)
        ]);
        AssertEquilibrium(Steady(geometry, 250, Oil, Wall).Pipe, courant);
    }

    [Test]
    public void EquilibriumWithReverseFlow()
    {
        var geometry = new PipeGeometry(8000, Diameter, Roughness, 1000,
            [new ElevationPoint(0, 0), new ElevationPoint(3000, 15), new ElevationPoint(8000, -20)]);
        var (_, pipe) = Steady(geometry, -200, Oil, Wall);
        Assert.That(pipe.MassFlowRates, Is.All.LessThan(0));
        AssertEquilibrium(pipe, 1.0);
    }

    [Test]
    public void EquilibriumSingleSegment()
    {
        var (_, pipe) = Steady(Horizontal(1000, 2000), 300, Oil, Wall);
        Assert.That(pipe.SegmentCount, Is.EqualTo(1));
        AssertEquilibrium(pipe, 1.0);
    }

    [Test]
    public void NegativePressureRejected()
    {
        // Uphill pipe: the outlet static pressure is low, so the rarefaction from closing the inlet
        // drives the upper points below zero while the inlet itself stays positive.
        var geometry = new PipeGeometry(10_000, Diameter, Roughness, 1000,
            [new ElevationPoint(0, 0), new ElevationPoint(10_000, 150)]);
        var (_, pipe) = Steady(geometry, 100, Oil, Wall, inletPressure: 15e5);
        pipe.FreezeProperties();
        var outletPressure = pipe.Pressures[^1];
        var dt = pipe.GetMaxTimeStep();

        for (var step = 0; step < 3 * pipe.SegmentCount; step++)
        {
            var pressures = pipe.Pressures.ToArray();
            var flows = pipe.MassFlowRates.ToArray();
            var inlet = pipe.InletFlow;
            WaveClosures closures;
            try
            {
                closures = pipe.PrepareStep(dt);
            }
            catch (InvalidOperationException)
            {
                Assert.That(step, Is.GreaterThan(0));
                Assert.That(pipe.Pressures, Is.EqualTo(pressures));
                Assert.That(pipe.MassFlowRates, Is.EqualTo(flows));
                Assert.That(pipe.InletFlow, Is.EqualTo(inlet));
                Assert.That(pipe.IsFrozen, Is.True);
                return;
            }

            var outletFlow = (closures.OutletInvariant - outletPressure) / closures.OutletResistance;
            pipe.CompleteStep(closures.InletInvariant, 0, outletPressure, outletFlow);
        }

        Assert.Fail("The rarefaction wave did not produce a non-positive pressure.");
    }

    [Test]
    public void CourantExceeded()
    {
        var (_, pipe) = Steady(Horizontal(10_000, 1000), 300, Oil, Wall);
        pipe.FreezeProperties();
        var pressures = pipe.Pressures.ToArray();
        var limit = pipe.GetMaxTimeStep();
        var u = 300 / (Density * Math.PI * Diameter * Diameter / 4);
        Assert.That(limit, Is.LessThan(1000 / 1100.0).And.GreaterThan(1000 / (1120 + u)));

        Assert.Throws<ArgumentOutOfRangeException>(() => pipe.PrepareStep(limit * (1 + 1e-9)));
        Assert.Throws<ArgumentOutOfRangeException>(() => pipe.PrepareStep(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => pipe.PrepareStep(double.NaN));
        Assert.That(pipe.Pressures, Is.EqualTo(pressures));
        Assert.DoesNotThrow(() => pipe.PrepareStep(limit));
    }

    [Test]
    public void CompleteStepUpdatesEnds()
    {
        var (_, pipe) = Steady(Horizontal(10_000, 1000), 300, Oil, Wall);
        pipe.FreezeProperties();
        var mixture = pipe.InletFlow.Mixture;
        var closures = pipe.PrepareStep(pipe.GetMaxTimeStep());
        Assert.That(closures.InletResistance, Is.GreaterThan(5000).And.LessThan(6000));

        pipe.CompleteStep(2e6, 310, 1.5e6, 290);

        Assert.That(pipe.Pressures[0], Is.EqualTo(2e6));
        Assert.That(pipe.MassFlowRates[0], Is.EqualTo(310));
        Assert.That(pipe.Pressures[^1], Is.EqualTo(1.5e6));
        Assert.That(pipe.MassFlowRates[^1], Is.EqualTo(290));
        Assert.That(pipe.InletFlow.Pressure, Is.EqualTo(2e6));
        Assert.That(pipe.InletFlow.MassFlowRate, Is.EqualTo(310));
        Assert.That(pipe.OutletFlow.Pressure, Is.EqualTo(1.5e6));
        Assert.That(pipe.OutletFlow.MassFlowRate, Is.EqualTo(290));
        Assert.That(pipe.InletFlow.Mixture, Is.SameAs(mixture));
        Assert.That(pipe.InletFlow.Temperature, Is.EqualTo(Temperature));
        Assert.Throws<InvalidOperationException>(() => pipe.CompleteStep(2e6, 310, 1.5e6, 290));
    }

    [Test]
    public void PressuresAndFlowsAreSnapshotsUnaffectedBySteps()
    {
        var (_, pipe) = Steady(Horizontal(10_000, 1000), 300, Oil, Wall);
        pipe.FreezeProperties();
        var pressures = pipe.Pressures;
        var flows = pipe.MassFlowRates;
        var pressuresBefore = pressures.ToArray();
        var flowsBefore = flows.ToArray();

        for (var step = 0; step < 3; step++)
        {
            pipe.PrepareStep(pipe.GetMaxTimeStep());
            pipe.CompleteStep(2e6, 310, 1.5e6, 290);
        }

        Assert.That(pipe.Pressures, Is.Not.EqualTo(pressuresBefore));
        Assert.That(pressures, Is.EqualTo(pressuresBefore));
        Assert.That(flows, Is.EqualTo(flowsBefore));
    }

    [Test]
    public void TooManySegmentsRejected()
    {
        var geometry = new PipeGeometry(1000, Diameter, Roughness, 1e-9,
            [new ElevationPoint(0, 0), new ElevationPoint(1000, 0)]);
        Assert.Throws<ArgumentException>(() => new PipeModel(1, geometry, PipeMode.Wave, Wall));
    }

    /// <summary>
    /// Runs 200 steps with both ends closed by their unchanged steady pressures through the end arcs
    /// G_in = (p_in − C⁻)/R and G_out = (C⁺ − p_out)/R and checks that the profile does not move.
    /// </summary>
    private static void AssertEquilibrium(PipeModel pipe, double courant)
    {
        pipe.FreezeProperties();
        var pressures = pipe.Pressures.ToArray();
        var flows = pipe.MassFlowRates.ToArray();
        var (inlet, outlet) = (pressures[0], pressures[^1]);
        var dt = courant * pipe.GetMaxTimeStep();
        var flowTolerance = 0.0;

        for (var step = 0; step < 200; step++)
        {
            var closures = pipe.PrepareStep(dt);
            flowTolerance = PressureTolerance / Math.Min(closures.InletResistance, closures.OutletResistance);
            pipe.CompleteStep(inlet, (inlet - closures.InletInvariant) / closures.InletResistance,
                outlet, (closures.OutletInvariant - outlet) / closures.OutletResistance);
        }

        for (var i = 0; i <= pipe.SegmentCount; i++)
        {
            Assert.That(pipe.Pressures[i], Is.EqualTo(pressures[i]).Within(PressureTolerance), $"p at point {i}");
            Assert.That(pipe.MassFlowRates[i], Is.EqualTo(flows[i]).Within(flowTolerance), $"G at point {i}");
        }
    }

    private static PipeGeometry Horizontal(double length, double segmentLength) =>
        new(length, Diameter, Roughness, segmentLength, [new ElevationPoint(0, 0), new ElevationPoint(length, 0)]);

    /// <summary>
    /// Pressure source at the inlet and a fixed mass flow at the outlet (withdrawal for positive
    /// <paramref name="massFlowRate"/>, injection for negative), solved with <see cref="Tight"/> tolerances.
    /// </summary>
    private static (Graph Graph, PipeModel Pipe) Steady(PipeGeometry geometry, double massFlowRate, OilPassport oil,
        PipeWall? wall, PipeMode mode = PipeMode.Wave, double inletPressure = 5e6)
    {
        var properties = new OilPropertiesModel([oil]);
        var mixture = new OilMixture([(oil, 1)]);
        var inlet = ProducerModel.FromPressure(1, inletPressure, mixture, Temperature);
        INodeModel outlet = massFlowRate >= 0
            ? ConsumerModel.FromMassFlowRate(2, massFlowRate)
            : ProducerModel.FromMassFlowRate(2, -massFlowRate, mixture, Temperature, inletPressure);
        var graph = new Graph();
        graph.AddNode(inlet);
        graph.AddNode(outlet);
        var pipe = new PipeModel(7, geometry, mode, wall);
        graph.AddArc(pipe, 1, 2);
        inlet.CalcFlow = inlet.Flow.Bind(properties);
        outlet.CalcFlow = new Flow(inletPressure, outlet.Flow.MassFlowRate, Temperature, mixture).Bind(properties);
        pipe.InletFlow = new Flow(inletPressure, 0, Temperature, mixture).Bind(properties);
        pipe.OutletFlow = pipe.InletFlow;

        new HydraulicSolver().Solve(graph, Tight);
        return (graph, pipe);
    }
}
