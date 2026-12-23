namespace HydroNet.Numerics;

/// <summary>Minimum degree elimination order of a symmetric pattern and the structure of its factors.</summary>
/// <remarks>
/// The elimination graph is kept explicitly: removing a vertex joins its neighbours into a clique (Tinney, Walker
/// 1967, scheme 2; Rose 1972). Written from these papers, not from existing code. Vertices wait in one doubly linked
/// list per degree. Memory is O(fill).
/// </remarks>
internal static class MinimumDegree
{
    /// <returns>Vertices in elimination order, and for each pivot the ascending positions of its later neighbours.</returns>
    public static (int[] Order, int[] Starts, int[] Indices) Analyze(int[] rowPointers, int[] columns)
    {
        var n = rowPointers.Length - 1;
        var neighbours = Neighbours(rowPointers, columns);
        var degrees = new int[n];
        var (heads, next, previous) = (new int[n + 1], new int[n], new int[n]);
        Array.Fill(heads, -1);

        void Insert(int v)
        {
            var head = heads[degrees[v]];
            (next[v], previous[v], heads[degrees[v]]) = (head, -1, v);
            if (head >= 0)
                previous[head] = v;
        }

        void Remove(int v)
        {
            if (previous[v] >= 0)
                next[previous[v]] = next[v];
            else
                heads[degrees[v]] = next[v];
            if (next[v] >= 0)
                previous[next[v]] = previous[v];
        }

        for (var v = n - 1; v >= 0; v--)
        {
            degrees[v] = neighbours[v].Length;
            Insert(v);
        }

        var (order, position, starts, marks) = (new int[n], new int[n], new int[n + 1], new int[n]);
        var (stamp, lowest) = (0, 0);
        for (var k = 0; k < n; k++)
        {
            while (heads[lowest] < 0)
                lowest++;
            var pivot = heads[lowest];
            Remove(pivot);
            (order[k], position[pivot]) = (pivot, k);
            var clique = neighbours[pivot].AsSpan(0, degrees[pivot]);
            starts[k + 1] = starts[k] + clique.Length;
            if (clique.Length == n - k - 1)
            {
                // The minimum degree joins everything left: the rest is a full matrix in any order.
                for (var i = 0; i < clique.Length; i++)
                {
                    var v = clique[i];
                    (order[k + 1 + i], position[v]) = (v, k + 1 + i);
                    starts[k + 2 + i] = starts[k + 1 + i] + clique.Length - 1 - i;
                    neighbours[v] = clique[(i + 1)..].ToArray();
                }

                break;
            }

            foreach (var v in clique)
            {
                Remove(v);
                var list = neighbours[v];
                var count = 0;
                marks[v] = ++stamp;
                for (var i = 0; i < degrees[v]; i++)
                    if (list[i] != pivot)
                        marks[list[count++] = list[i]] = stamp;
                foreach (var w in clique)
                    if (marks[w] != stamp)
                    {
                        if (count == list.Length)
                            Array.Resize(ref list, 2 * count + 2);
                        list[count++] = w;
                    }

                neighbours[v] = list;
                degrees[v] = count;
                Insert(v);
                lowest = Math.Min(lowest, count);
            }
        }

        var indices = new int[starts[n]];
        for (var k = 0; k < n; k++)
        {
            for (var i = starts[k]; i < starts[k + 1]; i++)
                indices[i] = position[neighbours[order[k]][i - starts[k]]];
            Array.Sort(indices, starts[k], starts[k + 1] - starts[k]);
        }

        return (order, starts, indices);
    }

    /// <summary>Neighbour lists of A + Aᵀ without the diagonal and duplicates.</summary>
    private static int[][] Neighbours(int[] rowPointers, int[] columns)
    {
        var n = rowPointers.Length - 1;
        var counts = new int[n];
        for (var i = 0; i < n; i++)
            for (var k = rowPointers[i]; k < rowPointers[i + 1]; k++)
                if (columns[k] != i)
                {
                    counts[i]++;
                    counts[columns[k]]++;
                }

        var lists = new int[n][];
        for (var i = 0; i < n; i++)
            lists[i] = new int[counts[i]];
        Array.Clear(counts);
        for (var i = 0; i < n; i++)
            for (var k = rowPointers[i]; k < rowPointers[i + 1]; k++)
                if (columns[k] != i)
                {
                    lists[i][counts[i]++] = columns[k];
                    lists[columns[k]][counts[columns[k]]++] = i;
                }

        for (var i = 0; i < n; i++)
        {
            Array.Sort(lists[i]);
            var unique = 0;
            for (var k = 0; k < lists[i].Length; k++)
                if (k == 0 || lists[i][k] != lists[i][k - 1])
                    lists[i][unique++] = lists[i][k];
            Array.Resize(ref lists[i], unique);
        }

        return lists;
    }
}
