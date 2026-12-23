namespace HydroNet.Numerics.Tests;

/// <summary>CSR test matrices and patterns.</summary>
internal static class SparseMatrices
{
    /// <summary>CSR arrays of a dense matrix: its non-zero entries and the whole diagonal.</summary>
    public static (int[] Rows, int[] Columns, double[] Values) Csr(double[,] a)
    {
        var n = a.GetLength(0);
        var rows = new int[n + 1];
        var columns = new List<int>();
        var values = new List<double>();
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
                if (a[i, j] != 0 || i == j)
                {
                    columns.Add(j);
                    values.Add(a[i, j]);
                }

            rows[i + 1] = columns.Count;
        }

        return (rows, [.. columns], [.. values]);
    }

    /// <summary>Unsymmetric matrix of a graph whose diagonal strictly dominates its column.</summary>
    public static double[,] ColumnDominant(int n, IEnumerable<(int A, int B)> edges)
    {
        var random = new Random(5);
        var a = new double[n, n];
        for (var i = 0; i < n; i++)
            a[i, i] = 0.01;
        foreach (var (i, j) in edges)
        {
            var (forward, backward) = (random.NextDouble() + 0.1, random.NextDouble() + 0.1);
            a[i, j] = -forward;
            a[j, j] += forward;
            a[j, i] = -backward;
            a[i, i] += backward;
        }

        return a;
    }

    public static IEnumerable<(int, int)> Chain(int n) => Enumerable.Range(1, n - 1).Select(i => (i - 1, i));

    public static IEnumerable<(int, int)> Cycle(int n) => Chain(n).Append((n - 1, 0));

    public static IEnumerable<(int, int)> Complete(int n) =>
        Enumerable.Range(0, n).SelectMany(i => Enumerable.Range(i + 1, n - i - 1).Select(j => (i, j)));

    public static IEnumerable<(int, int)> Grid(int side)
    {
        for (var i = 0; i < side * side; i++)
        {
            if (i % side > 0)
                yield return (i - 1, i);
            if (i >= side)
                yield return (i - side, i);
        }
    }
}
