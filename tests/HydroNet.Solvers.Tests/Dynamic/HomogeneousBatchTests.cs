using HydroNet.Abstractions.Models;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Dynamic;

public class HomogeneousBatchTests
{
    private static readonly OilPassport Heavy = Oil with { Id = 2, Density = 960 };
    private static readonly OilMixture HeavyMixture = new([(Heavy, 1)]);

    [Test]
    public void SameOilKeepsMixture()
    {
        var (solver, _) = CreateLine();
        var initial = solver.GetBatchProfile(7).Batches[0].Batch.Fluid.Mixture;

        for (var step = 0; step < 100; step++)
            solver.Step(1);

        var profile = solver.GetBatchProfile(7);
        Assert.That(profile.Batches, Has.Count.EqualTo(1));
        Assert.That(profile.Batches[0].Batch.Fluid.Mixture, Is.SameAs(initial));
    }

    [Test]
    public void FirstChangeEndsFastPath()
    {
        var (solver, source) = CreateLine();
        var initial = solver.GetBatchProfile(7).Batches[0].Batch.Fluid.Mixture;
        var boundary = source.Flow;
        var accepted = source.CalcFlow;

        source.SetSupply(HeavyMixture, Temperature + 1);

        Assert.That(source.Flow.Pressure, Is.EqualTo(boundary.Pressure));
        Assert.That(source.Flow.MassFlowRate, Is.EqualTo(boundary.MassFlowRate));
        Assert.That(source.CalcFlow, Is.EqualTo(accepted));
        solver.Step(1);

        Assert.That(source.CalcFlow.State.Density, Is.GreaterThan(Density));
        var profile = solver.GetBatchProfile(7);
        Assert.That(profile.Batches, Has.Count.EqualTo(2));
        Assert.That(profile.Batches[0].Batch.Mass, Is.Positive);
        Assert.That(profile.Batches[0].Batch.Fluid.Mixture, Is.SameAs(HeavyMixture));
        Assert.That(profile.Batches[0].Batch.Fluid.Temperature, Is.EqualTo(Temperature + 1));
        Assert.That(profile.Batches[1].Batch.Fluid.Mixture, Is.SameAs(initial));
    }

    [Test]
    public void IncompatibleDestinationNodeRollsBackStep()
    {
        var (solver, source) = CreateLine();
        source.CalcFlow = source.CalcFlow.Bind(Properties);
        var before = source.CalcFlow;
        var batches = solver.GetBatchProfile(7).Batches;
        source.SetSupply(HeavyMixture, Temperature);

        Assert.Catch<ArgumentException>(() => solver.Step(solver.TimeStep));

        Assert.That(solver.Time, Is.Zero);
        Assert.That(source.CalcFlow, Is.EqualTo(before));
        Assert.That(source.CalcFlow.PropertiesModel, Is.SameAs(Properties));
        Assert.That(solver.GetBatchProfile(7).Batches, Is.EqualTo(batches));
    }

    [Test]
    public void SupplyChangeRejectsIncompatiblePassportWithSameId()
    {
        var (solver, source) = CreateLine();
        solver.Step(1);
        var time = solver.Time;
        var profile = solver.GetBatchProfile(7);
        var accepted = source.CalcFlow;

        source.SetSupply(new OilMixture([(Oil with { Density = 999 }, 1)]), Temperature);

        Assert.Catch<ArgumentException>(() => solver.Step(1));
        Assert.That(solver.Time, Is.EqualTo(time));
        Assert.That(source.CalcFlow, Is.EqualTo(accepted));
        Assert.That(solver.GetBatchProfile(7).Batches, Is.EqualTo(profile.Batches));
    }

    [Test]
    public void CustomNodeChangesSupplyAfterHydraulicUpdate()
    {
        var source = new ChangingSource();
        var solver = Initialize(source);
        source.ChangeAfterUpdate = true;
        solver.Step(2 * solver.TimeStep);
        Assert.That(solver.GetBatchProfile(7).Batches[0].Batch.Fluid.Mixture, Is.SameAs(HeavyMixture));
    }

    private sealed class ChangingSource : INodeModel
    {
        public long Id => 1;
        public bool IsProducer => true;
        public NodeBorderType BorderType => NodeBorderType.Pressure;
        public Flow Flow { get; private set; } = new(Pin, 0, Temperature, Mix);
        public bool ChangeAfterUpdate { get; set; }
        public Flow CalcFlow
        {
            get;
            set
            {
                field = value.Copy();
                if (ChangeAfterUpdate)
                    Flow = Flow with { Mixture = HeavyMixture };
            }
        }
    }

    private static (DynamicSolver Solver, ProducerModel Source) CreateLine()
    {
        var source = ProducerModel.FromPressure(1, Pin, Mix, Temperature);
        return (Initialize(source), source);
    }

    private static DynamicSolver Initialize(INodeModel source)
    {
        var model = new OilPropertiesModel([Oil, Heavy]);
        var graph = new Graph();
        graph.AddNode(source);
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 10));
        var pipe = new PipeModel(7, Horizontal(800, 100), PipeMode.Wave, Wall);
        graph.AddArc(pipe, 1, 2);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        foreach (var node in graph.Nodes)
            node.Model!.CalcFlow = node.Model.CalcFlow.Bind(model);
        pipe.InletFlow = pipe.InletFlow.Bind(model);
        pipe.OutletFlow = pipe.OutletFlow.Bind(model);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(graph, new() { MaxSegmentLength = 100 });
        return solver;
    }
}
