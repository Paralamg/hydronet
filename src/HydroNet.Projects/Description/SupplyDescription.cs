namespace HydroNet.Projects.Description;

/// <summary>Подаваемая в сеть нефть.</summary>
/// <param name="Oil">Номер нефти.</param>
/// <param name="Temperature">Температура подачи, К.</param>
public sealed record SupplyDescription(long Oil, double Temperature);
