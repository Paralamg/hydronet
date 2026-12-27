using HydroNet.Projects.Description;

namespace HydroNet.Calibration.Archive;

/// <summary>Finds the nearest pressure and flow points in every direction along the network.</summary>
internal static class PointNeighbors
{
    /// <returns>Ids of neighbours in ascending order for every point of the project.</returns>
    public static IReadOnlyDictionary<long, IReadOnlyList<long>> Find(PipelineDescription description)
    {
        (long Id, long From, long To)[] arcs =
        [
            .. description.Pipes.Select(pipe => (pipe.Id, pipe.From, pipe.To)),
            .. description.Equipment.Select(equipment => (equipment.Id, equipment.From, equipment.To))
        ];
        var ends = arcs.ToDictionary(arc => arc.Id);
        var arcsOfNode = arcs.SelectMany(arc => new[] { (Node: arc.From, Arc: arc), (Node: arc.To, Arc: arc) })
            .ToLookup(item => item.Node, item => item.Arc);
        var witnesses = description.DataPoints.Where(point => IsWitness(point.Quantity)).ToLookup(point => point.Location, point => point.Id);
        return description.DataPoints.ToDictionary(point => point.Id, Search);

        IReadOnlyList<long> Search(DataPointDescription point)
        {
            var found = new SortedSet<long>();
            var visited = new HashSet<DataPointLocation> { point.Location };
            var queue = new Queue<long>();
            Meet(point.Location);
            if (point.Location is DataPointLocation.AtNode { Node: var start })
                queue.Enqueue(start);
            else if (point.Location is DataPointLocation.OnArc { Arc: var arc })
            {
                Enter(ends[arc].From);
                Enter(ends[arc].To);
            }

            while (queue.TryDequeue(out var node))
                foreach (var next in arcsOfNode[node])
                {
                    var place = new DataPointLocation.OnArc(next.Id);
                    if (visited.Add(place) && !Meet(place))
                        Enter(next.From == node ? next.To : next.From);
                }

            found.Remove(point.Id);
            return [.. found];

            void Enter(long node)
            {
                var place = new DataPointLocation.AtNode(node);
                if (visited.Add(place) && !Meet(place))
                    queue.Enqueue(node);
            }

            bool Meet(DataPointLocation place)
            {
                found.UnionWith(witnesses[place]);
                return witnesses.Contains(place);
            }
        }
    }

    // A change of regime reaches pressures and flows at once, while other quantities follow the oil.
    private static bool IsWitness(DataPointQuantity quantity) =>
        quantity.IsFlow() || quantity is DataPointQuantity.GaugePressure or DataPointQuantity.AbsolutePressure;
}
