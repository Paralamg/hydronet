using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using NUnit.Framework;

namespace HydroNet.Models.Tests;

public class FlowTests
{
    private static readonly TestOil Oil = new(1e-5);

    [Test]
    public void WritingFlowAllocatesNothing()
    {
        var valve = new ValveModel(1, 0.5, 10) { InletFlow = Oil.At(1e6, 1), OutletFlow = Oil.At(1e6, 1) };
        var node = ConsumerModel.FromMassFlowRate(2, 1);
        node.CalcFlow = Oil.At(1e6, 1);
        Write(1);

        var before = GC.GetAllocatedBytesForCurrentThread();
        Write(100);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.That(valve.InletFlow.Pressure, Is.EqualTo(1e6 + 99));
        Assert.That(allocated, Is.Zero);

        void Write(int count)
        {
            for (var i = 0; i < count; i++)
            {
                valve.InletFlow = valve.InletFlow with { Pressure = 1e6 + i, MassFlowRate = i };
                node.CalcFlow = node.CalcFlow with { Pressure = 1e6 + i, MassFlowRate = i };
            }
        }
    }

    [Test]
    public void EvaluationMatchesStateAtTheSamePressure()
    {
        var flow = Oil.At(1e6, 1) with { Temperature = 290 };
        var state = flow.StateAt(2e6);
        var density = new FluidDensity(state.Density, state.DensityPressureDerivative);

        Assert.That(flow.DensityAt(2e6), Is.EqualTo(density));
        Assert.That(flow.PropertiesAt(2e6), Is.EqualTo(new FluidProperties(density, state.KinematicViscosity,
            state.KinematicViscosityPressureDerivative)));
    }

    [Test]
    public void UnboundFlowRejectsEvaluation()
    {
        var unbound = new Flow(1e6, 1, 300, Oil.Mixture);
        var empty = Oil.At(1e6, 1) with { Mixture = null };
        foreach (var flow in new[] { unbound, empty })
        {
            Assert.Throws<InvalidOperationException>(() => flow.DensityAt(1e6));
            Assert.Throws<InvalidOperationException>(() => flow.PropertiesAt(1e6));
        }
    }
}
