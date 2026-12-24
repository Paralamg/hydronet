using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Models.Laws;

namespace HydroNet.Models.Arcs;

/// <summary>Насос с паспортной напорной характеристикой, остановом и линейным изменением частоты.</summary>
/// <remarks>
/// Использует прямую характеристику Южанина H(Q) с пересчётом по частоте и обточке.
/// Рабочий объёмный расход вычисляется при среднем абсолютном давлении концов.
/// Около нулевого расхода характеристика сглажена с ошибкой не больше 0,01 Па, а при обратном расходе продолжена
/// симметрично относительно напора при нулевом расходе. Это условное продолжение для сходимости расчёта: оно не
/// описывает турбинный режим и не заменяет обратный клапан. Характеристика из одного постоянного напора не
/// определяет расход, и решатель отклоняет её.
/// <para>
/// Остановленный насос закрыт (<see cref="IsClosed"/>) и не пропускает нефть в обе стороны. Это упрощение: без обвода с
/// обратным клапаном поток при полном останове обрывается сразу. Ход частоты продвигает нестационарный решатель;
/// стационарный расчёт использует текущую частоту. Момент инерции не учитывается.
/// </para>
/// </remarks>
public sealed class PumpModel : ArcModel, IHydraulicSolver, IClosableArc, ITimeDependentArc
{
    // Below this speed the head is under 0.01 % of the nominal one, while the flow referred to the nominal speed grows
    // without bound and spoils the cubic terms of the characteristic.
    private const double MinFrequency = 0.01;

    // Inner steps such as 1/3 s do not sum up to the duration exactly.
    private const double RampTolerance = 1e-9;

    private readonly double[] _headCharacteristic;
    private readonly double[]? _alternativeHeadCharacteristic;
    private readonly double _impellerReduction;
    private readonly double _baseSwitchingFlowRate;
    private PumpControl _control;
    private PumpControl _saved;
    private double _switchingFlowRate;
    private double _speedFactor;

    /// <summary>Создаёт насос с постоянной относительной частотой вращения.</summary>
    /// <param name="id">Идентификатор дуги.</param>
    /// <param name="headCharacteristic">
    /// Коэффициенты полинома по возрастанию степени. Аргумент в м³/ч, напор в м.
    /// </param>
    /// <param name="relativeFrequency">
    /// Отношение текущей частоты вращения к номинальной, больше нуля; меньше 0,01 — насос остановлен.
    /// </param>
    /// <param name="impellerReduction">Доля уменьшения диаметра рабочего колеса в диапазоне [0, 1).</param>
    /// <param name="switchingFlowRate">
    /// Порог выбора альтернативной характеристики по расходу, приведённому к номинальным оборотам
    /// и исходному колесу, м³/с. Задаётся вместе с <paramref name="alternativeHeadCharacteristic"/>.
    /// </param>
    /// <param name="alternativeHeadCharacteristic">Коэффициенты альтернативного полинома в тех же единицах.</param>
    public PumpModel(long id, IReadOnlyList<double> headCharacteristic,
        double relativeFrequency = 1.0, double impellerReduction = 0.0, double? switchingFlowRate = null,
        IReadOnlyList<double>? alternativeHeadCharacteristic = null)
        : base(id)
    {
        Guard.IsTrue(double.IsFinite(relativeFrequency) && relativeFrequency > 0, nameof(relativeFrequency));
        Guard.IsTrue(impellerReduction >= 0 && impellerReduction < 1, nameof(impellerReduction));

        if (switchingFlowRate.HasValue != (alternativeHeadCharacteristic is not null))
            throw new ArgumentException("Порог расхода и альтернативную характеристику нужно задать вместе.");

        _impellerReduction = impellerReduction;
        _headCharacteristic = CopyCharacteristic(headCharacteristic, nameof(headCharacteristic));
        _baseSwitchingFlowRate = double.PositiveInfinity;
        if (alternativeHeadCharacteristic is not null && switchingFlowRate is double threshold)
        {
            Guard.IsTrue(double.IsFinite(threshold) && threshold >= 0, nameof(switchingFlowRate));
            _baseSwitchingFlowRate = threshold;
            _alternativeHeadCharacteristic = CopyCharacteristic(alternativeHeadCharacteristic,
                nameof(alternativeHeadCharacteristic));
        }

        RelativeFrequency = relativeFrequency;
    }

    /// <summary>
    /// Отношение текущей частоты вращения к номинальной, 0 — насос остановлен. Можно менять между расчётами:
    /// пересчитываются множитель скорости (с прежней обточкой) и порог переключения характеристики.
    /// </summary>
    /// <remarks>
    /// Присваивание прерывает незавершённый ход и запускает остановленный насос. Значение должно быть положительным;
    /// меньше 0,01 оно сохраняется как 0. Для останова служит <see cref="Stop"/>.
    /// </remarks>
    /// <exception cref="ArgumentException">Значение неконечно или неположительно. Прежнее управление сохраняется.</exception>
    public double RelativeFrequency
    {
        get => _control.Frequency;
        set
        {
            Guard.IsTrue(double.IsFinite(value) && value > 0, nameof(value));
            Control = new PumpControl(Effective(value));
        }
    }

    /// <summary>Показывает, что насос остановлен: <see cref="RelativeFrequency"/> равна нулю.</summary>
    /// <remarks>В начале пуска с нуля насос закрыт, пока частота меньше 0,01.</remarks>
    public bool IsClosed => _control.Frequency == 0;

    /// <summary>Показывает, что линейный ход частоты не закончен.</summary>
    public bool IsChanging => _control.IsChanging;

    /// <summary>Частота вместе с незавершённым ходом; для отката и обратных действий.</summary>
    internal PumpControl Control
    {
        get => _control;
        set
        {
            _control = value;
            _speedFactor = value.Frequency * (1 - _impellerReduction);
            // Сравниваем в рабочих координатах, чтобы деление на частоту не сместило точку переключения.
            _switchingFlowRate = _baseSwitchingFlowRate * _speedFactor;
        }
    }

    /// <summary>Линейно снижает частоту от текущей до нуля.</summary>
    /// <param name="duration">Неотрицательная длительность, с; 0 — остановить сразу.</param>
    /// <exception cref="ArgumentException">Длительность неконечна или отрицательна. Прежнее управление сохраняется.</exception>
    public void Stop(double duration) => BeginRamp(duration, 0);

    /// <summary>Линейно меняет частоту от текущей до заданной; запускает остановленный насос.</summary>
    /// <param name="duration">Неотрицательная длительность, с; 0 — сразу.</param>
    /// <param name="relativeFrequency">Конечное отношение частоты вращения к номинальной, не меньше 0,01.</param>
    /// <exception cref="ArgumentException">Недопустимая длительность или частота. Прежнее управление сохраняется.</exception>
    public void Start(double duration, double relativeFrequency = 1)
    {
        Guard.IsTrue(double.IsFinite(relativeFrequency) && relativeFrequency >= MinFrequency, nameof(relativeFrequency));
        BeginRamp(duration, relativeFrequency);
    }

    private void BeginRamp(double duration, double target)
    {
        Guard.IsTrue(double.IsFinite(duration) && duration >= 0, nameof(duration));
        Control = duration == 0
            ? new PumpControl(target)
            : new PumpControl(_control.Frequency, _control.Frequency, target, duration, 0, true);
    }

    void ITimeDependentArc.Advance(double timeStep)
    {
        if (!_control.IsChanging)
            return;
        var ramp = _control;
        var elapsed = ramp.Elapsed + timeStep;
        Control = elapsed >= ramp.Duration * (1 - RampTolerance)
            ? new PumpControl(ramp.Target)
            : ramp with
            {
                Elapsed = elapsed,
                Frequency = Effective(ramp.From + (ramp.Target - ramp.From) * (elapsed / ramp.Duration))
            };
    }

    void ITimeDependentArc.SaveTimeState() => _saved = _control;

    void ITimeDependentArc.RestoreTimeState() => Control = _saved;

    private static double Effective(double frequency) => frequency < MinFrequency ? 0 : frequency;

    /// <summary>Вычисляет невязку прибавки давления и её частные производные.</summary>
    /// <remarks>
    /// Положительный расход направлен от начала к концу дуги. На пороге переключения используются
    /// значение и производная альтернативного полинома. Вычисление пропорционально числу коэффициентов.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Насос остановлен (<see cref="IsClosed"/>): уравнения перепада давления у него нет.
    /// </exception>
    public ArcParameters SolveHydraulic()
    {
        if (IsClosed)
            throw new InvalidOperationException($"Насос {Id} остановлен: уравнения перепада давления нет.");

        var density = DensityAt(InletFlow.Pressure, OutletFlow.Pressure);
        return MassFlowLaws.Pump(InletFlow.Pressure - OutletFlow.Pressure, InletFlow.MassFlowRate, density,
            _speedFactor, Characteristic(InletFlow.MassFlowRate, density.Value));
    }

    // Сравниваем в кг/с. Обратное деление G на ρ может сдвинуть границу на один шаг double.
    private double[] Characteristic(double massFlowRate, double density) =>
        _alternativeHeadCharacteristic is not null && massFlowRate >= density * _switchingFlowRate
            ? _alternativeHeadCharacteristic
            : _headCharacteristic;

    private static double[] CopyCharacteristic(IReadOnlyList<double> characteristic, string parameterName)
    {
        Guard.IsNotNull(characteristic, parameterName);
        var coefficients = characteristic.ToArray();
        Guard.IsTrue(coefficients.Length > 0 && coefficients.All(double.IsFinite), parameterName);
        return coefficients;
    }
}
