using MathNet.Numerics.LinearAlgebra.Double;
using NUnit.Framework;

namespace HydroNet.Numerics.Tests;

public class MatrixSolverTests
{
    [Test]
    public void ReuseFactors()
    {
        var a = DenseMatrix.OfArray(new double[,] { { 150, -50 }, { -150, 350 } });
        var bA = DenseVector.OfArray([100, 0]);
        var bB = DenseVector.OfArray([0, 200]);
        var lu = MatrixSolver.FactorLU(a);

        var first = lu.Solve(bA);
        a.Clear();
        var second = lu.Solve(bB);

        Assert.That(first[0], Is.EqualTo(7d / 9).Within(1e-12));
        Assert.That(first[1], Is.EqualTo(1d / 3).Within(1e-12));
        Assert.That(second[0], Is.EqualTo(2d / 9).Within(1e-12));
        Assert.That(second[1], Is.EqualTo(2d / 3).Within(1e-12));
    }

    [TestCase(1, double.NaN)]
    [TestCase(1e200, 1e-200)]
    [TestCase(1e-200, 1e200)]
    public void ReuseFactors_RejectsBadSecondSolveAndRemainsUsable(double a, double bad)
    {
        var lu = MatrixSolver.FactorLU(DenseMatrix.OfArray(new double[,] { { a } }));

        Assert.That(lu.Solve(DenseVector.OfArray([a]))[0], Is.EqualTo(1).Within(1e-12));
        Assert.Throws<InvalidOperationException>(() => lu.Solve(DenseVector.OfArray([bad])));
        Assert.That(lu.Solve(DenseVector.OfArray([-a]))[0], Is.EqualTo(-1).Within(1e-12));
    }

    [TestCase(22, 22, 15, 15, 0, 1)]
    [TestCase(1, 2, 49, 98, 1, 49)]
    public void SolveLU_RejectsDependentColumnsDespiteRounding(double a, double b, double c, double d,
        double first, double second)
    {
        var matrix = SparseMatrix.OfArray(new double[,] { { a, b }, { c, d } });
        var rhs = DenseVector.OfArray([first, second]);

        Assert.Throws<InvalidOperationException>(() => MatrixSolver.SolveLU(matrix, rhs));
    }

    [Test]
    public void SolveLU_RejectsUnderflowWithLargeBackwardError()
    {
        var matrix = DenseMatrix.OfArray(new double[,] { { 1e200 } });
        var rhs = DenseVector.OfArray([1e-200]);

        Assert.Throws<InvalidOperationException>(() => MatrixSolver.SolveLU(matrix, rhs));
    }

    [TestCase(1e-200, 1e-200)]
    [TestCase(1e308, 1e-200)]
    public void SolveLU_AllowsIndependentColumnsAtDifferentScales(double a, double b)
    {
        var matrix = DenseMatrix.OfArray(new double[,] { { a, 0 }, { 0, b } });
        var rhs = DenseVector.OfArray([a, -b]);

        Assert.That(MatrixSolver.SolveLU(matrix, rhs).ToArray(), Is.EqualTo(new[] { 1.0, -1.0 }).Within(1e-14));
    }

    [Test]
    public void SolveLU_RejectsOverflowDuringFactorization()
    {
        var matrix = DenseMatrix.OfArray(new double[,] { { 1e308, 1e308 }, { -1e308, 1e308 } });
        var rhs = DenseVector.OfArray([1e308, 0]);

        Assert.Throws<InvalidOperationException>(() => MatrixSolver.SolveLU(matrix, rhs));
    }

    [Test]
    public void SolveLU_SolvesSparseSystemWithRowPivoting()
    {
        var leftSide = SparseMatrix.OfArray(new double[,] { { 0, 2 }, { 1, 3 } });
        var rightSide = DenseVector.OfArray([4, 7]);

        var solution = MatrixSolver.SolveLU(leftSide, rightSide);

        Assert.That(solution.ToArray(), Is.EqualTo(new double[] { 1, 2 }).Within(1e-12));
    }

    [Test]
    public void SolveLU_RejectsSingularSystemWithCompatibleRightSide()
    {
        var leftSide = SparseMatrix.OfArray(new double[,] { { 1, 2 }, { 2, 4 } });
        var rightSide = DenseVector.OfArray([1, 2]);

        Assert.Throws<InvalidOperationException>(() => MatrixSolver.SolveLU(leftSide, rightSide));
    }

    [Test]
    public void SolveLU_RejectsNonFiniteSolution()
    {
        var leftSide = DenseMatrix.OfArray(new double[,] { { 1 } });
        var rightSide = DenseVector.OfArray([double.NaN]);

        Assert.Throws<InvalidOperationException>(() => MatrixSolver.SolveLU(leftSide, rightSide));
    }

    [Test]
    public void SolveLU_RejectsRightSideWithWrongLength()
    {
        var leftSide = DenseMatrix.CreateIdentity(2);
        var rightSide = DenseVector.OfArray([1]);

        Assert.Catch<ArgumentException>(() => MatrixSolver.SolveLU(leftSide, rightSide));
    }
}
