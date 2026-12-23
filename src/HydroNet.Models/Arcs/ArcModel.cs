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
    public Flow InletFlow { get; set; }

    /// <inheritdoc/>
    public Flow OutletFlow { get; set; }

    /// <inheritdoc/>
    public virtual bool PreservesFluid => true;

    /// <inheritdoc/>
    public virtual double GetOutletTemperature(double inletTemperature) => inletTemperature;

    /// <inheritdoc/>
    public virtual IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;

    /// <summary>
    /// Свойства среды входа при среднем абсолютном давлении двух точек, Па, но не ниже
    /// <see cref="MinPropertyPressure"/>. Ниже этого давления свойства постоянны и их производные по давлению равны нулю.
    /// </summary>
    protected IFluidState StateAt(double inletPressure, double outletPressure)
    {
        var pressure = inletPressure * 0.5 + outletPressure * 0.5;
        return pressure < MinPropertyPressure
            ? new PressureIndependentState(InletFlow.StateAt(MinPropertyPressure))
            : InletFlow.StateAt(pressure);
    }

    /// <summary>Свойства среды входа при среднем абсолютном давлении концов дуги.</summary>
    protected IFluidState MeanState => StateAt(InletFlow.Pressure, OutletFlow.Pressure);

    /// <summary>Плотность <see cref="StateAt"/> без объекта состояния и без вычисления вязкости.</summary>
    /// <param name="inletPressure">Абсолютное давление первой точки, Па.</param>
    /// <param name="outletPressure">Абсолютное давление второй точки, Па.</param>
    protected FluidDensity DensityAt(double inletPressure, double outletPressure)
    {
        var pressure = inletPressure * 0.5 + outletPressure * 0.5;
        return pressure < MinPropertyPressure
            ? InletFlow.DensityAt(MinPropertyPressure) with { PressureDerivative = 0 }
            : InletFlow.DensityAt(pressure);
    }

    /// <summary>Плотность и вязкость <see cref="StateAt"/> без объекта состояния.</summary>
    /// <param name="inletPressure">Абсолютное давление первой точки, Па.</param>
    /// <param name="outletPressure">Абсолютное давление второй точки, Па.</param>
    protected FluidProperties PropertiesAt(double inletPressure, double outletPressure)
    {
        var pressure = inletPressure * 0.5 + outletPressure * 0.5;
        return pressure < MinPropertyPressure
            ? new FluidProperties(DensityAt(inletPressure, outletPressure),
                InletFlow.PropertiesAt(MinPropertyPressure).KinematicViscosity, 0)
            : InletFlow.PropertiesAt(pressure);
    }

    // Created only for iterates below the property floor. The derivatives must match the frozen properties: at a loss
    // comparable with the bulk modulus the leftover ones keep Newton from converging.
    private sealed class PressureIndependentState(IFluidState state) : IFluidState
    {
        public double Density => state.Density;
        public double DensityPressureDerivative => 0;
        public double KinematicViscosity => state.KinematicViscosity;
        public double KinematicViscosityPressureDerivative => 0;
        public double DynamicViscosity => state.DynamicViscosity;
        public double HeatCapacity => state.HeatCapacity;
        public double SpecificEnthalpy => state.SpecificEnthalpy;
        public double StandardDensity => state.StandardDensity;
    }
}
