using MathNet.Numerics.LinearAlgebra.Double;
using NUnit.Framework;
using static HydroNet.Numerics.Tests.SparseMatrices;

namespace HydroNet.Numerics.Tests;

public class PivotingLuTests
{
    /// <summary>Unsymmetric matrix with about three off-diagonal entries per row and every third diagonal zero.</summary>
    private static double[,] RandomWithZeroDiagonals()
    {
        const int n = 40;
        var random = new Random(7);
        var a = new double[n, n];
        for (var i = 0; i < n; i++)
        {
            for (var k = 0; k < 3; k++)
                a[i, random.Next(n)] = 2 * random.NextDouble() - 1;
            a[i, (i + 1) % n] = 2 * random.NextDouble() - 1;
            a[i, i] = i % 3 == 0 ? 0 : 2 * random.NextDouble() - 1;
        }

        return a;
    }

    private static IEnumerable<TestCaseData> Regular()
    {
        foreach (var tolerance in new[] { 0.1, 1.0 })
        {
            yield return new TestCaseData(new double[,] { { 0, 1, 0 }, { 2, 5, 1 }, { 0, 3, 6 } }, tolerance)
                .SetArgDisplayNames("small", tolerance.ToString("F1"));
            yield return new TestCaseData(RandomWithZeroDiagonals(), tolerance)
                .SetArgDisplayNames("random", tolerance.ToString("F1"));
        }
    }

    [TestCaseSource(nameof(Regular))]
    public void MatchesDenseSolutionWithRowExchanges(double[,] a, double tolerance)
    {
        var (rows, columns, values) = Csr(a);
        var dense = DenseMatrix.OfArray(a);
        var b = Enumerable.Range(0, a.GetLength(0)).Select(i => Math.Sin(i + 1)).ToArray();
        var expected = dense.Solve(DenseVector.OfArray(b));
        var transposed = dense.Transpose().Solve(DenseVector.OfArray(b));

        var factors = PivotingLu.Factorize(rows, columns, values, tolerance);
        Assert.That(factors, Is.Not.Null);
        var x = (double[])b.Clone();
        factors!.Solve(x);
        Assert.That(x, Is.EqualTo(expected.ToArray()).Within(1e-12 * expected.InfinityNorm()));
        x = (double[])b.Clone();
        factors.SolveTranspose(x);
        Assert.That(x, Is.EqualTo(transposed.ToArray()).Within(1e-12 * transposed.InfinityNorm()));
    }

    private static readonly double[][,] Singular =
    [
        new double[,] { { 1, 1 }, { 1, 1 } },
        new double[,] { { 1, 0 }, { 1, 0 } },
        new[,] { { 1, double.NaN }, { 1, 1 } }
    ];

    [Test]
    public void ReturnsNullForSingularMatrix([ValueSource(nameof(Singular))] double[,] a, [Values(0.1, 1.0)] double tolerance)
    {
        var (rows, columns, values) = Csr(a);
        Assert.That(PivotingLu.Factorize(rows, columns, values, tolerance), Is.Null);
    }
}
