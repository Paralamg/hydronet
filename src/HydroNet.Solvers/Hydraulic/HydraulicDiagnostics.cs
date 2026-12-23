namespace HydroNet.Solvers.Hydraulic;

/// <summary>Счётчики и длительности стадий <see cref="HydraulicSolver"/> для стенда масштабирования.</summary>
/// <remarks>
/// Счётчики и длительности накапливаются до <see cref="Reset"/> и только при <see cref="Enabled"/>; выключенная
/// диагностика не опрашивает таймер. Длительности — в тиках <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>.
/// Размеры структуры описывают последнее её построение и заполняются всегда.
/// </remarks>
internal sealed class HydraulicDiagnostics
{
    /// <summary>Включает накопление счётчиков и длительностей.</summary>
    public bool Enabled { get; set; }

    /// <summary>Вызовы расчёта, итерации с поправкой, решения линейной системы и перестройки структуры.</summary>
    public long Solves, Iterations, LinearSolves, StructureBuilds;

    /// <summary>
    /// Сумма по итерациям числа арок, жёсткость которых ограничена около нулевого расхода
    /// (<see cref="HydraulicSolver.MaxStiffnessRatio"/>); ноль, если ограничение не действовало.
    /// </summary>
    public long LimitedArcs;

    /// <summary>
    /// Длительности стадий. Evaluate — вычисление арок, небаланса и проверка допусков; Linearize — линеаризация
    /// законов; Assemble — сборка узловой системы; Lu — численные факторизации и решения блоков после первого;
    /// Correct — поправки; Structure — перестройка шаблона, компонент и блоков вместе с первым линейным решением после
    /// неё (отложенный символический анализ и первая численная факторизация).
    /// </summary>
    public long EvaluateTicks, LinearizeTicks, AssembleTicks, LuTicks, CorrectTicks, StructureTicks;

    /// <summary>Число блоков, наибольший блок и число хранимых ненулевых элементов узловой матрицы.</summary>
    public int BlockCount, LargestBlock, NonZeros;

    /// <summary>Число тупиковых узлов, исключённых из узловой системы (<see cref="DeadEnds"/>).</summary>
    public int PeeledNodes;

    /// <summary>Обнуляет счётчики и длительности; размеры структуры и <see cref="Enabled"/> сохраняются.</summary>
    public void Reset()
    {
        Solves = Iterations = LinearSolves = StructureBuilds = LimitedArcs = 0;
        EvaluateTicks = LinearizeTicks = AssembleTicks = LuTicks = CorrectTicks = StructureTicks = 0;
    }
}
