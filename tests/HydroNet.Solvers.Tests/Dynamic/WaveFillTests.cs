using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Pipes;
using HydroNet.Abstractions.Waves;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Network;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Dynamic;

public class WaveFillTests
{
    private static readonly OilPassport Heavy = new(2, 1, 960, ReferencePressure, BulkModulus,
        new ViscosityData.Constant(Viscosity), 2000, 260, 100);
    private static readonly OilPropertiesModel Model = new([Oil, Heavy]);
    private static readonly WaveFluid A = new(Mix, Temperature);
    private static readonly WaveFluid B = new(new OilMixture([(Heavy, 1)]), Temperature);
    private static WaveOptions Options(WaveFillUnit unit, double first, double second) => new()
    {
        MaxSegmentLength = 100,
        InitialBatches = new Dictionary<long, WaveFill> { [7] = new(unit, [new(A, first), new(B, second)]) }
    };

    private static (Graph, PipeModel, DynamicSolver) Line(double rate = 10)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        graph.AddNode(ConsumerModel.FromMassFlowRate(2, Math.Abs(rate)));
        var pipe = new PipeModel(7, Horizontal(800, 100), PipeMode.Wave, Wall);
        graph.AddArc(pipe, rate < 0 ? 2 : 1, rate < 0 ? 1 : 2);
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        pipe.InletFlow = pipe.InletFlow.Bind(Model);
        pipe.OutletFlow = pipe.OutletFlow.Bind(Model);
        return (graph, pipe, new DynamicSolver(new HydraulicSolver()));
    }

    [TestCase(0)]
    [TestCase(-10)]
    [TestCase(10)]
    public void DefaultFill(double rate)
    {
        var (graph, pipe, solver) = Line(rate);
        if (rate <= 0)
            pipe.OutletFlow = pipe.OutletFlow with { Mixture = B.Mixture };
        pipe.InletFlow = pipe.InletFlow with { MassFlowRate = rate };
        solver.Initialize(graph, new() { MaxSegmentLength = 100 });
        Assert.That(solver.GetBatchProfile(7).Batches.Single().Batch.Fluid, Is.EqualTo(rate < 0 ? B : A));
    }

    [Test]
    public void FillByLengthOrMass()
    {
        var (graph, pipe, solver) = Line();
        pipe.InletFlow = pipe.InletFlow with { Mixture = null };
        solver.Initialize(graph, Options(WaveFillUnit.LengthFraction, .5, .5));
        var p = solver.GetBatchProfile(7);
        Assert.That(pipe.InletFlow.Mixture, Is.SameAs(A.Mixture));
        var x = pipe.ProfileCoordinates;
        var pressures = pipe.Pressures;
        for (var half = 0; half < 2; half++)
        {
            double mass = 0;
            for (var i = 1; i < x.Count; i++)
            {
                var length = Math.Max(0, Math.Min(x[i], 400 * (half + 1)) - Math.Max(x[i - 1], 400 * half));
                // At equilibrium MassAt is linear within each cell, including the cell crossing the front.
                var light = Math.Clamp((400 - x[i - 1]) / (x[i] - x[i - 1]), 0, 1);
                var mix = light == 0 ? B.Mixture : light == 1 ? A.Mixture
                    : new OilMixture([(Oil, light), (Heavy, 1 - light)]);
                var state = Model.CreateState(mix, (pressures[i - 1] + pressures[i]) / 2, Temperature);
                mass += length * Area * state.Density;
            }
            Assert.That(p.Batches[half].Batch.Mass, Is.EqualTo(mass).Within(1e-7));
        }
    }

    [TestCase(0)]
    [TestCase(double.NaN)]
    [TestCase(.6)]
    public void InvalidFill(double amount)
    {
        var (graph, _, solver) = Line();
        Assert.Catch<ArgumentException>(() => solver.Initialize(graph, Options(WaveFillUnit.LengthFraction, amount, .5)));
    }

    [Test]
    public void InvalidConfiguration()
    {
        var (graph, pipe, solver) = Line();
        var options = Options(WaveFillUnit.Mass, 1, 3);
        void Reject(long id, WaveFill fill) => Assert.Catch<ArgumentException>(() =>
            solver.Initialize(graph, options with { InitialBatches = new Dictionary<long, WaveFill> { [id] = fill } }));
        Reject(99, options.InitialBatches[7]);
        Reject(7, new(WaveFillUnit.Mass, []));
        Reject(7, new((WaveFillUnit)99, [new(A, 1)]));
        Reject(7, new(WaveFillUnit.Mass, [new(A with { Temperature = double.NaN }, 1)]));
        Assert.Catch<ArgumentException>(() =>
            solver.Initialize(graph, options with { BatchTolerance = new(-1, 0) }));
        pipe.InletFlow = pipe.InletFlow.Bind(Properties);
        Reject(7, options.InitialBatches[7]);
    }

    [Test]
    public void OrdinaryOverrideStillValidatesEndFluids()
    {
        var (graph, pipe, _) = Line();
        pipe.OutletFlow = pipe.OutletFlow with { Mixture = B.Mixture };
        var wave = pipe.NewWave();
        wave.Build(.1);
        var views = new Dictionary<long, ISegmentedArc> { [7] = wave.SteadyView };
        var network = ComputationalNetwork.BuildSteady(graph, views);
        Assert.Throws<ArgumentException>(() =>
            new HydraulicSolver().Solve(network, Tight, CancellationToken.None, writeSteadyResults: true));
    }

    [Test]
    public void ChangedStepUsesCurrentSpeed()
    {
        var (graph, pipe, solver) = Line(300);
        var options = Options(WaveFillUnit.Mass, 1, 3);
        solver.Initialize(graph, options);
        var initial = solver.Grids.Single().WaveSpeed;
        solver.Initialize(graph, options);
        Assert.That(solver.Grids.Single().WaveSpeed, Is.EqualTo(initial));
        var state = Model.CreateState(new OilMixture([(Oil, .25), (Heavy, .75)]), pipe.Pressures.Average(), Temperature);
        var elastic = Diameter * (1 - Wall.PoissonRatio * Wall.PoissonRatio) / (Wall.YoungModulus * Wall.Thickness);
        var expected = 1 / Math.Sqrt(state.Density * (state.DensityPressureDerivative / state.Density + elastic));
        Assert.That(expected, Is.Not.EqualTo(initial));
        var limit = (expected + initial) / 10;
        solver.Initialize(graph, options with { MaxSegmentLength = limit });
        Assert.That(solver.Grids.Single().WaveSpeed, Is.EqualTo(expected).Within(1e-10));
        Assert.That(solver.TimeStep, Is.EqualTo(WaveTimeStep.Choose(expected, limit).TimeStep));
    }

    [Test]
    public void RegridToBox()
    {
        var (graph, _, solver) = Line();
        solver.Initialize(graph, Options(WaveFillUnit.Mass, 1, 3));
        var p = solver.GetBatchProfile(7);
        Assert.That(p.Batches[1].Batch.Mass / p.Batches[0].Batch.Mass, Is.EqualTo(3).Within(1e-12));
        Assert.That(p.RelativeMassError, Is.LessThan(1e-12));
        solver.Initialize(graph, Options(WaveFillUnit.Mass, 2, 2) with { MaxSegmentLength = 2000 });
        Assert.That(solver.Grids.Single().CharacteristicSegments, Is.Zero);
        var rebuilt = solver.GetBatchProfile(7);
        Assert.That(rebuilt.Batches.Select(x => x.Batch), Is.EqualTo(p.Batches.Select(x => x.Batch)));
    }

    [Test]
    public void ResetOnSteady()
    {
        var (graph, _, solver) = Line();
        solver.Initialize(graph, Options(WaveFillUnit.Mass, 1, 3));
        new HydraulicSolver().Solve(graph, Tight);
        solver.Initialize(graph, new() { MaxSegmentLength = 100 });
        Assert.That(solver.GetBatchProfile(7).Batches, Has.Count.EqualTo(1));
    }
}
