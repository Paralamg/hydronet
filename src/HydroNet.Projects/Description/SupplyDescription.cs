namespace HydroNet.Projects.Description;

/// <summary>Подаваемая в сеть нефть.</summary>
/// <param name="Oil">Имя нефти.</param>
/// <param name="Temperature">Температура подачи, К.</param>
public sealed record SupplyDescription(string Oil, double Temperature);
