using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Waves;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Transport;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Transport;

public class WaveTransportTests
{
    private static readonly OilPassport Heavy = new(2, 1, 960, ReferencePressure, BulkModulus,
        new ViscosityData.Constant(Viscosity), 2000, 260, 100);
    private static readonly OilPropertiesModel Model = new([Oil, Heavy]);
    private static readonly WaveFluid B = new(new OilMixture([(Heavy, 1)]), Temperature);

    private static DynamicSolver Chain(bool reverse) => Chain(reverse, out _);

    private static DynamicSolver Chain(bool reverse, out Graph graph)
    {
        graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(new JunctionModel(2, Pin));
        graph.AddNode(ConsumerModel.FromMassFlowRate(3, 10));
        graph.AddArc(new PipeModel(7, Horizontal(800, 100), PipeMode.Wave, Wall), reverse ? 2 : 1, reverse ? 1 : 2);
        graph.AddArc(new PipeModel(8, Horizontal(800, 100), PipeMode.Wave, Wall), 2, 3);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        foreach (var node in graph.Nodes)
            node.Model!.CalcFlow = node.Model.CalcFlow.Bind(Model);
        foreach (var arc in graph.Arcs)
        {
            arc.Model!.InletFlow = arc.Model.InletFlow.Bind(Model);
            arc.Model.OutletFlow = arc.Model.OutletFlow.Bind(Model);
        }
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(graph, new()
        {
            MaxSegmentLength = 100,
            InitialBatches = new Dictionary<long, WaveFill> { [7] = new(WaveFillUnit.Mass, [new(B, 1)]) }
        });
        return solver;
    }

    [TestCase(true)]
    [TestCase(false)]
    public void CrossTwoPipesInOneStep(bool reverse)
    {
        var solver = Chain(reverse);
        var outgoing = B.Mixture;
        solver.Step(solver.TimeStep);
        var nextPipe = solver.GetBatchProfile(8);
        Assert.That(nextPipe.Batches[0].Batch.Fluid.Mixture, Is.SameAs(outgoing));
        solver.Step(solver.TimeStep);
        var combined = Chain(reverse);
        combined.Step(2 * combined.TimeStep);
        foreach (var id in new[] { 7, 8 })
            Assert.That(combined.GetBatchProfile(id).Batches, Is.EqualTo(solver.GetBatchProfile(id).Batches));
    }

    [Test]
    public void ResidualOutflowUsesPreviousNodeFluid()
    {
        var graph = new Graph();
        graph.AddNode(new JunctionModel(1, Pin));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 1e-13));
        var pipe = new PipeModel(7, Horizontal(800, 100), PipeMode.QuasiSteady);
        graph.AddArc(pipe, 1, 2);
        Bind(graph);
        pipe.InletFlow = pipe.OutletFlow = new Flow(Pin, 1e-13, Temperature, B.Mixture).Bind(Model);
        var flows = new StepFlows(graph, new HashSet<long>());
        flows.Capture();
        flows.Complete(1);
        var orientation = FlowOrientation.BuildDynamic(graph, flows, 1, 1e-12);
        new DynamicMixing(Model).Solve(orientation, [null], [null], 1e-12, default);
        Assert.That(pipe.OutletFlow.Mixture, Is.SameAs(Mix));
    }

    [Test]
    public void IncompatibleWavePortRollsBackStep()
    {
        var solver = Chain(false, out var graph);
        var pipe = graph.Arcs[0].Model!;
        pipe.OutletFlow = pipe.OutletFlow.Bind(Properties);
        var before = Bits(graph, solver);
        var batches = solver.GetBatchProfile(7).Batches;

        Assert.Catch<ArgumentException>(() => solver.Step(solver.TimeStep));

        Assert.That(Bits(graph, solver), Is.EqualTo(before));
        Assert.That(solver.GetBatchProfile(7).Batches, Is.EqualTo(batches));
        Assert.That(pipe.OutletFlow.Mixture, Is.SameAs(Mix));
        Assert.That(graph.Nodes[1].Model!.CalcFlow.Mixture, Is.SameAs(Mix));
    }

    [Test]
    public void UnboundWavePortUsesNetworkModel()
    {
        var solver = Chain(false, out var graph);
        var pipe = graph.Arcs[0].Model!;
        var outlet = pipe.OutletFlow;
        pipe.OutletFlow = new Flow(outlet.Pressure, outlet.MassFlowRate, Temperature, Mix);

        solver.Step(solver.TimeStep);

        Assert.That(pipe.OutletFlow.PropertiesModel, Is.SameAs(Model));
        Assert.That(pipe.OutletFlow.State.Density, Is.GreaterThan(Density));
    }

    [Test]
    public void EquivalentSupplyAllowsUniformStorageInTwoPort()
    {
        var (graph, _, box, valve) = TwoPort.BoxPipeTests.MixedLine(3);
        var solver = new DynamicSolver(new HydraulicSolver());
        var dt = solver.InitializeOnGeometryGrid(graph);
        ((ProducerModel)graph.Nodes[0].Model!).SetSupply(new OilMixture([(Oil, 1)]), Temperature);
        valve.ResistanceCoefficient = 4000;

        solver.Step(dt, Tight);

        Assert.That(box.InletFlow.MassFlowRate, Is.Not.EqualTo(box.OutletFlow.MassFlowRate));
        Assert.That(solver.GetBatchProfile(7).Batches, Has.Count.EqualTo(1));
    }

    [Test]
    public void HeterogeneousStorageRequiresBatchModel()
    {
        var (graph, _, _, valve) = TwoPort.BoxPipeTests.MixedLine(3);
        var solver = new DynamicSolver(new HydraulicSolver());
        var dt = solver.InitializeOnGeometryGrid(graph);
        ((ProducerModel)graph.Nodes[0].Model!).SetSupply(Mix, Temperature + 1);
        valve.ResistanceCoefficient = 4000;
        var before = Bits(graph, solver);

        var error = Assert.Throws<InvalidOperationException>(() => solver.Step(dt, Tight));

        Assert.That(error!.Message, Does.Contain("8").And.Contain("парти"));
        Assert.That(Bits(graph, solver), Is.EqualTo(before));
    }

    [Test]
    public void UniformPathValidatesSupplyPassport()
    {
        var graph = new Graph();
        var incompatible = new OilMixture([(Oil with { Density = 999 }, 1)]);
        graph.AddNode(ProducerModel.FromPressure(1, Pin, incompatible, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 10));
        graph.AddArc(new PipeModel(7, Horizontal(800, 100), PipeMode.Wave, Wall), 1, 2);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(graph, new() { MaxSegmentLength = 100 });
        Assert.Catch<ArgumentException>(() => solver.Step(solver.TimeStep));
    }
}
