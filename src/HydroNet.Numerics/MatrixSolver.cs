using CommunityToolkit.Diagnostics;
using MathNet.Numerics.LinearAlgebra;

namespace HydroNet.Numerics;

/// <summary>Решает системы линейных уравнений.</summary>
public static class MatrixSolver
{
    /// <summary>
    /// Решает систему Ax = b с помощью LU-разложения MathNet.Numerics.
    /// </summary>
    /// <param name="leftSide">Квадратная матрица коэффициентов A.</param>
    /// <param name="rightSide">Вектор правой части b.</param>
    /// <returns>Вектор решения x.</returns>
    /// <exception cref="InvalidOperationException">
    /// LU-разложение имеет нулевой ведущий элемент
    /// или решение содержит неконечные значения.
    /// </exception>
    /// <remarks>
    /// LU-разложение может потребовать до O(n³) операций
    /// и O(n²) памяти, в том числе для разреженной матрицы.
    /// </remarks>
    public static Vector<double> SolveLU(Matrix<double> leftSide, Vector<double> rightSide)
    {
        Guard.IsNotNull(leftSide);
        Guard.IsNotNull(rightSide);
        Guard.IsGreaterThan(leftSide.RowCount, 0);
        Guard.IsEqualTo(leftSide.RowCount, leftSide.ColumnCount);
        Guard.IsEqualTo(rightSide.Count, leftSide.RowCount);

        var decomposition = leftSide.LU();

        if (decomposition.U.Diagonal().Any(value => value == 0.0))
        {
            throw new InvalidOperationException("Матрица коэффициентов вырождена.");
        }

        var solution = decomposition.Solve(rightSide);

        if (solution.Any(value => !double.IsFinite(value)))
        {
            throw new InvalidOperationException(
                "Решение линейной системы содержит NaN или бесконечность.");
        }

        return solution;
    }
}
