using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Waves;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Batches;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Batches;

public class BatchProjectionTests
{
    private static readonly OilPassport A = new(101, 100, 800, 101_325, null,
        new ViscosityData.Constant(1e-5), null, 260, 100);
    private static readonly OilPassport B = A with { Id = 102, Density = 1000 };
    private static readonly OilMixture MixA = new([(A, 1)]);
    private static readonly OilMixture MixB = new([(B, 1)]);
    private static readonly OilPropertiesModel Model = new([A, B]);
    private static readonly WaveFluid First = new(MixA, 290);
    private static readonly WaveFluid Second = new(MixB, 310);

    private sealed class CountingModel(bool cache) : IFluidPropertiesModel
    {
        public bool CanCacheSpecificEnthalpy => cache;
        public int Calls { get; private set; }
        public void Validate(IFluidMixture mixture) => Model.Validate(mixture);
        public IFluidMixture CreateMixture(IReadOnlyDictionary<long, double> fractions) => Model.CreateMixture(fractions);
        public double Temperature(IFluidMixture mixture, double h) => Model.Temperature(mixture, h);

        public IFluidState CreateState(IFluidMixture mixture, double p, double t)
        {
            Calls++;
            return Model.CreateState(mixture, p, t);
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void EnthalpyFollowsQueueEntryAndIsInvalidatedOnMerge(bool cache)
    {
        var model = new CountingModel(cache);
        var queue = new BatchQueue(model, new(), [new(First, 1), new(Second, 1)]);
        var projection = new BatchProjection([0, 1], 1);
        projection.Update([800], queue, model);
        var saved = queue.Copy();
        projection.Update([800], queue, model);
        Assert.That(model.Calls, Is.EqualTo(cache ? 2 : 4));

        queue.Add(true, new(First with { Temperature = 290.0008 }, 1));
        projection.Update([800], queue, model);
        Assert.That(model.Calls, Is.EqualTo(cache ? 3 : 6));
        var reference = new BatchProjection([0, 1], 1);
        reference.Update([800], new BatchQueue(Model, new(), queue.Items), Model);
        Assert.That(projection.Cells[0].Temperature, Is.EqualTo(reference.Cells[0].Temperature));

        projection.Update([800], saved, model);
        Assert.That(model.Calls, Is.EqualTo(cache ? 3 : 8));
    }

    [Test]
    public void CachedEnthalpySurvivesWrapAndGrowthButNotReuseWithAnotherModel()
    {
        var model = new CountingModel(true);
        var queue = new BatchQueue(model, new(), [new(First, 1), new(Second, 1)]);
        var projection = new BatchProjection([0, 1], 1);
        projection.Update([800], queue, model);
        queue.Take(true, 1);
        queue.Add(false, new(First, 1));
        queue.Add(false, new(Second, 1));
        queue.Add(false, new(First with { Temperature = 295 }, 1));
        projection.Update([800], queue, model);
        Assert.That(model.Calls, Is.EqualTo(5));

        queue.Add(true, new(First, 1));
        projection.Update([800], queue, model);
        Assert.That(model.Calls, Is.EqualTo(6));
        var temperature = projection.Cells[0].Temperature;
        var other = new CountingModel(true);
        projection.Update([800], queue, other);
        Assert.That(other.Calls, Is.EqualTo(5));
        Assert.That(projection.Cells[0].Temperature, Is.EqualTo(temperature));
    }

    [Test]
    public void UnequalCells()
    {
        var queue = new BatchQueue(Model, new(), [new(First, 900), new(Second, 400)]);
        var projection = new BatchProjection([0, 2, 3], 1);
        projection.Update([800, 1000], queue, Model);
        var profile = projection.Snapshot(queue);

        Assert.That(profile.HydraulicMass, Is.EqualTo(2600));
        Assert.That(profile.RelativeMassError, Is.EqualTo(0.5));
        Assert.That(profile.Batches[0].End, Is.EqualTo(2.2).Within(1e-12));
        Assert.That(projection.Cells[1].Mixture.Fractions[A.Id], Is.EqualTo(0.2).Within(1e-12));
        Assert.That(queue.Mass, Is.EqualTo(1300));
        Assert.That(projection.MassAt(2.2), Is.EqualTo(1800).Within(1e-12));
    }

    [Test]
    public void TwoFrontsInShortLastCell()
    {
        var queue = new BatchQueue(Model, new(), [new(First, 1625), new(Second, 50), new(First, 25)]);
        var projection = new BatchProjection([0, 2, 2.1], 1);
        projection.Update([800, 1000], queue, Model);
        var batches = projection.Snapshot(queue).Batches;
        Assert.That(batches[1].Start, Is.EqualTo(2.025).Within(1e-12));
        Assert.That(batches[1].End, Is.EqualTo(2.075).Within(1e-12));
        Assert.That(projection.Cells[1].Mixture.Fractions[B.Id], Is.EqualTo(0.5).Within(1e-12));
    }

    [Test]
    public void EnthalpyAcrossFront()
    {
        var queue = new BatchQueue(Model, new(), [new(First, 900), new(Second, 400)]);
        var projection = new BatchProjection([0, 2, 3], 1);
        projection.Update([800, 1000], queue, Model);

        var cell = projection.Cells[1];
        var hA = Model.CreateState(MixA, 101_325, First.Temperature).SpecificEnthalpy;
        var hB = Model.CreateState(MixB, 101_325, Second.Temperature).SpecificEnthalpy;
        Assert.That(cell.Temperature, Is.EqualTo(Model.Temperature(cell.Mixture, 0.2 * hA + 0.8 * hB)).Within(1e-9));
    }

    [Test]
    public void FrontAtCellBoundary()
    {
        var queue = new BatchQueue(Model, new(), [new(First, 800), new(Second, 500)]);
        var projection = new BatchProjection([0, 2, 3], 1);
        projection.Update([800, 1000], queue, Model);
        var profile = projection.Snapshot(queue);

        Assert.That(projection.Cells, Is.EqualTo(new[] { First, Second }));
        Assert.That(profile.Batches[0].End, Is.EqualTo(2));
        Assert.That(profile.Batches[1].Start, Is.EqualTo(2));
    }

    [Test]
    public void ProjectsLastBatchAfterWithdrawal()
    {
        var queue = new BatchQueue(Model, new(), [new(First, 0.1), new(Second, 0.4)]);
        queue.Take(true, 0.4);
        Assert.That(queue.Items, Has.Count.EqualTo(1));

        var projection = new BatchProjection([0, 1, 2], 1);
        projection.Update([800, 800], queue, Model);

        Assert.That(projection.Cells, Is.EqualTo(new[] { Second, Second }));
    }

    [Test]
    public void RetainsSeveralFrontsInShortLastCell()
    {
        var queue = new BatchQueue(Model, new(), [new(First, 1e6), new(Second, 1e-12), new(First, 2e-12)]);
        var projection = new BatchProjection([0, 999_999, 1_000_000], 1);
        projection.Update([1, 1], queue, Model);

        Assert.That(projection.Cells[0], Is.SameAs(First));
        Assert.That(projection.Cells[1].Mixture.Fractions.TryGetValue(B.Id, out var fraction), Is.True);
        Assert.That(fraction, Is.EqualTo(1e-12 / (1 + 3e-12)).Within(1e-24));
        Assert.That(projection.Snapshot(queue).Batches, Has.Count.EqualTo(3));
    }

    [Test]
    public void BoxOnly()
    {
        var queue = new BatchQueue(Model, new(), [new(First, 200), new(Second, 400), new(First, 200)]);
        var projection = new BatchProjection([0, 4], 1);
        projection.Update([800], queue, Model);
        var profile = projection.Snapshot(queue);
        queue.Take(true, 200);

        Assert.That(profile.Batches.Select(position => position.Start), Is.EqualTo(new[] { 0d, 1d, 3d }));
        Assert.That(profile.Batches.Select(position => position.End), Is.EqualTo(new[] { 1d, 3d, 4d }));
        Assert.That(profile.Batches[0].Batch.Mass, Is.EqualTo(200));
        Assert.That(projection.Cells.Single().Mixture.Fractions[A.Id], Is.EqualTo(0.5));
    }
}
