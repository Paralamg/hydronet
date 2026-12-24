using HydroNet.Abstractions.Models;
using HydroNet.Models.Actions;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Network;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Actions;

[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class GraphActionTests
{
    private static readonly TestOil Oil = new(8e-7);

    private sealed record UnknownAction(long TargetId) : IModelAction;

    /// <summary>Violates the contract: returns no inverse action.</summary>
    private sealed record NoInverseAction(long ArcId) : ArcAction<PumpModel>(ArcId)
    {
        protected override IArcAction Apply(PumpModel model) => null!;
    }

    /// <summary>Applies normally, but its inverse action throws.</summary>
    private sealed record BrokenUndoAction(long ArcId, bool Throws = false) : ArcAction<PumpModel>(ArcId)
    {
        protected override IArcAction Apply(PumpModel model) =>
            Throws ? throw new NotSupportedException("broken undo") : this with { Throws = true };
    }

    private readonly Graph _graph = new();
    private readonly ProducerModel _producer = ProducerModel.FromPressure(1, 5e5, Oil.Mixture, 300);
    private readonly ConsumerModel _consumer = ConsumerModel.FromMassFlowRate(2, 5);
    private readonly ValveModel _valve = new(1, 0.5);
    private readonly PumpModel _pump = new(2, [200, 0, -1e-5]);

    // Node and arc identifiers coincide on purpose; arc 3 and node 4 have no model.
    [SetUp]
    public void BuildGraph()
    {
        _graph.AddNode(_producer);
        _graph.AddNode(_consumer);
        _graph.AddNode(4);
        _graph.AddArc(_valve, 1, 2);
        _graph.AddArc(_pump, 1, 2);
        _graph.AddArc(3, 1, 2);
    }

    [Test]
    public void NodeAndArcWithSameIdAreDistinguished()
    {
        _graph.Apply([new SetPressureAction(1, 6e5), new SetOpeningAction(1, 0.4), new SetFrequencyAction(2, 0.9),
            new SetMassFlowRateAction(2, 7)]);

        Assert.That(_producer.Flow.Pressure, Is.EqualTo(6e5));
        Assert.That(_valve.Opening, Is.EqualTo(0.4));
        Assert.That(_pump.RelativeFrequency, Is.EqualTo(0.9));
        Assert.That(_consumer.Flow.MassFlowRate, Is.EqualTo(-7));
    }

    [Test]
    public void UndoRestoresInitialControls()
    {
        var undo = _graph.Apply([new SetOpeningAction(1, 0.4), new SetPressureAction(1, 6e5), new SetOpeningAction(1, 0.2)]);
        Assert.That(_valve.Opening, Is.EqualTo(0.2));

        _graph.Apply(undo);

        Assert.That(_valve.Opening, Is.EqualTo(1));
        Assert.That(_producer.Flow.Pressure, Is.EqualTo(5e5));
    }

    private static IEnumerable<TestCaseData> FailingActions()
    {
        yield return new TestCaseData(new SetOpeningAction(99, 0.5), typeof(KeyNotFoundException)).SetArgDisplayNames("NoArc");
        yield return new TestCaseData(new SetPressureAction(99, 5e5), typeof(KeyNotFoundException)).SetArgDisplayNames("NoNode");
        yield return new TestCaseData(new SetOpeningAction(2, 0.5), typeof(ArgumentException)).SetArgDisplayNames("OtherModel");
        yield return new TestCaseData(new SetOpeningAction(3, 0.5), typeof(ArgumentException)).SetArgDisplayNames("ArcWithoutModel");
        yield return new TestCaseData(new SetPressureAction(4, 5e5), typeof(ArgumentException)).SetArgDisplayNames("NodeWithoutModel");
        yield return new TestCaseData(new UnknownAction(1), typeof(ArgumentException)).SetArgDisplayNames("UnknownKind");
        yield return new TestCaseData(null, typeof(ArgumentException)).SetArgDisplayNames("Null");
    }

    [TestCaseSource(nameof(FailingActions))]
    public void FailedActionUndoesPreviousOnes(IModelAction? failing, Type error)
    {
        Assert.Throws(error, () => _graph.Apply([new SetOpeningAction(1, 0.4), new SetPressureAction(1, 6e5), failing!]));

        Assert.That(_valve.Opening, Is.EqualTo(1));
        Assert.That(_producer.Flow.Pressure, Is.EqualTo(5e5));
    }

    [Test]
    public void MissingInverseUndoesPreviousOnes()
    {
        var error = Assert.Throws<InvalidOperationException>(() => _graph.Apply(
            [new SetOpeningAction(1, 0.4), new SetPressureAction(1, 6e5), new NoInverseAction(2)]))!;

        Assert.That(error.Message, Does.Contain(nameof(NoInverseAction)).And.Contain("2"));
        Assert.That(_valve.Opening, Is.EqualTo(1));
        Assert.That(_producer.Flow.Pressure, Is.EqualTo(5e5));
    }

    [Test]
    public void BrokenUndoDoesNotStopRollback()
    {
        var error = Assert.Throws<AggregateException>(() => _graph.Apply([new SetPressureAction(1, 6e5),
            new BrokenUndoAction(2), new SetOpeningAction(1, 0.4), new SetOpeningAction(99, 0.5)]))!;

        Assert.That(error.InnerExceptions.Select(e => e.GetType()),
            Is.EqualTo(new[] { typeof(KeyNotFoundException), typeof(NotSupportedException) }));
        Assert.That(_valve.Opening, Is.EqualTo(1));
        Assert.That(_producer.Flow.Pressure, Is.EqualTo(5e5));
    }

    [Test]
    public void EmptyListChangesNothing() => Assert.That(_graph.Apply([]), Is.Empty);

    [Test]
    public void NullArgumentsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => _graph.Apply(null!));
        Assert.Throws<ArgumentNullException>(() => ((Graph)null!).Apply([]));
    }
}
