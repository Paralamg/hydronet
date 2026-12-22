using System.Diagnostics;
using HydroNet.Scaling.Measure;
using HydroNet.Scaling.Networks;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;

namespace HydroNet.Scaling.Tests;

public class StageDriverTests
{
    private const double MinPressure = 0.3e6;
    private const double MaxPressure = 7.4e6;

    private static (BuiltNetwork Network, WaveOptions Options) Prepare(double dx, bool batches)
    {
        var network = Druzhba.Build(1, dx, batches ? Scenario.BatchOils : [Scenario.HydraulicOil]);
        Scenario.SolveSteady(network);
        return (network, Scenario.WaveOptions(network, dx, batches, threads: 1));
    }

    [TestCase(false)]
    [TestCase(true, Ignore = "Public DynamicSolver.Step is singular with a non-uniform batch fill on Druzhba(1); " +
        "deferred to the solver robustness task.")]
    public void DriverMatchesPublicStepBitwise(bool batches)
    {
        var (publicNet, publicOptions) = Prepare(2000, batches);
        var (driverNet, driverOptions) = Prepare(2000, batches);
        Assert.That(FieldChecksum.Of(driverNet.Graph), Is.EqualTo(FieldChecksum.Of(publicNet.Graph)));

        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(publicNet.Graph, publicOptions);
        var driver = new StageDriver(driverNet.Graph, driverOptions, new HydraulicSolver());
        Assert.That(FieldChecksum.Of(driverNet.Graph), Is.EqualTo(FieldChecksum.Of(publicNet.Graph)));

        for (var step = 0; step < 15; step++)
        {
            Scenario.Apply(publicNet, step);
            Scenario.Apply(driverNet, step);
            solver.Step(1, Scenario.HydraulicOptions);
            driver.Step(1, Scenario.HydraulicOptions);
            Assert.That(FieldChecksum.Of(driverNet.Graph), Is.EqualTo(FieldChecksum.Of(publicNet.Graph)),
                $"step {step}");
        }

        var pressures = driverNet.Graph.Nodes.Select(node => node.Model!.CalcFlow.Pressure).ToArray();
        TestContext.Out.WriteLine($"batches={batches}: min {pressures.Min():F0} Pa, max {pressures.Max():F0} Pa");
        if (batches)
            Assert.Multiple(() =>
            {
                Assert.That(pressures.Min(), Is.GreaterThanOrEqualTo(MinPressure));
                Assert.That(pressures.Max(), Is.LessThanOrEqualTo(MaxPressure));
            });
    }

    [Test]
    public void StageSumIsCloseToStepTime()
    {
        var (network, options) = Prepare(500, batches: false);
        var driver = new StageDriver(network.Graph, options, new HydraulicSolver());
        var measured = 0.0;
        for (var step = 0; step < 10; step++)
        {
            Scenario.Apply(network, step);
            var start = Stopwatch.GetTimestamp();
            driver.Step(1, Scenario.HydraulicOptions);
            measured += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        var t = driver.Times;
        var sum = t.PrepareMs + t.HydraulicMs + t.CompleteMs + t.WriteMs + t.TransportMs + t.SnapshotMs;
        Assert.That(t.SnapshotMs, Is.Positive);
        TestContext.Out.WriteLine($"measured {measured:F2} ms, stages {sum:F2} ms: {t}");
        Assert.That(sum / measured, Is.InRange(0.9, 1.1));
    }

    [Test]
    public void ScenarioRampsFrequency()
    {
        var network = Druzhba.Build(Druzhba.MaxLevel, 2000, [Scenario.HydraulicOil]);
        Assert.That(network.ScenarioPumps, Is.Not.Empty);

        void Check(double time, double frequency)
        {
            Scenario.Apply(network, time);
            Assert.That(network.ScenarioPumps.Select(pump => pump.RelativeFrequency),
                Is.All.EqualTo(frequency).Within(1e-12), $"t = {time}");
        }

        Check(0, 1);
        Check(25, 0.975);
        Check(60, 0.95);
    }
}
