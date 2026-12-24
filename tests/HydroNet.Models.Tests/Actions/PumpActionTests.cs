using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Models.Actions;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Network;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Actions;

public class PumpActionTests
{
    private readonly PumpModel _pump = new(2, [250.0]);
    private readonly Graph _graph = new();

    public PumpActionTests()
    {
        _graph.AddNode(new JunctionModel(1));
        _graph.AddNode(new JunctionModel(2));
        _graph.AddArc(_pump, 1, 2);
    }

    [SetUp]
    public void Reset() => _pump.RelativeFrequency = 1;

    private static IEnumerable<IModelAction> Commands() =>
        [new StopPumpAction(2, 5), new StopPumpAction(2, 0), new StartPumpAction(2, 3, 0.9), new SetFrequencyAction(2, 0.7)];

    [TestCaseSource(nameof(Commands))]
    public void UndoRestoresUnfinishedRamp(IModelAction command)
    {
        _pump.Stop(0);
        _pump.Start(10);
        ((ITimeDependentArc)_pump).Advance(4);
        var control = _pump.Control;

        var undo = _graph.Apply([command]);
        Assert.That(_pump.Control, Is.Not.EqualTo(control));
        _graph.Apply(undo);

        Assert.That(_pump.Control, Is.EqualTo(control));
    }

    [Test]
    public void StartUsesNominalFrequencyByDefault()
    {
        _graph.Apply([new StopPumpAction(2, 0)]);
        Assert.That(_pump.IsClosed, Is.True);

        _graph.Apply([new StartPumpAction(2, 0)]);

        Assert.That(_pump.RelativeFrequency, Is.EqualTo(1));
    }

    [Test]
    public void SetFrequencyRestartsStoppedPump()
    {
        _pump.Stop(0);

        var undo = _graph.Apply([new SetFrequencyAction(2, 0.8)]);
        Assert.That(_pump.RelativeFrequency, Is.EqualTo(0.8));

        _graph.Apply(undo);
        Assert.That(_pump.IsClosed, Is.True);
    }

    [Test]
    public void RunningPumpKeepsPlainUndo() =>
        Assert.That(_graph.Apply([new SetFrequencyAction(2, 0.8)]), Is.EqualTo(new[] { new SetFrequencyAction(2, 1) }));

    [Test]
    public void RejectedActionNamesPump()
    {
        _pump.Stop(10);
        var control = _pump.Control;

        Assert.That(() => _graph.Apply([new StopPumpAction(2, -1)]),
            Throws.ArgumentException.With.Message.Contains("ArcId = 2"));

        Assert.That(_pump.Control, Is.EqualTo(control));
    }
}
