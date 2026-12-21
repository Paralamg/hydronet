using NUnit.Framework;
using HydroNet.Solvers.Tests.Acceptance;

namespace HydroNet.Solvers.Tests.Dynamic;

/// <summary>
/// Steep reflected fronts in a wave pipe whose length is a multiple of the cell: the outlet of a 20 km pipe closes in
/// 1 s and the reflections return four times in 80 s. With the new-point friction of the interior points only
/// linearized about the accepted flow, the 500 m grid drifted from the eight times finer one at every arrival
/// (1.99e-2 of the Joukowsky rise; 2.96e-3 with the trapezoid solved exactly). Stage 4.1, results/09-fixed-step.md.
/// </summary>
public class WavePipeFrontTests
{
    [Test]
    public void ReflectedFrontsFollowFineGrid()
    {
        var (error, grid) = NoncommensuratePipeAcceptanceTests.Measure(20_000, closure: 1, cell: 500,
            remainderAtReservoir: false, endTime: 80);
        Assert.That(grid.RemainderLength, Is.Zero);
        Assert.That(error, Is.LessThan(5e-3));
    }
}
