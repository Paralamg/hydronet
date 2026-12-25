namespace HydroNet.Projects.Description;

/// <summary>Постоянное местное сопротивление, например фильтр.</summary>
/// <param name="Name">Имя, уникальное среди труб и оборудования.</param>
/// <param name="From">Узел начала.</param>
/// <param name="To">Узел конца.</param>
/// <param name="Diameter">Диаметр проходного сечения, м.</param>
/// <param name="Resistance">Безразмерный коэффициент местного сопротивления.</param>
public sealed record ResistanceDescription(string Name, string From, string To, double Diameter, double Resistance)
    : EquipmentDescription(Name, From, To);
