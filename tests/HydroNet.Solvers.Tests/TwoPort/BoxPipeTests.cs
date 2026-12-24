using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Pipes;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.TwoPort;

/// <summary>
/// Checks of the two-port contract with an element whose ends are coupled (Preissmann box scheme): exact end
/// derivatives including the cross terms, the condensed nodal step solving the full discrete system, exact mass
/// balance, and zero and reverse flow without limiters (stage 4.1, part 7).
/// </summary>
public class BoxPipeTests
{
    private const double Speed = 1100, Lambda = 0.02, Rho = Density;

    private static BoxPipe Box(long id, double length, int segments, double theta = 0.5) =>
        new(id, length, segments, Diameter, Speed, Rho, Lambda, theta);

    /// <summary>
    /// Y from <see cref="ITwoPortArc.Linearize"/> at a converged interior equals the central difference of the end
    /// flows of the locally solved pipe, including ∂G_вх/∂p_вых and ∂G_вых/∂p_вх, which the network must not drop.
    /// </summary>
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(4)]
    [TestCase(16)]
    public void EndDerivativesMatchFiniteDifferences(int segments)
    {
        var pipe = Box(1, 2000, segments);
        pipe.InletFlow = new Flow(5e6, 300);
        pipe.InitializeSteady();
        var dt = 0.4 * pipe.SegmentLength / Speed * segments;
        var (pa, pb) = (5.02e6, 4.97e6);

        var y = Converge(pipe, dt, pa, pb);
        var h = 10.0;
        var (inPlus, outPlus) = EndFlows(pipe, dt, pa + h, pb);
        var (inMinus, outMinus) = EndFlows(pipe, dt, pa - h, pb);
        var (inUp, outUp) = EndFlows(pipe, dt, pa, pb + h);
        var (inDown, outDown) = EndFlows(pipe, dt, pa, pb - h);
        var fd = new[]
        {
            (inPlus - inMinus) / (2 * h), (inUp - inDown) / (2 * h),
            (outPlus - outMinus) / (2 * h), (outUp - outDown) / (2 * h)
        };
        var exact = new[] { y.InletByInlet, y.InletByOutlet, y.OutletByInlet, y.OutletByOutlet };
        TestContext.Out.WriteLine($"S = {segments}: Y = [{exact[0]:G6} {exact[1]:G6}; {exact[2]:G6} {exact[3]:G6}], " +
                                  $"|Y_AB/Y_AA| = {Math.Abs(exact[1] / exact[0]):G3}");
        for (var i = 0; i < 4; i++)
            Assert.That(exact[i], Is.EqualTo(fd[i]).Within(1e-6 * Math.Abs(exact[0])), $"entry {i}");
        Assert.That(Math.Abs(y.InletByOutlet), Is.GreaterThan(1e-6 * Math.Abs(y.InletByInlet)), "ends are coupled");
    }

    [Test]
    public void PivotedCorrectionSatisfiesLinearizedEquationsAtLowCourantNumber()
    {
        var pipe = Box(1, 1000, 2);
        pipe.InletFlow = new Flow(5e6, 300);
        pipe.InitializeSteady();
        pipe.BeginStep(0.5 * pipe.SegmentLength / Speed);
        var (a, b) = (pipe.Pressures[0], pipe.Pressures[^1]);
        Assert.That(pipe.Linearize(a, b).LocalResidual, Is.LessThan(1e-6));

        pipe.Correct(1, 0);

        Assert.That(pipe.Linearize(a + 1, b).LocalResidual, Is.LessThan(1e-6));
    }

    /// <summary>
    /// Producer — MOC wave pipe 10 km — junction — box pipe 600 m — junction — valve — pressure consumer. The valve
    /// is throttled; every accepted layer of the box pipe satisfies all its scheme equations, the valve law and the
    /// node balances hold, the box pipe keeps its mass exactly, and the local Newton residuals fall quadratically.
    /// </summary>
    [Test]
    public void CondensedStepSolvesFullDiscreteSystem()
    {
        var (graph, wave, box, valve) = MixedLine(boxSegments: 3);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        var dt = solver.TimeStep;
        var mass = box.StoredMass();
        var drift = 0.0;
        var maxIterations = 0;
        valve.ResistanceCoefficient = 4000;
        for (var step = 0; step < 60; step++)
        {
            var (oldP, oldG) = (box.Pressures.ToArray(), box.Flows.ToArray());
            solver.Step(dt, Tight);

            var layer = box.LayerResidual(box.Pressures, box.Flows, oldP, oldG, dt);
            Assert.That(layer, Is.LessThanOrEqualTo(Tight.PressureAccuracy), $"scheme equations at step {step}");
            Assert.That(Math.Abs(valve.SolveHydraulic().Factor), Is.LessThan(1e-4), "valve law");
            Assert.That(wave.OutletFlow.MassFlowRate, Is.EqualTo(box.InletFlow.MassFlowRate).Within(1e-9), "junction 2");
            Assert.That(box.OutletFlow.MassFlowRate, Is.EqualTo(valve.InletFlow.MassFlowRate).Within(1e-9), "junction 3");

            // Σ continuity over the segments: ΔM = Δt·[θ(G_0 − G_S) + (1 − θ)(Ğ_0 − Ğ_S)] with θ = ½.
            var newMass = box.StoredMass();
            var inflow = dt * 0.5 * (box.Flows[0] - box.Flows[^1] + oldG[0] - oldG[^1]);
            drift = Math.Max(drift, Math.Abs(newMass - mass - inflow));
            mass = newMass;

            maxIterations = Math.Max(maxIterations, box.History.Count);
            if (step < 3)
                TestContext.Out.WriteLine($"step {step}: local residuals {string.Join(", ", box.History.Select(r => r.ToString("G3")))} Pa");
        }

        TestContext.Out.WriteLine($"mass drift per step ≤ {drift:G3} kg, at most {maxIterations} linearizations per step, " +
                                  $"G = {valve.InletFlow.MassFlowRate:G6} kg/s");
        Assert.That(drift, Is.LessThan(1e-9 * Math.Abs(mass)), "mass conservation to round-off");
        // The first step needs the most: the valve coefficient jumps 40-fold; later steps take four corrections.
        Assert.That(maxIterations, Is.LessThanOrEqualTo(8));
    }

    /// <summary>
    /// A box pipe between two pressure nodes starts at rest (G = 0 everywhere: f′(0) = 0, the steady law has no
    /// flow derivative) and the pressure difference is then reversed: no clipping, the flow changes sign, the scheme
    /// holds every step.
    /// </summary>
    [Test]
    public void StartsAtRestAndReversesWithoutLimiters()
    {
        var graph = new Graph();
        var left = ProducerModel.FromPressure(1, Pin, Mix, Temperature);
        var right = ConsumerModel.FromPressure(2, Pin);
        graph.AddNode(left);
        graph.AddNode(right);
        var box = Box(10, 1000, 5);
        graph.AddArc(box, 1, 2);
        Bind(graph);
        box.InletFlow = box.InletFlow with { Pressure = Pin, MassFlowRate = 0 };
        box.OutletFlow = box.OutletFlow with { Pressure = Pin, MassFlowRate = 0 };
        box.InitializeSteady();

        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        var dt = box.SegmentLength / Speed;
        right.SetBoundary(Pin - 2e5);
        var history = new List<double>();
        for (var step = 0; step < 400; step++)
        {
            if (step == 200)
                right.SetBoundary(Pin + 2e5);
            var (oldP, oldG) = (box.Pressures.ToArray(), box.Flows.ToArray());
            solver.Step(dt, Tight);
            Assert.That(box.LayerResidual(box.Pressures, box.Flows, oldP, oldG, dt), Is.LessThanOrEqualTo(Tight.PressureAccuracy));
            history.Add(box.Flows[0]);
        }

        TestContext.Out.WriteLine($"G_вх after 200 steps {history[199]:G6} kg/s, after 400 steps {history[^1]:G6} kg/s");
        Assert.That(history[199], Is.GreaterThan(100), "forward flow");
        Assert.That(history[^1], Is.LessThan(-100), "reversed flow");
    }

    /// <summary>
    /// The dead end behind the box pipe: a free node with zero demand. G_S = 0 holds exactly at every step while the
    /// interior oscillates through zero; the nodal matrix stays regular without a reference pressure there.
    /// </summary>
    [Test]
    public void DeadEndNeedsNoReferencePressure()
    {
        var graph = new Graph();
        var source = ProducerModel.FromPressure(1, Pin, Mix, Temperature);
        graph.AddNode(source);
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        var box = Box(10, 3000, 6);
        graph.AddArc(box, 1, 2);
        Bind(graph);
        box.InletFlow = box.InletFlow with { Pressure = Pin, MassFlowRate = 0 };
        box.OutletFlow = box.OutletFlow with { Pressure = Pin, MassFlowRate = 0 };
        box.InitializeSteady();

        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        var dt = box.SegmentLength / Speed;
        source.SetBoundary(Pin + 3e5);
        var extremes = (Min: double.MaxValue, Max: double.MinValue);
        for (var step = 0; step < 120; step++)
        {
            solver.Step(dt, Tight);
            Assert.That(box.Flows[^1], Is.EqualTo(0).Within(1e-9), "dead end");
            extremes = (Math.Min(extremes.Min, box.Flows[3]), Math.Max(extremes.Max, box.Flows[3]));
        }

        TestContext.Out.WriteLine($"mid-pipe flow oscillates in [{extremes.Min:G4}, {extremes.Max:G4}] kg/s, " +
                                  $"dead-end pressure {box.Pressures[^1]:G8} Pa");
        Assert.That(extremes.Min, Is.LessThan(0));
        Assert.That(extremes.Max, Is.GreaterThan(0));
    }

    /// <summary>
    /// Instant valve closure in front of a box pipe at Cr = 1, θ = ½: the box scheme carries the Joukowsky jump
    /// (c/S)·ΔG to the reservoir without loss over a short time (friction is small over 5 km).
    /// </summary>
    [Test]
    public void JoukowskyJumpAtCourantOne()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        graph.AddNode(ConsumerModel.FromPressure(3, Pin - 3e5));
        var box = Box(10, 5000, 10);
        var valve = new LocalResistanceModel(20, Diameter, 100);
        graph.AddArc(box, 1, 2);
        graph.AddArc(valve, 2, 3);
        Bind(graph);
        StartFlow(box, 300);
        new HydraulicSolver().Solve(graph, Tight);
        box.InitializeSteady();
        var g0 = box.Flows[^1];
        var before = box.Pressures[^1];

        var solver = new DynamicSolver(new HydraulicSolver());
        solver.InitializeOnGeometryGrid(graph);
        valve.ResistanceCoefficient = 1e9;
        solver.Step(box.SegmentLength / Speed, Tight);
        var g1 = box.Flows[^1];
        var rise = box.Pressures[^1] - before;
        var joukowsky = Speed / box.Area * (g0 - g1);
        TestContext.Out.WriteLine($"G {g0:G6} → {g1:G6} kg/s, rise {rise:G6} Pa, (c/S)ΔG = {joukowsky:G6} Pa");
        Assert.That(rise, Is.EqualTo(joukowsky).Within(0.01 * joukowsky));
    }

    /// <summary>
    /// Wave pipes decouple their ends: in a tree of wave pipes every free node is its own 1×1 block of the nodal
    /// matrix, while a box pipe couples its ends. The block structure is what a block-aware linear solver can use.
    /// </summary>
    [Test]
    public void WavePipesSplitTheNodalMatrixIntoBlocks()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(0, Pin, Mix, Temperature));
        for (var i = 1; i <= 7; i++)
            graph.AddNode(ConsumerModel.FromMassFlowRate(i, 2));
        for (var i = 1; i <= 7; i++)
            graph.AddArc(WavePipe(100 + i, Horizontal(2000, 500)), (i - 1) / 2, i);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);

        var nodal = new HydraulicSolver();
        var solver = new DynamicSolver(nodal);
        solver.InitializeOnGeometryGrid(graph);
        solver.Step(solver.TimeStep, Tight);
        Assert.That(nodal.System!.RowCount, Is.EqualTo(7), "no extra nodes for wave ends");
        Assert.That(nodal.System.NonZeroCount, Is.EqualTo(7), "diagonal: seven independent blocks");

        var (mixed, _, _, _) = MixedLine(boxSegments: 2);
        var coupled = new HydraulicSolver();
        var mixedSolver = new DynamicSolver(coupled);
        mixedSolver.InitializeOnGeometryGrid(mixed);
        mixedSolver.Step(mixedSolver.TimeStep, Tight);
        Assert.That(coupled.System!.RowCount, Is.EqualTo(2));
        Assert.That(coupled.System.NonZeroCount, Is.EqualTo(4), "the box pipe couples its two free ends");
    }

    /// <summary>Producer — MOC pipe — box pipe — valve — pressure consumer, solved to a steady state.</summary>
    /// <summary>
    /// The limit Δt → ∞ after the end pressures change. From a steady old layer one huge step gives the steady flow
    /// of the new drop for any θ: the old-layer terms cancel. From a transient old layer (here one second after the
    /// change) only θ = 1 does; with θ = ½ the trapezoid keeps half the weight on the old layer, and the end flows
    /// stay off the steady value by a large part of the change.
    /// </summary>
    [TestCase(1.0, false, true)]
    [TestCase(0.5, false, true)]
    [TestCase(1.0, true, true)]
    [TestCase(0.5, true, false)]
    public void InfiniteStepGivesSteadyFlow(double theta, bool transientOldLayer, bool steady)
    {
        const double length = 5000, inlet = 5e6, oldFlow = 300;
        var box = Box(8, length, 10, theta);
        box.InletFlow = new Flow(inlet, oldFlow);
        box.OutletFlow = new Flow(inlet, oldFlow);
        box.InitializeSteady();
        var outlet = box.Pressures[^1] - 1e5;

        // Steady flow of the new drop by the pipe's own steady law.
        box.OutletFlow = box.OutletFlow with { Pressure = outlet };
        var flow = oldFlow;
        for (var i = 0; i < 50; i++)
        {
            box.InletFlow = box.InletFlow with { MassFlowRate = flow };
            var law = box.SolveHydraulic();
            flow -= law.Factor / law.FlowRateDerivative;
        }

        if (transientOldLayer)
        {
            Converge(box, 1, inlet, outlet);
            box.CompleteStep();
        }

        // Continuity is scaled by c²Δt/(SΔx), so at a huge step its round-off grows with Δt: iterate a fixed number of
        // times and check the end flows instead of the local residual.
        box.BeginStep(1e6);
        var l = box.Linearize(inlet, outlet);
        for (var i = 0; i < 30; i++)
        {
            box.Correct(0, 0);
            l = box.Linearize(inlet, outlet);
        }

        TestContext.Out.WriteLine(
            $"θ = {theta}, transient old layer {transientOldLayer}: steady {flow:F6}, end flows {l.InletFlow:F6} / {l.OutletFlow:F6} kg/s");
        if (steady)
        {
            Assert.That(l.InletFlow, Is.EqualTo(flow).Within(1e-5 * flow));
            Assert.That(l.OutletFlow, Is.EqualTo(flow).Within(1e-5 * flow));
        }
        else
        {
            Assert.That(Math.Abs(l.InletFlow - flow), Is.GreaterThan(0.1 * Math.Abs(flow - oldFlow)));
        }
    }

    /// <summary>
    /// A user step of five inner steps fails in the third: the time, the graph, the wave profile and the box layer are
    /// as before the step, and the next step equals bitwise the same step of a run without the failure.
    /// </summary>
    [Test]
    public void StepRollsBackWhenAnInnerStepFails()
    {
        var (graph, wave, box, valve) = MixedLine(boxSegments: 3);
        var (clean, _, _, cleanValve) = MixedLine(boxSegments: 3);
        var solver = new DynamicSolver(new HydraulicSolver());
        var reference = new DynamicSolver(new HydraulicSolver());
        var dt = solver.InitializeOnGeometryGrid(graph);
        reference.InitializeOnGeometryGrid(clean);
        valve.ResistanceCoefficient = cleanValve.ResistanceCoefficient = 4000;
        solver.Step(dt, Tight);
        reference.Step(dt, Tight);
        var before = Bits(graph, solver);
        var profile = wave.Pressures.ToArray();
        var layer = box.Pressures.ToArray();

        box.OnBeginStep = call => { if (call == 3) throw new InvalidOperationException("inner step 3 fails"); };
        Assert.Throws<InvalidOperationException>(() => solver.Step(5 * dt, Tight));
        box.OnBeginStep = null;

        Assert.That(Bits(graph, solver), Is.EqualTo(before));
        Assert.That(wave.Pressures, Is.EqualTo(profile));
        Assert.That(box.Pressures, Is.EqualTo(layer));
        solver.Step(5 * dt, Tight);
        reference.Step(5 * dt, Tight);
        Assert.That(Bits(graph, solver), Is.EqualTo(Bits(clean, reference)));
    }

    // A two-port the user step cannot roll back is rejected before the equilibrium pass writes anything: the graph
    // and the pipe descriptions keep the user's steady solution (spec decision 13).
    [Test]
    public void NonRestorableTwoPortRejectedBeforeGraphChanges()
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        graph.AddNode(ConsumerModel.FromMassFlowRate(3, 0));
        graph.AddNode(ConsumerModel.FromPressure(4, Pin - 6e5));
        var wave = WavePipe(7, Horizontal(10_000, 1000));
        var box = Box(8, 600, 3);
        graph.AddArc(wave, 1, 2);
        graph.AddArc(new NonRestorablePort(box), 2, 3);
        graph.AddArc(new ValveModel(20, Diameter, 100), 3, 4);
        Bind(graph);
        StartFlow(box, 300);
        new HydraulicSolver().Solve(graph, Tight);
        var solver = new DynamicSolver(new HydraulicSolver());
        var before = Bits(graph, solver);
        var profile = wave.Pressures.ToArray();

        Assert.Throws<ArgumentException>(() =>
            solver.Initialize(graph, new WaveOptions { MaxSegmentLength = 500, Hydraulic = Tight }));

        Assert.That(Bits(graph, solver), Is.EqualTo(before));
        Assert.That(wave.Pressures, Is.EqualTo(profile));
    }

    /// <summary>The test Preissmann pipe without <see cref="IRestorableArc"/>.</summary>
    private sealed class NonRestorablePort(BoxPipe inner) : IArcModel, IHydraulicSolver, ITwoPortArc
    {
        public long Id => inner.Id;
        public Flow InletFlow { get => inner.InletFlow; set => inner.InletFlow = value; }
        public Flow OutletFlow { get => inner.OutletFlow; set => inner.OutletFlow = value; }
        public double GetOutletTemperature(double inletTemperature) => inletTemperature;
        public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;
        public ArcParameters SolveHydraulic() => inner.SolveHydraulic();
        public bool HasDecoupledEnds => inner.HasDecoupledEnds;
        public void BeginStep(double timeStep) => inner.BeginStep(timeStep);
        public PortLinearization Linearize(double inletPressure, double outletPressure) =>
            inner.Linearize(inletPressure, outletPressure);
        public void Correct(double inletPressureCorrection, double outletPressureCorrection) =>
            inner.Correct(inletPressureCorrection, outletPressureCorrection);
        public void CompleteStep() => inner.CompleteStep();
    }

    [Test]
    public void CancellationRollsBackUserStep()
    {
        var (graph, _, box, valve) = MixedLine(boxSegments: 3);
        var solver = new DynamicSolver(new HydraulicSolver());
        var dt = solver.InitializeOnGeometryGrid(graph);
        valve.ResistanceCoefficient = 4000;
        var before = Bits(graph, solver);
        using var cancellation = new CancellationTokenSource();
        box.OnBeginStep = call => { if (call == 2) cancellation.Cancel(); };

        Assert.Throws<OperationCanceledException>(() => solver.Step(5 * dt, Tight, cancellation.Token));

        Assert.That(Bits(graph, solver), Is.EqualTo(before));
    }

    internal static (Graph Graph, PipeModel Wave, BoxPipe Box, LocalResistanceModel Valve) MixedLine(int boxSegments)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 0));
        graph.AddNode(ConsumerModel.FromMassFlowRate(3, 0));
        graph.AddNode(ConsumerModel.FromPressure(4, Pin - 6e5));
        var wave = WavePipe(7, Horizontal(10_000, 1000));
        var box = Box(8, 600, boxSegments);
        var valve = new LocalResistanceModel(20, Diameter, 100);
        graph.AddArc(wave, 1, 2);
        graph.AddArc(box, 2, 3);
        graph.AddArc(valve, 3, 4);
        Bind(graph);
        StartFlow(box, 300);
        new HydraulicSolver().Solve(graph, Tight);
        box.InitializeSteady();
        return (graph, wave, box, valve);
    }

    /// <summary>
    /// Initial guess of the steady solve: the quadratic steady law has F_G = 0 at G = 0 and no zero-flow secant
    /// (stage 4.1, part 7, § 6 item 2), unlike the transient two-port.
    /// </summary>
    private static void StartFlow(BoxPipe box, double flow)
    {
        box.InletFlow = box.InletFlow with { MassFlowRate = flow };
        box.OutletFlow = box.OutletFlow with { MassFlowRate = flow };
    }

    /// <summary>Iterates the element alone at fixed end pressures until its local residual vanishes.</summary>
    private static PortLinearization Converge(BoxPipe pipe, double dt, double inlet, double outlet)
    {
        pipe.BeginStep(dt);
        var l = pipe.Linearize(inlet, outlet);
        // The residuals reach round-off of the pressures, ε·5 MPa ≈ 1e-9 Pa, after two or three corrections.
        for (var i = 0; i < 20 && l.LocalResidual > 1e-8; i++)
        {
            pipe.Correct(0, 0);
            l = pipe.Linearize(inlet, outlet);
        }

        Assert.That(l.LocalResidual, Is.LessThanOrEqualTo(1e-8));
        return l;
    }

    private static (double Inlet, double Outlet) EndFlows(BoxPipe pipe, double dt, double inlet, double outlet)
    {
        var l = Converge(pipe, dt, inlet, outlet);
        return (l.InletFlow, l.OutletFlow);
    }
}
