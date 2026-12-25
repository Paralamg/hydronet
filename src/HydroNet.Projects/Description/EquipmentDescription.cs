namespace HydroNet.Projects.Description;

/// <summary>Оборудование между двумя узлами.</summary>
/// <param name="Id">Номер больше нуля, уникальный среди труб и оборудования.</param>
/// <param name="From">Узел начала. Расход от начала к концу положителен.</param>
/// <param name="To">Узел конца.</param>
/// <param name="Name">Имя или <see langword="null"/>.</param>
public abstract record EquipmentDescription(long Id, long From, long To, string? Name);
