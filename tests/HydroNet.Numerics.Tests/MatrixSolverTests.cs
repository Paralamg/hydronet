using MathNet.Numerics.LinearAlgebra.Double;
using NUnit.Framework;

namespace HydroNet.Numerics.Tests;

public class MatrixSolverTests
{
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
