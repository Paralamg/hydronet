using HydroNet.Models.Nodes;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Nodes;

public class NodeModelTests
{
    private static readonly TestOil Oil = new(20e-6);

    [Test]
    public void AllNodesDeriveFromNodeModel()
    {
        Assert.That(new JunctionModel(1), Is.InstanceOf<NodeModel>());
        Assert.That(ConsumerModel.FromPressure(2, 1e5), Is.InstanceOf<NodeModel>());
        Assert.That(ProducerModel.FromMassFlowRate(3, 1, Oil.Mixture, 300), Is.InstanceOf<NodeModel>());
    }
}
