using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Models.Laws;

namespace HydroNet.Models.Arcs;

/// <summary>Стационарная модель работающего насоса по паспортной напорной характеристике.</summary>
/// <remarks>
/// Использует прямую характеристику Южанина H(Q) с пересчётом по частоте и обточке.
/// Рабочий объёмный расход вычисляется при среднем абсолютном давлении концов.
/// </remarks>
public sealed class PumpModel : ArcModel, IHydraulicSolver, IZeroFlowLinearization
{
    private readonly double[] _headCharacteristic;
    private readonly double[]? _alternativeHeadCharacteristic;
    private readonly double _impellerReduction;
    private readonly double _baseSwitchingFlowRate;
    private double _relativeFrequency;
    private double _switchingFlowRate;
    private double _speedFactor;

    /// <summary>Создаёт насос с постоянной относительной частотой вращения.</summary>
    /// <param name="id">Идентификатор дуги.</param>
    /// <param name="headCharacteristic">
    /// Коэффициенты полинома по возрастанию степени. Аргумент в м³/ч, напор в м.
    /// </param>
    /// <param name="relativeFrequency">Отношение текущей частоты вращения к номинальной.</param>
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
    /// Положительное отношение текущей частоты вращения к номинальной. Можно менять между расчётами:
    /// пересчитываются множитель скорости (с прежней обточкой) и порог переключения характеристики.
    /// </summary>
    public double RelativeFrequency
    {
        get => _relativeFrequency;
        set
        {
            Guard.IsTrue(double.IsFinite(value) && value > 0, nameof(value));
            _relativeFrequency = value;
            _speedFactor = value * (1 - _impellerReduction);
            // Сравниваем в рабочих координатах, чтобы деление на частоту не сместило точку переключения.
            _switchingFlowRate = _baseSwitchingFlowRate * _speedFactor;
        }
    }

    // Secant of the pump law from zero flow to the flow q at which the highest term of the head polynomial changes
    // the pressure rise by pressureScale; for a quadratic characteristic |a2| q^2 rho g s^2 = pressureScale.
    double IZeroFlowLinearization.GetZeroFlowSlope(double pressureScale)
    {
        const double secondsPerHour = 3600;
        const double gravity = 9.81;
        var density = MeanState.Density;
        var characteristic = Characteristic(0, density);
        var degree = characteristic.Length > 2 && characteristic[2] != 0 ? 2 : characteristic.Length - 1;
        while (degree > 0 && characteristic[degree] == 0)
            degree--;

        if (degree > 0)
        {
            var head = pressureScale / (density * gravity * _speedFactor * _speedFactor);
            var flow = Math.Pow(head / Math.Abs(characteristic[degree]), 1.0 / degree);
            // (H(q) - H(0)) / q without the constant term, so that a small q loses no digits.
            var difference = characteristic[^1];
            for (var index = characteristic.Length - 2; index > 0; index--)
                difference = difference * flow + characteristic[index];

            var slope = gravity * _speedFactor * secondsPerHour * difference;
            if (double.IsFinite(slope) && slope != 0)
                return slope;
        }

        // A constant head has no slope of its own: take pressureScale over a flow of 1 m3/h.
        return -pressureScale * secondsPerHour / density;
    }

    /// <summary>Вычисляет невязку прибавки давления и её частные производные.</summary>
    /// <remarks>
    /// Положительный расход направлен от начала к концу дуги. На пороге переключения используются
    /// значение и производная альтернативного полинома. Вычисление пропорционально числу коэффициентов.
    /// </remarks>
    public ArcParameters SolveHydraulic()
    {
        var state = MeanState;
        return MassFlowLaws.Pump(InletFlow.Pressure - OutletFlow.Pressure, InletFlow.MassFlowRate, state,
            _speedFactor, Characteristic(InletFlow.MassFlowRate, state.Density));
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
