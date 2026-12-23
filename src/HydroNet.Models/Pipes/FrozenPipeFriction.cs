using System.Runtime.CompilerServices;
using HydroNet.Abstractions.Fluids;
using HydroNet.Models.Laws;

namespace HydroNet.Models.Pipes;

/// <summary>
/// Закон трения сегмента трубы с замороженными свойствами среды при нулевом перепаде давления: невязка и её
/// производная по расходу те же, что у <see cref="MassFlowLaws.Pipe"/>, побитово.
/// </summary>
/// <remarks>
/// Плотность, вязкость, площадь, масштаб потерь, гидростатика и величины шероховатости вычисляются один раз в
/// конструкторе; <see cref="At"/> не обращается к модели среды и не вызывает степенную функцию. Значения зависят
/// только от геометрии сегмента и замороженного состояния, поэтому пересчитываются лишь вместе с сеткой.
/// </remarks>
internal readonly struct FrozenPipeFriction
{
    private readonly double _density;
    private readonly double _viscosity;
    private readonly double _diameter;
    private readonly double _area;
    private readonly double _scale;
    private readonly double _hydrostatic;
    private readonly PipeHydraulicResistance.Prepared _resistance;

    /// <summary>Сегмент длиной <paramref name="length"/>, м, с перепадом высоты <paramref name="dz"/>, м.</summary>
    /// <param name="oil">Замороженные свойства среды сегмента.</param>
    /// <param name="d">Внутренний диаметр, м.</param>
    /// <param name="length">Длина сегмента, м.</param>
    /// <param name="roughness">Эквивалентная шероховатость, м.</param>
    /// <param name="dz">Перепад высоты от начала к концу, м.</param>
    /// <param name="multiplier">Множитель сопротивления.</param>
    public FrozenPipeFriction(in FluidProperties oil, double d, double length, double roughness, double dz,
        double multiplier)
    {
        _density = oil.Density.Value;
        _viscosity = oil.KinematicViscosity;
        _diameter = d;
        _area = MassFlowLaws.PipeArea(d);
        _scale = MassFlowLaws.PipeScale(d, length, multiplier);
        _hydrostatic = MassFlowLaws.Hydrostatic(_density, dz);
        _resistance = PipeHydraulicResistance.Prepare(roughness / d);
    }

    /// <summary>Невязка закона при нулевом перепаде, Па, и её производная по расходу, Па·с/кг, при расходе g, кг/с.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public (double Residual, double FlowDerivative) At(double g)
    {
        var (velocity, reynolds) = MassFlowLaws.PipeKinematics(g, _density, _viscosity, _diameter, _area);
        if (reynolds < 1)
        {
            var slope = MassFlowLaws.LaminarSlope(_scale, _viscosity, _diameter, _area);
            return (0 - _hydrostatic - slope * g, -slope);
        }

        var (lambda, derivative) = PipeHydraulicResistance.Evaluate(reynolds, _resistance);
        var (residual, _, _, flowDerivative) = MassFlowLaws.PipeFriction(0, velocity, reynolds, lambda, derivative,
            _density, _area, _scale, _hydrostatic);
        return (residual, flowDerivative);
    }
}
