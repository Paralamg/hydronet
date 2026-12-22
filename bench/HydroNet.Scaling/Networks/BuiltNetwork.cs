using HydroNet.Fluids.Oil;
using HydroNet.Models.Arcs;
using HydroNet.Models.Pipes;
using HydroNet.Network;

namespace HydroNet.Scaling.Networks;

/// <summary>Размер построенной сети.</summary>
/// <param name="Nodes">Число узлов.</param>
/// <param name="Arcs">Число дуг.</param>
/// <param name="Pipes">Число труб.</param>
/// <param name="Stations">Число НПС.</param>
/// <param name="Pumps">Число насосов, включая резервные.</param>
/// <param name="ClosedValves">Число закрытых задвижек.</param>
/// <param name="Rings">Цикломатическое число подграфа открытых дуг: M_откр − N + C_откр.</param>
/// <param name="PipeLengthKm">Суммарная длина труб, км.</param>
public sealed record NetworkStats(int Nodes, int Arcs, int Pipes, int Stations, int Pumps,
    int ClosedValves, int Rings, double PipeLengthKm);

/// <summary>Построенная сеть с заполненным начальным состоянием, готовая к стационарному расчёту.</summary>
/// <param name="Graph">Граф сети.</param>
/// <param name="Properties">Модель свойств нефтей сети.</param>
/// <param name="Stats">Размер сети.</param>
/// <param name="ScenarioPumps">Насосы, частота которых меняется в сценарии.</param>
/// <param name="Pipes">Трубы по идентификатору дуги с расстоянием от головы сети, км.</param>
public sealed record BuiltNetwork(Graph Graph, OilPropertiesModel Properties, NetworkStats Stats,
    IReadOnlyList<PumpModel> ScenarioPumps,
    IReadOnlyDictionary<long, (PipeModel Pipe, double HeadDistanceKm)> Pipes);
