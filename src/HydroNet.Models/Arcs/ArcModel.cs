using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;

namespace HydroNet.Models.Arcs;

/// <summary>Общая основа расчётных моделей дуг: идентификатор, состояния концов и тождественный перенос среды.</summary>
public abstract class ArcModel : IArcModel
{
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

    /// <summary>Свойства среды входа при среднем абсолютном давлении двух точек, Па.</summary>
    protected IFluidState StateAt(double inletPressure, double outletPressure) =>
        InletFlow.StateAt(inletPressure * 0.5 + outletPressure * 0.5);

    /// <summary>Свойства среды входа при среднем абсолютном давлении концов дуги.</summary>
    protected IFluidState MeanState => StateAt(InletFlow.Pressure, OutletFlow.Pressure);
}
