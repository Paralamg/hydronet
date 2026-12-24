using HydroNet.Abstractions.Models;
using HydroNet.Models.Actions;
using HydroNet.Models.Nodes;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Actions;

public class NodeActionTests
{
    private static readonly TestOil Oil = new(8e-7);
    private static readonly TestOil Other = new(2e-5);

    private static IEnumerable<TestCaseData> Boundaries()
    {
        yield return new TestCaseData(ProducerModel.FromPressure(1, 5e5, Oil.Mixture, 300),
            new SetPressureAction(1, 6e5), new SetPressureAction(1, 5e5), 6e5, 0.0).SetArgDisplayNames("ProducerPressure");
        yield return new TestCaseData(ConsumerModel.FromPressure(1, 5e5),
            new SetPressureAction(1, 6e5), new SetPressureAction(1, 5e5), 6e5, 0.0).SetArgDisplayNames("ConsumerPressure");
        yield return new TestCaseData(ProducerModel.FromMassFlowRate(1, 5, Oil.Mixture, 300, 3e5),
            new SetMassFlowRateAction(1, 7), new SetMassFlowRateAction(1, 5), 3e5, 7.0).SetArgDisplayNames("ProducerFlow");
        yield return new TestCaseData(ConsumerModel.FromMassFlowRate(1, 5, 3e5),
            new SetMassFlowRateAction(1, 7), new SetMassFlowRateAction(1, 5), 3e5, -7.0).SetArgDisplayNames("ConsumerFlow");
    }

    [TestCaseSource(nameof(Boundaries))]
    public void BoundaryActionSetsValueAndReturnsInverse(NodeModel node, INodeAction action, INodeAction inverse,
        double pressure, double massFlowRate)
    {
        var (flow, calc) = (node.Flow, node.CalcFlow);

        var undo = action.Apply(node);

        Assert.That(action.TargetId, Is.EqualTo(1));
        Assert.That((node.Flow.Pressure, node.Flow.MassFlowRate), Is.EqualTo((pressure, massFlowRate)));
        Assert.That(node.CalcFlow, Is.EqualTo(calc));
        Assert.That(undo, Is.EqualTo(inverse));
        undo.Apply(node);
        Assert.That(node.Flow, Is.EqualTo(flow));
    }

    // The withdrawal is stored with a minus sign, so a zero one is −0.0.
    [Test]
    public void ZeroWithdrawalCanBeRestored()
    {
        var node = ConsumerModel.FromMassFlowRate(1, 0);
        INodeAction action = new SetMassFlowRateAction(1, 7);

        var undo = action.Apply(node);
        undo.Apply(node);

        Assert.That(node.Flow.MassFlowRate, Is.Zero);
    }

    private static IEnumerable<TestCaseData> OtherBorders()
    {
        yield return new TestCaseData(ProducerModel.FromMassFlowRate(1, 5, Oil.Mixture, 300), new SetPressureAction(1, 6e5));
        yield return new TestCaseData(ConsumerModel.FromMassFlowRate(1, 5), new SetPressureAction(1, 6e5));
        yield return new TestCaseData(ProducerModel.FromPressure(1, 5e5, Oil.Mixture, 300), new SetMassFlowRateAction(1, 7));
        yield return new TestCaseData(ConsumerModel.FromPressure(1, 5e5), new SetMassFlowRateAction(1, 7));
        yield return new TestCaseData(new JunctionModel(1), new SetPressureAction(1, 6e5));
        yield return new TestCaseData(new JunctionModel(1), new SetMassFlowRateAction(1, 7));
        yield return new TestCaseData(new JunctionModel(1), new SetMassFlowRateAction(1, 0));
    }

    [TestCaseSource(nameof(OtherBorders))]
    public void OtherBorderTypeIsRejected(NodeModel node, INodeAction action)
    {
        var (flow, border) = (node.Flow, node.BorderType);

        var error = Assert.Throws<ArgumentException>(() => action.Apply(node))!;

        Assert.That(error.Message, Does.Contain("1"));
        Assert.That((node.Flow, node.BorderType), Is.EqualTo((flow, border)));
    }

    [TestCase(double.NaN)]
    [TestCase(-1)]
    public void RejectedBoundaryKeepsNode(double value)
    {
        var pressure = ConsumerModel.FromPressure(1, 5e5);
        var demand = ConsumerModel.FromMassFlowRate(1, 5);
        INodeAction setPressure = new SetPressureAction(1, value), setDemand = new SetMassFlowRateAction(1, value);

        Assert.Catch<ArgumentException>(() => setPressure.Apply(pressure));
        Assert.Catch<ArgumentException>(() => setDemand.Apply(demand));

        Assert.That(pressure.Flow.Pressure, Is.EqualTo(5e5));
        Assert.That(demand.Flow.MassFlowRate, Is.EqualTo(-5));
    }

    private static IEnumerable<TestCaseData> RejectedActions()
    {
        yield return new TestCaseData(ConsumerModel.FromPressure(17, 5e5), new SetPressureAction(17, -1));
        yield return new TestCaseData(ConsumerModel.FromMassFlowRate(17, 5), new SetMassFlowRateAction(17, -1));
        yield return new TestCaseData(ProducerModel.FromPressure(17, 5e5, Oil.Mixture, 300),
            new SetSupplyAction(17, null!, 310));
    }

    [TestCaseSource(nameof(RejectedActions))]
    public void RejectedValueNamesAction(NodeModel node, INodeAction action)
    {
        var error = Assert.Throws<ArgumentException>(() => action.Apply(node))!;

        Assert.That(error.Message, Does.Contain(action.GetType().Name).And.Contain("17"));
        Assert.That(error.InnerException, Is.InstanceOf<ArgumentException>());
    }

    [Test]
    public void SupplyActionReturnsPreviousMixture()
    {
        var node = ProducerModel.FromPressure(1, 5e5, Oil.Mixture, 300);
        var (flow, calc) = (node.Flow, node.CalcFlow);
        INodeAction action = new SetSupplyAction(1, Other.Mixture, 310);

        var undo = action.Apply(node);

        Assert.That(node.Flow.Mixture, Is.SameAs(Other.Mixture));
        Assert.That(node.Flow.Temperature, Is.EqualTo(310));
        Assert.That((node.Flow.Pressure, node.Flow.MassFlowRate), Is.EqualTo((flow.Pressure, flow.MassFlowRate)));
        Assert.That(node.CalcFlow, Is.EqualTo(calc));
        Assert.That(((SetSupplyAction)undo).Mixture, Is.SameAs(Oil.Mixture));
        undo.Apply(node);
        Assert.That(node.Flow, Is.EqualTo(flow));
    }

    [Test]
    public void RejectedSupplyKeepsNode()
    {
        var node = ProducerModel.FromPressure(1, 5e5, Oil.Mixture, 300);
        var flow = node.Flow;
        INodeAction noMixture = new SetSupplyAction(1, null!, 310), cold = new SetSupplyAction(1, Other.Mixture, 0);

        Assert.Catch<ArgumentException>(() => noMixture.Apply(node));
        Assert.Catch<ArgumentException>(() => cold.Apply(node));
        Assert.Throws<ArgumentException>(() => cold.Apply(ConsumerModel.FromPressure(1, 5e5)));

        Assert.That(node.Flow, Is.EqualTo(flow));
    }
}
