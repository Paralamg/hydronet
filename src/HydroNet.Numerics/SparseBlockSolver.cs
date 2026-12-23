using CommunityToolkit.Diagnostics;
using CSparse;
using CSparse.Double;
using CSparse.Double.Factorization;

namespace HydroNet.Numerics;

/// <summary>
/// Решает разреженные системы A·x = b с постоянным шаблоном, разбивая их на независимые блоки — компоненты
/// связности шаблона — и факторизуя каждый блок отдельно.
/// </summary>
/// <remarks>
/// Шаблон CSR задаётся один раз; меняются только значения. Блоки из одного уравнения хранятся плоскими массивами
/// и решаются делением первыми, за O(1) каждый и без отдельных объектов; больший блок — разреженным LU (CSparse.NET, упорядочение минимальной степени по A + Aᵀ, частичный выбор ведущего
/// элемента). Упорядочение и символьный анализ блока выполняются при первом решении и затем переиспользуются
/// (<see cref="SparseLU.Refactorize"/>). Блоки независимы; параллельно решаются, только если факторизуемых
/// блоков много (не меньше 64 блоков и 4096 строк в блоках больше одного уравнения) и это допускает
/// <see cref="MaxDegreeOfParallelism"/>. Решение
/// каждого блока проверяется на конечность и относительную обратную ошибку η = ‖Ax − b‖∞ / (‖A‖∞‖x‖∞ + ‖b‖∞)
/// не больше 10⁻¹², как в <see cref="LuFactors"/>. Почти вырожденный блок отвергается: блок из одного уравнения —
/// если |a| не больше 10⁻¹² суммы модулей вкладов в a (взаимное уничтожение вкладов при сборке, когда эти суммы
/// переданы), больший — если оценка числа обусловленности κ₁(D⁻¹A) после выравнивания строк (D — суммы модулей
/// строк) больше 10¹². Оценка ‖(D⁻¹A)⁻¹‖₁ — метод Хагера–Хайэма: несколько решений с готовыми факторами A и Aᵀ на
/// каждую численную факторизацию. Память — O(nnz) для шаблона и заполнения факторов блоков.
/// Экземпляр не потокобезопасен.
/// </remarks>
public sealed class SparseBlockSolver
{
    private const double MaxBackwardError = 1e-12;
    private const double MinCancellationRatio = 1e-12, MaxConditionNumber = 1e12;
    private const string SingularMessage = "Матрица коэффициентов численно вырождена.";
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
    /// Затраты O(n + nnz). Блоки — компоненты связности неориентированного графа шаблона, поэтому в каждом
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

    /// <summary>Решает систему с текущими значениями шаблона в заданный массив, не выделяя память.</summary>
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
    /// блоков. При исключении содержимое <paramref name="solution"/> не определено.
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
            var x = b / pivot;
            if (!double.IsFinite(x))
                throw new InvalidOperationException("Решение линейной системы содержит NaN или бесконечность.");

            var scale = Math.Abs(pivot) * Math.Abs(x) + Math.Abs(b);
            var error = scale == 0 ? 0 : Math.Abs(pivot * x - b) / scale;
            if (!double.IsFinite(error) || error > MaxBackwardError)
                throw new InvalidOperationException("Недопустимая обратная ошибка решения линейной системы.");
            solution[row] = x;
        }
    }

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

    /// <summary>Блок из двух и более уравнений: его строки, локальная матрица CSC и отображение элементов шаблона на неё.</summary>
    private sealed class Block
    {
        private readonly int[] _rows;
        private readonly int[] _rowPointers;
        private readonly int[] _columns;
        private readonly int[] _rowSources;
        private readonly int[] _columnSources;
        private readonly double[] _values;
        private readonly double[] _rightSide;
        private readonly double[] _solution;
        private readonly SparseMatrix _matrix;
        private readonly double[] _rowScales, _x, _y, _z, _w;
        private SparseLU? _factors;

        public Block(int[] rows, int[] local, int[] rowPointers, int[] columns)
        {
            _rows = rows;
            var n = rows.Length;
            var count = rows.Sum(row => rowPointers[row + 1] - rowPointers[row]);
            _rowPointers = new int[n + 1];
            _columns = new int[count];
            _rowSources = new int[count];
            _values = new double[count];
            _rightSide = new double[n];
            _solution = new double[n];

            // Local CSR: positions of the global pattern, used for the backward error.
            var position = 0;
            for (var i = 0; i < n; i++)
            {
                for (var k = rowPointers[rows[i]]; k < rowPointers[rows[i] + 1]; k++)
                {
                    _columns[position] = local[columns[k]];
                    _rowSources[position++] = k;
                }

                _rowPointers[i + 1] = position;
            }

            // Local CSC for CSparse, built once: entries are counted per column and placed in row order.
            var columnPointers = new int[n + 1];
            foreach (var column in _columns)
                columnPointers[column + 1]++;
            for (var j = 0; j < n; j++)
                columnPointers[j + 1] += columnPointers[j];
            var next = (int[])columnPointers.Clone();
            var rowIndices = new int[count];
            _columnSources = new int[count];
            for (var i = 0; i < n; i++)
                for (var k = _rowPointers[i]; k < _rowPointers[i + 1]; k++)
                {
                    var slot = next[_columns[k]]++;
                    rowIndices[slot] = i;
                    _columnSources[slot] = _rowSources[k];
                }

            _matrix = new SparseMatrix(n, n, _values, rowIndices, columnPointers);
            (_rowScales, _x, _y, _z, _w) = (new double[n], new double[n], new double[n], new double[n], new double[n]);
        }

        public int Size => _rows.Length;

        public void Solve(double[] values, double[] rightSide, double[] solution)
        {
            for (var k = 0; k < _columnSources.Length; k++)
                _values[k] = values[_columnSources[k]];
            for (var i = 0; i < _rows.Length; i++)
                _rightSide[i] = rightSide[_rows[i]];

            SolveSparse();
            CheckCondition(values);

            foreach (var value in _solution)
                if (!double.IsFinite(value))
                    throw new InvalidOperationException("Решение линейной системы содержит NaN или бесконечность.");
            CheckBackwardError(values);
            for (var i = 0; i < _rows.Length; i++)
                solution[_rows[i]] = _solution[i];
        }

        private void SolveSparse()
        {
            try
            {
                if (_factors is null)
                    _factors = SparseLU.Create(_matrix, ColumnOrdering.MinimumDegreeAtPlusA, 1.0);
                else
                    _factors.Refactorize(_matrix, 1.0);
            }
            catch (Exception error)
            {
                _factors = null;
                throw new InvalidOperationException(SingularMessage, error);
            }

            _factors.Solve(_rightSide, _solution);
        }

        /// <summary>
        /// Отвергает блок, если κ₁(B) = ‖B‖₁·‖B⁻¹‖₁ для B = D⁻¹A больше 10¹²; D — суммы модулей строк A, поэтому
        /// ‖B‖∞ = 1, а плохо масштабированные, но хорошо обусловленные строки (разные единицы проводимости дуг) не
        /// отвергаются. ‖B⁻¹‖₁ оценивается снизу методом Хагера–Хайэма (Higham 1988, алгоритм 4.1 с
        /// дополнительным вектором): B⁻¹v = A⁻¹(Dv), B⁻ᵀv = D·A⁻ᵀv. Не больше пяти пар решений с готовыми факторами.
        /// </summary>
        private void CheckCondition(double[] values)
        {
            var n = _rows.Length;
            for (var i = 0; i < n; i++)
            {
                double sum = 0;
                for (var k = _rowPointers[i]; k < _rowPointers[i + 1]; k++)
                    sum += Math.Abs(values[_rowSources[k]]);
                if (sum == 0)
                    throw new InvalidOperationException(SingularMessage);
                _rowScales[i] = sum;
            }

            // ‖B‖₁: column sums of |a_ij|/d_i.
            var normB = 0.0;
            Array.Clear(_z);
            for (var i = 0; i < n; i++)
                for (var k = _rowPointers[i]; k < _rowPointers[i + 1]; k++)
                    _z[_columns[k]] += Math.Abs(values[_rowSources[k]]) / _rowScales[i];
            foreach (var sum in _z)
                normB = Math.Max(normB, sum);

            var estimate = EstimateInverseNorm();
            var condition = normB * estimate;
            if (!double.IsFinite(condition) || condition > MaxConditionNumber)
                throw new InvalidOperationException(SingularMessage);
        }

        /// <summary>Нижняя оценка ‖B⁻¹‖₁, B = D⁻¹A, по факторам A.</summary>
        private double EstimateInverseNorm()
        {
            var n = _rows.Length;
            Array.Fill(_x, 1.0 / n);
            var estimate = 0.0;
            var previous = -1;
            for (var iteration = 0; iteration < 5; iteration++)
            {
                ApplyInverse(_x, _y);
                var norm = 0.0;
                foreach (var value in _y)
                    norm += Math.Abs(value);
                if (iteration > 0 && norm <= estimate)
                    break;
                estimate = norm;

                for (var i = 0; i < n; i++)
                    _z[i] = _y[i] >= 0 ? 1 : -1;
                ApplyInverseTranspose(_z, _y);
                var (best, product) = (0, 0.0);
                for (var i = 0; i < n; i++)
                {
                    product += _y[i] * _x[i];
                    if (Math.Abs(_y[i]) > Math.Abs(_y[best]))
                        best = i;
                }

                if (iteration > 0 && (Math.Abs(_y[best]) <= product || best == previous))
                    break;
                Array.Clear(_x);
                _x[best] = 1;
                previous = best;
            }

            // Higham's extra vector guards against the estimator's known failure cases.
            for (var i = 0; i < n; i++)
                _x[i] = (i % 2 == 0 ? 1 : -1) * (1 + (n == 1 ? 0 : (double)i / (n - 1)));
            ApplyInverse(_x, _y);
            var alternative = 0.0;
            foreach (var value in _y)
                alternative += Math.Abs(value);
            return Math.Max(estimate, 2 * alternative / (3 * n));
        }

        /// <summary>y = B⁻¹v = A⁻¹(Dv).</summary>
        private void ApplyInverse(double[] v, double[] y)
        {
            for (var i = 0; i < v.Length; i++)
                _w[i] = _rowScales[i] * v[i];
            _factors!.Solve(_w, y);
        }

        /// <summary>y = B⁻ᵀv = (AᵀD⁻¹)⁻¹v = D·A⁻ᵀv.</summary>
        private void ApplyInverseTranspose(double[] v, double[] y)
        {
            _factors!.SolveTranspose(v, y);
            for (var i = 0; i < y.Length; i++)
                y[i] *= _rowScales[i];
        }

        /// <summary>η = ‖Ax − b‖∞ / (‖A‖∞‖x‖∞ + ‖b‖∞) по строкам блока.</summary>
        private void CheckBackwardError(double[] values)
        {
            double residual = 0, matrixNorm = 0, xNorm = 0, bNorm = 0;
            for (var i = 0; i < _rows.Length; i++)
            {
                xNorm = Math.Max(xNorm, Math.Abs(_solution[i]));
                bNorm = Math.Max(bNorm, Math.Abs(_rightSide[i]));
                double product = 0, rowSum = 0;
                for (var k = _rowPointers[i]; k < _rowPointers[i + 1]; k++)
                {
                    var value = values[_rowSources[k]];
                    product += value * _solution[_columns[k]];
                    rowSum += Math.Abs(value);
                }

                residual = Math.Max(residual, Math.Abs(product - _rightSide[i]));
                matrixNorm = Math.Max(matrixNorm, rowSum);
            }

            var scale = matrixNorm * xNorm + bNorm;
            var error = scale == 0 ? 0 : residual / scale;
            if (!double.IsFinite(error) || error > MaxBackwardError)
                throw new InvalidOperationException("Недопустимая обратная ошибка решения линейной системы.");
        }
    }
}
