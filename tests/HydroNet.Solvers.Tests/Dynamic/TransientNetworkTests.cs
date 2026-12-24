using HydroNet.Abstractions.Models;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Dynamic;

/// <summary>Network scenarios of <see cref="DynamicSolver"/> with wave pipes (spec items 10, 11, 13–16).</summary>
public class TransientNetworkTests
{
    /// <summary>Producer at 5 MPa — wave pipe 10 km — junction — pump — consumer, as in the solver tests.</summary>
    private sealed record Line(Graph Graph, PipeModel Pipe, PumpModel Pump, ProducerModel Producer, ConsumerModel Consumer);

    private static Line PumpLine(double demand, double segment = 1000)
    {
        var graph = new Graph();
        var producer = ProducerModel.FromPressure(1, Pin, Mix, Temperature);
        graph.AddNode(producer);
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        var consumer = ConsumerModel.FromMassFlowRate(3, demand);
        graph.AddNode(consumer);
        var pipe = WavePipe(10, new PipeGeometry(10_000, Diameter, Roughness, segment,
            [new ElevationPoint(0, 0), new ElevationPoint(4000, 30), new ElevationPoint(10_000, 10)]));
        var pump = new PumpModel(20, [200.0, -0.01, -2e-5]);
        graph.AddArc(pipe, 1, 2);
        graph.AddArc(pump, 2, 3);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        return new Line(graph, pipe, pump, producer, consumer);
    }

    private static DynamicSolver Start(Graph graph)
    {
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        return solver;
    }

    /// <summary>The internal step: the cells are cΔt, so the Courant number is 1 by construction.</summary>
    private static double SafeStep(DynamicSolver solver) => solver.TimeStep;

    /// <summary>
    /// Characteristic resistance (c/S)·(1 − ½Δt·s′(G)) of a segment for the accepted flow G, Pa·s/kg; s′ is the slope of
    /// the steady segment law by the flow, central difference, times S/Δx.
    /// </summary>
    private static double CharacteristicResistance(PipeModel pipe, int segment, double speed, double flow, double dt,
        double diameter)
    {
        const double epsilon = 1e-3;
        var area = Math.PI * diameter * diameter / 4;
        var length = pipe.Coordinates[segment + 1] - pipe.Coordinates[segment];
        var (p0, p1) = (pipe.Pressures[segment], pipe.Pressures[segment + 1]);
        var slope = (pipe.Steady().SolveSegment(segment, p0, p1, flow + epsilon).Factor -
                     pipe.Steady().SolveSegment(segment, p0, p1, flow - epsilon).Factor) / (2 * epsilon);
        return speed / area * (1 - 0.5 * dt * area / length * slope);
    }

    /// <summary>Wave speed of every segment at the mean of its end pressures, as frozen by Initialize.</summary>
    private static double[] SegmentSpeeds(PipeModel pipe, double diameter, PipeWall wall)
    {
        var speeds = new double[pipe.SegmentCount];
        for (var k = 0; k < speeds.Length; k++)
        {
            var state = Properties.CreateState(Mix, 0.5 * (pipe.Pressures[k] + pipe.Pressures[k + 1]), Temperature);
            var compliance = diameter * (1 - wall.PoissonRatio * wall.PoissonRatio) / (wall.YoungModulus * wall.Thickness);
            speeds[k] = 1 / Math.Sqrt(state.Density * (state.DensityPressureDerivative / state.Density + compliance));
        }

        return speeds;
    }

    /// <summary>Σ S·Δx·p̄_k/c_k², kg: the stored-mass functional of the scheme, up to a constant.</summary>
    private static double Storage(PipeModel pipe, double[] speeds)
    {
        var dx = pipe.ProfileCoordinates[1] - pipe.ProfileCoordinates[0];
        var sum = 0.0;
        for (var k = 0; k < speeds.Length; k++)
            sum += Area * dx * 0.5 * (pipe.Pressures[k] + pipe.Pressures[k + 1]) / (speeds[k] * speeds[k]);
        return sum;
    }

    private sealed record Balance(double Stored, double PipeIntegral, double NetworkIntegral, double Settling);

    /// <summary>
    /// Raises the demand of the pump line from 300 to 390 kg/s and runs for <paramref name="time"/> seconds with
    /// step Δt = <paramref name="fraction"/>·Δx/c. The pipe accounts its stored mass
    /// as <paramref name="storageScale"/>·Σ S·Δx·p̄_k/c_k².
    /// </summary>
    private static Balance RunBalance(double time, double fraction, double segment = 1000)
    {
        var line = PumpLine(300, segment);
        var solver = Start(line.Graph);
        var dt = SafeStep(solver) * fraction;
        // The scheme stores mass with the pipe's single frozen wave speed.
        var speeds = Enumerable.Repeat(solver.Grids.Single().WaveSpeed, line.Pipe.ProfileCoordinates.Count - 1).ToArray();
        var steps = (int)Math.Round(time / dt);
        var storage0 = Storage(line.Pipe, speeds);
        var pipeInflow = line.Pipe.InletFlow.MassFlowRate - line.Pipe.OutletFlow.MassFlowRate;
        var networkInflow = line.Producer.CalcFlow.MassFlowRate + line.Consumer.CalcFlow.MassFlowRate;
        double pipeIntegral = 0, networkIntegral = 0;
        line.Consumer.SetBoundary(390);
        for (var step = 0; step < steps; step++)
        {
            solver.Step(dt, Tight);
            var pipeNow = line.Pipe.InletFlow.MassFlowRate - line.Pipe.OutletFlow.MassFlowRate;
            var networkNow = line.Producer.CalcFlow.MassFlowRate + line.Consumer.CalcFlow.MassFlowRate;
            pipeIntegral += dt * 0.5 * (pipeInflow + pipeNow);
            networkIntegral += dt * 0.5 * (networkInflow + networkNow);
            (pipeInflow, networkInflow) = (pipeNow, networkNow);
        }

        return new Balance(Storage(line.Pipe, speeds) - storage0, pipeIntegral, networkIntegral,
            Math.Abs(pipeInflow));
    }

    // Tests the stored-mass functional Σ S·Δx·p̄_k/c_k² against the boundary integral ∫(G_in − G_out)dt in a
    // transient that settles (the last Gin − Gout is below 1e-3 kg/s), so that ΔM is the whole net transfer of
    // about 258 kg and not a difference of oscillating waves. The scheme is not exactly conservative. With friction at
    // the foot the mismatch fell at first order (ratios 2.06, 2.03, 2.02): it came from the friction integral. With
    // the trapezoid it is checked by refinement on wave grids with Δt = Δx/c (Cr = 1): halving Δx must cut it about
    // four times (measured 4.02, 4.01, 4.01), and the finest grid must leave less than 0.01 % of ΔM (measured 0.002 %).
    // The stored mass uses the pipe's single frozen wave speed, as the scheme does.
    // A systematic error of the storage term does not shrink under refinement.
    [Test]
    public void WavePipeMassBalance()
    {
        var mismatch = new List<double>();
        var stored = 0.0;
        foreach (var segment in new[] { 1000.0, 500, 250, 125 })
        {
            var r = RunBalance(300, 1, segment: segment);
            mismatch.Add(r.Stored - r.PipeIntegral);
            stored = r.Stored;
            TestContext.Out.WriteLine($"Δx = {segment}: ΔM = {r.Stored:G8} kg, ∫(Gin−Gout)dt = {r.PipeIntegral:G8} kg, " +
                $"mismatch {mismatch[^1]:G4} kg ({Math.Abs(mismatch[^1] / r.Stored):P3}), network ∫ΣG_ext dt = {r.NetworkIntegral:G8} kg, " +
                $"last |Gin−Gout| {r.Settling:G3} kg/s");
            Assert.That(r.Settling, Is.LessThan(1e-3), "the pipe has settled");
            Assert.That(Math.Abs(r.Stored), Is.GreaterThan(250), "the scenario transfers mass");
            // The pump and the junction store nothing, so the network supplies equal the pipe's boundary flows.
            Assert.That(r.NetworkIntegral, Is.EqualTo(r.PipeIntegral).Within(1e-6 * Math.Abs(r.Stored)));
            if (mismatch.Count > 1)
                Assert.That(mismatch[^2] / mismatch[^1], Is.InRange(3.5, 5), $"second-order convergence at Δx = {segment}");
        }

        Assert.That(Math.Abs(mismatch[^1]), Is.LessThan(1e-4 * Math.Abs(stored)));
    }

    /// <summary>Pipe, wall and wave pipe with the same relative wall thickness, so that c does not depend on D.</summary>
    private static (PipeModel Pipe, double Diameter, PipeWall Wall) FrictionlessPipe(long id, double length, double segment,
        double diameter)
    {
        var wall = new PipeWall(Wall.Thickness * diameter / Diameter, Wall.YoungModulus, Wall.PoissonRatio);
        var geometry = new PipeGeometry(length, diameter, Roughness, segment,
            [new ElevationPoint(0, 0), new ElevationPoint(length, 0)]);
        return (new PipeModel(id, geometry, PipeMode.Wave, wall, resistanceMultiplier: 1e-12), diameter, wall);
    }

    [TestCase(0.3, TestName = "JunctionTransmission_NarrowDownstream")]
    [TestCase(0.8, TestName = "JunctionTransmission_WideDownstream")]
    public void JunctionTransmission(double downstreamDiameter)
    {
        const double length = 10_000, segment = 1000, g0 = 10, rise = 1e5;
        var graph = new Graph();
        var producer = ProducerModel.FromPressure(1, Pin, Mix, Temperature);
        graph.AddNode(producer);
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        graph.AddNode(ConsumerModel.FromMassFlowRate(3, g0));
        var (first, d1, wall1) = FrictionlessPipe(7, length, segment, Diameter);
        var (second, d2, wall2) = FrictionlessPipe(8, length, segment, downstreamDiameter);
        graph.AddArc(first, 1, 2);
        graph.AddArc(second, 2, 3);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);

        var solver = Start(graph);
        var dt = SafeStep(solver);
        var (c1, c2) = (SegmentSpeeds(first, d1, wall1)[0], SegmentSpeeds(second, d2, wall2)[0]);
        var (s1, s2) = (Math.PI * d1 * d1 / 4, Math.PI * d2 * d2 / 4);
        Assert.That(c2, Is.EqualTo(c1).Within(1e-9 * c1), "the walls scale with D, so both pipes share c");
        var (z1, z2) = (c1 / s1, c2 / s2);
        var transmission = 2 * z2 / (z1 + z2);
        var reflection = (z2 - z1) / (z1 + z2);
        var n = first.SegmentCount;
        Assert.That(second.SegmentCount, Is.EqualTo(n));
        var defect = 1 - dt * c1 / segment;
        TestContext.Out.WriteLine($"Z1 = {z1:G6}, Z2 = {z2:G6}: T = {transmission:G6}, R = {reflection:G6}, CFL defect {defect:E3}");

        var p0 = (Upstream: first.Pressures.ToArray(), Downstream: second.Pressures.ToArray());
        var history = new List<(double[] Upstream, double[] Downstream, double[] UpstreamFlow, double[] DownstreamFlow)>
        {
            (p0.Upstream, p0.Downstream, first.MassFlowRates.ToArray(), second.MassFlowRates.ToArray())
        };
        producer.SetBoundary(Pin + rise);
        for (var step = 1; step <= 3 * n; step++)
        {
            solver.Step(dt, Tight);
            history.Add((first.Pressures.ToArray(), second.Pressures.ToArray(),
                first.MassFlowRates.ToArray(), second.MassFlowRates.ToArray()));
        }

        // The front is applied at the end of step 1 and reaches the junction (point n) after n + 1 steps.
        // The reflection returns to point n − j after n + 1 + j steps and, bounced off the fixed-pressure inlet,
        // again after 3n + 1 − j; the transmitted wave bounces off the fixed outlet flow and returns to point j
        // after 3n + 1 − j. Between these moments both plateaus are uniform and a constant state is preserved
        // exactly; only the front is smeared, and at CFL defect δ ≈ 1e-3 the share of a jump that lags k cells
        // behind it is about δ^k, i.e. 1e-9 at the 3 cells used here. The tolerance of 1e-4 of the jump
        // leaves room for the junction and still rejects a 1 % error of an impedance (it moves T by ≥ 4e-3).
        const int offset = 3;
        // The fronts arrive at step n + 1 + offset; sampling starts 3 steps (cells) later.
        var first0 = n + offset + 4;
        var last = 3 * n - offset;
        const double smear = 1e-4;
        TestContext.Out.WriteLine($"plateau window steps {first0}..{last}, tolerance {smear:E1} of the jump");
        for (var step = first0; step <= last; step++)
        {
            var upstream = history[step].Upstream[n - offset] - p0.Upstream[n - offset];
            var downstream = history[step].Downstream[offset] - p0.Downstream[offset];
            // Total upstream pressure is the incident plus the reflected jump: (1 + R)·Δp = T·Δp.
            Assert.That(upstream, Is.EqualTo(transmission * rise).Within(smear * rise), $"upstream pressure, step {step}");
            Assert.That(downstream, Is.EqualTo(transmission * rise).Within(smear * rise), $"downstream pressure, step {step}");
            // Flows of the waves: incident Δp/Z1, reflected −R·Δp/Z1, transmitted T·Δp/Z2.
            var flowScale = rise / Math.Min(z1, z2);
            Assert.That(history[step].UpstreamFlow[n - offset] - history[0].UpstreamFlow[n - offset],
                Is.EqualTo((1 - reflection) * rise / z1).Within(smear * flowScale), $"upstream flow, step {step}");
            Assert.That(history[step].DownstreamFlow[offset] - history[0].DownstreamFlow[offset],
                Is.EqualTo(transmission * rise / z2).Within(smear * flowScale), $"downstream flow, step {step}");
        }

        var measured = history[first0 + 2].Downstream[offset] - p0.Downstream[offset];
        var reflected = history[first0 + 2].Upstream[n - offset] - p0.Upstream[n - offset] - rise;
        TestContext.Out.WriteLine($"transmitted Δp = {measured / rise:G8}·Δp0 (T = {transmission:G8}); reflected Δp = {reflected / rise:G8}·Δp0 (R = {reflection:G8})");
        Assert.That(reflected, Is.EqualTo(reflection * rise).Within(smear * rise));
    }

    [Test]
    public void PumpTransient()
    {
        var line = PumpLine(300);
        var solver = Start(line.Graph);
        var dt = SafeStep(solver);
        var n = line.Pipe.SegmentCount;
        var inletPressure0 = line.Pipe.Pressures[^1];
        var segmentDrop0 = line.Pipe.Pressures[^2] - line.Pipe.Pressures[^1];
        var speed = SegmentSpeeds(line.Pipe, Diameter, Wall)[^1];
        var defect = 1 - dt * SegmentSpeeds(line.Pipe, Diameter, Wall).Min() / (line.Pipe.Coordinates[1] - line.Pipe.Coordinates[0]);

        line.Consumer.SetBoundary(390);
        for (var step = 1; step <= 3 * n; step++)
        {
            solver.Step(dt, Tight);
            var pipeEnd = line.Pipe.OutletFlow.MassFlowRate;
            // Node balances: the junction stores nothing, the pump and the consumer carry the demand.
            Assert.That(line.Graph.Nodes[1].Model!.CalcFlow.MassFlowRate, Is.EqualTo(0).Within(1e-9), $"junction balance, step {step}");
            Assert.That(pipeEnd, Is.EqualTo(390).Within(1e-9), $"pipe outlet flow, step {step}");
            Assert.That(line.Pump.InletFlow.MassFlowRate, Is.EqualTo(390).Within(1e-9), $"pump flow, step {step}");
            Assert.That(line.Consumer.CalcFlow.MassFlowRate, Is.EqualTo(-390).Within(1e-9));
            Assert.That(line.Pump.InletFlow.Pressure, Is.EqualTo(line.Pipe.Pressures[^1]).Within(1e-6), "pump inlet pressure");
            Assert.That(line.Pump.OutletFlow.Pressure, Is.EqualTo(line.Consumer.CalcFlow.Pressure).Within(1e-6));
            // The pump keeps its steady law at the instantaneous flow.
            Assert.That(Math.Abs(line.Pump.SolveHydraulic().Factor), Is.LessThan(1e-4), $"pump law residual, step {step}");
            if (step == 1)
            {
                // The pipe end has just been hit by the flow step: only the outlet invariant knows the old flow, so the
                // pressure there drops by R·ΔG with the characteristic resistance R = (c/S)·(1 − ½Δt·s′) of the
                // trapezoid (the friction of the new flow over half a step, an O(Δt) error at a jump); the
                // interpolation foot adds the CFL defect share of one segment drop.
                var surge = CharacteristicResistance(line.Pipe, n - 1, speed, 300, dt, Diameter) * 90;
                var drop = inletPressure0 - line.Pipe.Pressures[^1];
                TestContext.Out.WriteLine($"pump inlet pressure drop {drop:G8} Pa, (c/S)·ΔG = {surge:G8} Pa");
                Assert.That(drop, Is.EqualTo(surge).Within(2 * defect * (surge + Math.Abs(segmentDrop0))));
                Assert.That(line.Pipe.InletFlow.MassFlowRate, Is.EqualTo(300).Within(1e-6));
            }
        }

        // The rarefaction reaches the producer after n steps, so that the pipe inlet flow rises towards 390.
        Assert.That(line.Pipe.InletFlow.MassFlowRate, Is.GreaterThan(305));
        Assert.That(line.Producer.CalcFlow.MassFlowRate, Is.EqualTo(line.Pipe.InletFlow.MassFlowRate).Within(1e-9));
        Assert.That(solver.Time, Is.EqualTo(3 * n * dt).Within(1e-9).Percent);

        // A new pump frequency applies at the next step and changes the pressure rise.
        var before = line.Pump.OutletFlow.Pressure - line.Pump.InletFlow.Pressure;
        line.Pump.RelativeFrequency = 1.05;
        solver.Step(dt, Tight);
        var after = line.Pump.OutletFlow.Pressure - line.Pump.InletFlow.Pressure;
        TestContext.Out.WriteLine($"pump rise {before:G8} Pa -> {after:G8} Pa at 1.05 of the nominal speed");
        Assert.That(after, Is.GreaterThan(before));
        Assert.That(Math.Abs(line.Pump.SolveHydraulic().Factor), Is.LessThan(1e-4));
    }

    /// <summary>
    /// Producer — wave pipe — <paramref name="valve"/> — wave pipe — pressure consumer; <paramref name="bypass"/> goes in
    /// parallel to the valve and is returned as <c>graph.Arcs[3].Model</c>.
    /// </summary>
    private static (Graph Graph, PipeModel Upstream, TArc Valve, PipeModel Downstream) ValveBetweenPipes<TArc>(TArc valve,
        ValveModel? bypass = null)
        where TArc : ArcModel
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        graph.AddNode(ConsumerModel.FromMassFlowRate(3, 0));
        graph.AddNode(ConsumerModel.FromPressure(4, Pin - 5e5));
        var upstream = WavePipe(7, Horizontal(5000, 1000));
        var downstream = WavePipe(8, Horizontal(5000, 1000));
        graph.AddArc(upstream, 1, 2);
        graph.AddArc(valve, 2, 3);
        graph.AddArc(downstream, 3, 4);
        if (bypass is not null)
            graph.AddArc(bypass, 2, 3);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        return (graph, upstream, valve, downstream);
    }

    // Closes the valve between two long wave pipes and opens it again on one solver. Without a bypass the closure splits
    // the two free nodes into two pressure blocks; the open bypass keeps one block and carries the whole flow. The
    // first closed layer is the valve step of ValveResistanceStep with the new flow equal to the bypass flow.
    [TestCase(false, TestName = "ValveClosureBetweenPipes_NoBypass")]
    [TestCase(true, TestName = "ValveClosureBetweenPipes_Bypass")]
    public void ValveClosureBetweenPipes(bool bypass)
    {
        // ξ = 3000 keeps the flow and thus the closing jump moderate.
        var (graph, upstream, valve, downstream) = ValveBetweenPipes(new ValveModel(20, Diameter, 3000),
            bypass ? new ValveModel(21, Diameter, 3000) : null);
        var hydraulic = new HydraulicSolver();
        var solver = new DynamicSolver(hydraulic);
        solver.InitializeOnGeometryGrid(graph);
        var dt = SafeStep(solver);
        var n = upstream.SegmentCount;

        solver.Step(dt, Tight);
        Assert.That(hydraulic.BlockCount, Is.EqualTo(1), "open valve");
        var g0 = upstream.OutletFlow.MassFlowRate;
        var up0 = upstream.Pressures.ToArray();
        var down0 = downstream.Pressures.ToArray();

        valve.Opening = 0;
        solver.Step(dt, Tight);
        var bypassFlow = bypass ? graph.Arcs[3].Model!.InletFlow.MassFlowRate : 0;
        var rise = upstream.Pressures[^1] - up0[^1];
        var fall = down0[0] - downstream.Pressures[0];
        TestContext.Out.WriteLine($"G0 = {g0:G8} kg/s, bypass {bypassFlow:G8} kg/s, rise {rise:G6} Pa, fall {fall:G6} Pa");
        Assert.That(hydraulic.BlockCount, Is.EqualTo(bypass ? 1 : 2));
        Assert.That(valve.InletFlow.MassFlowRate, Is.Zero);
        Assert.That(valve.OutletFlow.MassFlowRate, Is.Zero);
        Assert.That(valve.InletFlow.Pressure, Is.EqualTo(upstream.OutletFlow.Pressure));
        Assert.That(valve.OutletFlow.Pressure, Is.EqualTo(downstream.InletFlow.Pressure));
        Assert.That(upstream.OutletFlow.MassFlowRate, Is.EqualTo(bypassFlow).Within(1e-9));
        Assert.That(downstream.InletFlow.MassFlowRate, Is.EqualTo(bypassFlow).Within(1e-9));
        var (cu, cd) = (SegmentSpeeds(upstream, Diameter, Wall)[^1], SegmentSpeeds(downstream, Diameter, Wall)[0]);
        var (ru, rd) = (CharacteristicResistance(upstream, n - 1, cu, g0, dt, Diameter),
            CharacteristicResistance(downstream, 0, cd, g0, dt, Diameter));
        Assert.That(rise, Is.EqualTo(ru * (g0 - bypassFlow)).Within(0.01 * rise));
        Assert.That(fall, Is.EqualTo(rd * (g0 - bypassFlow)).Within(0.01 * fall));

        // Another step in the same mode reuses the structure.
        var closedSystem = hydraulic.System;
        solver.Step(dt, Tight);
        Assert.That(hydraulic.System, Is.SameAs(closedSystem));
        Assert.That(valve.InletFlow.MassFlowRate, Is.Zero);

        valve.Opening = 1;
        solver.Step(dt, Tight);
        Assert.That(hydraulic.System, Is.Not.SameAs(closedSystem));
        Assert.That(hydraulic.BlockCount, Is.EqualTo(1));
        Assert.That(valve.InletFlow.MassFlowRate, Is.GreaterThan(0));
        Assert.That(upstream.OutletFlow.MassFlowRate,
            Is.EqualTo(valve.InletFlow.MassFlowRate + (bypass ? graph.Arcs[3].Model!.InletFlow.MassFlowRate : 0)).Within(1e-9));
        Assert.That(Math.Abs(valve.SolveHydraulic().Factor), Is.LessThan(1e-4));
    }

    // Two parallel valves swap their states in one command: the number of closed arcs stays the same, yet the active
    // path changes and the structure must follow it.
    [Test]
    public void SwapParallelValves()
    {
        var second = new ValveModel(21, Diameter, 3000);
        var (graph, upstream, first, downstream) = ValveBetweenPipes(new ValveModel(20, Diameter, 3000), second);
        second.Opening = 0;
        var solver = Start(graph);
        var dt = SafeStep(solver);
        solver.Step(dt, Tight);
        Assert.That(second.InletFlow.MassFlowRate, Is.Zero);
        Assert.That(first.InletFlow.MassFlowRate, Is.GreaterThan(0));

        (first.Opening, second.Opening) = (0, 1);
        solver.Step(dt, Tight);
        Assert.That(first.OutletFlow.MassFlowRate, Is.Zero);
        Assert.That(first.InletFlow.MassFlowRate, Is.Zero);
        Assert.That(second.InletFlow.MassFlowRate, Is.GreaterThan(0));
        Assert.That(upstream.OutletFlow.MassFlowRate, Is.EqualTo(second.InletFlow.MassFlowRate).Within(1e-9));
        Assert.That(downstream.InletFlow.MassFlowRate, Is.EqualTo(second.OutletFlow.MassFlowRate).Within(1e-9));
        Assert.That(Math.Abs(second.SolveHydraulic().Factor), Is.LessThan(1e-4));
    }

    [Test]
    public void ValveResistanceStep()
    {
        var (graph, upstream, valve, downstream) = ValveBetweenPipes(new LocalResistanceModel(20, Diameter, 100));
        var solver = Start(graph);
        var dt = SafeStep(solver);
        var g0 = valve.InletFlow.MassFlowRate;
        var n = upstream.SegmentCount;
        var up0 = upstream.Pressures.ToArray();
        var down0 = downstream.Pressures.ToArray();
        TestContext.Out.WriteLine($"steady flow {g0:G8} kg/s, valve drop {valve.InletFlow.Pressure - valve.OutletFlow.Pressure:G6} Pa");

        valve.ResistanceCoefficient = 3000;
        solver.Step(dt, Tight);
        var g1 = valve.InletFlow.MassFlowRate;
        var rise = upstream.Pressures[^1] - up0[^1];
        var fall = down0[0] - downstream.Pressures[0];
        TestContext.Out.WriteLine($"after step 1: G = {g1:G8} kg/s, upstream rise {rise:G6} Pa, downstream fall {fall:G6} Pa");
        // The throttled valve passes less flow, the wave raises the pressure in front of it and lowers it behind it.
        Assert.That(g1, Is.LessThan(0.9 * g0).And.GreaterThan(0));
        Assert.That(upstream.OutletFlow.MassFlowRate, Is.EqualTo(g1).Within(1e-9));
        Assert.That(downstream.InletFlow.MassFlowRate, Is.EqualTo(g1).Within(1e-9));
        Assert.That(rise, Is.GreaterThan(0));
        Assert.That(fall, Is.GreaterThan(0));
        Assert.That(Math.Abs(valve.SolveHydraulic().Factor), Is.LessThan(1e-4), "valve law residual at the new coefficient");
        // The wave amplitude of each pipe is R·ΔG with the characteristic resistance R = (c/S)·(1 − ½Δt·s′) of the
        // trapezoid; friction relaxes it only slowly.
        var (cu, cd) = (SegmentSpeeds(upstream, Diameter, Wall)[^1], SegmentSpeeds(downstream, Diameter, Wall)[0]);
        var (ru, rd) = (CharacteristicResistance(upstream, n - 1, cu, g0, dt, Diameter),
            CharacteristicResistance(downstream, 0, cd, g0, dt, Diameter));
        Assert.That(rise, Is.EqualTo(ru * (g0 - g1)).Within(0.01 * rise));
        Assert.That(fall, Is.EqualTo(rd * (g0 - g1)).Within(0.01 * fall));
        Assert.That(upstream.InletFlow.MassFlowRate, Is.EqualTo(g0).Within(1e-6));
        Assert.That(downstream.OutletFlow.MassFlowRate, Is.EqualTo(g0).Within(1e-6));

        // The waves leave the valve in both directions at the speed c: after j more steps the points j segments
        // away have the full amplitude.
        for (var j = 1; j <= 3; j++)
        {
            solver.Step(dt, Tight);
            var upRise = upstream.Pressures[n - j] - up0[n - j];
            var downFall = down0[j] - downstream.Pressures[j];
            TestContext.Out.WriteLine($"j = {j}: upstream Δp {upRise:G6} Pa, downstream Δp {-downFall:G6} Pa");
            Assert.That(upRise, Is.GreaterThan(0.9 * rise), $"upstream wave at {j} segments");
            Assert.That(downFall, Is.GreaterThan(0.9 * fall), $"downstream wave at {j} segments");
        }

        Assert.That(upstream.Pressures[0], Is.EqualTo(up0[0]), "the inlet is still quiet");
        Assert.That(upstream.Pressures[n - 4] - up0[n - 4], Is.LessThan(0.1 * rise), "the wave has not gone beyond j segments");
    }

    [Test]
    public void QuasiSteadyPipeFollowsLaw()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        var consumer = ConsumerModel.FromMassFlowRate(3, 300);
        graph.AddNode(consumer);
        var wave = WavePipe(7, Horizontal(10_000, 1000));
        var quasi = new PipeModel(8, new PipeGeometry(2000, Diameter, Roughness, 500,
            [new ElevationPoint(0, 0), new ElevationPoint(1000, 15), new ElevationPoint(2000, 5)]));
        graph.AddArc(wave, 1, 2);
        graph.AddArc(quasi, 2, 3);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        Assert.That(quasi.Mode, Is.EqualTo(PipeMode.QuasiSteady));
        var solver = Start(graph);
        var dt = SafeStep(solver);

        var n = wave.SegmentCount;
        for (var step = 1; step < n; step++)
        {
            // The demand changes at every step, so that the wave pipe keeps lagging behind it.
            var demand = 300 + 60 * Math.Sin(step);
            consumer.SetBoundary(demand);
            solver.Step(dt, Tight);
            // Every segment carries the instantaneous demand and satisfies its steady law at the solved pressures.
            for (var k = 0; k < quasi.SegmentCount; k++)
            {
                Assert.That(quasi.Steady().GetSegmentMassFlowRate(k), Is.EqualTo(demand).Within(1e-9), $"flow of segment {k}, step {step}");
                var residual = quasi.Steady().SolveSegment(k, quasi.Pressures[k], quasi.Pressures[k + 1], demand).Factor;
                Assert.That(Math.Abs(residual), Is.LessThan(1e-4), $"law residual of segment {k}, step {step}");
            }

            Assert.That(quasi.Pressures[0], Is.EqualTo(wave.Pressures[^1]).Within(1e-6));
            Assert.That(quasi.InletFlow.MassFlowRate, Is.EqualTo(demand).Within(1e-9));
            Assert.That(wave.OutletFlow.MassFlowRate, Is.EqualTo(demand).Within(1e-9));
            // The wave pipe, in contrast, has not yet felt the demand at its inlet: interpolation passes a signal
            // one cell per step with the share δ ≈ 1e-3 of the CFL defect, i.e. δ^n ≪ 1e-9 of the jump at the inlet.
            Assert.That(wave.InletFlow.MassFlowRate, Is.EqualTo(300).Within(1e-6), $"wave pipe inlet flow, step {step}");
        }
    }

    /// <summary>Producer — valve 20 — wave pipe 7 — <paramref name="outletValve"/> — pressure consumer, after the steady solve.</summary>
    private static (Graph Graph, ValveModel InletValve, PipeModel Pipe, TArc OutletValve) ValveWavePipeValveLine<TArc>(
        TArc outletValve) where TArc : ArcModel
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        graph.AddNode(ConsumerModel.FromMassFlowRate(3, 0));
        graph.AddNode(ConsumerModel.FromPressure(4, Pin - 5e5));
        var inletValve = new ValveModel(20, Diameter, 100);
        var pipe = WavePipe(7, Horizontal(10_000, 1000));
        graph.AddArc(inletValve, 1, 2);
        graph.AddArc(pipe, 2, 3);
        graph.AddArc(outletValve, 3, 4);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        return (graph, inletValve, pipe, outletValve);
    }

    [Test]
    public void ValveWavePipeValve()
    {
        var (graph, inletValve, pipe, outletValve) = ValveWavePipeValveLine(new LocalResistanceModel(21, Diameter, 100));
        var solver = Start(graph);
        var dt = SafeStep(solver);
        var g0 = pipe.InletFlow.MassFlowRate;
        var n = pipe.SegmentCount;

        outletValve.ResistanceCoefficient = 400;
        var maxDifference = 0.0;
        double final = 0;
        for (var step = 1; step <= 6 * n; step++)
        {
            solver.Step(dt, Tight);
            var difference = pipe.InletFlow.MassFlowRate - pipe.OutletFlow.MassFlowRate;
            maxDifference = Math.Max(maxDifference, Math.Abs(difference));
            // The end flows belong to the valves on both sides.
            Assert.That(inletValve.OutletFlow.MassFlowRate, Is.EqualTo(pipe.InletFlow.MassFlowRate).Within(1e-9));
            Assert.That(outletValve.InletFlow.MassFlowRate, Is.EqualTo(pipe.OutletFlow.MassFlowRate).Within(1e-9));
            if (step == 1)
            {
                TestContext.Out.WriteLine($"step 1: Gin = {pipe.InletFlow.MassFlowRate:G8}, Gout = {pipe.OutletFlow.MassFlowRate:G8}, steady {g0:G8} kg/s");
                // The outlet valve throttles at once, the inlet valve only through the wave.
                Assert.That(pipe.OutletFlow.MassFlowRate, Is.LessThan(0.9 * g0));
                Assert.That(pipe.InletFlow.MassFlowRate - pipe.OutletFlow.MassFlowRate, Is.GreaterThan(0.1 * g0));
            }

            final = difference;
        }

        TestContext.Out.WriteLine($"max |Gin − Gout| = {maxDifference:G6} kg/s, last = {final:G6} kg/s");
        Assert.That(pipe.OutletFlow.MassFlowRate, Is.LessThan(g0), "the throttled line passes less flow");
        Assert.That(maxDifference, Is.GreaterThan(0.1 * g0));
    }

    // Both valves of a flowing wave pipe close at once: the pipe is cut off from every given pressure, yet its own
    // characteristics support both ends, so no temporary reference is needed and both end nodes stay free rows. The
    // stopped flow raises the pressure at the outlet and lowers it at the inlet; an offtake then drains the stored mass.
    [Test]
    public void TrappedWavePipe()
    {
        var (graph, inletValve, pipe, outletValve) = ValveWavePipeValveLine(new ValveModel(21, Diameter, 100));
        var hydraulic = new HydraulicSolver();
        var solver = new DynamicSolver(hydraulic);
        solver.InitializeOnGeometryGrid(graph);
        var dt = SafeStep(solver);
        Assert.That(pipe.InletFlow.MassFlowRate, Is.GreaterThan(0));
        var before = pipe.Pressures.ToArray();

        (inletValve.Opening, outletValve.Opening) = (0, 0);
        solver.Step(dt, Tight);
        Assert.That(hydraulic.System!.RowCount, Is.EqualTo(2));
        Assert.That(pipe.Pressures[0], Is.LessThan(before[0]));
        Assert.That(pipe.Pressures[^1], Is.GreaterThan(before[^1]));
        Assert.That(pipe.InletFlow.MassFlowRate, Is.EqualTo(0).Within(1e-9));
        Assert.That(pipe.OutletFlow.MassFlowRate, Is.EqualTo(0).Within(1e-9));
        Assert.That(inletValve.OutletFlow.MassFlowRate, Is.Zero);
        Assert.That(outletValve.InletFlow.MassFlowRate, Is.Zero);

        ((ConsumerModel)graph.Nodes[2].Model!).SetBoundary(1);
        Assert.DoesNotThrow(() => solver.Step(dt, Tight));
        Assert.That(pipe.OutletFlow.MassFlowRate, Is.EqualTo(1).Within(1e-9));
        Assert.That(pipe.InletFlow.MassFlowRate, Is.EqualTo(0).Within(1e-9));
    }

    // The steady equilibrium of the wave grids before the first step has no storage: a pipe cut off on both sides
    // before Initialize has no given pressure and is rejected.
    [Test]
    public void SteadyWaveInitializationNeedsPressure()
    {
        var (graph, inletValve, _, outletValve) = ValveWavePipeValveLine(new ValveModel(21, Diameter, 100));
        (inletValve.Opening, outletValve.Opening) = (0, 0);
        var solver = new DynamicSolver(new HydraulicSolver());
        Assert.Throws<ArgumentException>(() => solver.InitializeOnGeometryGrid(graph));
    }

    [Test]
    public void ParallelWavePipes()
    {
        // Identical pipes between the same nodes share the demand equally and keep identical profiles.
        var identical = ParallelLine(Horizontal(10_000, 1000), Wall);
        var solver = Start(identical.Graph);
        var dt = SafeStep(solver);
        var n = identical.First.SegmentCount;
        identical.Consumer.SetBoundary(480);
        for (var step = 1; step <= 2 * n; step++)
        {
            solver.Step(dt, Tight);
            Assert.That(identical.First.MassFlowRates, Is.EqualTo(identical.Second.MassFlowRates).Within(1e-9), $"flows, step {step}");
            Assert.That(identical.First.Pressures, Is.EqualTo(identical.Second.Pressures).Within(1e-6), $"pressures, step {step}");
            Assert.That(identical.First.OutletFlow.MassFlowRate, Is.EqualTo(240).Within(1e-9), $"outlet flow, step {step}");
            Assert.That(identical.Producer.CalcFlow.MassFlowRate,
                Is.EqualTo(identical.First.InletFlow.MassFlowRate + identical.Second.InletFlow.MassFlowRate).Within(1e-9));
        }

        // Different pipes: every pipe obeys its own end invariants and the nodes balance the sums.
        var geometry = new PipeGeometry(5000, 0.3, Roughness, 1000, [new ElevationPoint(0, 0), new ElevationPoint(5000, 20)]);
        var wall = new PipeWall(0.0048, Wall.YoungModulus, Wall.PoissonRatio);
        var mixed = ParallelLine(geometry, wall);
        var twin = new PipeModel(mixed.Second.Id, geometry, PipeMode.Wave, wall);
        twin.InletFlow = mixed.Second.InletFlow;
        twin.OutletFlow = mixed.Second.OutletFlow;
        twin.SetSteadyProfile(mixed.Second.Pressures.ToArray(),
            Enumerable.Range(0, twin.SegmentCount).Select(mixed.Second.Steady().GetSegmentMassFlowRate).ToArray());
        solver = Start(mixed.Graph);
        dt = SafeStep(solver);
        var twinWave = twin.NewWave();
        twinWave.Build(dt);
        twinWave.Activate();
        var ends = twinWave.PrepareStep();
        var demand = mixed.Consumer.CalcFlow.MassFlowRate;
        mixed.Consumer.SetBoundary(-demand * 1.3);
        solver.Step(dt, Tight);

        var nodePressure = mixed.Consumer.CalcFlow.Pressure;
        Assert.That(mixed.First.Pressures[^1], Is.EqualTo(nodePressure).Within(1e-6));
        Assert.That(mixed.Second.Pressures[^1], Is.EqualTo(nodePressure).Within(1e-6));
        Assert.That(mixed.First.OutletFlow.MassFlowRate + mixed.Second.OutletFlow.MassFlowRate,
            Is.EqualTo(-demand * 1.3).Within(1e-9));
        Assert.That(mixed.Producer.CalcFlow.MassFlowRate,
            Is.EqualTo(mixed.First.InletFlow.MassFlowRate + mixed.Second.InletFlow.MassFlowRate).Within(1e-9));
        var secondInlet = ends.InletFlow + ends.InletByInlet * Pin;
        var secondOutlet = ends.OutletFlow + ends.OutletByOutlet * nodePressure;
        TestContext.Out.WriteLine($"narrow pipe: Gin = {mixed.Second.InletFlow.MassFlowRate:G10} vs {secondInlet:G10}, Gout = {mixed.Second.OutletFlow.MassFlowRate:G10} vs {secondOutlet:G10}");
        Assert.That(mixed.Second.InletFlow.MassFlowRate, Is.EqualTo(secondInlet).Within(1e-9));
        Assert.That(mixed.Second.OutletFlow.MassFlowRate, Is.EqualTo(secondOutlet).Within(1e-9));
    }

    private sealed record Parallel(Graph Graph, PipeModel First, PipeModel Second, ProducerModel Producer, ConsumerModel Consumer);

    /// <summary>Producer at 5 MPa — two wave pipes in parallel (the first is the 10 km base pipe) — consumer of 400 kg/s.</summary>
    private static Parallel ParallelLine(PipeGeometry secondGeometry, PipeWall secondWall)
    {
        var graph = new Graph();
        var producer = ProducerModel.FromPressure(1, Pin, Mix, Temperature);
        var consumer = ConsumerModel.FromMassFlowRate(2, 400);
        graph.AddNode(producer);
        graph.AddNode(consumer);
        var first = WavePipe(7, Horizontal(10_000, 1000));
        var second = new PipeModel(8, secondGeometry, PipeMode.Wave, secondWall);
        graph.AddArc(first, 1, 2);
        graph.AddArc(second, 1, 2);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        return new Parallel(graph, first, second, producer, consumer);
    }
}
