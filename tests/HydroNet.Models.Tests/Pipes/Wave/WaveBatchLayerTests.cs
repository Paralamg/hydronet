using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Pipes;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Pipes.Wave;

public class WaveBatchLayerTests
{
    private const double Diameter = 0.5, Roughness = 1e-4, Viscosity = 1e-5, Density = 850, BulkModulus = 1.5e9;
    private const double ReferencePressure = 101325, Temperature = 300;
    private static readonly PipeWall Wall = new(0.008, 2e11, 0.28);
    private static readonly OilPassport Oil = new(1, 1, Density, ReferencePressure, BulkModulus,
        new ViscosityData.Constant(Viscosity), 2000, 260, 100);
    private static readonly OilPassport Heavy = new(2, 1, 960, ReferencePressure, BulkModulus,
        new ViscosityData.Constant(Viscosity), 2000, 260, 100);
    private static readonly WaveFluid A = new(new OilMixture([(Oil, 1)]), Temperature);
    private static readonly WaveFluid B = new(new OilMixture([(Heavy, 1)]), Temperature);
    private static readonly WaveFluid C = A with { Temperature = 310 };

    private static IWaveBatchArc Build(double cells = 4)
    {
        var geometry = new PipeGeometry(100, Diameter, Roughness, 100, [new(0, 0), new(100, 0)]);
        var pipe = new PipeModel(7, geometry, PipeMode.Wave, Wall);
        pipe.InletFlow = pipe.OutletFlow = new Flow(5e6, 10, Temperature, A.Mixture).Bind(new OilPropertiesModel([Oil, Heavy]));
        pipe.SetSteadyProfile([5e6, 5e6], [10]);
        var wave = (IWaveBatchArc)pipe.NewWave();
        wave.ConfigureBatches(new(WaveFillUnit.Mass, [new(A, 10)]), null, new());
        wave.Build(100 / cells / wave.EstimateWaveSpeed());
        wave.Activate();
        return wave;
    }

    [Test]
    public void CompetingExits()
    {
        var wave = Build();
        wave.Withdraw(2, -3);
        wave.Inject(2, -3, B, C);
        wave.RefreshBatchCells();
        Assert.That(wave.GetBatchProfile().Batches.Select(x => x.Batch), Is.EqualTo(new WaveBatch[] { new(B, 2), new(A, 10), new(C, 3) }));
        Assert.That(wave.Withdraw(-1, 2), Is.EqualTo((B, C)));
        wave.Inject(-1, 2, null, null);
        wave.RefreshBatchCells();
        var profile = wave.GetBatchProfile();
        Assert.That(profile.Batches.Select(x => x.Batch.Mass), Is.EqualTo(new[] { 1d, 10d, 1d }));
        Assert.Throws<InvalidOperationException>(() => wave.Withdraw(-7, 6));
        Assert.That(wave.GetBatchProfile().Batches, Is.EqualTo(profile.Batches));
    }

    [Test]
    public void UniformStockChecksBothExitsBeforeAddingInputs()
    {
        var wave = Build();
        wave.SaveLayer();
        Assert.Throws<InvalidOperationException>(() => wave.AdvanceUniform(10, 11));
        Assert.Throws<InvalidOperationException>(() => wave.AdvanceUniform(-6, 5));
        wave.AdvanceUniform(-2, 1);
        Assert.That(wave.GetBatchProfile().Batches.Single().Batch, Is.EqualTo(new WaveBatch(A, 7)));
        wave.RestoreLayer();
        Assert.That(wave.GetBatchProfile().Batches.Single().Batch, Is.EqualTo(new WaveBatch(A, 10)));
    }

    [Test]
    public void ChangedCellOnly()
    {
        var wave = Build();
        var view = wave.SteadyView;
        var before = view.SolveSegment(0, 5e6, 5e6, 10);
        wave.Inject(1, 0, B, null);
        wave.RefreshBatchCells();
        Assert.That(view.SolveSegment(0, 5e6, 5e6, 10), Is.Not.EqualTo(before));
        Assert.That(view.SolveSegment(1, 5e6, 5e6, 10), Is.EqualTo(before));
    }

    [Test]
    public void RestoreBox()
    {
        var wave = Build(.5);
        var before = wave.PrepareStep();
        wave.SaveLayer();
        wave.Inject(1, 0, B, null);
        wave.RefreshBatchCells();
        var after = wave.PrepareStep();
        Assert.That(after, Is.Not.EqualTo(before));
        wave.RestoreLayer();
        Assert.That(wave.PrepareStep(), Is.EqualTo(before));
        wave.Inject(1, 0, B, null);
        wave.RefreshBatchCells();
        Assert.That(wave.PrepareStep(), Is.EqualTo(after));
    }
}
