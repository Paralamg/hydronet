using CommunityToolkit.Diagnostics;
using MathNet.Numerics.LinearAlgebra;

namespace HydroNet.Numerics;

/// <summary>Решает системы линейных уравнений.</summary>
public static class MatrixSolver
{
    private const double MachineEpsilon = 2.220446049250313e-16;
    private const double MaxBackwardError = 1e-12;

    /// <summary>
    /// Решает систему Ax = b с помощью LU-разложения MathNet.Numerics.
    /// </summary>
    /// <param name="leftSide">Квадратная матрица коэффициентов A.</param>
    /// <param name="rightSide">Вектор правой части b.</param>
    /// <returns>Вектор решения x.</returns>
    /// <exception cref="InvalidOperationException">
    /// Матрица численно вырождена, относительная обратная ошибка превышает 10⁻¹²
    /// или входные данные, факторы разложения либо решение содержат неконечные значения.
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

        var columnScales = new double[leftSide.ColumnCount];
        foreach (var (_, column, value) in leftSide.EnumerateIndexed(Zeros.AllowSkip))
            columnScales[column] = Math.Max(columnScales[column], Math.Abs(value));

        if (columnScales.Any(value => !double.IsFinite(value)) || rightSide.Any(value => !double.IsFinite(value)))
            throw new InvalidOperationException("Система содержит NaN или бесконечность.");

        var decomposition = leftSide.LU();
        var upper = decomposition.U;
        if (HasNonFiniteValues(upper) || HasNonFiniteValues(decomposition.L))
            throw new InvalidOperationException("LU-разложение содержит NaN или бесконечность.");

        // Перестановка строк при выборе ведущего элемента сохраняет масштаб каждого столбца.
        var tolerance = leftSide.RowCount * MachineEpsilon;
        for (var i = 0; i < columnScales.Length; i++)
        {
            if (Math.Abs(upper[i, i]) <= tolerance * columnScales[i])
                throw new InvalidOperationException("Матрица коэффициентов численно вырождена.");
        }

        var solution = decomposition.Solve(rightSide);

        if (solution.Any(value => !double.IsFinite(value)))
        {
            throw new InvalidOperationException(
                "Решение линейной системы содержит NaN или бесконечность.");
        }

        if (BackwardError(leftSide, rightSide, solution, columnScales.Max()) > MaxBackwardError)
            throw new InvalidOperationException("Слишком велика обратная ошибка решения линейной системы.");

        return solution;
    }

    // η = ‖Ax − b‖∞ / (‖A‖∞ ‖x‖∞ + ‖b‖∞). Масштабируем обе части одной степенью двойки,
    // чтобы не переполнять произведение норм и суммы по строкам даже при A порядка 10³⁰⁸.
    private static double BackwardError(Matrix<double> matrix, Vector<double> rhs, Vector<double> solution,
        double largestCoefficient)
    {
        var xNorm = solution.InfinityNorm();
        var bNorm = rhs.InfinityNorm();
        if (xNorm == 0)
            return bNorm == 0 ? 0 : 1;

        var xExponent = Math.ILogB(xNorm);
        var exponent = Math.Max(Math.ILogB(largestCoefficient) + xExponent, Math.ILogB(bNorm));
        var rowSums = new double[matrix.RowCount];
        var products = new double[matrix.RowCount];
        foreach (var (row, column, value) in matrix.EnumerateIndexed(Zeros.AllowSkip))
        {
            var coefficient = Math.ScaleB(value, xExponent - exponent);
            rowSums[row] += Math.Abs(coefficient);
            products[row] += coefficient * Math.ScaleB(solution[column], -xExponent);
        }

        var residual = 0.0;
        for (var i = 0; i < products.Length; i++)
            residual = Math.Max(residual, Math.Abs(products[i] - Math.ScaleB(rhs[i], -exponent)));

        return residual / (rowSums.Max() * Math.ScaleB(xNorm, -xExponent) + Math.ScaleB(bNorm, -exponent));
    }

    private static bool HasNonFiniteValues(Matrix<double> matrix) =>
        matrix.Enumerate(Zeros.AllowSkip).Any(value => !double.IsFinite(value));
}
