using HydroNet.Models.Arcs;
using HydroNet.Models.Pipes;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Arcs;

public class ArcModelTests
{
    private static readonly TestOil Oil = new(20e-6);

    [Test]
    public void AllArcsDeriveFromArcModelWithIdentityTransport()
    {
        ArcModel[] arcs = [new PumpModel(1, [100.0]), new ValveModel(2, 0.5, 1), new PipeModel(3, 100, 0.5, 1e-5, 0)];
        foreach (var arc in arcs)
        {
            Assert.That(arc.PreservesFluid, Is.True);
            Assert.That(arc.GetOutletTemperature(310.5), Is.EqualTo(310.5));
            Assert.That(arc.GetOutletMixture(Oil.Mixture), Is.SameAs(Oil.Mixture));
        }
    }
}
