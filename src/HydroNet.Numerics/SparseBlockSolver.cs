using CommunityToolkit.Diagnostics;

namespace HydroNet.Numerics;

/// <summary>
/// Решает разреженные системы A·x = b с постоянным шаблоном, разбивая их на независимые блоки — компоненты
/// связности шаблона — и факторизуя каждый блок отдельно.
/// </summary>
/// <remarks>
/// Шаблон CSR задаётся один раз; меняются только значения. Блоки из одного уравнения хранятся плоскими массивами
/// и решаются делением первыми, за O(1) каждый и без отдельных объектов; больший блок — разреженным LU. Порядок
/// исключения (минимальная степень по A + Aᵀ) и структура факторов блока строятся в конструкторе и затем
/// переиспользуются. Ведущие элементы берутся с диагонали, такое решение не выделяет память. Если диагональный
/// элемент меньше десятой доли своего столбца или решение не прошло проверку, блок решается заново с перестановками
/// строк; такое решение выделяет память. Отвергнуть блок может только строгий частичный выбор ведущего элемента.
/// Блоки независимы; параллельно решаются, только если факторизуемых
/// блоков много (не меньше 64 блоков и 4096 строк в блоках больше одного уравнения) и это допускает
/// <see cref="MaxDegreeOfParallelism"/>. Решение
/// каждого блока проверяется на конечность и относительную обратную ошибку η = ‖Ax − b‖∞ / (‖A‖∞‖x‖∞ + ‖b‖∞)
/// не больше 10⁻¹², как в <see cref="LuFactors"/>. Почти вырожденный блок отвергается: блок из одного уравнения —
/// если |a| не больше 10⁻¹² суммы модулей вкладов в a (взаимное уничтожение вкладов при сборке, когда эти суммы
/// переданы), больший — если оценка числа обусловленности κ₁(D⁻¹A) после выравнивания строк (D — суммы модулей
/// строк) больше 10¹². Оценка ‖(D⁻¹A)⁻¹‖₁ — метод Хагера–Хайэма: несколько решений с готовыми факторами A и Aᵀ на
/// каждую численную факторизацию. Память — O(nnz) для шаблона и заполнения факторов блоков.
/// Правая часть блока с нормой меньше 2⁻⁹⁰⁰ перед решением умножается на степень двойки, а решение делится обратно:
/// денормализованные числа теряют относительную точность, и проверка η отвергала бы верное решение.
/// Экземпляр не потокобезопасен.
/// </remarks>
public sealed class SparseBlockSolver
{
    private const double MaxBackwardError = 1e-12;
    private const double MinCancellationRatio = 1e-12, MaxConditionNumber = 1e12;
    private const string SingularMessage = "Матрица коэффициентов численно вырождена.";
    // 2^-900 and 2^500: the smallest double, 2^-1074, becomes 2^-574, far from the subnormal range.
    private const double TinyRightSide = 1.1830521861667747e-271;
    private const int TinyShift = 500;
    private const int ParallelBlocks = 64, ParallelRows = 4096;

    private readonly int[] _rowPointers;
    private readonly int[] _columns;
    private readonly Block[] _blocks;
    private readonly int[] _scalarRows;
    private readonly int[] _scalarEntries;
    private readonly bool _parallel;

    /// <summary>Строит разбиение шаблона на блоки.</summary>
    /// <param name="order">Порядок системы n ≥ 0.</param>
    /// <param name="rowPointers">Неубывающие указатели строк CSR длины n + 1 от нуля до числа элементов.</param>
    /// <param name="columns">Индексы столбцов от 0 до n − 1, строго возрастающие внутри каждой строки.</param>
    /// <exception cref="ArgumentException">Некорректный порядок системы или шаблон CSR.</exception>
    /// <remarks>
    /// Затраты O(n + nnz) на разбиение и анализ порядка исключения каждого блока: почти линейный для разветвлённых
    /// сетей, заметно дороже одного решения для сильно закольцованных. Блоки — компоненты связности неориентированного
    /// графа шаблона, поэтому в каждом
    /// блоке матрица A(блок, блок) содержит все ненулевые элементы его строк и столбцов.
    /// </remarks>
    public SparseBlockSolver(int order, int[] rowPointers, int[] columns)
    {
        Guard.IsGreaterThanOrEqualTo(order, 0);
        Guard.IsNotNull(rowPointers);
        Guard.IsNotNull(columns);
        Guard.IsEqualTo(rowPointers.Length, order + 1);
        Guard.IsEqualTo(rowPointers[0], 0, nameof(rowPointers));
        Guard.IsEqualTo(rowPointers[order], columns.Length);
        for (var row = 0; row < order; row++)
            Guard.IsGreaterThanOrEqualTo(rowPointers[row + 1], rowPointers[row], nameof(rowPointers));
        Order = order;
        _rowPointers = rowPointers;
        _columns = columns;

        var parent = new int[order];
        for (var i = 0; i < order; i++)
            parent[i] = i;
        for (var row = 0; row < order; row++)
        {
            var previous = -1;
            for (var k = rowPointers[row]; k < rowPointers[row + 1]; k++)
            {
                Guard.IsInRange(columns[k], previous + 1, order, nameof(columns));
                Union(parent, row, columns[k]);
                previous = columns[k];
            }
        }

        var members = new Dictionary<int, List<int>>();
        for (var i = 0; i < order; i++)
        {
            var root = Find(parent, i);
            if (!members.TryGetValue(root, out var list))
                members.Add(root, list = []);
            list.Add(i);
        }

        // Scalar blocks are kept flat: a row whose block is itself holds at most its diagonal in the pattern.
        var blocks = new List<Block>();
        var (scalarRows, scalarEntries) = (new List<int>(), new List<int>());
        var local = new int[order];
        foreach (var rows in members.Values.OrderBy(list => list[0]))
        {
            if (rows.Count == 1)
            {
                var row = rows[0];
                scalarRows.Add(row);
                scalarEntries.Add(rowPointers[row + 1] > rowPointers[row] ? rowPointers[row] : -1);
                continue;
            }

            for (var j = 0; j < rows.Count; j++)
                local[rows[j]] = j;
            blocks.Add(new Block(rows.ToArray(), local, rowPointers, columns));
        }

        _blocks = [.. blocks];
        _scalarRows = [.. scalarRows];
        _scalarEntries = [.. scalarEntries];
        BlockCount = _blocks.Length + _scalarRows.Length;
        LargestBlock = _blocks.Length > 0 ? _blocks.Max(b => b.Size) : _scalarRows.Length > 0 ? 1 : 0;
        // Scalar blocks cost a division each: threads pay off only for many factorized blocks (measured, part 7).
        _parallel = _blocks.Length >= ParallelBlocks && _blocks.Sum(b => b.Size) >= ParallelRows;
    }

    /// <summary>Порядок системы.</summary>
    public int Order { get; }

    /// <summary>Число независимых блоков.</summary>
    public int BlockCount { get; }

    /// <summary>Порядок наибольшего блока.</summary>
    public int LargestBlock { get; }

    /// <summary>
    /// Верхняя граница числа потоков факторизации блоков. Ноль (по умолчанию) означает автоматический выбор,
    /// единица — решение в вызывающем потоке. Решение от значения не зависит.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Значение отрицательно.</exception>
    public int MaxDegreeOfParallelism
    {
        get;
        set
        {
            Guard.IsGreaterThanOrEqualTo(value, 0);
            field = value;
        }
    }

    /// <summary>Решает A·x = b для значений A в порядке шаблона CSR.</summary>
    /// <param name="values">Значения элементов шаблона, длина nnz.</param>
    /// <param name="rightSide">Правая часть b, длина n.</param>
    /// <returns>Новый вектор решения x.</returns>
    /// <exception cref="InvalidOperationException">
    /// Блок численно вырожден, входные данные или решение неконечны либо обратная ошибка превышает 10⁻¹².
    /// </exception>
    /// <remarks>Затраты — сумма численных факторизаций и решений блоков; блок из одного уравнения — O(1).</remarks>
    public double[] Solve(double[] values, double[] rightSide)
    {
        var solution = new double[Order];
        Solve(values, rightSide, solution);
        return solution;
    }

    /// <summary>Решает систему с текущими значениями шаблона в заданный массив.</summary>
    /// <param name="values">Значения элементов в порядке шаблона CSR конструктора.</param>
    /// <param name="rightSide">Правая часть b длины <see cref="Order"/>.</param>
    /// <param name="solution">Массив решения x длины <see cref="Order"/>; не совпадает с <paramref name="rightSide"/>.</param>
    /// <param name="magnitudes">
    /// Необязательные суммы модулей вкладов, из которых собраны значения, в порядке шаблона; по ним блок из одного
    /// уравнения проверяется на взаимное уничтожение вкладов. Без них вырожденным считается только нулевой элемент.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Блок численно вырожден или почти вырожден, входные данные или решение неконечны либо обратная ошибка
    /// превышает 10⁻¹².
    /// </exception>
    /// <remarks>
    /// Затраты те же, что у <see cref="Solve(double[], double[])"/>, плюс оценка обусловленности факторизуемых
    /// блоков. Пока блокам не нужны перестановки строк, последовательное решение не выделяет память. При исключении
    /// содержимое <paramref name="solution"/> не определено.
    /// </remarks>
    public void Solve(double[] values, double[] rightSide, double[] solution, double[]? magnitudes = null)
    {
        Guard.IsNotNull(values);
        Guard.IsNotNull(rightSide);
        Guard.IsNotNull(solution);
        Guard.IsEqualTo(values.Length, _columns.Length);
        if (magnitudes is not null)
            Guard.IsEqualTo(magnitudes.Length, _columns.Length);
        Guard.IsEqualTo(rightSide.Length, Order);
        Guard.IsEqualTo(solution.Length, Order);
        Guard.IsFalse(ReferenceEquals(solution, rightSide), nameof(solution));
        foreach (var value in values)
            if (!double.IsFinite(value))
                throw new InvalidOperationException("Матрица содержит NaN или бесконечность.");
        foreach (var value in rightSide)
            if (!double.IsFinite(value))
                throw new InvalidOperationException("Правая часть содержит NaN или бесконечность.");

        SolveScalars(values, rightSide, solution, magnitudes);
        if (!_parallel || MaxDegreeOfParallelism == 1)
        {
            foreach (var block in _blocks)
                block.Solve(values, rightSide, solution);
            return;
        }

        SolveParallel(values, rightSide, solution);
    }

    // Kept apart from Solve: the closure is allocated on entry.
    private void SolveParallel(double[] values, double[] rightSide, double[] solution)
    {
        try
        {
            Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, _blocks.Length),
                new ParallelOptions { MaxDegreeOfParallelism = MaxDegreeOfParallelism == 0 ? -1 : MaxDegreeOfParallelism },
                range =>
                {
                    for (var b = range.Item1; b < range.Item2; b++)
                        _blocks[b].Solve(values, rightSide, solution);
                });
        }
        catch (AggregateException error) when (error.InnerExceptions.All(e => e is InvalidOperationException))
        {
            throw new InvalidOperationException(error.InnerExceptions[0].Message, error);
        }
    }

    /// <summary>Блоки из одного уравнения: x = b/a с той же проверкой, что у <see cref="Block"/>.</summary>
    private void SolveScalars(double[] values, double[] rightSide, double[] solution, double[]? magnitudes)
    {
        for (var i = 0; i < _scalarRows.Length; i++)
        {
            var row = _scalarRows[i];
            var entry = _scalarEntries[i];
            var pivot = entry < 0 ? 0 : values[entry];
            if (pivot == 0 || magnitudes is not null && Math.Abs(pivot) <= MinCancellationRatio * magnitudes[entry])
                throw new InvalidOperationException(SingularMessage);
            var b = rightSide[row];
            var shift = Shift(Math.Abs(b));
            if (shift != 0)
                b = Math.ScaleB(b, shift);
            var x = b / pivot;
            if (!double.IsFinite(x))
                throw new InvalidOperationException("Решение линейной системы содержит NaN или бесконечность.");

            var scale = Math.Abs(pivot) * Math.Abs(x) + Math.Abs(b);
            var error = scale == 0 ? 0 : Math.Abs(pivot * x - b) / scale;
            if (!double.IsFinite(error) || error > MaxBackwardError)
                throw new InvalidOperationException("Недопустимая обратная ошибка решения линейной системы.");
            solution[row] = shift == 0 ? x : Math.ScaleB(x, -shift);
        }
    }

    /// <summary>Показатель степени двойки, на которую умножается правая часть с нормой <paramref name="norm"/>.</summary>
    private static int Shift(double norm) => norm is > 0 and < TinyRightSide ? TinyShift : 0;

    private static int Find(int[] parent, int i)
    {
        while (parent[i] != i)
            i = parent[i] = parent[parent[i]];
        return i;
    }

    private static void Union(int[] parent, int a, int b)
    {
        var (ra, rb) = (Find(parent, a), Find(parent, b));
        if (ra != rb)
            parent[Math.Max(ra, rb)] = Math.Min(ra, rb);
    }

    /// <summary>
    /// Блок из двух и более уравнений: строки в порядке исключения, локальная матрица CSR и её факторы.
    /// </summary>
    private sealed class Block
    {
        private readonly int[] _rows;
        private readonly int[] _rowPointers;
        private readonly int[] _columns;
        private readonly int[] _sources;
        private readonly double[] _values, _rightSide, _solution, _rowSums, _x, _y, _z, _extra;
        private readonly SymmetricPatternLu _factors;
        private PivotingLu? _pivoting;

        public Block(int[] rows, int[] local, int[] rowPointers, int[] columns)
        {
            var n = rows.Length;
            var (pointers, localColumns) = Extract(rows, local, rowPointers, columns, null);
            var (order, starts, indices) = MinimumDegree.Analyze(pointers, localColumns);

            // The block is stored in elimination order: the factors then need no permutation.
            _rows = new int[n];
            _extra = new double[n];
            for (var k = 0; k < n; k++)
            {
                _rows[k] = rows[order[k]];
                _extra[k] = (order[k] % 2 == 0 ? 1 : -1) * (1 + (double)order[k] / (n - 1));
            }

            for (var k = 0; k < n; k++)
                local[_rows[k]] = k;
            _sources = new int[localColumns.Length];
            (_rowPointers, _columns) = Extract(_rows, local, rowPointers, columns, _sources);
            _factors = new SymmetricPatternLu(starts, indices, _rowPointers, _columns);
            _values = new double[_columns.Length];
            (_rightSide, _solution, _rowSums) = (new double[n], new double[n], new double[n]);
            (_x, _y, _z) = (new double[n], new double[n], new double[n]);
        }

        public int Size => _rows.Length;

        private static (int[] Pointers, int[] Columns) Extract(int[] rows, int[] local, int[] rowPointers,
            int[] columns, int[]? sources)
        {
            var pointers = new int[rows.Length + 1];
            for (var i = 0; i < rows.Length; i++)
                pointers[i + 1] = pointers[i] + rowPointers[rows[i] + 1] - rowPointers[rows[i]];
            var result = new int[pointers[^1]];
            var position = 0;
            foreach (var row in rows)
                for (var k = rowPointers[row]; k < rowPointers[row + 1]; k++)
                {
                    if (sources is not null)
                        sources[position] = k;
                    result[position++] = local[columns[k]];
                }

            return (pointers, result);
        }

        public void Solve(double[] values, double[] rightSide, double[] solution)
        {
            var (sources, local, rows) = (_sources, _values, _rows);
            for (var k = 0; k < sources.Length; k++)
                local[k] = values[sources[k]];
            var norm = 0.0;
            for (var i = 0; i < rows.Length; i++)
            {
                _rightSide[i] = rightSide[rows[i]];
                norm = Math.Max(norm, Math.Abs(_rightSide[i]));
            }

            var shift = Shift(norm);
            if (shift != 0)
                for (var i = 0; i < rows.Length; i++)
                    _rightSide[i] = Math.ScaleB(_rightSide[i], shift);

            // Only strict partial pivoting may reject a block: the cheaper pivot choices pass it on.
            _pivoting = null;
            if (!_factors.TryFactorize(local) || SolveAndCheck() is not null)
            {
                _pivoting = PivotingLu.Factorize(_rowPointers, _columns, local, 0.1);
                if (_pivoting is null || SolveAndCheck() is not null)
                {
                    _pivoting = PivotingLu.Factorize(_rowPointers, _columns, local, 1) ??
                                throw new InvalidOperationException(SingularMessage);
                    if (SolveAndCheck() is { } error)
                        throw new InvalidOperationException(error);
                }
            }

            for (var i = 0; i < rows.Length; i++)
                solution[rows[i]] = shift == 0 ? _solution[i] : Math.ScaleB(_solution[i], -shift);
        }

        /// <summary>Решает систему с готовыми факторами; возвращает причину отказа или <see langword="null"/>.</summary>
        private string? SolveAndCheck()
        {
            Array.Copy(_rightSide, _solution, _rows.Length);
            ApplyInverse(_solution);
            if (!IsWellConditioned())
                return SingularMessage;
            foreach (var value in _solution)
                if (!double.IsFinite(value))
                    return "Решение линейной системы содержит NaN или бесконечность.";
            var error = BackwardError();
            return !double.IsFinite(error) || error > MaxBackwardError
                ? "Недопустимая обратная ошибка решения линейной системы."
                : null;
        }

        private void ApplyInverse(double[] x)
        {
            if (_pivoting is null)
                _factors.Solve(x);
            else
                _pivoting.Solve(x);
        }

        private void ApplyInverseTranspose(double[] x)
        {
            if (_pivoting is null)
                _factors.SolveTranspose(x);
            else
                _pivoting.SolveTranspose(x);
        }

        /// <summary>
        /// Ложь, если κ₁(B) = ‖B‖₁·‖B⁻¹‖₁ для B = D⁻¹A больше 10¹²; D — суммы модулей строк A, поэтому
        /// ‖B‖∞ = 1, а плохо масштабированные, но хорошо обусловленные строки (разные единицы проводимости дуг) не
        /// отвергаются. ‖B⁻¹‖₁ оценивается снизу методом Хагера–Хайэма (Higham 1988, алгоритм 4.1 с
        /// дополнительным вектором): B⁻¹v = A⁻¹(Dv), B⁻ᵀv = D·A⁻ᵀv. Не больше пяти пар решений с готовыми факторами.
        /// </summary>
        private bool IsWellConditioned()
        {
            var (pointers, columns, values, rowSums, columnSums) = (_rowPointers, _columns, _values, _rowSums, _z);
            Array.Clear(columnSums);
            for (var i = 0; i < rowSums.Length; i++)
            {
                double sum = 0;
                for (var k = pointers[i]; k < pointers[i + 1]; k++)
                    sum += Math.Abs(values[k]);
                if (sum == 0)
                    return false;
                rowSums[i] = sum;
                for (var k = pointers[i]; k < pointers[i + 1]; k++)
                    columnSums[columns[k]] += Math.Abs(values[k]) / sum;
            }

            var norm = 0.0;
            foreach (var sum in columnSums)
                norm = Math.Max(norm, sum);
            var condition = norm * EstimateInverseNorm();
            return double.IsFinite(condition) && condition <= MaxConditionNumber;
        }

        /// <summary>Нижняя оценка ‖B⁻¹‖₁, B = D⁻¹A, по факторам A.</summary>
        private double EstimateInverseNorm()
        {
            var (x, y, z, rowSums) = (_x, _y, _z, _rowSums);
            var n = x.Length;
            Array.Fill(x, 1.0 / n);
            var estimate = 0.0;
            var previous = -1;
            for (var iteration = 0; iteration < 5; iteration++)
            {
                for (var i = 0; i < y.Length; i++)
                    y[i] = rowSums[i] * x[i];
                ApplyInverse(y);
                var norm = 0.0;
                foreach (var value in y)
                    norm += Math.Abs(value);
                if (iteration > 0 && norm <= estimate)
                    break;
                estimate = norm;

                for (var i = 0; i < y.Length; i++)
                    z[i] = y[i] >= 0 ? 1 : -1;
                ApplyInverseTranspose(z);
                var (best, largest, product) = (0, -1.0, 0.0);
                for (var i = 0; i < z.Length; i++)
                {
                    var value = z[i] * rowSums[i];
                    product += value * x[i];
                    if (Math.Abs(value) > largest)
                        (best, largest) = (i, Math.Abs(value));
                }

                if (iteration > 0 && (largest <= product || best == previous))
                    break;
                Array.Clear(x);
                x[best] = 1;
                previous = best;
            }

            // Higham's extra vector guards against the estimator's known failure cases.
            for (var i = 0; i < y.Length; i++)
                y[i] = rowSums[i] * _extra[i];
            ApplyInverse(y);
            var alternative = 0.0;
            foreach (var value in y)
                alternative += Math.Abs(value);
            return Math.Max(estimate, 2 * alternative / (3 * n));
        }

        /// <summary>η = ‖Ax − b‖∞ / (‖A‖∞‖x‖∞ + ‖b‖∞) по строкам блока; суммы строк уже посчитаны.</summary>
        private double BackwardError()
        {
            var (pointers, columns, values, solution) = (_rowPointers, _columns, _values, _solution);
            double residual = 0, matrixNorm = 0, xNorm = 0, bNorm = 0;
            for (var i = 0; i < solution.Length; i++)
            {
                xNorm = Math.Max(xNorm, Math.Abs(solution[i]));
                bNorm = Math.Max(bNorm, Math.Abs(_rightSide[i]));
                matrixNorm = Math.Max(matrixNorm, _rowSums[i]);
                double product = 0;
                for (var k = pointers[i]; k < pointers[i + 1]; k++)
                    product += values[k] * solution[columns[k]];
                residual = Math.Max(residual, Math.Abs(product - _rightSide[i]));
            }

            var scale = matrixNorm * xNorm + bNorm;
            return scale == 0 ? 0 : residual / scale;
        }
    }
}
