using MathNet.Numerics.LinearAlgebra.Double;
using NUnit.Framework;
using static HydroNet.Numerics.Tests.SparseMatrices;

namespace HydroNet.Numerics.Tests;

public class SymmetricPatternLuTests
{
    private static (int[] Order, int[] Starts, int[] Indices) Analyze(int n, IEnumerable<(int, int)> edges)
    {
        var (rows, columns, _) = Csr(ColumnDominant(n, edges));
        return MinimumDegree.Analyze(rows, columns);
    }

    [Test]
    public void TreeHasNoFill() => Assert.That(Analyze(33, Chain(33)).Indices, Has.Length.EqualTo(32));

    /// <summary>A cycle of n vertices needs n − 3 fill edges.</summary>
    [Test]
    public void CycleHasMinimalFill() => Assert.That(Analyze(10, Cycle(10)).Indices, Has.Length.EqualTo(17));

    [Test]
    public void CompleteGraphIsFull() => Assert.That(Analyze(6, Complete(6)).Indices, Has.Length.EqualTo(15));

    [Test]
    public void OrderIsPermutationAndIndicesAscend()
    {
        var (order, starts, indices) = Analyze(25, Grid(5));

        Assert.That(order, Is.EquivalentTo(Enumerable.Range(0, 25)));
        Assert.That(starts[^1], Is.EqualTo(indices.Length));
        for (var k = 0; k < 25; k++)
        {
            var list = indices[starts[k]..starts[k + 1]];
            Assert.That(list, Is.Ordered.Ascending.And.Unique.And.All.GreaterThan(k));
        }
    }

    [Test]
    public void OneSidedEntryCouplesBothVertices() =>
        Assert.That(MinimumDegree.Analyze([0, 2, 3], [0, 1, 1]).Indices, Has.Length.EqualTo(1));

    private static double[,] Matrix(string name) => name switch
    {
        "tree" => ColumnDominant(33, Chain(33)),
        "grid" => ColumnDominant(25, Grid(5)),
        // Too much fill for stored update positions.
        "full" => ColumnDominant(40, Complete(40)),
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };

    /// <summary>The matrix in elimination order, its CSR values and a factorizer of its pattern.</summary>
    private static (double[,] Matrix, double[] Values, SymmetricPatternLu Factors) Prepare(double[,] a)
    {
        var n = a.GetLength(0);
        var (rows, columns, _) = Csr(a);
        var (order, starts, indices) = MinimumDegree.Analyze(rows, columns);
        var ordered = new double[n, n];
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++)
                ordered[i, j] = a[order[i], order[j]];
        var (orderedRows, orderedColumns, values) = Csr(ordered);
        return (ordered, values, new SymmetricPatternLu(starts, indices, orderedRows, orderedColumns));
    }

    [TestCase("tree")]
    [TestCase("grid")]
    [TestCase("full")]
    public void MatchesDenseSolution(string name)
    {
        var (a, values, factors) = Prepare(Matrix(name));
        var dense = DenseMatrix.OfArray(a);
        var b = Enumerable.Range(0, a.GetLength(0)).Select(i => Math.Sin(i + 1)).ToArray();
        var expected = dense.Solve(DenseVector.OfArray(b));
        var transposed = dense.Transpose().Solve(DenseVector.OfArray(b));

        Assert.That(factors.TryFactorize(values), Is.True);
        var x = (double[])b.Clone();
        factors.Solve(x);
        Assert.That(x, Is.EqualTo(expected.ToArray()).Within(1e-12 * expected.InfinityNorm()));
        x = (double[])b.Clone();
        factors.SolveTranspose(x);
        Assert.That(x, Is.EqualTo(transposed.ToArray()).Within(1e-12 * transposed.InfinityNorm()));
    }

    [TestCase(1, 1, 20, 1, false)]
    [TestCase(1, 1, 5, 1, true)]
    [TestCase(0, 1, 1, 0, false)]
    [TestCase(double.NaN, 1, 1, 1, false)]
    public void RejectsSmallPivot(double a, double b, double c, double d, bool accepted)
    {
        var factors = new SymmetricPatternLu([0, 1, 1], [1], [0, 2, 4], [0, 1, 0, 1]);
        Assert.That(factors.TryFactorize([a, b, c, d]), Is.EqualTo(accepted));
    }

    /// <summary>Entries left from other values, also from a failed factorization, would change the factors.</summary>
    [TestCase("grid")]
    [TestCase("full")]
    public void RefactorizationMatchesFreshFactors(string name)
    {
        var (_, values, reused) = Prepare(Matrix(name));
        var (_, _, fresh) = Prepare(Matrix(name));
        double[] Solution(SymmetricPatternLu factors)
        {
            var x = Enumerable.Range(0, Matrix(name).GetLength(0)).Select(i => Math.Sin(i + 1)).ToArray();
            factors.Solve(x);
            return x;
        }

        var other = values.Select((value, i) => value * (1 + 0.01 * Math.Cos(i))).ToArray();
        var broken = (double[])values.Clone();
        broken[^1] = double.NaN;

        Assert.That(reused.TryFactorize(other), Is.True);
        Assert.That(reused.TryFactorize(broken), Is.False);
        Assert.That(reused.TryFactorize(values), Is.True);
        Assert.That(fresh.TryFactorize(values), Is.True);
        Assert.That(Solution(reused).Select(BitConverter.DoubleToInt64Bits),
            Is.EqualTo(Solution(fresh).Select(BitConverter.DoubleToInt64Bits)));
    }

    [Test]
    public void RefactorizationAllocatesNothing()
    {
        var (_, values, factors) = Prepare(Matrix("grid"));
        var x = new double[25];

        void Repeat(int count)
        {
            for (var i = 0; i < count; i++)
            {
                Array.Fill(x, 1.0);
                factors.TryFactorize(values);
                factors.Solve(x);
                factors.SolveTranspose(x);
            }
        }

        Repeat(100);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Repeat(100);
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
    }
}
