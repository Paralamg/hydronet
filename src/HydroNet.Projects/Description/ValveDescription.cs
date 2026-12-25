namespace HydroNet.Projects.Description;

/// <summary>Задвижка.</summary>
/// <param name="Name">Имя, уникальное среди труб и оборудования.</param>
/// <param name="From">Узел начала.</param>
/// <param name="To">Узел конца.</param>
/// <param name="Diameter">Диаметр проходного сечения, м.</param>
/// <param name="OpenResistance">Безразмерный коэффициент местного сопротивления полностью открытой задвижки.</param>
public sealed record ValveDescription(string Name, string From, string To, double Diameter,
    double OpenResistance = 0.05) : EquipmentDescription(Name, From, To);
