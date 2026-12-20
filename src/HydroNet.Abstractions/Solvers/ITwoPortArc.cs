namespace HydroNet.Abstractions.Solvers;

/// <summary>
/// Линеаризация массовых расходов обоих концов двухполюсника по давлениям концов около текущего состояния:
/// G_вх ≈ <see cref="InletFlow"/> + <see cref="InletByInlet"/>·δp_вх + <see cref="InletByOutlet"/>·δp_вых,
/// G_вых ≈ <see cref="OutletFlow"/> + <see cref="OutletByInlet"/>·δp_вх + <see cref="OutletByOutlet"/>·δp_вых.
/// </summary>
/// <param name="InletFlow">Прогноз расхода на входе ĝ_вх при текущих давлениях концов, кг/с.</param>
/// <param name="OutletFlow">Прогноз расхода на выходе ĝ_вых при текущих давлениях концов, кг/с.</param>
/// <param name="InletByInlet">∂G_вх/∂p_вх, кг/(с·Па).</param>
/// <param name="InletByOutlet">∂G_вх/∂p_вых, кг/(с·Па).</param>
/// <param name="OutletByInlet">∂G_вых/∂p_вх, кг/(с·Па).</param>
/// <param name="OutletByOutlet">∂G_вых/∂p_вых, кг/(с·Па).</param>
/// <param name="LocalResidual">
/// Наибольшая невязка собственных уравнений элемента в текущем состоянии, приведённая к давлению, Па; для
/// дуги МГГ — |F|. Участвует в критерии сходимости наравне с невязками законов дуг.
/// </param>
/// <param name="LocalMassResidual">
/// Наибольший небаланс массы во внутренних точках элемента, кг/с, если элемент хранит такие уравнения отдельно
/// (балансы внутренних точек стационарной трубы); сравнивается с допуском по расходу. Иначе ноль.
/// </param>
/// <remarks>
/// Массовые расходы положительны от начала дуги к концу, давления абсолютные. Прогнозы уже включают
/// собственную ньютоновскую поправку элемента при замороженных давлениях концов (исключение внутренних
/// неизвестных), поэтому узловой решатель не знает о внутреннем устройстве элемента.
/// </remarks>
public readonly record struct PortLinearization(
    double InletFlow,
    double OutletFlow,
    double InletByInlet,
    double InletByOutlet,
    double OutletByInlet,
    double OutletByOutlet,
    double LocalResidual,
    double LocalMassResidual = 0)
{
    /// <summary>Концы развязаны: производные расхода одного конца по давлению другого равны нулю.</summary>
    public bool IsDiagonal => InletByOutlet == 0 && OutletByInlet == 0;

    /// <summary>Все значения конечны.</summary>
    public bool IsFinite =>
        double.IsFinite(InletFlow) && double.IsFinite(OutletFlow) && double.IsFinite(InletByInlet) &&
        double.IsFinite(InletByOutlet) && double.IsFinite(OutletByInlet) && double.IsFinite(OutletByOutlet) &&
        double.IsFinite(LocalResidual) && double.IsFinite(LocalMassResidual);
}

/// <summary>
/// Элемент, который узловой решатель МГГ видит как двухполюсник: два концевых расхода, зависящие от двух
/// давлений концов. Внутренние неизвестные элемент исключает сам.
/// </summary>
/// <remarks>
/// Порядок вызовов на шаге: <see cref="BeginStep"/> → (<see cref="Linearize"/> → решение узловой системы →
/// <see cref="Correct"/>)* → <see cref="CompleteStep"/>. Принятый слой меняется только в
/// <see cref="CompleteStep"/>; рабочий слой отклонённого шага перезаписывает следующий <see cref="BeginStep"/>.
/// Узловой решатель хранит концевые расходы сам и получает их от элемента только через
/// <see cref="PortLinearization"/>, поэтому после <see cref="Correct"/> расходы концов элемента равны
/// ĝ + Y·δp — тем, что решатель записал в баланс узлов.
/// </remarks>
public interface ITwoPortArc
{
    /// <summary>
    /// Концы развязаны при любом состоянии (метод характеристик): шаблон узловой матрицы не содержит связи
    /// начала с концом, и сеть может распадаться по таким элементам на независимые блоки.
    /// </summary>
    bool HasDecoupledEnds { get; }

    /// <summary>Готовит рабочий слой по принятому для шага Δt.</summary>
    /// <param name="timeStep">Шаг по времени Δt, с, положительный и конечный.</param>
    void BeginStep(double timeStep);

    /// <summary>
    /// Собирает и факторизует локальную систему при заданных давлениях концов и возвращает линеаризацию
    /// концевых расходов. Состояние элемента не меняется; факторизация хранится до <see cref="Correct"/>.
    /// </summary>
    /// <param name="inletPressure">Давление в начале, Па.</param>
    /// <param name="outletPressure">Давление в конце, Па.</param>
    PortLinearization Linearize(double inletPressure, double outletPressure);

    /// <summary>
    /// Применяет поправки давлений концов из узлового решения и восстанавливает внутренний профиль по
    /// сохранённой факторизации без нового решения.
    /// </summary>
    /// <param name="inletPressureCorrection">Поправка давления в начале, Па.</param>
    /// <param name="outletPressureCorrection">Поправка давления в конце, Па.</param>
    void Correct(double inletPressureCorrection, double outletPressureCorrection);

    /// <summary>Делает рабочий слой принятым и пишет состояния концов модели.</summary>
    void CompleteStep();
}
