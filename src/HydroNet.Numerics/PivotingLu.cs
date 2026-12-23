namespace HydroNet.Numerics;

/// <summary>Sparse LU with row exchanges for the rare blocks that <see cref="SymmetricPatternLu"/> leaves.</summary>
/// <remarks>
/// Columns are eliminated left to right, each by the earlier columns it reaches (the left-looking scheme of Gilbert,
/// Peierls 1988). Reached pivots are taken from a heap in elimination order instead of the depth-first search of the
/// paper. The diagonal stays the pivot while it is at least <c>tolerance</c> of the largest entry of its column
/// (threshold pivoting: Duff, Erisman, Reid 2017), which keeps the fill of the elimination order. Written from these
/// descriptions, not from existing code. Every factorization allocates.
/// </remarks>
internal sealed class PivotingLu
{
    private readonly record struct Entry(int Index, double Value);

    private readonly List<Entry>[] _lower;
    private readonly List<Entry>[] _upper;
    private readonly double[] _pivots;
    private readonly int[] _pivotRows;
    private readonly double[] _work;

    private PivotingLu(int n)
    {
        (_lower, _upper) = (new List<Entry>[n], new List<Entry>[n]);
        (_pivots, _pivotRows, _work) = (new double[n], new int[n], new double[n]);
    }

    /// <summary>Factorizes a CSR matrix; null if a column has no usable pivot.</summary>
    public static PivotingLu? Factorize(int[] rowPointers, int[] columns, double[] values, double tolerance)
    {
        var n = rowPointers.Length - 1;
        var byColumn = new List<Entry>[n];
        for (var j = 0; j < n; j++)
            byColumn[j] = [];
        for (var i = 0; i < n; i++)
            for (var k = rowPointers[i]; k < rowPointers[i + 1]; k++)
                byColumn[columns[k]].Add(new Entry(i, values[k]));

        var lu = new PivotingLu(n);
        var (work, reached, step) = (new double[n], new int[n], new int[n]);
        Array.Fill(reached, -1);
        Array.Fill(step, -1);
        var heap = new PriorityQueue<int, int>();
        var pattern = new List<int>();
        for (var j = 0; j < n; j++)
        {
            void Reach(int row)
            {
                if (reached[row] == j)
                    return;
                (reached[row], work[row]) = (j, 0);
                if (step[row] >= 0)
                    heap.Enqueue(row, step[row]);
                else
                    pattern.Add(row);
            }

            pattern.Clear();
            foreach (var (row, value) in byColumn[j])
            {
                Reach(row);
                work[row] = value;
            }

            var upper = lu._upper[j] = [];
            while (heap.TryDequeue(out var row, out var k))
            {
                var u = work[row];
                upper.Add(new Entry(k, u));
                if (u == 0)
                    continue;
                foreach (var (target, l) in lu._lower[k])
                {
                    Reach(target);
                    work[target] -= l * u;
                }
            }

            var pivotRow = -1;
            foreach (var row in pattern)
            {
                var size = Math.Abs(work[row]);
                if (!double.IsFinite(size))
                    return null;
                if (size > 0 && (pivotRow < 0 || size > Math.Abs(work[pivotRow])))
                    pivotRow = row;
            }

            if (pivotRow >= 0 && step[j] < 0 && reached[j] == j && work[j] != 0 &&
                Math.Abs(work[j]) >= tolerance * Math.Abs(work[pivotRow]))
                pivotRow = j;

            if (pivotRow < 0)
                return null;
            var pivot = work[pivotRow];
            (lu._pivots[j], lu._pivotRows[j], step[pivotRow]) = (pivot, pivotRow, j);
            var lower = lu._lower[j] = [];
            foreach (var row in pattern)
                if (row != pivotRow && work[row] != 0)
                    lower.Add(new Entry(row, work[row] / pivot));
        }

        return lu;
    }

    /// <summary>Overwrites x = b with the solution of A·x = b.</summary>
    public void Solve(double[] x)
    {
        var n = _pivots.Length;
        for (var k = 0; k < n; k++)
        {
            var value = _work[k] = x[_pivotRows[k]];
            foreach (var (row, l) in _lower[k])
                x[row] -= l * value;
        }

        for (var k = n - 1; k >= 0; k--)
        {
            var value = _work[k] /= _pivots[k];
            foreach (var (i, u) in _upper[k])
                _work[i] -= u * value;
        }

        Array.Copy(_work, x, n);
    }

    /// <summary>Overwrites x = b with the solution of Aᵀ·x = b.</summary>
    public void SolveTranspose(double[] x)
    {
        var n = _pivots.Length;
        for (var k = 0; k < n; k++)
        {
            var value = x[k];
            foreach (var (i, u) in _upper[k])
                value -= u * _work[i];
            _work[k] = value / _pivots[k];
        }

        for (var k = n - 1; k >= 0; k--)
        {
            var value = _work[k];
            foreach (var (row, l) in _lower[k])
                value -= l * x[row];
            x[_pivotRows[k]] = value;
        }
    }
}
