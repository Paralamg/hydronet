using HydroNet.Abstractions.Solvers;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Batches;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Batches;

public class BatchQueueTests
{
    private static readonly OilPassport OilA = new(1, 1, 850, 101325, 1.5e9,
        new ViscosityData.Constant(1e-5), 2000, 260, 100);
    private static readonly OilPassport OilB = OilA with { Id = 2 };
    private static readonly OilPropertiesModel Model = new([OilA, OilB]);
    private static readonly OilMixture A = new([(OilA, 1)]);
    private static readonly OilMixture B = new([(OilB, 1)]);

    [Test]
    public void TakeAcrossBoundary()
    {
        var queue = new BatchQueue(Model, new(), [new(new(A, 290), 2), new(new(B, 310), 5)]);
        var exit = queue.Take(true, 4)!;
        Assert.That(exit.Mixture.Fractions[OilA.Id], Is.EqualTo(0.5));
        Assert.That(exit.Temperature, Is.EqualTo(300));
        Assert.That(queue.Mass, Is.EqualTo(3));
        Assert.That(queue.Items.Single().Fluid.Mixture, Is.SameAs(B));
        Assert.Throws<InvalidOperationException>(() => queue.Take(false, 4));
        Assert.That(queue.Mass, Is.EqualTo(3));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void MergeByUnion(bool start)
    {
        var queue = new BatchQueue(Model, new(), [new(new(A, 300), 1)]);
        queue.Add(start, new(new(new OilMixture([(OilA, 1)]), 300), 1));
        Assert.That(queue.Items.Single().Fluid.Mixture, Is.SameAs(A));

        queue.Add(start, new(Fluid(5e-7, 300.0005), 2));
        var merged = queue.Items.Single();
        Assert.That(merged.Fluid.Mixture.Fractions[OilB.Id], Is.EqualTo(2.5e-7).Within(1e-15));
        Assert.That(merged.Fluid.Temperature, Is.EqualTo(300.00025).Within(1e-12));

        foreach (var fluid in new[] { Fluid(2e-6, 300), Fluid(5e-7, 300.002) })
        {
            var separate = queue.Copy();
            separate.Add(start, new(fluid, 1));
            Assert.That(separate.Items, Has.Count.EqualTo(2));
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void SlowDrift(bool start)
    {
        var queue = new BatchQueue(Model, new(), [new(new(A, 300), 1)]);
        var fluid = Fluid(5e-7, 300.0005);
        for (var index = 0; index < 1000; index++)
            queue.Add(start, new(fluid, 0.001));

        Assert.That(queue.Items, Has.Count.EqualTo(1));
        var item = queue.Items.Single();
        Assert.That(item.Mass * item.Fluid.Mixture.Fractions[OilA.Id], Is.EqualTo(2 - 5e-7).Within(1e-12));
        Assert.That(item.Mass * item.Fluid.Mixture.Fractions[OilB.Id], Is.EqualTo(5e-7).Within(1e-15));
    }

    [Test]
    public void RejectOverdraw()
    {
        var queue = new BatchQueue(Model, new(0, 0), [new(new(A, 290), 2), new(new(B, 310), 5)]);
        var before = queue.Items;
        Assert.That(queue.Take(false, 0), Is.Null);
        Assert.Throws<InvalidOperationException>(() => queue.Take(false, Math.BitIncrement(7)));
        Assert.That(queue.Items, Is.EqualTo(before));
        Assert.That(queue.Mass, Is.EqualTo(7));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void TakeLargeBatchPreservesSmallNeighbor(bool start)
    {
        var large = new WaveBatch(new(A, 300), 1e6);
        var small = new WaveBatch(new(B, 310), 1e-11);
        WaveBatch[] initial = start ? [large, small] : [small, large];
        var queue = new BatchQueue(Model, new(), initial);

        Assert.That(queue.Take(start, 1e6), Is.SameAs(large.Fluid));
        Assert.That(queue.Mass, Is.EqualTo(small.Mass));
        Assert.That(queue.Items.Single(), Is.EqualTo(small));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void SmallTransfersAccumulateAcrossCopyAndGrowth(bool start)
    {
        var fluid = new WaveFluid(A, 300);
        var queue = new BatchQueue(Model, new(0, 0), [new(fluid, 1e6)]);
        for (int index = 0; index < 10; index++)
            queue.Add(start, new(fluid, 1e-11));

        queue = queue.Copy();
        for (int index = 0; index < 8; index++)
            queue.Add(!start, new(new(B, 310 + index), 1));

        Assert.That(queue.Take(start, 1e6), Is.SameAs(fluid));
        var small = start ? queue.Items.First() : queue.Items.Last();
        Assert.That(small.Mass, Is.EqualTo(1e-10).Within(1e-25));

        queue = new BatchQueue(Model, new(), [new(fluid, 1e6)]);
        for (int index = 0; index < 1000; index++)
            Assert.That(queue.Take(start, 1e-11), Is.SameAs(fluid));
        Assert.That(queue.Items.Single().Mass, Is.EqualTo(1e6 - 1e-8));
    }

    [Test]
    public void RejectOverdrawHiddenByRoundedMass()
    {
        var fluid = new WaveFluid(A, 300);
        var queue = new BatchQueue(Model, new(), [new(fluid, 1e6)]);

        Assert.That(queue.CanWithdraw(1e6, 1e-11), Is.False);
        Assert.That(queue.CanWithdraw(1e-11, 1e6), Is.False);
        Assert.That(queue.CanWithdraw(1e6, 0), Is.True);

        queue.Take(true, 1e-11);
        Assert.That(queue.Mass, Is.EqualTo(1e6));
        Assert.That(queue.CanWithdraw(0, 1e6), Is.False);
        Assert.Throws<InvalidOperationException>(() => queue.Take(false, 1e6));
        Assert.That(queue.Items.Single().Fluid, Is.SameAs(fluid));
        Assert.That(queue.CanWithdraw(1e6, 0), Is.False);
        Assert.That(queue.Take(false, 1e-11), Is.SameAs(fluid));
    }

    private static WaveFluid Fluid(double fractionB, double temperature)
        => new(new OilMixture([(OilA, 1 - fractionB), (OilB, fractionB)]), temperature);
}
