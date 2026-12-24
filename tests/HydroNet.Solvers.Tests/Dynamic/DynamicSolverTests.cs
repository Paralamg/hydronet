using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Waves;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests.Dynamic;

public class DynamicSolverTests
{
    internal const double Diameter = 0.5, Roughness = 1e-4, Viscosity = 1e-5, Density = 850, BulkModulus = 1.5e9;
    internal const double ReferencePressure = 101325, Temperature = 300, Pin = 5e6;
    internal static readonly double Area = Math.PI * Diameter * Diameter / 4;
    internal static readonly PipeWall Wall = new(0.008, 2e11, 0.28);
    internal static readonly OilPassport Oil = new(1, 1, Density, ReferencePressure, BulkModulus,
        new ViscosityData.Constant(Viscosity), 2000, 260, 100);
    internal static readonly OilPropertiesModel Properties = new([Oil]);
    internal static readonly OilMixture Mix = new([(Oil, 1)]);

    // Steady states are solved to 1e-6 Pa and every step to the same accuracy.
    internal static readonly HydraulicOptions Tight = new()
    {
        PressureAccuracy = 1e-6, FlowRateAccuracy = 1e-12, RelativeAccuracy = 0, MaxIterations = 100
    };

    [Test]
    public void EquilibriumNetworkWithPump()
    {
        var line = PumpLine(300);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(line.Graph);
        var before = Values(line.Graph);
        var dt = solver.TimeStep;

        for (var step = 0; step < 200; step++)
            solver.Step(dt, Tight);

        Assert.That(solver.Time, Is.EqualTo(200 * dt).Within(1e-9).Percent);
        var after = Values(line.Graph);
        // Relative 1e-9 of the absolute pressure scale (5e-3 Pa) and of the flow (3e-7 kg/s).
        for (var i = 0; i < before.Pressures.Length; i++)
            Assert.That(after.Pressures[i], Is.EqualTo(before.Pressures[i]).Within(1e-9 * Pin), $"pressure {i}");
        for (var i = 0; i < before.Flows.Length; i++)
            Assert.That(after.Flows[i], Is.EqualTo(before.Flows[i]).Within(1e-9 * 300), $"flow {i}");
        Assert.That(line.Pump.InletFlow.MassFlowRate, Is.EqualTo(300).Within(1e-9 * 300));
    }

    [Test]
    public void JoukowskySurge()
    {
        const double g0 = 10, segment = 1000;
        var (graph, pipe, outlet) = JoukowskyLine(g0, segment);
        var p0 = pipe.Pressures[^1];
        var c = WaveSpeed(p0);
        var surge = c / Area * g0;
        Assert.That(pipe.Pressures[0] - pipe.Pressures[^1], Is.LessThan(1e-9 * surge), "frictional drop");

        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        var dt = solver.TimeStep;
        // Δx = cΔt up to the drift velocity |u|/c ≈ 5e-5 that the Courant limit keeps.
        Assert.That(dt * c / segment, Is.LessThanOrEqualTo(1).And.GreaterThan(1 - 1e-4));

        var n = pipe.SegmentCount;
        var history = Run(solver, pipe, outlet, dt, 4 * n);
        // Each step the CFL defect δ = 1 − cΔt/Δx leaves a share δ of a jump behind the front; over 4N steps
        // and jumps of up to 2Δp (2G0) this bounds the smearing of plateaus.
        var smear = Math.Max(2 * 4 * n * (1 - dt * c / segment), 1e-12);
        TestContext.Out.WriteLine($"Joukowsky: CFL defect {1 - dt * c / segment:E3}, plateau tolerance {smear:E3}");

        var amplitude = history[1].Pressures[n] - p0;
        TestContext.Out.WriteLine($"Joukowsky: Δp = {amplitude:G10} Pa, (c/S)G0 = {surge:G10} Pa, dt = {dt:G10} s");
        Assert.That(amplitude, Is.EqualTo(surge).Within(1e-9 * surge));

        // The outlet flow switches on the first new layer t = Δt, so the front reaches the point at
        // distance d = jΔx from the outlet at Δt + d/c, i.e. after j + 1 steps (Δx = cΔt up to the CFL defect).
        for (var j = 1; j < n; j++)
        {
            var arrival = FirstStepAbove(history, n - j, p0 + surge / 2);
            TestContext.Out.WriteLine($"front at d = {j * segment} m: t − Δt = {(arrival - 1) * dt:G6} s, d/c = {j * segment / c:G6} s");
            Assert.That(arrival, Is.EqualTo(j + 1), $"arrival at distance {j * segment} m");
            Assert.That(history[arrival].Pressures[n - j] - p0, Is.EqualTo(surge).Within(smear * surge));
        }

        // The inlet holds its pressure: the wave reflects with the opposite sign and reverses the flow;
        // the reflection returns to the outlet 2L/c after the closure.
        for (var step = n + 1; step <= 3 * n; step++)
            Assert.That(history[step].Flows[0], Is.EqualTo(-g0).Within(smear * g0), $"inlet flow at step {step}");
        for (var step = 1; step <= 2 * n; step++)
            Assert.That(history[step].Pressures[n] - p0, Is.EqualTo(surge).Within(smear * surge), $"outlet at step {step}");
        var reflected = Enumerable.Range(2 * n + 1, 2 * n).Max(step => Math.Abs(history[step].Pressures[n] - p0 + surge));
        TestContext.Out.WriteLine($"reflected plateau at the outlet: max |Δp + (c/S)G0| = {reflected:G4} Pa");
        for (var step = 2 * n + 1; step <= 4 * n; step++)
            Assert.That(history[step].Pressures[n] - p0, Is.EqualTo(-surge).Within(smear * surge), $"outlet at step {step}");
        Assert.That(solver.Time, Is.EqualTo(4 * n * dt).Within(1e-9).Percent);
    }

    [Test]
    public void JoukowskyOnRefinedWaveGrid()
    {
        // The wave grid is half the geometry segment: the cells are cΔt, so the step keeps Cr = 1 on its own grid.
        const double g0 = 10, segment = 500, courant = 0.5;
        var (graph, pipe, outlet) = JoukowskyLine(g0, segment);
        var p0 = pipe.Pressures[^1];
        var c = WaveSpeed(p0);
        var surge = c / Area * g0;
        var solver = new DynamicSolver(new HydraulicSolver());
        var dt = courant * segment / c;
        solver.InitializeWithTimeStep(graph, dt);

        var n = pipe.ProfileCoordinates.Count - 1;
        var cell = pipe.ProfileCoordinates[1];
        Assert.That(n * cell, Is.EqualTo(10_000).Within(1e-6), "the refined wave grid is commensurate");
        var travel = n * cell / c;
        var steps = (int)Math.Ceiling(2 * travel / dt);
        var history = Run(solver, pipe, outlet, dt, steps);

        // The invariant p + (c/S)·G is uniform behind the front, so the plateau is exact until the inlet
        // reflection arrives after L/c.
        for (var step = 1; step * dt <= travel * (1 + 1e-12); step++)
            Assert.That(history[step].Pressures[n] - p0, Is.EqualTo(surge).Within(1e-9 * surge), $"plateau at step {step}");
        TestContext.Out.WriteLine($"refined plateau: Δp = {history[1].Pressures[n] - p0:G10} Pa, (c/S)G0 = {surge:G10} Pa");

        // With Cr = 1 the front moves one cell per step, so the half-amplitude crossing is within one step of d/c.
        for (var j = 1; j <= 3 * n / 4; j++)
        {
            var arrival = FirstStepAbove(history, n - j, p0 + surge / 2) * dt;
            var expected = j * cell / c;
            TestContext.Out.WriteLine($"refined front at d = {j * cell} m: t = {arrival:G6} s, d/c = {expected:G6} s");
            Assert.That(arrival, Is.EqualTo(expected).Within(dt * (1 + 1e-9)), $"arrival at distance {j * cell} m");
        }
    }

    [Test]
    public void GridsKeepCellsWithinMaxSegmentLength()
    {
        var line = PumpLine(300);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(line.Graph, new WaveOptions { MaxSegmentLength = 125 });
        var grid = solver.Grids.Single();
        Assert.Multiple(() =>
        {
            Assert.That(grid.ArcId, Is.EqualTo(line.Pipe.Id));
            Assert.That(solver.TimeStep, Is.EqualTo(1.0 / 9), "c ≈ 1100 m/s and 125 m give k = 9");
            Assert.That(grid.SegmentLength, Is.EqualTo(grid.WaveSpeed * solver.TimeStep));
            Assert.That(grid.SegmentLength, Is.LessThanOrEqualTo(125));
            Assert.That(grid.CharacteristicSegments * grid.SegmentLength + grid.RemainderLength,
                Is.EqualTo(10_000).Within(1e-6));
            Assert.That(line.Pipe.ProfileCoordinates[^1], Is.EqualTo(10_000));
        });
    }

    [TestCase(1.0)]
    [TestCase(10.0)]
    [TestCase(7.0)]
    public void StepAdvancesExactlyUserStep(double userStep)
    {
        var line = PumpLine(300);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(line.Graph, new WaveOptions { MaxSegmentLength = 500 }, time: 3);
        solver.Step(userStep, Tight);
        Assert.That(solver.Time, Is.EqualTo(3 + userStep));
    }

    [Test]
    public void StepDefaultsToOneSecond()
    {
        var line = PumpLine(300);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(line.Graph, new WaveOptions { MaxSegmentLength = 500 });
        solver.Step();
        Assert.That(solver.Time, Is.EqualTo(1));
    }

    [Test]
    public void StepAcceptsFloatingMultiple()
    {
        var line = PumpLine(300);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(line.Graph, new WaveOptions { MaxSegmentLength = 111 });
        Assert.That(solver.TimeStep, Is.EqualTo(0.1));
        var accumulated = 0.0;
        for (var i = 0; i < 7; i++)
            accumulated += 0.1;
        Assert.DoesNotThrow(() => solver.Step(accumulated, Tight));
    }

    [Test]
    public void StepRejectsNonMultiple()
    {
        var line = PumpLine(300);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(line.Graph, new WaveOptions { MaxSegmentLength = 125 });
        var before = Bits(line.Graph, solver);
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => solver.Step(0.3, Tight))!;
        Assert.That(error.Message, Does.Contain(solver.TimeStep.ToString()));
        Assert.That(Bits(line.Graph, solver), Is.EqualTo(before));
    }

    // More inner steps than an int holds would saturate the count and advance Time by more than was computed.
    [Test]
    public void StepRejectsInnerStepCountBeyondIntegerRange()
    {
        var line = PumpLine(300);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(line.Graph, new WaveOptions { MaxSegmentLength = 125 });
        var before = Bits(line.Graph, solver);
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.Step(1e12, Tight));
        Assert.That(Bits(line.Graph, solver), Is.EqualTo(before));
    }

    [Test]
    public void NetworkWithoutWavePipesStepsAnyTime()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 100));
        graph.AddArc(new PipeModel(7, Horizontal(1000, 100)), 1, 2);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(graph, new WaveOptions { MaxSegmentLength = 100 });
        Assert.That(solver.Grids, Is.Empty);
        solver.Step(0.37, Tight);
        Assert.That(solver.Time, Is.EqualTo(0.37));
    }

    [TestCase(0.0)]
    [TestCase(-5.0)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    public void InvalidMaxSegmentLengthRejected(double maxSegmentLength)
    {
        var line = PumpLine(300);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(line.Graph, new WaveOptions { MaxSegmentLength = 500 });
        var before = Bits(line.Graph, solver);
        Assert.Throws<ArgumentException>(() =>
            solver.Initialize(line.Graph, new WaveOptions { MaxSegmentLength = maxSegmentLength }));
        Assert.That(Bits(line.Graph, solver), Is.EqualTo(before));
        Assert.Throws<InvalidOperationException>(() => solver.Step());
    }

    [Test]
    public void InvalidReinitializationTimeDisablesPreviousNetwork()
    {
        var line = PumpLine(300);
        var solver = new DynamicSolver(new HydraulicSolver());
        var options = new WaveOptions { MaxSegmentLength = 500 };
        solver.Initialize(line.Graph, options);
        Assert.Throws<ArgumentException>(() => solver.Initialize(line.Graph, options, double.NaN));
        Assert.Throws<InvalidOperationException>(() => solver.Step());
        solver.Initialize(line.Graph, options);
        Assert.DoesNotThrow(() => solver.Step());
    }

    /// <summary>
    /// Producer — wave pipe 10 km with a remainder — short wave pipe 150 m (one box segment) — pump — consumer.
    /// Δx_max = 1000 m gives Δt = 0.5 s and cells of about 550 m.
    /// </summary>
    private static (Graph Graph, PipeModel Long, PipeModel Short, ConsumerModel Consumer) MixedWaveLine()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        graph.AddNode(ConsumerModel.FromMassFlowRate(3, 0));
        var consumer = ConsumerModel.FromMassFlowRate(4, 300);
        graph.AddNode(consumer);
        var longPipe = WavePipe(10, new PipeGeometry(10_000, Diameter, Roughness, 1000,
            [new ElevationPoint(0, 0), new ElevationPoint(4000, 30), new ElevationPoint(10_000, 10)]));
        var shortPipe = WavePipe(11, Horizontal(150, 50));
        graph.AddArc(longPipe, 1, 2);
        graph.AddArc(shortPipe, 2, 3);
        graph.AddArc(new PumpModel(20, [200.0, -0.01, -2e-5]), 3, 4);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        return (graph, longPipe, shortPipe, consumer);
    }

    private static readonly WaveOptions MixedOptions = new() { MaxSegmentLength = 1000, Hydraulic = Tight };

    [Test]
    public void InitialStateIsSchemeEquilibrium()
    {
        var (graph, longPipe, shortPipe, _) = MixedWaveLine();
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(graph, MixedOptions);
        Assert.That(solver.Grids.Single(g => g.ArcId == longPipe.Id).RemainderLength, Is.GreaterThan(0));
        Assert.That(solver.Grids.Single(g => g.ArcId == shortPipe.Id).CharacteristicSegments, Is.Zero);
        var before = Values(graph);

        for (var step = 0; step < 100; step++)
            solver.Step(1, Tight);

        var after = Values(graph);
        for (var i = 0; i < before.Pressures.Length; i++)
            Assert.That(after.Pressures[i], Is.EqualTo(before.Pressures[i]).Within(1e-6), $"pressure {i}");
        for (var i = 0; i < before.Flows.Length; i++)
            Assert.That(after.Flows[i], Is.EqualTo(before.Flows[i]).Within(1e-9), $"flow {i}");
    }

    [Test]
    public void FailedEquilibriumLeavesDescriptionsUnchanged()
    {
        var (graph, longPipe, shortPipe, consumer) = MixedWaveLine();
        var pressures = longPipe.Pressures.ToArray();
        var inlet = longPipe.InletFlow;
        var solver = new DynamicSolver(new HydraulicSolver());

        // The demand changes after the steady solve: one Newton iteration cannot reach the new equilibrium.
        consumer.SetBoundary(390);
        Assert.Throws<InvalidOperationException>(() => solver.Initialize(graph,
            MixedOptions with { Hydraulic = new HydraulicOptions { PressureAccuracy = 1e-6, FlowRateAccuracy = 1e-12, RelativeAccuracy = 0, MaxIterations = 1 } }));

        Assert.Multiple(() =>
        {
            Assert.That(longPipe.HasWaveProfile, Is.False);
            Assert.That(shortPipe.HasWaveProfile, Is.False);
            Assert.That(longPipe.Pressures, Is.EqualTo(pressures));
            Assert.That(longPipe.InletFlow.Pressure, Is.EqualTo(inlet.Pressure));
            Assert.That(longPipe.InletFlow.MassFlowRate, Is.EqualTo(inlet.MassFlowRate));
            Assert.Throws<InvalidOperationException>(() => solver.Step());
        });
    }

    [Test]
    public void ReinitializeWithSameOptionsCopiesProfile()
    {
        var (graph, longPipe, _, consumer) = MixedWaveLine();
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(graph, MixedOptions);
        consumer.SetBoundary(390);
        for (var step = 0; step < 5; step++)
            solver.Step(1, Tight);
        var coordinates = longPipe.ProfileCoordinates.ToArray();
        var pressures = longPipe.Pressures.ToArray();
        var flows = longPipe.MassFlowRates.ToArray();

        solver.Initialize(graph, MixedOptions, solver.Time);

        Assert.That(longPipe.ProfileCoordinates, Is.EqualTo(coordinates));
        Assert.That(longPipe.Pressures, Is.EqualTo(pressures));
        Assert.That(longPipe.MassFlowRates, Is.EqualTo(flows));
    }

    // A new grid is a one-time linear interpolation of the accepted profile; it is not conservative. The pipe mass
    // ∫ρS dx moves by S·Δ∫p dx/c²: 3e-8 of it at equilibrium (the kinks of the old piecewise-linear profile) and
    // 8e-7 across a transient front one cell wide after the 300 → 390 kg/s demand step (measured).
    [Test]
    public void ReinitializeWithNewMaxSegmentLengthInterpolates()
    {
        var (graph, longPipe, _, consumer) = MixedWaveLine();
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(graph, MixedOptions with { MaxSegmentLength = 500 });
        for (var step = 0; step < 5; step++)
            solver.Step(1, Tight);
        var grid = solver.Grids.Single(g => g.ArcId == longPipe.Id);
        var mass = PipeMass(longPipe);

        solver.Initialize(graph, MixedOptions with { MaxSegmentLength = 250 }, solver.Time);

        var refined = solver.Grids.Single(g => g.ArcId == longPipe.Id);
        Assert.That(refined.SegmentLength, Is.LessThan(grid.SegmentLength));
        Assert.That(longPipe.ProfileCoordinates, Has.Count.EqualTo(refined.CharacteristicSegments + 2));
        TestContext.Out.WriteLine($"equilibrium: mass change {(PipeMass(longPipe) - mass) / mass:E3}");
        Assert.That(PipeMass(longPipe), Is.EqualTo(mass).Within(1e-6 * mass), "equilibrium profile");

        consumer.SetBoundary(390);
        for (var step = 0; step < 5; step++)
            solver.Step(1, Tight);
        mass = PipeMass(longPipe);
        solver.Initialize(graph, MixedOptions with { MaxSegmentLength = 500 }, solver.Time);
        TestContext.Out.WriteLine($"transient: mass change {(PipeMass(longPipe) - mass) / mass:E3}");
        Assert.That(PipeMass(longPipe), Is.EqualTo(mass).Within(2e-6 * mass), "transient front");
    }

    [Test]
    public void InitializeAfterSteadySolveFindsEquilibriumAgain()
    {
        var (graph, longPipe, _, consumer) = MixedWaveLine();
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(graph, MixedOptions);
        consumer.SetBoundary(390);
        for (var step = 0; step < 5; step++)
            solver.Step(1, Tight);
        new HydraulicSolver().Solve(graph, Tight);
        Assert.That(longPipe.HasWaveProfile, Is.False);

        solver.Initialize(graph, MixedOptions, solver.Time);
        var before = Values(graph);
        for (var step = 0; step < 20; step++)
            solver.Step(1, Tight);

        var after = Values(graph);
        for (var i = 0; i < before.Pressures.Length; i++)
            Assert.That(after.Pressures[i], Is.EqualTo(before.Pressures[i]).Within(1e-6), $"pressure {i}");
        for (var i = 0; i < before.Flows.Length; i++)
            Assert.That(after.Flows[i], Is.EqualTo(before.Flows[i]).Within(1e-9), $"flow {i}");
    }

    /// <summary>Pipe mass ∫ρ(p)·S dx over the profile, trapezoid, kg.</summary>
    private static double PipeMass(PipeModel pipe)
    {
        var x = pipe.ProfileCoordinates;
        var rho = pipe.Pressures.Select(p => Properties.CreateState(Mix, p, Temperature).Density).ToArray();
        var sum = 0.0;
        for (var i = 1; i < x.Count; i++)
            sum += 0.5 * (rho[i - 1] + rho[i]) * (x[i] - x[i - 1]);
        return Area * sum;
    }

    [Test]
    public void DisabledBatchTrackingKeepsHydraulicsAndSkipsSupplyChanges()
    {
        var (graph, pipe, outlet) = JoukowskyLine(10, 1000);
        var (reference, _, referenceOutlet) = JoukowskyLine(10, 1000);
        var solver = new DynamicSolver(new HydraulicSolver());
        var clean = new DynamicSolver(new HydraulicSolver());
        var options = new WaveOptions { MaxSegmentLength = 500 };
        clean.Initialize(reference, options);
        solver.Initialize(graph, options with { EnableBatchTracking = false });
        Assert.That(clean.GetBatchProfile(pipe.Id).Batches, Has.Count.EqualTo(1));
        Assert.Throws<InvalidOperationException>(() => solver.GetBatchProfile(pipe.Id));
        ((ProducerModel)graph.Nodes[0].Model!).SetSupply(Mix, Temperature + 10);
        outlet.SetBoundary(0);
        referenceOutlet.SetBoundary(0);
        for (int i = 0; i < 10; i++)
        {
            solver.Step(1);
            clean.Step(1);
            Assert.That(Bits(graph, solver), Is.EqualTo(Bits(reference, clean)));
            Assert.That(pipe.InletFlow.Temperature, Is.EqualTo(Temperature));
        }
    }

    [Test]
    public void DisabledBatchTrackingCanBeChangedOnReinitialization()
    {
        var (graph, pipe, _) = JoukowskyLine(10, 1000);
        var solver = new DynamicSolver(new HydraulicSolver());
        var options = new WaveOptions { MaxSegmentLength = 500 };
        var fill = new WaveFill(WaveFillUnit.LengthFraction,
            [new(new(Mix, Temperature), 0.5), new(new(Mix, Temperature + 5), 0.5)]);
        solver.Initialize(graph, options with { InitialBatches = new Dictionary<long, WaveFill> { [pipe.Id] = fill } });
        Assert.That(solver.GetBatchProfile(pipe.Id).Batches, Has.Count.EqualTo(2));

        solver.Initialize(graph, options with { EnableBatchTracking = false });
        solver.Step(1);
        Assert.Throws<InvalidOperationException>(() => solver.GetBatchProfile(pipe.Id));

        solver.Initialize(graph, options, solver.Time);
        Assert.That(solver.GetBatchProfile(pipe.Id).Batches, Has.Count.EqualTo(1));
        solver.Step(1);
        Assert.That(solver.Time, Is.EqualTo(2));
    }

    [Test]
    public void DisabledBatchTrackingRejectsInitialFill()
    {
        var (graph, pipe, _) = JoukowskyLine(10, 1000);
        var solver = new DynamicSolver(new HydraulicSolver());
        var fill = new WaveFill(WaveFillUnit.LengthFraction, [new(new(Mix, Temperature), 1)]);
        Assert.Throws<ArgumentException>(() => solver.Initialize(graph, new WaveOptions
        {
            MaxSegmentLength = 500, EnableBatchTracking = false,
            InitialBatches = new Dictionary<long, WaveFill> { [pipe.Id] = fill }
        }));
        Assert.That(pipe.HasWaveProfile, Is.False);
    }

    [TestCase(1, true)]
    [TestCase(3, true)]
    [TestCase(3, false)]
    public void WaveSpeedFailureRollsBackUserStep(int steps, bool tracking)
    {
        var (graph, pipe, outlet) = JoukowskyLine(10, 1000);
        var (reference, _, referenceOutlet) = JoukowskyLine(10, 1000);
        var properties = new FallibleProperties();
        pipe.InletFlow = pipe.InletFlow.Bind(properties);
        pipe.OutletFlow = pipe.OutletFlow.Bind(properties);
        var solver = new DynamicSolver(new HydraulicSolver());
        var clean = new DynamicSolver(new HydraulicSolver());
        var options = new WaveOptions { MaxSegmentLength = 500, WaveSpeedTolerance = 0, EnableBatchTracking = tracking };
        solver.Initialize(graph, options);
        clean.Initialize(reference, options);
        outlet.SetBoundary(0);
        referenceOutlet.SetBoundary(0);
        solver.Step(solver.TimeStep);
        clean.Step(clean.TimeStep);
        var before = Bits(graph, solver);
        var warnings = solver.WaveSpeedWarnings.ToArray();
        Assert.That(warnings, Is.Not.Empty);
        var dt = steps * solver.TimeStep;

        properties.Fail = true;
        Assert.Throws<ArithmeticException>(() => solver.Step(dt));
        Assert.That(Bits(graph, solver), Is.EqualTo(before));
        Assert.That(solver.WaveSpeedWarnings, Is.EqualTo(warnings));

        properties.Fail = false;
        solver.Step(dt);
        clean.Step(dt);
        Assert.That(Bits(graph, solver), Is.EqualTo(Bits(reference, clean)));
        Assert.That(solver.WaveSpeedWarnings, Is.EqualTo(clean.WaveSpeedWarnings));
    }

    private sealed class FallibleProperties : IFluidPropertiesModel
    {
        public bool Fail { get; set; }
        public void Validate(IFluidMixture mixture) => Properties.Validate(mixture);
        public IFluidMixture CreateMixture(IReadOnlyDictionary<long, double> fractions) =>
            Properties.CreateMixture(fractions);
        public double Temperature(IFluidMixture mixture, double h) => Properties.Temperature(mixture, h);
        public IFluidState CreateState(IFluidMixture mixture, double p, double t) =>
            Fail ? throw new ArithmeticException() : Properties.CreateState(mixture, p, t);
    }

    [Test]
    public void WaveSpeedWarningRaisedAboveTolerance()
    {
        foreach (var (tolerance, expected) in new[] { (1e-6, 1), (0.5, 0) })
        {
            var (graph, longPipe, _, consumer) = MixedWaveLine();
            var solver = new DynamicSolver(new HydraulicSolver());
            solver.Initialize(graph, MixedOptions with { WaveSpeedTolerance = tolerance });
            Assert.That(solver.WaveSpeedWarnings, Is.Empty, "no warnings before the first step");

            // Stopping the demand sends a pressure rise up the long pipe; c = 1/√(ρ(1/K + D/(Eδ))) falls slightly as ρ
            // grows with the pressure at a constant bulk modulus.
            consumer.SetBoundary(0);
            solver.Step(5, Tight);

            var warnings = solver.WaveSpeedWarnings.Where(w => w.ArcId == longPipe.Id).ToArray();
            Assert.That(warnings, Has.Length.EqualTo(expected), $"tolerance {tolerance}");
            if (expected == 0)
                continue;
            var warning = warnings[0];
            var grid = solver.Grids.Single(g => g.ArcId == longPipe.Id);
            Assert.That(warning.FrozenWaveSpeed, Is.EqualTo(grid.WaveSpeed));
            Assert.That(Math.Abs(warning.CurrentWaveSpeed - warning.FrozenWaveSpeed),
                Is.GreaterThan(tolerance * warning.FrozenWaveSpeed));
        }
    }

    [Test]
    public void StepWithoutFreePressures()
    {
        var graph = new Graph();
        var inlet = ProducerModel.FromPressure(1, Pin, Mix, Temperature);
        var outlet = ConsumerModel.FromPressure(2, Pin - 2e5);
        graph.AddNode(inlet);
        graph.AddNode(outlet);
        var pipe = WavePipe(7, Horizontal(10_000, 1000));
        graph.AddArc(pipe, 1, 2);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        var flow = pipe.InletFlow.MassFlowRate;
        Assert.That(flow, Is.GreaterThan(0));
        // The outlet pressure drops: with no free pressures the end flows come straight from the end laws.
        var solver = new DynamicSolver(new HydraulicSolver());
        var twin = ClonePipe(pipe, solver.InitializeOnGeometryGrid(graph));
        var dt = solver.TimeStep;
        outlet.SetBoundary(Pin - 3e5);
        var ends = twin.PrepareStep();
        solver.Step(dt, Tight);

        var inletFlow = ends.InletFlow + ends.InletByInlet * Pin;
        var outletFlow = ends.OutletFlow + ends.OutletByOutlet * (Pin - 3e5);
        Assert.That(pipe.InletFlow.MassFlowRate, Is.EqualTo(inletFlow).Within(1e-12 * flow));
        Assert.That(pipe.OutletFlow.MassFlowRate, Is.EqualTo(outletFlow).Within(1e-12 * flow));
        Assert.That(pipe.OutletFlow.MassFlowRate, Is.GreaterThan(pipe.InletFlow.MassFlowRate));
        Assert.That(pipe.Pressures[^1], Is.EqualTo(Pin - 3e5));
        Assert.That(inlet.CalcFlow.MassFlowRate, Is.EqualTo(inletFlow).Within(1e-12 * flow));
        Assert.That(outlet.CalcFlow.MassFlowRate, Is.EqualTo(-outletFlow).Within(1e-12 * flow));
        Assert.That(outlet.CalcFlow.Pressure, Is.EqualTo(Pin - 3e5));
    }

    [Test]
    public void StepRequiresInitialization()
    {
        var line = PumpLine(300);
        var solver = new DynamicSolver(new HydraulicSolver());
        var before = Bits(line.Graph, solver);
        Assert.Throws<InvalidOperationException>(() => solver.Step(0.1));
                Assert.That(Bits(line.Graph, solver), Is.EqualTo(before));

        solver.InitializeOnGeometryGrid(line.Graph, 12.5);
        Assert.That(solver.Time, Is.EqualTo(12.5));
        var dt = solver.TimeStep;
        before = Bits(line.Graph, solver);

        line.Graph.AddNode(new JunctionModel(99, Pin));
        Assert.Throws<InvalidOperationException>(() => solver.Step(dt));
                line.Graph.RemoveNode(99);
        Assert.That(Bits(line.Graph, solver), Is.EqualTo(before));

        line.Graph.AddArc(new ValveModel(98, Diameter, 1), 2, 2);
        Assert.Throws<InvalidOperationException>(() => solver.Step(dt));
        line.Graph.RemoveArc(98);
        Assert.That(Bits(line.Graph, solver), Is.EqualTo(before));

        // Re-initialization accepts the current graph again.
        solver.InitializeOnGeometryGrid(line.Graph, 12.5);
        Assert.DoesNotThrow(() => solver.Step(dt));
    }

    [Test]
    public void InitializeRequiresSteadyProfile()
    {
        var graph = new Graph();
        var inlet = ProducerModel.FromPressure(1, Pin, Mix, Temperature);
        graph.AddNode(inlet);
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 10));
        var pipe = WavePipe(7, Horizontal(1000, 100));
        graph.AddArc(pipe, 1, 2);
        Bind(graph);
        var solver = new DynamicSolver(new HydraulicSolver());

        Assert.Throws<InvalidOperationException>(() => solver.InitializeOnGeometryGrid(graph));
        Assert.That(pipe.HasWaveProfile, Is.False);
        Assert.Throws<InvalidOperationException>(() => solver.Step(0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.InitializeOnGeometryGrid(new Graph()));
        Assert.Throws<ArgumentException>(() => solver.InitializeOnGeometryGrid(graph, double.NaN));
    }

    [Test]
    public void NoWavePipes()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        var outlet = ConsumerModel.FromMassFlowRate(2, 100);
        graph.AddNode(outlet);
        var pipe = new PipeModel(7, Horizontal(1000, 100));
        graph.AddArc(pipe, 1, 2);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        var pressures = pipe.Pressures.ToArray();

        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        Assert.That(solver.TimeStep, Is.EqualTo(1));
        outlet.SetBoundary(150);
        solver.Step(5, Tight);

        Assert.That(solver.Time, Is.EqualTo(5));
        Assert.That(pipe.Steady().GetSegmentMassFlowRate(9), Is.EqualTo(150).Within(1e-9));
        Assert.That(pipe.Pressures[^1], Is.LessThan(pressures[^1]));
        Assert.That(outlet.CalcFlow.Pressure, Is.EqualTo(pipe.Pressures[^1]));
    }

    [Test]
    public void NegativeInvariantAllowed()
    {
        // p_in − (c/S)·G < 0: the inlet invariant C⁻ is not a pressure and may be negative.
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, 1e6, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 300));
        var pipe = WavePipe(7, Horizontal(10_000, 1000));
        graph.AddArc(pipe, 1, 2);
        Bind(graph, 1e6);
        new HydraulicSolver().Solve(graph, Tight);
        Assert.That(1e6 - WaveSpeed(1e6) / Area * 300, Is.LessThan(0));
        var pressures = pipe.Pressures.ToArray();

        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        solver.Step(solver.TimeStep, Tight);

        Assert.That(pipe.Pressures, Is.EqualTo(pressures).Within(1e-9 * 1e6));
        Assert.That(pipe.InletFlow.MassFlowRate, Is.EqualTo(300).Within(1e-9 * 300));
    }

    [Test]
    public void SteadySolveUnfreezesWavePipesAndRequiresReinitialize()
    {
        var line = PumpLine(300);
        var hydraulic = new HydraulicSolver();
        var solver = new DynamicSolver(hydraulic);
        solver.InitializeOnGeometryGrid(line.Graph);
        var dt = solver.TimeStep;
        Assert.That(line.Pipe.HasWaveProfile, Is.True);

        hydraulic.Solve(line.Graph, Tight);

        Assert.That(line.Pipe.HasWaveProfile, Is.False);
        Assert.Throws<InvalidOperationException>(() => solver.Step(dt, Tight));

        solver.InitializeOnGeometryGrid(line.Graph);
        Assert.That(line.Pipe.HasWaveProfile, Is.True);
        Assert.DoesNotThrow(() => solver.Step(solver.TimeStep, Tight));
    }

    [Test]
    public void ReinitializeContinuesFromAcceptedLayer()
    {
        var line = PumpLine(300);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(line.Graph);
        var steady = line.Pipe.Pressures.ToArray();
        line.Consumer.SetBoundary(390);
        for (var step = 0; step < 3; step++)
            solver.Step(solver.TimeStep, Tight);
        var pressures = line.Pipe.Pressures.ToArray();
        var flows = line.Pipe.MassFlowRates.ToArray();
        Assume.That(pressures, Is.Not.EqualTo(steady));

        solver.InitializeOnGeometryGrid(line.Graph);

        Assert.That(line.Pipe.Pressures, Is.EqualTo(pressures));
        Assert.That(line.Pipe.MassFlowRates, Is.EqualTo(flows));
        Assert.DoesNotThrow(() => solver.Step(solver.TimeStep, Tight));
    }

    [Test]
    public void BoundariesRefreshBetweenSteps()
    {
        var line = PumpLine(300);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(line.Graph);
        var dt = solver.TimeStep;

        line.Consumer.SetBoundary(330);
        solver.Step(dt, Tight);

        Assert.That(line.Consumer.CalcFlow.MassFlowRate, Is.EqualTo(-330));
        Assert.That(line.Pump.InletFlow.MassFlowRate, Is.EqualTo(330).Within(1e-9));
        Assert.That(line.Pipe.OutletFlow.MassFlowRate, Is.EqualTo(330).Within(1e-9));
        Assert.That(line.Pipe.InletFlow.MassFlowRate, Is.EqualTo(300).Within(1e-6));
    }

    [Test]
    public void BorderTypeChangeRejected()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        var outlet = new SwitchableNode(2, new Flow(Pin - 1e5, -100));
        graph.AddNode(outlet);
        var pipe = WavePipe(7, Horizontal(10_000, 1000));
        graph.AddArc(pipe, 1, 2);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        var dt = solver.TimeStep;
        var before = Bits(graph, solver);

        outlet.BorderType = NodeBorderType.Pressure;
        Assert.Throws<InvalidOperationException>(() => solver.Step(dt, Tight));
        Assert.That(Bits(graph, solver), Is.EqualTo(before));

        outlet.BorderType = NodeBorderType.MassFlowRate;
        Assert.DoesNotThrow(() => solver.Step(dt, Tight));
        Assert.That(pipe.OutletFlow.MassFlowRate, Is.EqualTo(100).Within(1e-9));
    }

    [Test]
    public void InvalidUserStepRejected()
    {
        var line = PumpLine(300);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(line.Graph);
        var limit = solver.TimeStep;
        var before = Bits(line.Graph, solver);

        Assert.Throws<ArgumentOutOfRangeException>(() => solver.Step(limit * 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.Step(limit * 0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.Step(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.Step(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.Step(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.Step(double.PositiveInfinity));
        Assert.That(Bits(line.Graph, solver), Is.EqualTo(before));
        Assert.DoesNotThrow(() => solver.Step(limit, Tight));
    }

    [Test]
    public void RollbackOnNegativePressure()
    {
        // Uphill pipe with a low outlet pressure: stopping the inlet supply sends a rarefaction
        // of (c/S)·G ≈ 5.6e5 Pa that drives the upper inner points below zero.
        var graph = new Graph();
        var inlet = ProducerModel.FromMassFlowRate(1, 100, Mix, Temperature, 15e5);
        graph.AddNode(inlet);
        graph.AddNode(ConsumerModel.FromPressure(2, 2.4e5));
        var geometry = new PipeGeometry(10_000, Diameter, Roughness, 1000,
            [new ElevationPoint(0, 0), new ElevationPoint(10_000, 150)]);
        var pipe = WavePipe(7, geometry);
        graph.AddArc(pipe, 1, 2);
        Bind(graph, 15e5);
        new HydraulicSolver().Solve(graph, Tight);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        var dt = solver.TimeStep;
        inlet.SetBoundary(0);

        for (var step = 0; step < 3 * pipe.SegmentCount; step++)
        {
            var before = Bits(graph, solver);
            try
            {
                solver.Step(dt, Tight);
            }
            catch (InvalidOperationException error)
            {
                Assert.That(step, Is.GreaterThan(0));
                Assert.That(error.Message, Does.Contain("волновой трубы"));
                Assert.That(Bits(graph, solver), Is.EqualTo(before));
                Assert.That(pipe.HasWaveProfile, Is.True);
                return;
            }
        }

        Assert.Fail("The rarefaction wave did not produce a non-positive pressure.");
    }

    [Test]
    public void RollbackOnNonConvergence()
    {
        var line = PumpLine(300);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(line.Graph);
        var dt = solver.TimeStep;
        solver.Step(dt, Tight);
        line.Consumer.SetBoundary(390);
        var before = Bits(line.Graph, solver);

        var error = Assert.Throws<InvalidOperationException>(
            () => solver.Step(dt, new HydraulicOptions { MaxIterations = 1, PressureAccuracy = 1e-6 }))!;

        Assert.That(error.Message, Does.Contain("МГГ"));
        Assert.That(Bits(line.Graph, solver), Is.EqualTo(before));
        Assert.DoesNotThrow(() => solver.Step(dt, Tight));
        Assert.That(line.Pump.InletFlow.MassFlowRate, Is.EqualTo(390).Within(1e-9));
    }

    [Test]
    public void RollbackOnCancellation()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        graph.AddNode(ConsumerModel.FromPressure(3, Pin - 2e5));
        var pipe = WavePipe(7, Horizontal(10_000, 1000));
        var hook = new HookArc(8, 500);
        graph.AddArc(pipe, 1, 2);
        graph.AddArc(hook, 2, 3);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        var dt = solver.TimeStep;
        solver.Step(dt, Tight);
        var before = Bits(graph, solver);

        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => solver.Step(dt, Tight, cancelled.Token));
            Assert.That(Bits(graph, solver), Is.EqualTo(before));
        }

        using var during = new CancellationTokenSource();
        var calls = 0;
        hook.OnSolve = () =>
        {
            calls++;
            during.Cancel();
        };
        Assert.Throws<OperationCanceledException>(() => solver.Step(dt, Tight, during.Token));
        Assert.That(calls, Is.GreaterThan(0), "cancelled inside the nodal solver");
        Assert.That(Bits(graph, solver), Is.EqualTo(before));

        hook.OnSolve = null;
        Assert.DoesNotThrow(() => solver.Step(dt, Tight));
    }

    // The closure is cancelled in the second inner step, after the first one has changed the accepted pipe profile; the
    // retry with the same command or after the opening matches a network that made only the successful steps.
    [TestCase(false)]
    [TestCase(true)]
    public void CancelSecondInnerStepAfterClosure(bool reopen)
    {
        var (graph, pipe, hook, valve) = CancellationNetwork();
        var (control, _, _, controlValve) = CancellationNetwork();
        var solver = new DynamicSolver(new HydraulicSolver());
        var clean = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        clean.InitializeOnGeometryGrid(control);
        var dt = solver.TimeStep;
        solver.Step(dt, Tight);
        clean.Step(dt, Tight);
        var before = Bits(graph, solver);
        Assert.That(valve.InletFlow.MassFlowRate, Is.Positive, "the closure cuts a real flow");

        valve.Opening = 0;
        var outlet = pipe.OutletFlow.Pressure;
        using var during = new CancellationTokenSource();
        hook.OnSolve = () =>
        {
            if (pipe.OutletFlow.Pressure != outlet)
                during.Cancel();
        };
        Assert.Throws<OperationCanceledException>(() => solver.Step(2 * dt, Tight, during.Token));
        Assert.That(during.IsCancellationRequested, Is.True, "cancelled after the first inner step was written");
        Assert.That(Bits(graph, solver), Is.EqualTo(before));
        Assert.That(valve.IsClosed, Is.True);

        hook.OnSolve = null;
        valve.Opening = reopen ? 1 : 0;
        controlValve.Opening = reopen ? 1 : 0;
        solver.Step(2 * dt, Tight);
        clean.Step(2 * dt, Tight);
        Assert.That(Bits(graph, solver), Is.EqualTo(Bits(control, clean)));

        solver.Step(dt, Tight);
        clean.Step(dt, Tight);
        Assert.That(Bits(graph, solver), Is.EqualTo(Bits(control, clean)));
    }

    // The step with the open valve 10 and a new sink pressure is cancelled in its second inner step, after the first one
    // has moved node 4. The retry behind the closed valve keeps node 4 as a temporary reference at its pressure of the
    // accepted layer, so the computational network must roll back together with the graph.
    [Test]
    public void CancelledStepKeepsAcceptedPressureOfTemporaryReference()
    {
        var (graph, pipe, hook, sink, branch, withdrawal) = CutCancellationNetwork();
        var (control, _, _, controlSink, controlBranch, controlWithdrawal) = CutCancellationNetwork();
        var solver = new DynamicSolver(new HydraulicSolver());
        var clean = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        clean.InitializeOnGeometryGrid(control);
        var dt = solver.TimeStep;
        solver.Step(dt, Tight);
        clean.Step(dt, Tight);
        var before = Bits(graph, solver);
        Assert.That(branch.InletFlow.MassFlowRate, Is.EqualTo(1).Within(1e-9));

        sink.SetBoundary(Pin - 3e5);
        var outlet = pipe.OutletFlow.Pressure;
        using var during = new CancellationTokenSource();
        hook.OnSolve = () =>
        {
            if (pipe.OutletFlow.Pressure != outlet)
                during.Cancel();
        };
        Assert.Throws<OperationCanceledException>(() => solver.Step(2 * dt, Tight, during.Token));
        Assert.That(during.IsCancellationRequested, Is.True, "cancelled after the first inner step was written");
        Assert.That(Bits(graph, solver), Is.EqualTo(before));

        hook.OnSolve = null;
        controlSink.SetBoundary(Pin - 3e5);
        (branch.Opening, controlBranch.Opening) = (0, 0);
        withdrawal.SetBoundary(0);
        controlWithdrawal.SetBoundary(0);
        solver.Step(2 * dt, Tight);
        clean.Step(2 * dt, Tight);
        Assert.That(Bits(graph, solver), Is.EqualTo(Bits(control, clean)));
    }

    /// <summary>
    /// <see cref="CancellationNetwork"/> plus consumer 4 (1 kg/s) behind valve 10 from node 2; sink 3 is returned.
    /// </summary>
    private static (Graph Graph, PipeModel Pipe, HookArc Hook, ConsumerModel Sink, ValveModel Branch,
        ConsumerModel Withdrawal) CutCancellationNetwork()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        var sink = ConsumerModel.FromPressure(3, Pin - 2e5);
        graph.AddNode(sink);
        var withdrawal = ConsumerModel.FromMassFlowRate(4, 1);
        graph.AddNode(withdrawal);
        var pipe = WavePipe(7, Horizontal(10_000, 1000));
        var hook = new HookArc(8, 500);
        var branch = new ValveModel(10, Diameter, 100);
        graph.AddArc(pipe, 1, 2);
        graph.AddArc(hook, 2, 3);
        graph.AddArc(new ValveModel(9, Diameter, 100), 2, 3);
        graph.AddArc(branch, 2, 4);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        return (graph, pipe, hook, sink, branch, withdrawal);
    }

    /// <summary>Network of <see cref="RollbackOnCancellation"/> with a valve parallel to the hook arc.</summary>
    private static (Graph Graph, PipeModel Pipe, HookArc Hook, ValveModel Valve) CancellationNetwork()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        graph.AddNode(ConsumerModel.FromPressure(3, Pin - 2e5));
        var pipe = WavePipe(7, Horizontal(10_000, 1000));
        var hook = new HookArc(8, 500);
        var valve = new ValveModel(9, Diameter, 100);
        graph.AddArc(pipe, 1, 2);
        graph.AddArc(hook, 2, 3);
        graph.AddArc(valve, 2, 3);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        return (graph, pipe, hook, valve);
    }

    [Test]
    public void RetryEqualsCleanStep()
    {
        var retried = PumpLine(300);
        var clean = PumpLine(300);
        var first = new DynamicSolver(new HydraulicSolver());
        var second = new DynamicSolver(new HydraulicSolver());
        first.InitializeOnGeometryGrid(retried.Graph);
        second.InitializeOnGeometryGrid(clean.Graph);
        var dt = first.TimeStep;
        Assert.That(Bits(retried.Graph, first), Is.EqualTo(Bits(clean.Graph, second)));

        retried.Consumer.SetBoundary(390);
        clean.Consumer.SetBoundary(390);
        Assert.Throws<InvalidOperationException>(() => first.Step(dt, new HydraulicOptions { MaxIterations = 1 }));
        first.Step(dt, Tight);
        second.Step(dt, Tight);
        Assert.That(Bits(retried.Graph, first), Is.EqualTo(Bits(clean.Graph, second)));

        first.Step(2 * dt, Tight);
        second.Step(2 * dt, Tight);
        Assert.That(Bits(retried.Graph, first), Is.EqualTo(Bits(clean.Graph, second)));
    }

    [Test]
    public void RepeatedFailuresBetweenStepsKeepRetryEqualToCleanRun()
    {
        // The rollback buffers are reused by every user step: failures after accepted steps must not leak state.
        var retried = PumpLine(300);
        var clean = PumpLine(300);
        var first = new DynamicSolver(new HydraulicSolver());
        var second = new DynamicSolver(new HydraulicSolver());
        first.InitializeOnGeometryGrid(retried.Graph);
        second.InitializeOnGeometryGrid(clean.Graph);
        var dt = first.TimeStep;
        var failing = new HydraulicOptions { MaxIterations = 1 };

        foreach (var demand in new[] { 390.0, 350, 420 })
        {
            retried.Consumer.SetBoundary(demand);
            clean.Consumer.SetBoundary(demand);
            var before = Bits(retried.Graph, first);
            Assert.Throws<InvalidOperationException>(() => first.Step(2 * dt, failing));
            Assert.Throws<InvalidOperationException>(() => first.Step(dt, failing));
            Assert.That(Bits(retried.Graph, first), Is.EqualTo(before));
            first.Step(2 * dt, Tight);
            second.Step(2 * dt, Tight);
            Assert.That(Bits(retried.Graph, first), Is.EqualTo(Bits(clean.Graph, second)));
        }
    }

    [Test]
    public void StepsReuseNodalStructureUntilAnotherNetwork()
    {
        var line = PumpLine(300);
        var hydraulic = new HydraulicSolver();
        var solver = new DynamicSolver(hydraulic);
        solver.InitializeOnGeometryGrid(line.Graph);
        var dt = solver.TimeStep;

        solver.Step(dt, Tight);
        var system = hydraulic.System;
        line.Consumer.SetBoundary(390);
        Assert.Throws<InvalidOperationException>(() => solver.Step(dt, new HydraulicOptions { MaxIterations = 1 }));
        solver.Step(dt, Tight);
        Assert.That(hydraulic.System, Is.SameAs(system), "one template for every step of one network");

        hydraulic.Solve(line.Graph, Tight);
        Assert.That(hydraulic.System, Is.Not.SameAs(system), "a steady solve builds its own network");
    }

    [TestCase(0)]
    [TestCase(1)]
    public void StepPassesDegreeToLinearSolver(int degree)
    {
        var line = PumpLine(300);
        var hydraulic = new HydraulicSolver();
        var solver = new DynamicSolver(hydraulic);
        solver.Initialize(line.Graph, new WaveOptions { MaxSegmentLength = 1000, MaxDegreeOfParallelism = degree });

        solver.Step(1, Tight);

        Assert.That(hydraulic.LinearSolverDegree, Is.EqualTo(degree));
    }

    private sealed record Line(Graph Graph, PipeModel Pipe, PumpModel Pump, ConsumerModel Consumer);

    /// <summary>Producer at 5 MPa — wave pipe 10 km — junction — pump — consumer with the given demand.</summary>
    private static Line PumpLine(double demand)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        var consumer = ConsumerModel.FromMassFlowRate(3, demand);
        graph.AddNode(consumer);
        var pipe = WavePipe(10, new PipeGeometry(10_000, Diameter, Roughness, 1000,
            [new ElevationPoint(0, 0), new ElevationPoint(4000, 30), new ElevationPoint(10_000, 10)]));
        var pump = new PumpModel(20, [200.0, -0.01, -2e-5]);
        graph.AddArc(pipe, 1, 2);
        graph.AddArc(pump, 2, 3);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        return new Line(graph, pipe, pump, consumer);
    }

    /// <summary>Frictionless horizontal pipe 10 km: inlet at 5 MPa, outlet draws g0.</summary>
    private static (Graph, PipeModel, ConsumerModel) JoukowskyLine(double g0, double segment)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        var outlet = ConsumerModel.FromMassFlowRate(2, g0);
        graph.AddNode(outlet);
        var pipe = new PipeModel(7, Horizontal(10_000, segment), PipeMode.Wave, Wall, resistanceMultiplier: 1e-12);
        graph.AddArc(pipe, 1, 2);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        return (graph, pipe, outlet);
    }

    private sealed record Layer(double[] Pressures, double[] Flows);

    /// <summary>Stops the outlet flow at t = 0 and records the accepted layer after each step; entry 0 is the initial layer.</summary>
    private static List<Layer> Run(DynamicSolver solver, PipeModel pipe, ConsumerModel outlet, double dt, int steps)
    {
        var history = new List<Layer> { new(pipe.Pressures.ToArray(), pipe.MassFlowRates.ToArray()) };
        outlet.SetBoundary(0);
        for (var step = 0; step < steps; step++)
        {
            solver.Step(dt, Tight);
            history.Add(new(pipe.Pressures.ToArray(), pipe.MassFlowRates.ToArray()));
        }

        return history;
    }

    private static int FirstStepAbove(List<Layer> history, int point, double level)
    {
        for (var step = 0; step < history.Count; step++)
            if (history[step].Pressures[point] > level)
                return step;
        return -1;
    }

    /// <summary>Wave speed c = 1/√(ρ·(β_ρ + β_S)) with β_ρ = (∂ρ/∂p)/ρ at the given pressure.</summary>
    internal static double WaveSpeed(double pressure)
    {
        var state = Properties.CreateState(Mix, pressure, Temperature);
        var wall = Diameter * (1 - Wall.PoissonRatio * Wall.PoissonRatio) / (Wall.YoungModulus * Wall.Thickness);
        return 1 / Math.Sqrt(state.Density * (state.DensityPressureDerivative / state.Density + wall));
    }

    internal static PipeModel WavePipe(long id, PipeGeometry geometry) => new(id, geometry, PipeMode.Wave, Wall);

    internal static PipeGeometry Horizontal(double length, double segment) =>
        new(length, Diameter, Roughness, segment, [new ElevationPoint(0, 0), new ElevationPoint(length, 0)]);

    /// <summary>Active twin of a steady wave pipe: the same profile and step give the same grid and properties.</summary>
    private static IWaveArc ClonePipe(PipeModel pipe, double timeStep)
    {
        var twin = new PipeModel(pipe.Id, Horizontal(10_000, 1000), PipeMode.Wave, Wall);
        twin.InletFlow = pipe.InletFlow;
        twin.OutletFlow = pipe.OutletFlow;
        var flows = Enumerable.Range(0, pipe.SegmentCount).Select(pipe.Steady().GetSegmentMassFlowRate).ToArray();
        twin.SetSteadyProfile(pipe.Pressures.ToArray(), flows);
        var wave = twin.NewWave();
        wave.Build(timeStep);
        wave.Activate();
        return wave;
    }

    internal static void Bind(Graph graph, double pressure = Pin)
    {
        foreach (var node in graph.Nodes)
        {
            var model = node.Model!;
            var p = model.BorderType == NodeBorderType.Pressure ? model.Flow.Pressure : pressure;
            model.CalcFlow = new Flow(p, model.Flow.MassFlowRate, Temperature, Mix).Bind(Properties);
        }

        foreach (var arc in graph.Arcs)
        {
            arc.Model!.InletFlow = new Flow(pressure, 0, Temperature, Mix).Bind(Properties);
            arc.Model.OutletFlow = arc.Model.InletFlow;
        }
    }

    private sealed record Snapshot(double[] Pressures, double[] Flows);

    /// <summary>Pressures and flows of all nodes, arc ends and pipe profile points.</summary>
    private static Snapshot Values(Graph graph)
    {
        var pressures = new List<double>();
        var flows = new List<double>();
        foreach (var node in graph.Nodes)
        {
            pressures.Add(node.Model!.CalcFlow.Pressure);
            flows.Add(node.Model.CalcFlow.MassFlowRate);
        }

        foreach (var arc in graph.Arcs)
        {
            var model = arc.Model!;
            pressures.AddRange([model.InletFlow.Pressure, model.OutletFlow.Pressure]);
            flows.AddRange([model.InletFlow.MassFlowRate, model.OutletFlow.MassFlowRate]);
            if (model is PipeModel { HasProfile: true } pipe)
            {
                pressures.AddRange(pipe.Pressures);
                flows.AddRange(pipe.MassFlowRates);
            }
        }

        return new Snapshot([.. pressures], [.. flows]);
    }

    /// <summary>Bit patterns of all pressures and flows (including CalcFlow, InletFlow/OutletFlow, profiles) and time.</summary>
    internal static long[] Bits(Graph graph, DynamicSolver solver)
    {
        var values = Values(graph);
        return [.. values.Pressures.Concat(values.Flows).Append(solver.Time).Select(BitConverter.DoubleToInt64Bits)];
    }

    private sealed class SwitchableNode(long id, Flow flow) : INodeModel
    {
        public long Id => id;
        public bool IsProducer => false;
        public NodeBorderType BorderType { get; set; } = NodeBorderType.MassFlowRate;
        public Flow Flow => flow;
        public Flow CalcFlow { get; set; }
    }

    /// <summary>Linear resistance arc that runs a callback on every law evaluation.</summary>
    internal sealed class HookArc(long id, double resistance) : IArcModel, IHydraulicSolver
    {
        public Action? OnSolve { get; set; }
        public long Id => id;
        public Flow InletFlow { get; set; }
        public Flow OutletFlow { get; set; }

        public ArcParameters SolveHydraulic()
        {
            OnSolve?.Invoke();
            return new(InletFlow.Pressure - OutletFlow.Pressure - resistance * InletFlow.MassFlowRate, 1, -1, -resistance);
        }

        public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;
        public double GetOutletTemperature(double inletTemperature) => inletTemperature;
    }
}
