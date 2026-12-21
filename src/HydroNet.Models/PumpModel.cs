using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Models;

/// <summary>Стационарная модель работающего насоса по паспортной напорной характеристике.</summary>
/// <remarks>
/// Использует прямую характеристику Южанина H(Q) с пересчётом по частоте и обточке.
/// Рабочий объёмный расход вычисляется при среднем абсолютном давлении концов.
/// </remarks>
public sealed class PumpModel : IArcModel, IHydraulicSolver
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
    {
        Guard.IsTrue(double.IsFinite(relativeFrequency) && relativeFrequency > 0, nameof(relativeFrequency));
        Guard.IsTrue(impellerReduction >= 0 && impellerReduction < 1, nameof(impellerReduction));

        if (switchingFlowRate.HasValue != (alternativeHeadCharacteristic is not null))
            throw new ArgumentException("Порог расхода и альтернативную характеристику нужно задать вместе.");

        Id = id;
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

    /// <inheritdoc/>
    public long Id { get; }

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

    /// <inheritdoc/>
    public Flow InletFlow { get; set => field = value.Copy(); }

    /// <inheritdoc/>
    public Flow OutletFlow { get; set => field = value.Copy(); }

    /// <inheritdoc/>
    public bool PreservesFluid => true;

    /// <inheritdoc/>
    public double GetOutletTemperature(double inletTemperature) => inletTemperature;

    /// <inheritdoc/>
    public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;

    private IFluidState MeanState => InletFlow.StateAt(InletFlow.Pressure * 0.5 + OutletFlow.Pressure * 0.5);

    /// <summary>Вычисляет невязку прибавки давления и её частные производные.</summary>
    /// <remarks>
    /// Положительный расход направлен от начала к концу дуги. На пороге переключения используются
    /// значение и производная альтернативного полинома. Вычисление пропорционально числу коэффициентов.
    /// </remarks>
    public ArcParameters SolveHydraulic()
    {
        var state = MeanState;
        // Сравниваем в кг/с. Обратное деление G на ρ может сдвинуть границу на один шаг double.
        var characteristic = _alternativeHeadCharacteristic is not null &&
                             InletFlow.MassFlowRate >= state.Density * _switchingFlowRate
            ? _alternativeHeadCharacteristic
            : _headCharacteristic;
        return MassFlowLaws.Pump(InletFlow.Pressure - OutletFlow.Pressure, InletFlow.MassFlowRate, state,
            _speedFactor, characteristic);
    }

    private static double[] CopyCharacteristic(IReadOnlyList<double> characteristic, string parameterName)
    {
        Guard.IsNotNull(characteristic, parameterName);
        var coefficients = characteristic.ToArray();
        Guard.IsTrue(coefficients.Length > 0 && coefficients.All(double.IsFinite), parameterName);
        return coefficients;
    }
}
