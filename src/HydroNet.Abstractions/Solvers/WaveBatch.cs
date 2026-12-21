using HydroNet.Abstractions.Fluids;

namespace HydroNet.Abstractions.Solvers;

/// <summary>Состав и температура нефти в волновой трубе.</summary>
/// <param name="Mixture">Неизменяемый массовый состав по <see cref="IFluidMixture.Fractions"/>.</param>
/// <param name="Temperature">Абсолютная температура, К.</param>
public sealed record WaveFluid(IFluidMixture Mixture, double Temperature);

/// <summary>Партия нефти с однородным составом и температурой.</summary>
/// <param name="Fluid">Свойства нефти по <see cref="WaveFluid"/>.</param>
/// <param name="Mass">Масса партии, кг.</param>
public sealed record WaveBatch(WaveFluid Fluid, double Mass);

/// <summary>Включительные абсолютные допуски слияния соседних партий.</summary>
/// <param name="Fraction">Максимальная разность безразмерных массовых долей каждого компонента.</param>
/// <param name="Temperature">Максимальная разность температур, К.</param>
public sealed record BatchTolerance(double Fraction = 1e-6, double Temperature = 1e-3);
