namespace HydroNet.Projects.Description;

/// <summary>Постоянное местное сопротивление, например фильтр.</summary>
/// <param name="Id">Номер больше нуля, уникальный среди труб и оборудования.</param>
/// <param name="From">Узел начала.</param>
/// <param name="To">Узел конца.</param>
/// <param name="Diameter">Диаметр проходного сечения, м.</param>
/// <param name="Resistance">Безразмерный коэффициент местного сопротивления.</param>
/// <param name="Name">Имя или <see langword="null"/>.</param>
public sealed record ResistanceDescription(long Id, long From, long To, double Diameter, double Resistance,
    string? Name = null) : EquipmentDescription(Id, From, To, Name);
