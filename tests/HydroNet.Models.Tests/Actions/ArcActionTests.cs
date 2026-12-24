using HydroNet.Abstractions.Models;
using HydroNet.Models.Actions;
using HydroNet.Models.Arcs;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Actions;

public class ArcActionTests
{
    private static readonly TestOil Oil = new(8e-7);

    private static PumpModel Pump(double frequency) => new(1, [200, 0, -1e-5], frequency);

    private static IEnumerable<TestCaseData> Cases()
    {
        yield return Case(new ValveModel(1, 0.5) { Opening = 0.7 }, v => v.Opening,
            new SetOpeningAction(1, 0.4), new SetOpeningAction(1, 0.7), new SetOpeningAction(1, 1.5), "Opening");
        yield return Case(new ValveModel(1, 0.5) { Opening = 0.7 }, v => v.Opening,
            new SetOpeningAction(1, 0), new SetOpeningAction(1, 0.7), new SetOpeningAction(1, double.NaN), "Closure");
        yield return Case(new LocalResistanceModel(1, 0.5, 3), r => r.ResistanceCoefficient,
            new SetResistanceAction(1, 50), new SetResistanceAction(1, 3), new SetResistanceAction(1, 0), "Resistance");
        yield return Case(Pump(0.9), p => p.RelativeFrequency,
            new SetFrequencyAction(1, 1.05), new SetFrequencyAction(1, 0.9), new SetFrequencyAction(1, 0), "Frequency");

        static TestCaseData Case<T>(T model, Func<T, double> read, IArcAction action, IArcAction inverse,
            IArcAction rejected, string name) where T : ArcModel =>
            new TestCaseData(model, () => read(model), action, inverse, rejected).SetArgDisplayNames(name);
    }

    private static double Value(IArcAction action) => action switch
    {
        SetOpeningAction a => a.Opening,
        SetResistanceAction a => a.ResistanceCoefficient,
        SetFrequencyAction a => a.RelativeFrequency,
        _ => throw new ArgumentException("Unknown action", nameof(action))
    };

    [TestCaseSource(nameof(Cases))]
    public void ApplySetsValueAndReturnsInverse(ArcModel model, Func<double> read, IArcAction action,
        IArcAction inverse, IArcAction rejected)
    {
        var before = read();
        model.InletFlow = Oil.At(3e5, 17);
        model.OutletFlow = Oil.At(2e5, 16);

        var undo = action.Apply(model);

        Assert.That(action.TargetId, Is.EqualTo(1));
        Assert.That(read(), Is.EqualTo(Value(action)));
        Assert.That(undo, Is.EqualTo(inverse));
        undo.Apply(model);
        Assert.That(read(), Is.EqualTo(before));
        Assert.That((model.InletFlow.Pressure, model.InletFlow.MassFlowRate), Is.EqualTo((3e5, 17.0)));
        Assert.That((model.OutletFlow.Pressure, model.OutletFlow.MassFlowRate), Is.EqualTo((2e5, 16.0)));
    }

    [TestCaseSource(nameof(Cases))]
    public void RejectedValueKeepsModel(ArcModel model, Func<double> read, IArcAction action,
        IArcAction inverse, IArcAction rejected)
    {
        var before = read();

        Assert.Catch<ArgumentException>(() => rejected.Apply(model));

        Assert.That(read(), Is.EqualTo(before));
    }

    [Test]
    public void RejectedValueNamesAction()
    {
        IArcAction action = new SetOpeningAction(17, 1.5);

        var error = Assert.Throws<ArgumentException>(() => action.Apply(new ValveModel(17, 0.5)))!;

        Assert.That(error.Message, Does.Contain(nameof(SetOpeningAction)).And.Contain("17"));
        Assert.That(error.InnerException, Is.InstanceOf<ArgumentException>());
    }

    [Test]
    public void WrongModelIsRejected()
    {
        IArcAction action = new SetOpeningAction(1, 0.5);

        var error = Assert.Throws<ArgumentException>(() => action.Apply(Pump(1)))!;

        Assert.That(error.Message, Does.Contain("1").And.Contain("ValveModel").And.Contain("PumpModel"));
    }
}
