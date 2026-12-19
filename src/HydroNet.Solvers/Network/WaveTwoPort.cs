using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Solvers.Network;

/// <summary>Волновая дуга <see cref="IWaveArc"/> как двухполюсник с развязанными концами.</summary>
/// <remarks>
/// Концы связаны с внутренними точками только характеристиками принятого слоя: на шаге
/// p_вх − C⁻₀ = R_вх·G_вх и C⁺_N − p_вых = R_вых·G_вых (<see cref="WaveClosures"/>). Поэтому
/// ĝ_вх = (p_вх − C⁻₀)/R_вх, ∂G_вх/∂p_вх = 1/R_вх, ĝ_вых = (C⁺_N − p_вых)/R_вых, ∂G_вых/∂p_вых = −1/R_вых, а
/// перекрёстные производные равны нулю. Это заменяет прежние дополнительные узлы A′, B′ с заданными давлениями
/// и линейные арки к ним: на волновую дугу в узловой системе нет ни узлов, ни элементов связи концов.
/// </remarks>
/// <param name="model">Модель дуги: её состояния концов — принятый слой концов.</param>
/// <param name="wave">Волновая модель той же дуги.</param>
internal sealed class WaveTwoPort(IArcModel model, IWaveArc wave) : ITwoPortArc
{
    private WaveClosures _closures;
    private PortLinearization _last;
    private double _inletPressure, _inletFlow, _outletPressure, _outletFlow;

    /// <summary>Волновая модель дуги.</summary>
    public IWaveArc Wave { get; } = wave;

    /// <inheritdoc/>
    public bool HasDecoupledEnds => true;

    /// <inheritdoc/>
    /// <remarks>Вызывает <see cref="IWaveArc.PrepareStep"/>: внутренние точки нового слоя считаются здесь, O(S).</remarks>
    public void BeginStep(double timeStep)
    {
        _closures = Wave.PrepareStep(timeStep);
        (_inletPressure, _inletFlow) = (model.InletFlow.Pressure, model.InletFlow.MassFlowRate);
        (_outletPressure, _outletFlow) = (model.OutletFlow.Pressure, model.OutletFlow.MassFlowRate);
    }

    /// <inheritdoc/>
    /// <remarks>Невязка — наибольшая из невязок замыканий концов при текущих расходах, Па. O(1).</remarks>
    public PortLinearization Linearize(double inletPressure, double outletPressure)
    {
        var c = _closures;
        (_inletPressure, _outletPressure) = (inletPressure, outletPressure);
        var residual = Math.Max(
            Math.Abs(inletPressure - c.InletInvariant - c.InletResistance * _inletFlow),
            Math.Abs(c.OutletInvariant - outletPressure - c.OutletResistance * _outletFlow));
        _last = new PortLinearization(
            (inletPressure - c.InletInvariant) / c.InletResistance,
            (c.OutletInvariant - outletPressure) / c.OutletResistance,
            1 / c.InletResistance, 0, 0, -1 / c.OutletResistance, residual);
        return _last;
    }

    /// <inheritdoc/>
    public void Correct(double inletPressureCorrection, double outletPressureCorrection)
    {
        var l = _last;
        _inletPressure += inletPressureCorrection;
        _outletPressure += outletPressureCorrection;
        // The same expression as the nodal solver uses, so that both see bitwise equal end flows.
        _inletFlow = l.InletFlow + l.InletByInlet * inletPressureCorrection + l.InletByOutlet * outletPressureCorrection;
        _outletFlow = l.OutletFlow + l.OutletByInlet * inletPressureCorrection + l.OutletByOutlet * outletPressureCorrection;
    }

    /// <inheritdoc/>
    /// <remarks>Вызывает <see cref="IWaveArc.CompleteStep"/> с последними значениями концов.</remarks>
    public void CompleteStep() => Wave.CompleteStep(_inletPressure, _inletFlow, _outletPressure, _outletFlow);
}
