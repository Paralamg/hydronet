namespace HydroNet.Numerics;

/// <summary>
/// LU of a sparse matrix with pivots on the diagonal and a structure fixed at construction. Rows and columns are
/// already in elimination order.
/// </summary>
/// <remarks>
/// The structure is that of A + Aᵀ, so column k of L and row k of U share one index list. Elimination is the
/// right-looking (submatrix) form of Gaussian elimination (Duff, Erisman, Reid, "Direct Methods for Sparse Matrices",
/// 2017; George, Liu, "Computer Solution of Large Sparse Positive Definite Systems", 1981). Written from these
/// descriptions, not from existing code. Factorization and solves do not allocate.
/// </remarks>
internal sealed class SymmetricPatternLu
{
    /// <summary>Largest accepted |l|: a pivot below a tenth of its column is left to partial pivoting.</summary>
    private const double MaxMultiplier = 10;

    /// <summary>Target positions are stored while they take at most this many integers per factor entry.</summary>
    private const int StoredTargetsPerEntry = 8;

    private readonly int[] _starts;
    private readonly int[] _indices;
    private readonly double[] _lower;
    private readonly double[] _upper;
    private readonly double[] _diagonal;
    private readonly int[] _slots;
    private readonly int[]? _targets;

    /// <param name="starts">Start of the index list of each pivot, length n + 1.</param>
    /// <param name="indices">Later rows (columns) coupled to each pivot, ascending within a pivot.</param>
    /// <param name="rowPointers">CSR rows of A in elimination order.</param>
    /// <param name="columns">CSR columns of A in elimination order; any order within a row.</param>
    public SymmetricPatternLu(int[] starts, int[] indices, int[] rowPointers, int[] columns)
    {
        var n = starts.Length - 1;
        (_starts, _indices) = (starts, indices);
        (_lower, _upper, _diagonal) = (new double[indices.Length], new double[indices.Length], new double[n]);

        // Where each entry of A lands: 0..n-1 diagonal, then U, then L.
        _slots = new int[columns.Length];
        for (var i = 0; i < n; i++)
            for (var k = rowPointers[i]; k < rowPointers[i + 1]; k++)
            {
                var j = columns[k];
                _slots[k] = i == j ? i : i < j ? n + Find(i, j) : n + indices.Length + Find(j, i);
            }

        long pairs = 0;
        for (var k = 0; k < n; k++)
        {
            long m = starts[k + 1] - starts[k];
            pairs += m * (m - 1) / 2;
        }

        if (pairs > (long)StoredTargetsPerEntry * (indices.Length + n))
            return;
        _targets = new int[pairs];
        var next = 0;
        for (var k = 0; k < n; k++)
            for (var s = starts[k]; s < starts[k + 1]; s++)
            {
                var p = starts[indices[s]];
                for (var t = s + 1; t < starts[k + 1]; t++)
                {
                    while (indices[p] != indices[t])
                        p++;
                    _targets[next++] = p;
                }
            }
    }

    /// <summary>Factorizes A given in the CSR order of the constructor; false if a diagonal pivot is too small.</summary>
    public bool TryFactorize(double[] values)
    {
        var (diagonal, lower, upper) = (_diagonal, _lower, _upper);
        var (starts, indices, targets) = (_starts, _indices, _targets);
        var n = diagonal.Length;
        Array.Clear(diagonal);
        Array.Clear(lower);
        Array.Clear(upper);
        var slots = _slots;
        for (var k = 0; k < slots.Length; k++)
        {
            var slot = slots[k];
            if (slot < n)
                diagonal[slot] = values[k];
            else if ((slot -= n) < upper.Length)
                upper[slot] = values[k];
            else
                lower[slot - upper.Length] = values[k];
        }

        var next = 0;
        for (var k = 0; k < n; k++)
        {
            var inverse = 1 / diagonal[k];
            if (!double.IsFinite(inverse))
                return false;
            diagonal[k] = inverse;
            var (start, end) = (starts[k], starts[k + 1]);
            for (var s = start; s < end; s++)
            {
                var multiplier = lower[s] *= inverse;
                // Negated so that NaN is rejected as well.
                if (!(Math.Abs(multiplier) <= MaxMultiplier))
                    return false;
                diagonal[indices[s]] -= multiplier * upper[s];
            }

            if (end - start < 2)
                continue;
            for (var s = start; s < end; s++)
            {
                var (l, u) = (lower[s], upper[s]);
                if (targets is not null)
                {
                    for (var t = s + 1; t < end; t++)
                    {
                        var p = targets[next++];
                        upper[p] -= l * upper[t];
                        lower[p] -= lower[t] * u;
                    }

                    continue;
                }

                var q = starts[indices[s]];
                for (var t = s + 1; t < end; t++)
                {
                    var column = indices[t];
                    while (indices[q] != column)
                        q++;
                    upper[q] -= l * upper[t];
                    lower[q] -= lower[t] * u;
                }
            }
        }

        return true;
    }

    /// <summary>Overwrites x = b with the solution of A·x = b.</summary>
    public void Solve(double[] x)
    {
        var (starts, indices, lower, upper, diagonal) = (_starts, _indices, _lower, _upper, _diagonal);
        for (var k = 0; k < diagonal.Length; k++)
        {
            var value = x[k];
            for (var s = starts[k]; s < starts[k + 1]; s++)
                x[indices[s]] -= lower[s] * value;
        }

        for (var k = diagonal.Length - 1; k >= 0; k--)
        {
            var value = x[k];
            for (var s = starts[k]; s < starts[k + 1]; s++)
                value -= upper[s] * x[indices[s]];
            x[k] = value * diagonal[k];
        }
    }

    /// <summary>Overwrites x = b with the solution of Aᵀ·x = b.</summary>
    public void SolveTranspose(double[] x)
    {
        var (starts, indices, lower, upper, diagonal) = (_starts, _indices, _lower, _upper, _diagonal);
        for (var k = 0; k < diagonal.Length; k++)
        {
            var value = x[k] *= diagonal[k];
            for (var s = starts[k]; s < starts[k + 1]; s++)
                x[indices[s]] -= upper[s] * value;
        }

        for (var k = diagonal.Length - 1; k >= 0; k--)
        {
            var value = x[k];
            for (var s = starts[k]; s < starts[k + 1]; s++)
                value -= lower[s] * x[indices[s]];
            x[k] = value;
        }
    }

    private int Find(int pivot, int index) =>
        Array.BinarySearch(_indices, _starts[pivot], _starts[pivot + 1] - _starts[pivot], index);
}
