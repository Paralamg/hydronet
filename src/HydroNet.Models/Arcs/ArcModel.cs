using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;

namespace HydroNet.Models.Arcs;

/// <summary>Общая основа расчётных моделей дуг: идентификатор, состояния концов и тождественный перенос среды.</summary>
public abstract class ArcModel : IArcModel
{
    /// <summary>Наименьшее давление, при котором законы дуг берут свойства среды, Па.</summary>
    // Newton iterates may have non-positive pressures, where fluid properties are undefined. Between 0 and 1e4 Pa the
    // compressibility of oil is negligible, so the floor does not change a physical solution noticeably.
    protected const double MinPropertyPressure = 1e4;

    /// <summary>Создаёт дугу с заданным идентификатором.</summary>
    /// <param name="id">Идентификатор дуги.</param>
    protected ArcModel(long id) => Id = id;

    /// <inheritdoc/>
    public long Id { get; }

    /// <inheritdoc/>
    public Flow InletFlow { get; set => field = value.Copy(); }

    /// <inheritdoc/>
    public Flow OutletFlow { get; set => field = value.Copy(); }

    /// <inheritdoc/>
    public virtual bool PreservesFluid => true;

    /// <inheritdoc/>
    public virtual double GetOutletTemperature(double inletTemperature) => inletTemperature;

    /// <inheritdoc/>
    public virtual IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;

    /// <summary>
    /// Свойства среды входа при среднем абсолютном давлении двух точек, Па, но не ниже
    /// <see cref="MinPropertyPressure"/>.
    /// </summary>
    protected IFluidState StateAt(double inletPressure, double outletPressure) =>
        InletFlow.StateAt(Math.Max(MinPropertyPressure, inletPressure * 0.5 + outletPressure * 0.5));

    /// <summary>Свойства среды входа при среднем абсолютном давлении концов дуги.</summary>
    protected IFluidState MeanState => StateAt(InletFlow.Pressure, OutletFlow.Pressure);
}
