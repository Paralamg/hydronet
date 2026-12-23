using HydroNet.Scaling.Measure;
using HydroNet.Scaling.Networks;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;

namespace HydroNet.Scaling.Tests;

// The first Newton steps from a poor initial flow pass through negative pressures; the solution must still be found.
public class ColdStartTests
{
    private const int Seeds = 5;

    [TestCase(0.0)]
    [TestCase(1.0)]
    [TestCase(0.001)]
    [TestCase(-300.0)]
    [TestCase(5000.0)]
    public void SyntheticConvergesFromUniformFlow(double flow) => AssertConverges(_ => () => flow);

    [Test]
    public void SyntheticConvergesFromRandomFlow() => AssertConverges(seed =>
    {
        var random = new Random(1000 + seed);
        return () => 6000 * random.NextDouble() - 3000;
    });

    [Test]
    public void StartsReportCoversEveryStart()
    {
        var results = ColdStarts.Run(scale: 1, seeds: 2).ToArray();

        Assert.That(results.Select(result => result.Start),
            Is.EqualTo(new[] { "0", "1", "0.001", "-300", "5000", "random" }));
        Assert.That(results.Select(result => result.Failures), Is.All.Zero);
        Assert.That(results.Select(result => result.MaxIterations), Is.All.InRange(1, 10));
        Assert.That(results.All(result => result.MeanIterations <= result.MaxIterations), Is.True);
    }

    private static void AssertConverges(Func<int, Func<double>> massFlow)
    {
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var network = Synthetic.Build(1, seed, 2000, [Scenario.HydraulicOil]);
            Scenario.SetInitialFlow(network, massFlow(seed));
            var solver = new HydraulicSolver();
            solver.Diagnostics.Enabled = true;

            Scenario.SolveSteady(network, solver);

            Assert.That(solver.Diagnostics.Iterations, Is.LessThanOrEqualTo(10), $"seed {seed}");
        }
    }
}
