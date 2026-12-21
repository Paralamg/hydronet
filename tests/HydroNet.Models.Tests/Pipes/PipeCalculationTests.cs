using HydroNet.Abstractions.Pipes;
using HydroNet.Abstractions.Waves;
using HydroNet.Models.Pipes;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Pipes;

public class PipeCalculationTests
{
    private static PipeModel MakePipe(PipeMode mode) =>
        new(1, new PipeGeometry(3000, 0.5, 1e-4, 1000, [new ElevationPoint(0, 0), new ElevationPoint(3000, 0)]), mode);

    [Test]
    public void SteadyCalculationIsSegmented([Values] PipeMode mode) =>
        Assert.That(MakePipe(mode).CreateCalculation(CalculationKind.Steady),
            Is.InstanceOf<ISegmentedArc>().And.Not.InstanceOf<IWaveArc>());

    [Test]
    public void WaveCalculationOfWavePipeIsWave() =>
        Assert.That(MakePipe(PipeMode.Wave).CreateCalculation(CalculationKind.Wave), Is.InstanceOf<IWaveArc>());

    [Test]
    public void WaveCalculationOfQuasiSteadyPipeIsSegmented() =>
        Assert.That(MakePipe(PipeMode.QuasiSteady).CreateCalculation(CalculationKind.Wave),
            Is.InstanceOf<ISegmentedArc>().And.Not.InstanceOf<IWaveArc>());

    [Test]
    public void SteadyCalculationSharesDescriptionProfile()
    {
        var pipe = MakePipe(PipeMode.QuasiSteady);
        var steady = (ISegmentedArc)pipe.CreateCalculation(CalculationKind.Steady);

        steady.SetSteadyProfile([3e5, 2.5e5, 2e5, 1.5e5], [10, 10, 10]);

        Assert.That(pipe.Pressures, Is.EqualTo(new[] { 3e5, 2.5e5, 2e5, 1.5e5 }));
        Assert.That(pipe.HasProfile, Is.True);
        Assert.That(pipe.HasWaveProfile, Is.False);
    }

    [Test]
    public void UndefinedKindIsRejected() =>
        Assert.Throws<ArgumentException>(() => MakePipe(PipeMode.Wave).CreateCalculation((CalculationKind)0));
}
