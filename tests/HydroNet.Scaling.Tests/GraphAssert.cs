using HydroNet.Scaling.Networks;
using NUnit.Framework;

namespace HydroNet.Scaling.Tests;

internal static class GraphAssert
{
    public static void Same(BuiltNetwork first, BuiltNetwork second) => Assert.Multiple(() =>
    {
        Assert.That(Arcs(second), Is.EqualTo(Arcs(first)));
        Assert.That(Heights(second), Is.EqualTo(Heights(first)));
    });

    private static IEnumerable<(long, long, long, Type)> Arcs(BuiltNetwork network) =>
        network.Graph.Arcs.Select(arc => (arc.Id, arc.Start.Id, arc.End.Id, arc.Model!.GetType())).ToArray();

    private static IEnumerable<(long, double, double)> Heights(BuiltNetwork network) =>
        network.Pipes.OrderBy(pair => pair.Key)
            .Select(pair => (pair.Key, pair.Value.Pipe.Heights[0], pair.Value.Pipe.Heights[^1])).ToArray();
}
