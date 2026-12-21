using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Pipes;
using HydroNet.Abstractions.Waves;

namespace HydroNet.Solvers.Network;

/// <summary>Волновая дуга <see cref="IWaveArc"/> как двухполюсник с линейным законом концов.</summary>
/// <remarks>
/// На внутреннем шаге расходы концов — линейные функции давлений концов (<see cref="WaveEnds"/>): у трубы с
/// ячейками метода характеристик концы развязаны, у короткой трубы из одного сегмента Прейсмана связаны. Закон
/// точный, поэтому прогноз и производные не зависят от точки линеаризации. На волновую дугу в узловой системе нет
/// ни дополнительных узлов, ни элементов связи концов.
/// </remarks>
/// <param name="model">Модель дуги: её состояния концов — принятый слой концов.</param>
/// <param name="wave">Волновая модель той же дуги.</param>
internal sealed class WaveTwoPort(IArcModel model, IWaveArc wave) : ITwoPortArc
{
    private WaveEnds _ends;
    private PortLinearization _last;
    private double _inletPressure, _inletFlow, _outletPressure, _outletFlow;

    /// <summary>Волновая модель дуги.</summary>
    public IWaveArc Wave { get; } = wave;

    /// <inheritdoc/>
    public bool HasDecoupledEnds => Wave.HasDecoupledEnds;

    /// <inheritdoc/>
    /// <remarks>
    /// Вызывает <see cref="IWaveArc.PrepareStep"/>: внутренние точки нового слоя считаются здесь, O(S). Шаг задан
    /// при построении трубы и должен совпадать с <paramref name="timeStep"/>.
    /// </remarks>
    public void BeginStep(double timeStep) => SetPreparedEnds(Wave.PrepareStep());

    /// <summary>Принимает закон концов и начальное приближение расходов и давлений принятого слоя.</summary>
    internal void SetPreparedEnds(WaveEnds ends)
    {
        _ends = ends;
        (_inletPressure, _inletFlow) = (model.InletFlow.Pressure, model.InletFlow.MassFlowRate);
        (_outletPressure, _outletFlow) = (model.OutletFlow.Pressure, model.OutletFlow.MassFlowRate);
    }

    /// <inheritdoc/>
    /// <remarks>Невязка — расхождение текущих расходов концов с законом, приведённое к давлению своего конца.</remarks>
    public PortLinearization Linearize(double inletPressure, double outletPressure)
    {
        var e = _ends;
        (_inletPressure, _outletPressure) = (inletPressure, outletPressure);
        var inlet = e.InletFlow + e.InletByInlet * inletPressure + e.InletByOutlet * outletPressure;
        var outlet = e.OutletFlow + e.OutletByInlet * inletPressure + e.OutletByOutlet * outletPressure;
        var residual = Math.Max(Math.Abs((_inletFlow - inlet) / e.InletByInlet),
            Math.Abs((_outletFlow - outlet) / e.OutletByOutlet));
        _last = new PortLinearization(inlet, outlet, e.InletByInlet, e.InletByOutlet, e.OutletByInlet,
            e.OutletByOutlet, residual);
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
