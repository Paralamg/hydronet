using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Models;

/// <summary>Стационарная модель работающего насоса по паспортной напорной характеристике.</summary>
/// <remarks>
/// Использует прямую характеристику Южанина H(Q) с пересчётом по частоте и обточке.
/// Модель принимает рабочую плотность равной приведённой плотности.
/// </remarks>
public sealed class PumpModel : IArcModel, IHydraulicSolver
{
    private const double Gravity = 9.81;
    private const double SecondsPerHour = 3600;

    private readonly double[] _headCharacteristic;
    private readonly double[]? _alternativeHeadCharacteristic;
    private readonly double _switchingFlowRate;
    private readonly double _speedFactor;
    private readonly double _headToPressure;

    /// <summary>Создаёт насос с постоянной относительной частотой вращения.</summary>
    /// <param name="id">Идентификатор дуги.</param>
    /// <param name="density">Плотность жидкости, кг/м³.</param>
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
    public PumpModel(long id, double density, IReadOnlyList<double> headCharacteristic,
        double relativeFrequency = 1.0, double impellerReduction = 0.0, double? switchingFlowRate = null,
        IReadOnlyList<double>? alternativeHeadCharacteristic = null)
    {
        Guard.IsTrue(double.IsFinite(density) && density > 0, nameof(density));
        Guard.IsTrue(double.IsFinite(relativeFrequency) && relativeFrequency > 0, nameof(relativeFrequency));
        Guard.IsTrue(impellerReduction >= 0 && impellerReduction < 1, nameof(impellerReduction));

        if (switchingFlowRate.HasValue != (alternativeHeadCharacteristic is not null))
            throw new ArgumentException("Порог расхода и альтернативную характеристику нужно задать вместе.");

        Id = id;
        _speedFactor = relativeFrequency * (1 - impellerReduction);
        _headCharacteristic = CopyCharacteristic(headCharacteristic, nameof(headCharacteristic));
        _switchingFlowRate = double.PositiveInfinity;
        if (alternativeHeadCharacteristic is not null && switchingFlowRate is double threshold)
        {
            Guard.IsTrue(double.IsFinite(threshold) && threshold >= 0, nameof(switchingFlowRate));
            // Сравниваем в рабочих координатах, чтобы деление на частоту не сместило точку переключения.
            _switchingFlowRate = threshold * _speedFactor;
            _alternativeHeadCharacteristic = CopyCharacteristic(alternativeHeadCharacteristic,
                nameof(alternativeHeadCharacteristic));
        }

        _headToPressure = density * Gravity * _speedFactor * _speedFactor;
    }

    /// <inheritdoc/>
    public long Id { get; }

    /// <inheritdoc/>
    public HydraulicFlow InletFlow { get; set; }

    /// <inheritdoc/>
    public HydraulicFlow OutletFlow { get; set; }

    /// <summary>Вычисляет невязку прибавки давления и её частные производные.</summary>
    /// <remarks>
    /// Положительный расход направлен от начала к концу дуги. На пороге переключения используются
    /// значение и производная альтернативного полинома. Вычисление пропорционально числу коэффициентов.
    /// </remarks>
    public ArcParameters SolveHydraulic()
    {
        var flowRate = InletFlow.StandardVolumetricFlowRate;
        var characteristic = _alternativeHeadCharacteristic is not null && flowRate >= _switchingFlowRate
            ? _alternativeHeadCharacteristic
            : _headCharacteristic;
        var (head, headDerivative) = EvaluatePolynomial(characteristic, flowRate / _speedFactor * SecondsPerHour);

        var pressureRise = _headToPressure * head;
        var flowDerivative = _headToPressure * headDerivative * SecondsPerHour / _speedFactor;
        var residual = InletFlow.Pressure - OutletFlow.Pressure + pressureRise;

        return new ArcParameters(residual, 1.0, -1.0, flowDerivative);
    }

    private static double[] CopyCharacteristic(IReadOnlyList<double> characteristic, string parameterName)
    {
        Guard.IsNotNull(characteristic, parameterName);
        var coefficients = characteristic.ToArray();
        Guard.IsTrue(coefficients.Length > 0 && coefficients.All(double.IsFinite), parameterName);
        return coefficients;
    }

    private static (double Head, double Derivative) EvaluatePolynomial(double[] coefficients, double flowRate)
    {
        var head = coefficients[^1];
        var derivative = 0.0;
        for (var index = coefficients.Length - 2; index >= 0; index--)
        {
            derivative = derivative * flowRate + head;
            head = head * flowRate + coefficients[index];
        }

        return (head, derivative);
    }
}
