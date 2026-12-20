using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Solvers;
using MathNet.Numerics.LinearAlgebra.Double;
using MathNet.Numerics.LinearAlgebra.Storage;

namespace HydroNet.Solvers.Network;

/// <summary>
/// Узловая система ньютоновской поправки МГГ J·δp = −r по свободным давлениям в формате CSR с шаблоном,
/// построенным один раз.
/// </summary>
/// <remarks>
/// r — небаланс массы свободных узлов при прогнозах концевых расходов ĝ: r_i = q_i + Σ(вход в узел) ĝ_вых −
/// Σ(выход из узла) ĝ_вх; J = ∂r/∂p. Каждая арка вписывает свой блок 2×2 производных
/// <see cref="PortLinearization"/> прямо в значения CSR: строка начала получает −Y_вх·, строка конца +Y_вых·.
/// Столбцы узлов с заданным давлением исключены. Арка с развязанными концами
/// (<see cref="Branch.HasDecoupledEnds"/>) не создаёт элементов связи начала с концом. Сборка не выделяет
/// память: O(M) для M арок.
/// </remarks>
internal sealed class NodalSystem
{
    private readonly int[] _rowPointers;
    private readonly int[] _columns;
    private readonly double[] _values;
    private readonly double[] _magnitudes;
    private readonly double[] _residual;
    private readonly Slots[] _slots;

    /// <summary>Строит шаблон узловой матрицы.</summary>
    /// <param name="rowOf">Строка расчётного узла или −1 для узла с заданным давлением.</param>
    /// <param name="rows">Число свободных узлов.</param>
    /// <param name="branches">Арки в порядке расчётного представления.</param>
    /// <remarks>Затраты O(N + M log M) на сортировку столбцов строк.</remarks>
    public NodalSystem(int[] rowOf, int rows, IReadOnlyList<Branch> branches)
    {
        Guard.IsNotNull(rowOf);
        Guard.IsNotNull(branches);
        RowOf = rowOf;
        RowCount = rows;

        var entries = new List<(int Row, int Column)>(4 * branches.Count + rows);
        for (var row = 0; row < rows; row++)
            entries.Add((row, row));
        foreach (var branch in branches)
        {
            var (a, b) = (rowOf[branch.Start], rowOf[branch.End]);
            if (a >= 0 && b >= 0 && a != b && !branch.HasDecoupledEnds)
            {
                entries.Add((a, b));
                entries.Add((b, a));
            }
        }

        var unique = entries.Distinct().OrderBy(e => e.Row).ThenBy(e => e.Column).ToArray();
        _rowPointers = new int[rows + 1];
        _columns = new int[unique.Length];
        for (var k = 0; k < unique.Length; k++)
        {
            _rowPointers[unique[k].Row + 1]++;
            _columns[k] = unique[k].Column;
        }

        for (var row = 0; row < rows; row++)
            _rowPointers[row + 1] += _rowPointers[row];
        _values = new double[unique.Length];
        _magnitudes = new double[unique.Length];
        _residual = new double[rows];

        _slots = new Slots[branches.Count];
        for (var i = 0; i < branches.Count; i++)
        {
            var branch = branches[i];
            var (a, b) = (rowOf[branch.Start], rowOf[branch.End]);
            var coupled = a >= 0 && b >= 0 && a != b && !branch.HasDecoupledEnds;
            _slots[i] = new Slots(a, b,
                a >= 0 ? Find(a, a) : -1,
                coupled ? Find(a, b) : -1,
                coupled ? Find(b, a) : -1,
                b >= 0 ? Find(b, b) : -1,
                a >= 0 && a == b);
        }
    }

    /// <summary>Строка расчётного узла или −1 для узла с заданным давлением.</summary>
    public int[] RowOf { get; }

    /// <summary>Число свободных узлов — порядок системы.</summary>
    public int RowCount { get; }

    /// <summary>Число хранимых элементов шаблона.</summary>
    public int NonZeroCount => _values.Length;

    /// <summary>Начала строк шаблона CSR.</summary>
    public int[] RowPointers => _rowPointers;

    /// <summary>Столбцы элементов шаблона CSR.</summary>
    public int[] Columns => _columns;

    /// <summary>Значения элементов после <see cref="Stamp"/>; массив принадлежит системе.</summary>
    public double[] Values => _values;

    /// <summary>
    /// Суммы модулей вкладов арок в каждый элемент после <see cref="Stamp"/>; по ним решатель узнаёт взаимное
    /// уничтожение вкладов. Массив принадлежит системе.
    /// </summary>
    public double[] Magnitudes => _magnitudes;

    /// <summary>Небаланс r свободных узлов при прогнозах расходов после <see cref="Stamp"/>, кг/с.</summary>
    public ReadOnlySpan<double> Residual => _residual;

    /// <summary>Обнуляет значения матрицы и записывает в небаланс внешние подачи.</summary>
    /// <param name="supplies">Внешние подачи свободных узлов в порядке строк, кг/с; подача в сеть положительна.</param>
    public void Reset(ReadOnlySpan<double> supplies)
    {
        Guard.IsEqualTo(supplies.Length, RowCount);
        Array.Clear(_values);
        Array.Clear(_magnitudes);
        supplies.CopyTo(_residual);
    }

    /// <summary>Вписывает линеаризацию арки в матрицу и небаланс.</summary>
    /// <param name="branch">Индекс арки в порядке, переданном конструктору.</param>
    /// <param name="l">Линеаризация концевых расходов.</param>
    public void Stamp(int branch, in PortLinearization l)
    {
        var slots = _slots[branch];
        if (slots.Loop)
        {
            // A loop leaves and enters the same node: combine the ends first, so that an arc with one flow adds an
            // exact zero.
            var net = (l.OutletByInlet - l.InletByInlet) + (l.OutletByOutlet - l.InletByOutlet);
            _values[slots.StartStart] += net;
            _magnitudes[slots.StartStart] += Math.Abs(net);
            _residual[slots.StartRow] += l.OutletFlow - l.InletFlow;
            return;
        }

        if (slots.StartStart >= 0)
        {
            _values[slots.StartStart] -= l.InletByInlet;
            _magnitudes[slots.StartStart] += Math.Abs(l.InletByInlet);
            if (slots.StartEnd >= 0)
            {
                _values[slots.StartEnd] -= l.InletByOutlet;
                _magnitudes[slots.StartEnd] += Math.Abs(l.InletByOutlet);
            }
            _residual[slots.StartRow] -= l.InletFlow;
        }

        if (slots.EndEnd >= 0)
        {
            _values[slots.EndEnd] += l.OutletByOutlet;
            _magnitudes[slots.EndEnd] += Math.Abs(l.OutletByOutlet);
            if (slots.EndStart >= 0)
            {
                _values[slots.EndStart] += l.OutletByInlet;
                _magnitudes[slots.EndStart] += Math.Abs(l.OutletByInlet);
            }
            _residual[slots.EndRow] += l.OutletFlow;
        }
    }

    /// <summary>Создаёт разреженную матрицу MathNet по текущим значениям.</summary>
    /// <remarks>Копирует O(nnz) значений; шаблон не меняется.</remarks>
    public SparseMatrix ToMatrix() =>
        new(SparseCompressedRowMatrixStorage<double>.OfCompressedSparseRowFormat(RowCount, RowCount,
            _values.Length, _rowPointers, _columns, _values));

    /// <summary>Значение элемента (row, column) или ноль вне шаблона; для тестов и диагностики.</summary>
    public double this[int row, int column]
    {
        get
        {
            for (var k = _rowPointers[row]; k < _rowPointers[row + 1]; k++)
                if (_columns[k] == column)
                    return _values[k];
            return 0;
        }
    }

    private int Find(int row, int column)
    {
        var index = Array.BinarySearch(_columns, _rowPointers[row], _rowPointers[row + 1] - _rowPointers[row], column);
        Guard.IsGreaterThanOrEqualTo(index, 0);
        return index;
    }

    /// <summary>Строки концов арки и позиции элементов CSR, в которые она вписывает свой блок; −1 — нет.</summary>
    private readonly record struct Slots(int StartRow, int EndRow, int StartStart, int StartEnd, int EndStart,
        int EndEnd, bool Loop);
}
