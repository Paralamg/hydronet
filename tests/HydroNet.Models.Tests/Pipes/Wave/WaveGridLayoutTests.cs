using HydroNet.Models.Pipes.Wave;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Pipes.Wave;

public class WaveGridLayoutTests
{
    [TestCase(12300, 24, 300)]
    [TestCase(150, 0, 150)]
    [TestCase(12000, 24, 0)]
    public void SplitsLengthIntoCellsAndRemainder(double length, int cells, double remainder)
    {
        var layout = WaveGridLayout.Create(length, 1000, 0.5);
        Assert.Multiple(() =>
        {
            Assert.That(layout.CharacteristicSegments, Is.EqualTo(cells));
            Assert.That(layout.CellLength, Is.EqualTo(500));
            Assert.That(layout.RemainderLength, Is.EqualTo(remainder).Within(1e-9));
        });
    }

    [TestCase(1 + 1e-13)]
    [TestCase(1 - 1e-13)]
    public void NearlyCommensurateLengthSnapsToZeroRemainder(double scale)
    {
        var layout = WaveGridLayout.Create(12000 * scale, 1000, 0.5);
        Assert.Multiple(() =>
        {
            Assert.That(layout.CharacteristicSegments, Is.EqualTo(24));
            Assert.That(layout.RemainderLength, Is.Zero);
        });
    }

    [TestCase(0, 1000, 0.5)]
    [TestCase(100, 0, 0.5)]
    [TestCase(100, 1000, 0)]
    [TestCase(double.NaN, 1000, 0.5)]
    public void RejectsInvalidArguments(double length, double waveSpeed, double timeStep) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => WaveGridLayout.Create(length, waveSpeed, timeStep));

    // A cell count beyond the geometry limit would saturate the integer cast and build a wrong grid silently.
    [Test]
    public void RejectsGridBeyondSegmentLimit() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => WaveGridLayout.Create(1e9, 1, 1e-3));
}
