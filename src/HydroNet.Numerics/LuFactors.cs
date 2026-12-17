using CommunityToolkit.Diagnostics;
using MathNet.Numerics.LinearAlgebra;
using MathNet.Numerics.LinearAlgebra.Factorization;

namespace HydroNet.Numerics;

/// <summary>
/// Хранит снимок матрицы A и проверенное LU-разложение, полученное методом
/// <see cref="MatrixSolver.FactorLU"/>.
/// </summary>
public sealed class LuFactors
{
    private const double MaxBackwardError = 1e-12;

    private readonly Matrix<double> _matrix;
    private readonly LU<double> _decomposition;
    private readonly double _largestCoefficient;

    internal LuFactors(Matrix<double> matrix, LU<double> decomposition, double largestCoefficient)
    {
        _matrix = matrix;
        _decomposition = decomposition;
        _largestCoefficient = largestCoefficient;
    }

    /// <summary>Решает систему Ax = b без повторного разложения матрицы.</summary>
    /// <param name="b">Вектор правой части длины n, равной порядку матрицы A.</param>
    /// <returns>Новый вектор решения x.</returns>
    /// <exception cref="InvalidOperationException">
    /// Правая часть или решение содержат неконечные значения либо
    /// относительная обратная ошибка превышает 10⁻¹².
    /// </exception>
    /// <remarks>Решение и проверка обратной ошибки требуют до O(n²) операций.</remarks>
    public Vector<double> Solve(Vector<double> b)
    {
        Guard.IsNotNull(b);
        Guard.IsEqualTo(b.Count, _matrix.RowCount);

        if (b.Any(value => !double.IsFinite(value)))
            throw new InvalidOperationException("Правая часть содержит NaN или бесконечность.");

        var solution = _decomposition.Solve(b);
        if (solution.Any(value => !double.IsFinite(value)))
            throw new InvalidOperationException("Решение линейной системы содержит NaN или бесконечность.");

        var error = BackwardError(b, solution);
        if (!double.IsFinite(error) || error > MaxBackwardError)
            throw new InvalidOperationException("Недопустимая обратная ошибка решения линейной системы.");

        return solution;
    }

    // η = ‖Ax − b‖∞ / (‖A‖∞ ‖x‖∞ + ‖b‖∞). Масштабируем обе части одной степенью двойки,
    // чтобы не переполнять произведение норм и суммы по строкам даже при A порядка 10³⁰⁸.
    private double BackwardError(Vector<double> rhs, Vector<double> solution)
    {
        var xNorm = solution.InfinityNorm();
        var bNorm = rhs.InfinityNorm();
        if (xNorm == 0)
            return bNorm == 0 ? 0 : 1;

        var xExponent = Math.ILogB(xNorm);
        var exponent = Math.Max(Math.ILogB(_largestCoefficient) + xExponent, Math.ILogB(bNorm));
        var rowSums = new double[_matrix.RowCount];
        var products = new double[_matrix.RowCount];
        foreach (var (row, column, value) in _matrix.EnumerateIndexed(Zeros.AllowSkip))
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
}
