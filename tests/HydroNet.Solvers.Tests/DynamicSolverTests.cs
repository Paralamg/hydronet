using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;
using HydroNet.Fluids.Oil;
using HydroNet.Models;
using HydroNet.Network;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests;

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
        solver.Initialize(line.Graph);
        var before = Values(line.Graph);
        var dt = solver.GetMaxTimeStep();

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
        solver.Initialize(graph);
        var dt = solver.GetMaxTimeStep();
        // Δx = cΔt up to the drift velocity |u|/c ≈ 5e-5 that the Courant limit keeps.
        Assert.That(dt * c / segment, Is.LessThanOrEqualTo(1).And.GreaterThan(1 - 1e-4));

        var n = pipe.SegmentCount;
        var history = Run(solver, pipe, outlet, dt, 4 * n);
        // Each step the CFL defect δ = 1 − cΔt/Δx leaves a share δ of a jump behind the front; over 4N steps
        // and jumps of up to 2Δp (2G0) this bounds the smearing of plateaus.
        var smear = 2 * 4 * n * (1 - dt * c / segment);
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
    public void JoukowskyCoarseCourant()
    {
        const double g0 = 10, segment = 500, courant = 0.5;
        var (graph, pipe, outlet) = JoukowskyLine(g0, segment);
        var p0 = pipe.Pressures[^1];
        var c = WaveSpeed(p0);
        var surge = c / Area * g0;
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(graph);
        var dt = courant * segment / c;

        var n = pipe.SegmentCount;
        var travel = n * segment / c;
        var steps = (int)Math.Ceiling(2 * travel / dt);
        var history = Run(solver, pipe, outlet, dt, steps);

        // The invariant p + (c/S)·G is uniform behind the front, so the plateau is exact. Interpolation
        // carries a signal at most one cell per step (2c at CFL 0.5): the diffused precursor of the inlet
        // reflection cannot reach the outlet before L/c, after which it erodes the plateau.
        for (var step = 1; step * dt <= travel * (1 + 1e-12); step++)
            Assert.That(history[step].Pressures[n] - p0, Is.EqualTo(surge).Within(1e-9 * surge), $"plateau at step {step}");
        TestContext.Out.WriteLine($"coarse plateau: Δp = {history[1].Pressures[n] - p0:G10} Pa, (c/S)G0 = {surge:G10} Pa");

        // First-order interpolation smears the front symmetrically about its true position, so the
        // half-amplitude crossing lies within one step plus one cell transit of d/c. Points near the inlet
        // are left out: there the smeared front already overlaps its own reflection.
        for (var j = 1; j <= 3 * n / 4; j++)
        {
            var arrival = FirstStepAbove(history, n - j, p0 + surge / 2) * dt;
            var expected = j * segment / c;
            TestContext.Out.WriteLine($"coarse front at d = {j * segment} m: t = {arrival:G6} s, d/c = {expected:G6} s");
            Assert.That(arrival, Is.EqualTo(expected).Within(dt + segment / c), $"arrival at distance {j * segment} m");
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
        var twin = ClonePipe(pipe);

        // The outlet pressure drops: with no free pressures the end flows come straight from the end-arc laws.
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(graph);
        var dt = solver.GetMaxTimeStep();
        outlet.SetBoundary(Pin - 3e5);
        var closures = twin.PrepareStep(dt);
        solver.Step(dt, Tight);

        var inletFlow = (Pin - closures.InletInvariant) / closures.InletResistance;
        var outletFlow = (closures.OutletInvariant - (Pin - 3e5)) / closures.OutletResistance;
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
        Assert.Throws<InvalidOperationException>(() => solver.GetMaxTimeStep());
        Assert.That(Bits(line.Graph, solver), Is.EqualTo(before));

        solver.Initialize(line.Graph, 12.5);
        Assert.That(solver.Time, Is.EqualTo(12.5));
        var dt = solver.GetMaxTimeStep();
        before = Bits(line.Graph, solver);

        line.Graph.AddNode(new NodeModel(99, Pin));
        Assert.Throws<InvalidOperationException>(() => solver.Step(dt));
        Assert.Throws<InvalidOperationException>(() => solver.GetMaxTimeStep());
        line.Graph.RemoveNode(99);
        Assert.That(Bits(line.Graph, solver), Is.EqualTo(before));

        line.Graph.AddArc(new ValveModel(98, Diameter, 1), 2, 2);
        Assert.Throws<InvalidOperationException>(() => solver.Step(dt));
        line.Graph.RemoveArc(98);
        Assert.That(Bits(line.Graph, solver), Is.EqualTo(before));

        // Re-initialization accepts the current graph again.
        solver.Initialize(line.Graph, 12.5);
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

        Assert.Throws<InvalidOperationException>(() => solver.Initialize(graph));
        Assert.That(pipe.HasWaveProfile, Is.False);
        Assert.Throws<InvalidOperationException>(() => solver.Step(0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.Initialize(new Graph()));
        Assert.Throws<ArgumentException>(() => solver.Initialize(graph, double.NaN));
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
        solver.Initialize(graph);
        Assert.That(solver.GetMaxTimeStep(), Is.EqualTo(double.PositiveInfinity));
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
        solver.Initialize(graph);
        solver.Step(solver.GetMaxTimeStep(), Tight);

        Assert.That(pipe.Pressures, Is.EqualTo(pressures).Within(1e-9 * 1e6));
        Assert.That(pipe.InletFlow.MassFlowRate, Is.EqualTo(300).Within(1e-9 * 300));
    }

    [Test]
    public void SteadySolveUnfreezesWavePipesAndRequiresReinitialize()
    {
        var line = PumpLine(300);
        var hydraulic = new HydraulicSolver();
        var solver = new DynamicSolver(hydraulic);
        solver.Initialize(line.Graph);
        var dt = solver.GetMaxTimeStep();
        Assert.That(line.Pipe.HasWaveProfile, Is.True);

        hydraulic.Solve(line.Graph, Tight);

        Assert.That(line.Pipe.HasWaveProfile, Is.False);
        Assert.Throws<InvalidOperationException>(() => solver.Step(dt, Tight));
        Assert.Throws<InvalidOperationException>(() => solver.GetMaxTimeStep());

        solver.Initialize(line.Graph);
        Assert.That(line.Pipe.HasWaveProfile, Is.True);
        Assert.DoesNotThrow(() => solver.Step(solver.GetMaxTimeStep(), Tight));
    }

    [Test]
    public void ReinitializeContinuesFromAcceptedLayer()
    {
        var line = PumpLine(300);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(line.Graph);
        var steady = line.Pipe.Pressures.ToArray();
        line.Consumer.SetBoundary(390);
        for (var step = 0; step < 3; step++)
            solver.Step(solver.GetMaxTimeStep(), Tight);
        var pressures = line.Pipe.Pressures.ToArray();
        var flows = line.Pipe.MassFlowRates.ToArray();
        Assume.That(pressures, Is.Not.EqualTo(steady));

        solver.Initialize(line.Graph);

        Assert.That(line.Pipe.Pressures, Is.EqualTo(pressures));
        Assert.That(line.Pipe.MassFlowRates, Is.EqualTo(flows));
        Assert.DoesNotThrow(() => solver.Step(solver.GetMaxTimeStep(), Tight));
    }

    [Test]
    public void BoundariesRefreshBetweenSteps()
    {
        var line = PumpLine(300);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(line.Graph);
        var dt = solver.GetMaxTimeStep();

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
        solver.Initialize(graph);
        var dt = solver.GetMaxTimeStep();
        var before = Bits(graph, solver);

        outlet.BorderType = NodeBorderType.Pressure;
        Assert.Throws<InvalidOperationException>(() => solver.Step(dt, Tight));
        Assert.That(Bits(graph, solver), Is.EqualTo(before));

        outlet.BorderType = NodeBorderType.MassFlowRate;
        Assert.DoesNotThrow(() => solver.Step(dt, Tight));
        Assert.That(pipe.OutletFlow.MassFlowRate, Is.EqualTo(100).Within(1e-9));
    }

    [Test]
    public void CourantRejected()
    {
        var line = PumpLine(300);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(line.Graph);
        var limit = solver.GetMaxTimeStep();
        Assert.That(limit, Is.EqualTo(ClonePipe(line.Pipe).GetMaxTimeStep()));
        var before = Bits(line.Graph, solver);

        Assert.Throws<ArgumentOutOfRangeException>(() => solver.Step(limit * (1 + 1e-9)));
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
        solver.Initialize(graph);
        var dt = solver.GetMaxTimeStep();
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
        solver.Initialize(line.Graph);
        var dt = solver.GetMaxTimeStep();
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
        solver.Initialize(graph);
        var dt = solver.GetMaxTimeStep();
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

    [Test]
    public void RetryEqualsCleanStep()
    {
        var retried = PumpLine(300);
        var clean = PumpLine(300);
        var first = new DynamicSolver(new HydraulicSolver());
        var second = new DynamicSolver(new HydraulicSolver());
        first.Initialize(retried.Graph);
        second.Initialize(clean.Graph);
        var dt = first.GetMaxTimeStep();
        Assert.That(Bits(retried.Graph, first), Is.EqualTo(Bits(clean.Graph, second)));

        retried.Consumer.SetBoundary(390);
        clean.Consumer.SetBoundary(390);
        Assert.Throws<InvalidOperationException>(() => first.Step(dt, new HydraulicOptions { MaxIterations = 1 }));
        first.Step(dt / 2, Tight);
        second.Step(dt / 2, Tight);
        Assert.That(Bits(retried.Graph, first), Is.EqualTo(Bits(clean.Graph, second)));

        first.Step(dt / 2, Tight);
        second.Step(dt / 2, Tight);
        Assert.That(Bits(retried.Graph, first), Is.EqualTo(Bits(clean.Graph, second)));
    }

    [Test]
    public void StepsReuseNodalStructureUntilAnotherNetwork()
    {
        var line = PumpLine(300);
        var hydraulic = new HydraulicSolver();
        var solver = new DynamicSolver(hydraulic);
        solver.Initialize(line.Graph);
        var dt = solver.GetMaxTimeStep();

        solver.Step(dt, Tight);
        var system = hydraulic.System;
        line.Consumer.SetBoundary(390);
        Assert.Throws<InvalidOperationException>(() => solver.Step(dt, new HydraulicOptions { MaxIterations = 1 }));
        solver.Step(dt, Tight);
        Assert.That(hydraulic.System, Is.SameAs(system), "one template for every step of one network");

        hydraulic.Solve(line.Graph, Tight);
        Assert.That(hydraulic.System, Is.Not.SameAs(system), "a steady solve builds its own network");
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

    /// <summary>Frozen twin of a steady wave pipe: the same profile gives the same frozen properties.</summary>
    private static IWaveArc ClonePipe(PipeModel pipe)
    {
        var twin = new PipeModel(pipe.Id, Horizontal(10_000, 1000), PipeMode.Wave, Wall);
        twin.InletFlow = pipe.InletFlow;
        twin.OutletFlow = pipe.OutletFlow;
        var flows = Enumerable.Range(0, pipe.SegmentCount).Select(pipe.Steady().GetSegmentMassFlowRate).ToArray();
        twin.SetSteadyProfile(pipe.Pressures.ToArray(), flows);
        var wave = twin.NewWave();
        wave.FreezeProperties();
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
    private static long[] Bits(Graph graph, DynamicSolver solver)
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
    private sealed class HookArc(long id, double resistance) : IArcModel, IHydraulicSolver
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
