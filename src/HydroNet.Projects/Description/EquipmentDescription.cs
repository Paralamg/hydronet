namespace HydroNet.Projects.Description;

/// <summary>Оборудование между двумя узлами.</summary>
/// <param name="Name">Имя, уникальное среди труб и оборудования.</param>
/// <param name="From">Узел начала. Расход от начала к концу положителен.</param>
/// <param name="To">Узел конца.</param>
public abstract record EquipmentDescription(string Name, string From, string To);
