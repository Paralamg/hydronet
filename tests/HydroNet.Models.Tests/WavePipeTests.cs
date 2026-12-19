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
    private static readonly double Area = Math.PI * Diameter * Diameter / 4;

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
        var wavePipe = pipe.NewWave();
        Assert.Throws<InvalidOperationException>(wavePipe.FreezeProperties);
        Assert.That(wavePipe.IsFrozen, Is.False);
    }

    [Test]
    public void FreezeRequiresProfile()
    {
        var pipe = new PipeModel(7, Horizontal(1000, 100), PipeMode.Wave, Wall);
        var wavePipe = pipe.NewWave();
        Assert.That(wavePipe.IsWave, Is.True);
        Assert.Throws<InvalidOperationException>(wavePipe.FreezeProperties);
        Assert.Throws<InvalidOperationException>(() => wavePipe.GetMaxTimeStep());
        Assert.Throws<InvalidOperationException>(() => wavePipe.PrepareStep(0.01));

        var (_, steady) = Steady(Horizontal(1000, 100), 50, Oil, Wall, PipeMode.QuasiSteady);
        Assert.That(steady.CreateCalculation(CalculationKind.Wave), Is.Not.InstanceOf<IWaveArc>());
    }

    [Test]
    public void FreezeAndUnfreeze()
    {
        var (_, pipe) = Steady(Horizontal(1000, 100), 50, Oil, Wall);
        var wavePipe = pipe.NewWave();
        wavePipe.FreezeProperties();
        Assert.That(wavePipe.IsFrozen, Is.True);
        Assert.That(pipe.HasProfile, Is.True);
        wavePipe.FreezeProperties();
        Assert.That(wavePipe.IsFrozen, Is.True);

        var pressures = pipe.Pressures.ToArray();
        var flows = Enumerable.Range(0, pipe.SegmentCount).Select(pipe.GetSegmentMassFlowRate).ToArray();
        pipe.SetSteadyProfile(pressures, flows);
        Assert.That(wavePipe.IsFrozen, Is.False);
        Assert.Throws<InvalidOperationException>(() => wavePipe.GetMaxTimeStep());

        wavePipe.FreezeProperties();
        pipe.ClearProfile();
        Assert.That(wavePipe.IsFrozen, Is.False);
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
        var wavePipe = pipe.NewWave();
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
        var wavePipe = pipe.NewWave();
        Assert.That(pipe.MassFlowRates, Is.All.LessThan(0));
        AssertEquilibrium(pipe, 1.0);
    }

    [Test]
    public void EquilibriumSingleSegment()
    {
        var (_, pipe) = Steady(Horizontal(1000, 2000), 300, Oil, Wall);
        var wavePipe = pipe.NewWave();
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
        var wavePipe = pipe.NewWave();
        wavePipe.FreezeProperties();
        var outletPressure = pipe.Pressures[^1];
        var dt = wavePipe.GetMaxTimeStep();

        for (var step = 0; step < 3 * pipe.SegmentCount; step++)
        {
            var pressures = pipe.Pressures.ToArray();
            var flows = pipe.MassFlowRates.ToArray();
            var inlet = pipe.InletFlow;
            WaveClosures closures;
            try
            {
                closures = wavePipe.PrepareStep(dt);
            }
            catch (InvalidOperationException)
            {
                Assert.That(step, Is.GreaterThan(0));
                Assert.That(pipe.Pressures, Is.EqualTo(pressures));
                Assert.That(pipe.MassFlowRates, Is.EqualTo(flows));
                Assert.That(pipe.InletFlow, Is.EqualTo(inlet));
                Assert.That(wavePipe.IsFrozen, Is.True);
                return;
            }

            var outletFlow = (closures.OutletInvariant - outletPressure) / closures.OutletResistance;
            wavePipe.CompleteStep(closures.InletInvariant, 0, outletPressure, outletFlow);
        }

        Assert.Fail("The rarefaction wave did not produce a non-positive pressure.");
    }

    [Test]
    public void CourantExceeded()
    {
        var (_, pipe) = Steady(Horizontal(10_000, 1000), 300, Oil, Wall);
        var wavePipe = pipe.NewWave();
        wavePipe.FreezeProperties();
        var pressures = pipe.Pressures.ToArray();
        var limit = wavePipe.GetMaxTimeStep();
        var u = 300 / (Density * Math.PI * Diameter * Diameter / 4);
        Assert.That(limit, Is.LessThan(1000 / 1100.0).And.GreaterThan(1000 / (1120 + u)));

        Assert.Throws<ArgumentOutOfRangeException>(() => wavePipe.PrepareStep(limit * (1 + 1e-9)));
        Assert.Throws<ArgumentOutOfRangeException>(() => wavePipe.PrepareStep(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => wavePipe.PrepareStep(double.NaN));
        Assert.That(pipe.Pressures, Is.EqualTo(pressures));
        Assert.DoesNotThrow(() => wavePipe.PrepareStep(limit));
    }

    [TestCase(0.5)] // Re ≈ 150, laminar branch of λ(Re)
    [TestCase(10.0)] // Re ≈ 3000, transition branch
    public void EquilibriumLaminarAndTransition(double massFlowRate) =>
        AssertEquilibrium(Steady(Horizontal(10_000, 1000), massFlowRate, Oil, Wall).Pipe, 1.0);

    [Test]
    public void ClosureResistanceMatchesFrictionSlope()
    {
        const double segmentLength = 1000, epsilon = 1e-3;
        var (_, pipe) = Steady(Horizontal(10_000, segmentLength), 300, Oil, Wall);
        var wavePipe = pipe.NewWave();
        wavePipe.FreezeProperties();
        var dt = wavePipe.GetMaxTimeStep();
        var full = wavePipe.PrepareStep(dt);
        var half = wavePipe.PrepareStep(dt / 2);
        var last = pipe.SegmentCount;

        // R = (c/S)·(1 − ½Δt·s′) is linear in Δt, so c/S = 2·R(Δt/2) − R(Δt).
        Check(full.InletResistance, half.InletResistance, 0, pipe.MassFlowRates[0]);
        Check(full.OutletResistance, half.OutletResistance, last - 1, pipe.MassFlowRates[last]);

        void Check(double resistance, double halfResistance, int segment, double flow)
        {
            var wave = 2 * halfResistance - resistance;
            var (p0, p1) = (pipe.Pressures[segment], pipe.Pressures[segment + 1]);
            var slope = (pipe.SolveSegment(segment, p0, p1, flow + epsilon).Factor -
                         pipe.SolveSegment(segment, p0, p1, flow - epsilon).Factor) / (2 * epsilon);
            var source = Area / segmentLength * slope;
            Assert.That(resistance, Is.GreaterThan(wave), $"friction raises the resistance of segment {segment}");
            Assert.That(resistance, Is.EqualTo(wave * (1 - 0.5 * dt * source)).Within(1e-6).Percent,
                $"segment {segment}");
        }
    }

    [Test]
    public void TrapezoidFrictionErrorFallsAtSecondOrderOnCoarseGrids()
    {
        // Smooth outlet closure 300 → 0 kg/s over 5 s on a 5 km pipe; outlet pressure at 10 s against 640 segments.
        // The Courant limit includes |u|, so c·Δt/Δx < 1 and the foot interpolation adds a first-order error that
        // dominates below ≈ 125 m regardless of the friction scheme (stage 4.1, part 7, § 7.7). Measured errors on 10,
        // 20, 40 and 80 segments: 8509, 3377, 528 and 252 Pa. Single halvings are noisy (2.5, 6.4, then 2.1 at the
        // interpolation floor), so the check spans two halvings on the friction-dominated grids: 16.1 against 16 for
        // second order and 4 for first.
        var reference = OutletPressureAfterClosure(640, 10, 5);
        var errors = new[] { 10, 20, 40, 80 }.Select(n => Math.Abs(OutletPressureAfterClosure(n, 10, 5) - reference))
            .ToArray();
        TestContext.Out.WriteLine($"errors, Pa: {string.Join(", ", errors)}");

        Assert.That(errors[0] / errors[2], Is.GreaterThanOrEqualTo(12));
        Assert.That(errors[3], Is.LessThan(errors[2]), "the error keeps falling below 125 m");
    }

    [Test]
    public void InstantClosureWithReversalStaysBounded()
    {
        const double length = 5000;
        var (_, pipe) = Steady(Horizontal(length, 125), 300, Oil, Wall);
        var wavePipe = pipe.NewWave();
        wavePipe.FreezeProperties();
        var dt = wavePipe.GetMaxTimeStep();
        var wave = 2 * wavePipe.PrepareStep(dt / 2).OutletResistance - wavePipe.PrepareStep(dt).OutletResistance;
        var joukowsky = wave * 300;
        var (inlet, initialOutlet) = (pipe.Pressures[0], pipe.Pressures[^1]);
        var steps = (int)Math.Ceiling(6 * pipe.SegmentCount * 1.001);
        var (peak, reversed) = (initialOutlet, false);

        for (var step = 0; step < steps; step++)
        {
            var closures = wavePipe.PrepareStep(dt);
            var outlet = closures.OutletInvariant;
            wavePipe.CompleteStep(inlet, (inlet - closures.InletInvariant) / closures.InletResistance, outlet, 0);
            peak = Math.Max(peak, outlet);
            reversed |= pipe.MassFlowRates[0] < 0;
            Assert.That(pipe.Pressures, Is.All.Matches<double>(double.IsFinite), $"step {step}");
            Assert.That(pipe.MassFlowRates, Is.All.Matches<double>(double.IsFinite), $"step {step}");
        }

        Assert.That(reversed, Is.True, "the reflected wave reverses the inlet flow");
        Assert.That(peak - initialOutlet, Is.GreaterThan(0.9 * joukowsky).And.LessThanOrEqualTo(1.2 * joukowsky));
    }

    /// <summary>
    /// Horizontal 5 km pipe of <paramref name="segments"/> segments: inlet held at its steady pressure, outlet flow
    /// 300·(1 − σ(t/<paramref name="closure"/>)) with σ(s) = s²(3 − 2s); outlet pressure at <paramref name="time"/>,
    /// linear between the two layers around it.
    /// </summary>
    private static double OutletPressureAfterClosure(int segments, double time, double closure)
    {
        const double length = 5000;
        var (_, pipe) = Steady(Horizontal(length, length / segments), 300, Oil, Wall);
        var wavePipe = pipe.NewWave();
        wavePipe.FreezeProperties();
        var dt = wavePipe.GetMaxTimeStep();
        var inlet = pipe.Pressures[0];
        var (t, previous) = (0.0, pipe.Pressures[^1]);
        while (true)
        {
            var s = Math.Clamp((t + dt) / closure, 0, 1);
            var flow = 300 * (1 - s * s * (3 - 2 * s));
            var closures = wavePipe.PrepareStep(dt);
            var outlet = closures.OutletInvariant - closures.OutletResistance * flow;
            wavePipe.CompleteStep(inlet, (inlet - closures.InletInvariant) / closures.InletResistance, outlet, flow);
            if (t + dt >= time)
                return previous + (outlet - previous) * (time - t) / dt;
            (t, previous) = (t + dt, outlet);
        }
    }

    [Test]
    public void CompleteStepUpdatesEnds()
    {
        var (_, pipe) = Steady(Horizontal(10_000, 1000), 300, Oil, Wall);
        var wavePipe = pipe.NewWave();
        wavePipe.FreezeProperties();
        var mixture = pipe.InletFlow.Mixture;
        var closures = wavePipe.PrepareStep(wavePipe.GetMaxTimeStep());
        Assert.That(closures.InletResistance, Is.GreaterThan(5000).And.LessThan(6000));

        wavePipe.CompleteStep(2e6, 310, 1.5e6, 290);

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
        Assert.Throws<InvalidOperationException>(() => wavePipe.CompleteStep(2e6, 310, 1.5e6, 290));
    }

    [Test]
    public void PressuresAndFlowsAreSnapshotsUnaffectedBySteps()
    {
        var (_, pipe) = Steady(Horizontal(10_000, 1000), 300, Oil, Wall);
        var wavePipe = pipe.NewWave();
        wavePipe.FreezeProperties();
        var pressures = pipe.Pressures;
        var flows = pipe.MassFlowRates;
        var pressuresBefore = pressures.ToArray();
        var flowsBefore = flows.ToArray();

        for (var step = 0; step < 3; step++)
        {
            wavePipe.PrepareStep(wavePipe.GetMaxTimeStep());
            wavePipe.CompleteStep(2e6, 310, 1.5e6, 290);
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
        var wavePipe = pipe.NewWave();
        wavePipe.FreezeProperties();
        var pressures = pipe.Pressures.ToArray();
        var flows = pipe.MassFlowRates.ToArray();
        var (inlet, outlet) = (pressures[0], pressures[^1]);
        var dt = courant * wavePipe.GetMaxTimeStep();
        var flowTolerance = 0.0;

        for (var step = 0; step < 200; step++)
        {
            var closures = wavePipe.PrepareStep(dt);
            flowTolerance = PressureTolerance / Math.Min(closures.InletResistance, closures.OutletResistance);
            wavePipe.CompleteStep(inlet, (inlet - closures.InletInvariant) / closures.InletResistance,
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
