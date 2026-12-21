using HydroNet.Abstractions.Fluids;

namespace HydroNet.Abstractions.Transport;

/// <summary>Перенос через дугу от фактического входа к выходу с учётом направления массового расхода.</summary>
public interface ITransportSolver
{
    /// <summary>Возвращает температуру на выходе, К.</summary>
    /// <param name="inletTemperature">Температура на входе, К.</param>
    double GetOutletTemperature(double inletTemperature);

    /// <summary>Возвращает массовый состав на выходе.</summary>
    /// <param name="inletMixture">Массовый состав на входе.</param>
    IFluidMixture GetOutletMixture(IFluidMixture inletMixture);
}
