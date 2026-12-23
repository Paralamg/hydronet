using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Pipes;
using HydroNet.Solvers.Hydraulic;

namespace HydroNet.Solvers.Network;

/// <summary>
/// Стационарная сегментированная труба <see cref="ISegmentedArc"/> как двухполюсник: внутренние давления и расходы
/// сегментов исключаются прогонкой внутри трубы, и в узловую систему входят только её концы.
/// </summary>
/// <remarks>
/// <para>
/// Неизвестные трубы из S сегментов: давления p_1…p_{S−1} внутренних точек и расходы G_0…G_{S−1}; уравнения —
/// законы сегментов F_k(p_k, p_{k+1}, G_k) = 0 и балансы внутренних точек G_{k−1} = G_k. Ньютоновская поправка при
/// поправках концов δp_0, δp_S линейна: балансы дают δG_k = δG_0 + d_k, d_k = G_0 − G_k, а закон сегмента —
/// δp_{k+1} = −(F_k + a_k·δp_k + c_k·δG_k)/b_k с a = ∂F/∂p_нач, b = ∂F/∂p_кон, c = ∂F/∂G. Прогонка от начала даёт
/// δp_k = α_k + β_k·δp_0 + γ_k·δG_0, а условие δp_S = δp_вых — поправку δG_0 = (δp_вых − α_S − β_S·δp_0)/γ_S.
/// Отсюда ĝ = G_0 − α_S/γ_S, ∂G/∂p_вх = −β_S/γ_S, ∂G/∂p_вых = 1/γ_S для обоих концов. Это точное исключение
/// (дополнение Шура) той же системы, которую прежде решала узловая матрица с S − 1 внутренними узлами, за O(S)
/// и без заполнения.
/// </para>
/// <para>
/// Наклон c_k выбирается так же, как прежде для арки сегмента: около нулевого расхода (|G_k| не больше допуска)
/// — секущая <see cref="ISegmentedArc.GetSegmentZeroFlowSlope"/>. Если γ_S = 0 (все наклоны нулевые), поправку
/// расхода найти нельзя. Профиль пишется в трубу только методом <see cref="WriteProfile"/> после успешного
/// расчёта; при отказе рабочее состояние просто отбрасывается.
/// </para>
/// </remarks>
internal sealed class SegmentedTwoPort : ITwoPortArc
{
    private readonly long _arcId;
    private readonly IArcModel _model;
    private readonly ISegmentedArc _pipe;
    private readonly int _segments;
    private readonly double[] _pressures, _flows, _alpha, _beta, _gamma, _offsets;
    private PortLinearization _last;

    /// <summary>Копия профиля, который переживает шаг: давления точек и расходы сегментов.</summary>
    internal (double[] Pressures, double[] Flows) SaveState() => ((double[])_pressures.Clone(), (double[])_flows.Clone());

    internal void RestoreState((double[] Pressures, double[] Flows) state)
    {
        Array.Copy(state.Pressures, _pressures, _pressures.Length);
        Array.Copy(state.Flows, _flows, _flows.Length);
    }

    /// <summary>Создаёт двухполюсник по профилю трубы или по начальному приближению.</summary>
    /// <param name="arcId">Идентификатор дуги.</param>
    /// <param name="model">Модель дуги.</param>
    /// <param name="pipe">Сегменты той же модели.</param>
    /// <param name="startPressure">Начальное давление в начале, Па.</param>
    /// <param name="endPressure">Начальное давление в конце, Па.</param>
    /// <remarks>
    /// Без профиля давления интерполируются линейно между концами, а расходы равны расходу
    /// <see cref="IArcModel.InletFlow"/>, как прежде для внутренних узлов. Затраты O(S).
    /// </remarks>
    public SegmentedTwoPort(long arcId, IArcModel model, ISegmentedArc pipe, double startPressure, double endPressure)
    {
        _arcId = arcId;
        _model = model;
        _pipe = pipe;
        _segments = pipe.SegmentCount;
        _pressures = new double[_segments + 1];
        _flows = new double[_segments];
        _alpha = new double[_segments + 1];
        _beta = new double[_segments + 1];
        _gamma = new double[_segments + 1];
        _offsets = new double[_segments];
        _pressures[0] = startPressure;
        _pressures[_segments] = endPressure;
        for (var k = 1; k < _segments; k++)
            _pressures[k] = pipe.HasProfile
                ? pipe.GetPointPressure(k)
                : startPressure + (endPressure - startPressure) * k / _segments;
        for (var k = 0; k < _segments; k++)
            _flows[k] = pipe.HasProfile ? pipe.GetSegmentMassFlowRate(k) : model.InletFlow.MassFlowRate;
    }

    /// <summary>Допуск по расходу, кг/с: при |G_k| не больше него используется секущая около нуля.</summary>
    /// <remarks>Задаётся узловым решателем из допусков текущего расчёта.</remarks>
    public double FlowRateAccuracy { get; set; }

    /// <summary>Начальный расход в начале трубы, кг/с.</summary>
    public double InletFlow => _flows[0];

    /// <summary>Начальный расход в конце трубы, кг/с.</summary>
    public double OutletFlow => _flows[^1];

    /// <inheritdoc/>
    public bool HasDecoupledEnds => false;

    /// <inheritdoc/>
    /// <remarks>Стационарная труба не имеет слоёв: шаг ничего не готовит.</remarks>
    public void BeginStep(double timeStep)
    {
    }

    /// <inheritdoc/>
    /// <remarks>S вычислений законов сегментов и прогонка O(S).</remarks>
    /// <exception cref="InvalidOperationException">
    /// Неконечная невязка или производная сегмента, нулевая производная по давлению в конце сегмента или нельзя
    /// найти поправку расхода (γ_S = 0).
    /// </exception>
    public PortLinearization Linearize(double inletPressure, double outletPressure)
    {
        _pressures[0] = inletPressure;
        _pressures[_segments] = outletPressure;
        double residual = 0, imbalance = 0;
        (_alpha[0], _beta[0], _gamma[0]) = (0, 1, 0);
        for (var k = 0; k < _segments; k++)
        {
            var (start, end, flow) = (_pressures[k], _pressures[k + 1], _flows[k]);
            var law = _pipe.SolveSegment(k, start, end, flow);
            if (!double.IsFinite(law.Factor) || !double.IsFinite(law.InletPressureDerivative) ||
                !double.IsFinite(law.OutletPressureDerivative) || !double.IsFinite(law.FlowRateDerivative))
                throw new InvalidOperationException($"У дуги {_arcId} неконечная невязка или производная.");
            if (law.OutletPressureDerivative == 0)
                throw new InvalidOperationException($"У дуги {_arcId} закон сегмента не зависит от давления в его конце.");

            var slope = law.FlowRateDerivative;
            if (Math.Abs(flow) <= FlowRateAccuracy)
            {
                // The same secant as the former segment arc between free nodes.
                var roundoff = Math.Max(double.Epsilon, Math.ScaleB(Math.Max(start, end), -53));
                slope = _pipe.GetSegmentZeroFlowSlope(k, start, end, Math.Max(Math.Abs(law.Factor), roundoff));
            }

            _offsets[k] = k == 0 ? 0 : _offsets[k - 1] + (_flows[k - 1] - flow);
            var b = law.OutletPressureDerivative;
            _alpha[k + 1] = -(law.Factor + law.InletPressureDerivative * _alpha[k] + slope * _offsets[k]) / b;
            _beta[k + 1] = -law.InletPressureDerivative * _beta[k] / b;
            _gamma[k + 1] = -(law.InletPressureDerivative * _gamma[k] + slope) / b;
            residual = Math.Max(residual, Math.Abs(law.Factor));
            if (k > 0)
                imbalance = Math.Max(imbalance, Math.Abs(_flows[k - 1] - flow));
        }

        var gamma = _gamma[_segments];
        var inverse = 1 / gamma;
        if (!double.IsFinite(inverse) || inverse == 0)
            throw new InvalidOperationException($"У дуги {_arcId} нельзя обратить производную по расходу.");

        var shift = -_alpha[_segments] * inverse;
        var byInlet = -_beta[_segments] * inverse;
        _last = new PortLinearization(_flows[0] + shift, _flows[^1] + _offsets[^1] + shift,
            byInlet, inverse, byInlet, inverse, residual, imbalance);
        return _last;
    }

    /// <inheritdoc/>
    /// <remarks>O(S): поправки внутренних точек по коэффициентам прогонки.</remarks>
    public void Correct(double inletPressureCorrection, double outletPressureCorrection)
    {
        var (a, b) = (inletPressureCorrection, outletPressureCorrection);
        var flowCorrection = (b - _alpha[_segments] - _beta[_segments] * a) / _gamma[_segments];
        for (var k = 1; k < _segments; k++)
        {
            _pressures[k] += _alpha[k] + _beta[k] * a + _gamma[k] * flowCorrection;
            if (!double.IsFinite(_pressures[k]))
                throw new InvalidOperationException(
                    $"Поправка дала недопустимое давление {_pressures[k]} Па в точке {k} дуги {_arcId}.");
        }
        for (var k = 1; k < _segments - 1; k++)
            _flows[k] += flowCorrection + _offsets[k];

        // End flows by the same expression as the nodal solver: ĝ + Y·δp.
        var l = _last;
        _flows[0] = l.InletFlow + l.InletByInlet * a + l.InletByOutlet * b;
        if (_segments > 1)
            _flows[^1] = l.OutletFlow + l.OutletByInlet * a + l.OutletByOutlet * b;
        _pressures[0] += a;
        _pressures[_segments] += b;
    }

    /// <summary>Наименьшее давление в точках текущего профиля, включая концы, Па. Затраты O(S).</summary>
    internal double LowestPressure() => _pressures.Min();

    /// <summary>
    /// Строит профиль трубы тупиковой ветви при нулевом расходе всех сегментов по давлению одного конца и возвращает
    /// давление другого.
    /// </summary>
    /// <param name="knownPressure">Давление известного конца, Па.</param>
    /// <param name="knownAtInlet">Известно давление начала трубы; иначе — конца.</param>
    /// <param name="options">Точность скалярного метода Ньютона (<see cref="DeadEnds.SolvePressure{TLaw}"/>).</param>
    /// <returns>Давление другого конца, Па.</returns>
    /// <remarks>
    /// Законы сегментов решаются по очереди от известного конца, O(S) вычислений закона на итерацию. Профиль
    /// пишется в трубу позже, как обычно, через <see cref="WriteProfile"/>.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Давление точки не найдено (см. <see cref="DeadEnds.SolvePressure{TLaw}"/>).</exception>
    public double SolveZeroFlow(double knownPressure, bool knownAtInlet, HydraulicOptions options)
    {
        Array.Clear(_flows);
        if (knownAtInlet)
        {
            _pressures[0] = knownPressure;
            for (var k = 0; k < _segments; k++)
                _pressures[k + 1] = DeadEnds.SolvePressure(new SegmentAtZeroFlow(_pipe, k), _pressures[k],
                    unknownIsOutlet: true, options, _arcId);
            return _pressures[_segments];
        }

        _pressures[_segments] = knownPressure;
        for (var k = _segments - 1; k >= 0; k--)
            _pressures[k] = DeadEnds.SolvePressure(new SegmentAtZeroFlow(_pipe, k), _pressures[k + 1],
                unknownIsOutlet: false, options, _arcId);
        return _pressures[0];
    }

    /// <summary>Закон сегмента трубы при нулевом расходе.</summary>
    private readonly record struct SegmentAtZeroFlow(ISegmentedArc Pipe, int Segment) : IZeroFlowLaw
    {
        public ArcParameters Solve(double startPressure, double endPressure) =>
            Pipe.SolveSegment(Segment, startPressure, endPressure, 0);
    }

    /// <inheritdoc/>
    /// <remarks>Записывает профиль, как <see cref="WriteProfile"/>.</remarks>
    public void CompleteStep() => WriteProfile();

    /// <summary>
    /// Записывает профиль в трубу через <see cref="ISegmentedArc.SetSteadyProfile"/> и состояния концов модели:
    /// давления крайних точек и расход первого сегмента на обоих концах.
    /// </summary>
    public void WriteProfile()
    {
        _pipe.SetSteadyProfile(_pressures.ToArray(), _flows.ToArray());
        // Ends share one flow: transport and diagnostics require equal end rates on an arc.
        _model.InletFlow = _model.InletFlow with { Pressure = _pressures[0], MassFlowRate = _flows[0] };
        _model.OutletFlow = _model.OutletFlow with { Pressure = _pressures[_segments], MassFlowRate = _flows[0] };
    }
}
