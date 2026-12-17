using CommunityToolkit.Diagnostics;
using MathNet.Numerics.LinearAlgebra;

namespace HydroNet.Numerics;

/// <summary>Решает системы линейных уравнений.</summary>
public static class MatrixSolver
{
    private const double MachineEpsilon = 2.220446049250313e-16;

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
    /// Для нескольких правых частей используйте <see cref="FactorLU"/> один раз.
    /// </remarks>
    public static Vector<double> SolveLU(Matrix<double> leftSide, Vector<double> rightSide)
    {
        Guard.IsNotNull(leftSide);
        Guard.IsNotNull(rightSide);
        Guard.IsEqualTo(rightSide.Count, leftSide.RowCount);

        return FactorLU(leftSide).Solve(rightSide);
    }

    /// <summary>
    /// Создаёт проверенное LU-разложение снимка матрицы для решения систем
    /// с разными правыми частями методом <see cref="LuFactors.Solve"/>.
    /// </summary>
    /// <param name="a">Непустая квадратная матрица коэффициентов A.</param>
    /// <returns>Разложение, независимое от последующих изменений <paramref name="a"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// Матрица численно вырождена или обнаружены неконечные значения в матрице либо факторах.
    /// </exception>
    /// <remarks>До O(n³) операций и O(n²) памяти, в том числе для разреженной матрицы.</remarks>
    public static LuFactors FactorLU(Matrix<double> a)
    {
        Guard.IsNotNull(a);
        Guard.IsGreaterThan(a.RowCount, 0);
        Guard.IsEqualTo(a.RowCount, a.ColumnCount);

        var snapshot = a.Clone();
        var columnScales = new double[snapshot.ColumnCount];
        foreach (var (_, column, value) in snapshot.EnumerateIndexed(Zeros.AllowSkip))
            columnScales[column] = Math.Max(columnScales[column], Math.Abs(value));

        if (columnScales.Any(value => !double.IsFinite(value)))
            throw new InvalidOperationException("Матрица содержит NaN или бесконечность.");

        var decomposition = snapshot.LU();
        var upper = decomposition.U;
        if (HasNonFiniteValues(upper) || HasNonFiniteValues(decomposition.L))
            throw new InvalidOperationException("LU-разложение содержит NaN или бесконечность.");

        // Перестановка строк при выборе ведущего элемента сохраняет масштаб каждого столбца.
        var tolerance = snapshot.RowCount * MachineEpsilon;
        for (var i = 0; i < columnScales.Length; i++)
        {
            if (Math.Abs(upper[i, i]) <= tolerance * columnScales[i])
                throw new InvalidOperationException("Матрица коэффициентов численно вырождена.");
        }

        return new LuFactors(snapshot, decomposition, columnScales.Max());
    }

    private static bool HasNonFiniteValues(Matrix<double> matrix) =>
        matrix.Enumerate(Zeros.AllowSkip).Any(value => !double.IsFinite(value));
}
