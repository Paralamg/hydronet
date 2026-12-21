using HydroNet.Fluids.Oil;
using HydroNet.Models;
using HydroNet.Network;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.DynamicSolverTests;

namespace HydroNet.Solvers.Tests;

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

        var profile = solver.GetBatchProfile(7);
        Assert.That(profile.Batches, Has.Count.EqualTo(2));
        Assert.That(profile.Batches[0].Batch.Mass, Is.Positive);
        Assert.That(profile.Batches[0].Batch.Fluid.Mixture, Is.SameAs(HeavyMixture));
        Assert.That(profile.Batches[0].Batch.Fluid.Temperature, Is.EqualTo(Temperature + 1));
        Assert.That(profile.Batches[1].Batch.Fluid.Mixture, Is.SameAs(initial));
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

    private static (DynamicSolver Solver, ProducerModel Source) CreateLine()
    {
        var model = new OilPropertiesModel([Oil, Heavy]);
        var graph = new Graph();
        var source = ProducerModel.FromPressure(1, Pin, Mix, Temperature);
        graph.AddNode(source);
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, 10));
        var pipe = new PipeModel(7, Horizontal(800, 100), PipeMode.Wave, Wall);
        graph.AddArc(pipe, 1, 2);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        pipe.InletFlow = pipe.InletFlow.Bind(model);
        pipe.OutletFlow = pipe.OutletFlow.Bind(model);
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(graph, new() { MaxSegmentLength = 100 });
        return (solver, source);
    }
}
