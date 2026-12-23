using MathNet.Numerics.LinearAlgebra.Double;
using NUnit.Framework;

namespace HydroNet.Numerics.Tests;

public class SparseBlockSolverTests
{
    /// <summary>Builds CSR arrays of a dense matrix, keeping only its non-zero entries and the diagonal.</summary>
    private static (int[] Rows, int[] Columns, double[] Values) Csr(double[,] a)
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

    [TestCase(new[] { 0, 2 }, new[] { 0, 0 })]
    [TestCase(new[] { 0, 2, 2 }, new[] { 1, 0 })]
    [TestCase(new[] { 1, 1 }, new[] { 0 })]
    [TestCase(new[] { 0, 2, 1 }, new[] { 0 })]
    [TestCase(new[] { 0, -1, 1 }, new[] { 0 })]
    [TestCase(new[] { 0, 1 }, new[] { -1 })]
    [TestCase(new[] { 0, 1 }, new[] { 1 })]
    public void RejectsInvalidCsrPattern(int[] rows, int[] columns)
    {
        Assert.That(() => new SparseBlockSolver(rows.Length - 1, rows, columns),
            Throws.InstanceOf<ArgumentException>());
    }

    [Test]
    public void SplitsIntoComponentsAndMatchesDenseSolution()
    {
        // Blocks {0, 2, 4} (unsymmetric), {1} and {3, 5}.
        var a = new double[,]
        {
            { 4, 0, 1, 0, 0, 0 },
            { 0, 3, 0, 0, 0, 0 },
            { 2, 0, 5, 0, -1, 0 },
            { 0, 0, 0, 2, 0, 1 },
            { 0, 0, 3, 0, 6, 0 },
            { 0, 0, 0, -1, 0, 7 }
        };
        var b = new double[] { 1, 2, 3, 4, 5, 6 };
        var (rows, columns, values) = Csr(a);
        var solver = new SparseBlockSolver(6, rows, columns);

        Assert.That(solver.BlockCount, Is.EqualTo(3));
        Assert.That(solver.LargestBlock, Is.EqualTo(3));
        var x = solver.Solve(values, b);
        var reference = DenseMatrix.OfArray(a).Solve(DenseVector.OfArray(b));
        Assert.That(x, Is.EqualTo(reference.ToArray()).Within(1e-14));
    }

    [Test]
    public void ReusesSymbolicAnalysisForNewValues()
    {
        var a = new double[,] { { 4, 1, 0 }, { 2, 5, 1 }, { 0, 3, 6 } };
        var (rows, columns, values) = Csr(a);
        var solver = new SparseBlockSolver(3, rows, columns);
        Assert.That(solver.Solve(values, [5, 8, 9]), Is.EqualTo(new[] { 1.0, 1, 1 }).Within(1e-14));

        // Same pattern, new values: a zero leading pivot forces a row exchange in the refactorization.
        var changed = new double[,] { { 0, 1, 0 }, { 2, 5, 1 }, { 0, 3, 6 } };
        var (_, _, newValues) = Csr(changed);
        Assert.That(solver.Solve(newValues, [1, 8, 9]), Is.EqualTo(new[] { 1.0, 1, 1 }).Within(1e-14));
    }

    [Test]
    public void RejectsSingularBlocks()
    {
        var a = new double[,] { { 1, 1, 0 }, { 1, 1, 0 }, { 0, 0, 2 } };
        var (rows, columns, values) = Csr(a);
        var solver = new SparseBlockSolver(3, rows, columns);
        Assert.That(() => solver.Solve(values, [1, 2, 3]), Throws.InvalidOperationException);

        var scalar = new SparseBlockSolver(1, [0, 1], [0]);
        Assert.That(() => scalar.Solve([0], [1]), Throws.InvalidOperationException);
        Assert.That(() => scalar.Solve([double.NaN], [1]), Throws.InvalidOperationException);
    }

    /// <summary>
    /// A one-node block whose diagonal is a near-total cancellation of the stamped contributions is rejected; the
    /// same small diagonal without cancellation is solved.
    /// </summary>
    [Test]
    public void RejectsScalarBlockWithCancelledDiagonal()
    {
        var solver = new SparseBlockSolver(1, [0, 1], [0]);
        var solution = new double[1];

        Assert.That(() => solver.Solve([1e-14], [1], solution, [2.0]), Throws.InvalidOperationException
            .With.Message.EqualTo("Матрица коэффициентов численно вырождена."));
        solver.Solve([1e-14], [1], solution, [1e-14]);
        Assert.That(solution[0], Is.EqualTo(1e14).Within(1e-2));
        solver.Solve([1e-14], [1], solution);
        Assert.That(solution[0], Is.EqualTo(1e14).Within(1e-2), "without magnitudes only an exact zero is singular");
    }

    /// <summary>
    /// A 3×3 block with condition number ≈ 10¹⁴ factorizes with a small backward error, yet its solution is
    /// meaningless: the condition estimate rejects it. A well-conditioned block whose rows differ in scale by 10¹²
    /// is accepted: the estimate is taken after row equilibration.
    /// </summary>
    [Test]
    public void RejectsIllConditionedBlockButAcceptsBadlyScaledOne()
    {
        const double delta = 1e-13;
        // det = δ, so κ ≈ 10/δ = 10¹⁴.
        var nearlySingular = new double[,] { { 1, 1, 1 }, { 1, 1 + delta, 1 }, { 1, 1, 2 } };
        var (rows, columns, values) = Csr(nearlySingular);
        var solver = new SparseBlockSolver(3, rows, columns);
        Assert.That(() => solver.Solve(values, [1, 2, 3]), Throws.InvalidOperationException
            .With.Message.EqualTo("Матрица коэффициентов численно вырождена."));

        var scaled = new double[,] { { 4e-9, 1e-9, 0 }, { 2e3, 5e3, 1e3 }, { 0, 3e-6, 6e-6 } };
        (rows, columns, values) = Csr(scaled);
        solver = new SparseBlockSolver(3, rows, columns);
        var b = new[] { 5e-9, 8e3, 9e-6 };
        var reference = DenseMatrix.OfArray(scaled).Solve(DenseVector.OfArray(b));
        Assert.That(solver.Solve(values, b), Is.EqualTo(reference.ToArray()).Within(1e-12));
    }

    [Test]
    public void SolvesIntoGivenArrayAndRejectsEmptyScalarRow()
    {
        var a = new double[,] { { 4, 1, 0, 0 }, { 2, 5, 0, 0 }, { 0, 0, 3, 0 }, { 0, 0, 0, -2 } };
        var (rows, columns, values) = Csr(a);
        var solver = new SparseBlockSolver(4, rows, columns);
        double[] b = [5, 7, 6, 4];
        var x = new double[4];

        solver.Solve(values, b, x);

        Assert.That(x, Is.EqualTo(solver.Solve(values, b)));
        Assert.That(x, Is.EqualTo(new[] { 1.0, 1, 2, -2 }).Within(1e-14));
        Assert.That(solver.BlockCount, Is.EqualTo(3));
        Assert.That(() => solver.Solve(values, b, b), Throws.ArgumentException);

        // Row 1 has no stored entry: its scalar block is singular.
        var empty = new SparseBlockSolver(2, [0, 1, 1], [0]);
        Assert.That(() => empty.Solve([1], [1, 1]), Throws.InvalidOperationException);
    }

    /// <summary>System of independent 2×2 blocks with the solution of ones.</summary>
    private static (int[] Rows, int[] Columns, double[] Values, double[] RightSide) IndependentPairs(int pairs)
    {
        var n = 2 * pairs;
        var rows = new int[n + 1];
        var columns = new int[2 * n];
        var values = new double[2 * n];
        var b = new double[n];
        for (var p = 0; p < pairs; p++)
        {
            var (i, j) = (2 * p, 2 * p + 1);
            // [[3 + p, 1], [1, 2]] x = [4 + p, 3] has x = (1, 1).
            columns[2 * i] = i; values[2 * i] = 3 + p;
            columns[2 * i + 1] = j; values[2 * i + 1] = 1;
            columns[2 * j] = i; values[2 * j] = 1;
            columns[2 * j + 1] = j; values[2 * j + 1] = 2;
            rows[i + 1] = 2 * i + 2;
            rows[j + 1] = 2 * j + 2;
            (b[i], b[j]) = (4 + p, 3);
        }

        return (rows, columns, values, b);
    }

    /// <summary>With degree 1 every factorization runs on the calling thread and gives the same bits.</summary>
    [Test]
    [NonParallelizable]
    public void SingleDegreeUsesOnlyCallingThread()
    {
        var (rows, columns, values, b) = IndependentPairs(2500);
        var expected = new SparseBlockSolver(b.Length, rows, columns).Solve(values, b);
        var solver = new SparseBlockSolver(b.Length, rows, columns) { MaxDegreeOfParallelism = 1 };
        var solution = new double[b.Length];
        solver.Solve(values, b, solution);

        // Every refactorization allocates, so allocations outside this thread reveal other workers. The test host may
        // allocate a little on its own threads.
        var (total, own) = (GC.GetTotalAllocatedBytes(true), GC.GetAllocatedBytesForCurrentThread());
        for (var i = 0; i < 20; i++)
            solver.Solve(values, b, solution);
        own = GC.GetAllocatedBytesForCurrentThread() - own;
        total = GC.GetTotalAllocatedBytes(true) - total;

        TestContext.Out.WriteLine($"own {own} B, total {total} B");
        Assert.That(total - own, Is.LessThan(0.02 * total));
        Assert.That(solution.Select(BitConverter.DoubleToInt64Bits), Is.EqualTo(expected.Select(BitConverter.DoubleToInt64Bits)));
    }

    [Test]
    public void NegativeDegreeIsRejected()
    {
        var solver = new SparseBlockSolver(1, [0, 1], [0]);
        Assert.That(solver.MaxDegreeOfParallelism, Is.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => solver.MaxDegreeOfParallelism = -1);
    }

    /// <summary>Many independent 2×2 blocks (5000 factorized rows) take the parallel path.</summary>
    [Test]
    public void ParallelBlocksMatchSequentialFormula()
    {
        const int pairs = 2500;
        var (rows, columns, values, b) = IndependentPairs(pairs);
        var solver = new SparseBlockSolver(2 * pairs, rows, columns);
        Assert.That(solver.BlockCount, Is.EqualTo(pairs));
        Assert.That(solver.Solve(values, b), Is.All.EqualTo(1).Within(1e-13));

        // Make the first pair singular, then retry with the original coefficients.
        values[0] = 0.5;
        Assert.That(() => solver.Solve(values, b), Throws.InvalidOperationException);
        values[0] = 3;
        Assert.That(solver.Solve(values, b), Is.All.EqualTo(1).Within(1e-13));
    }
}
