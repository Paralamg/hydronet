namespace HydroNet.Projects.Description;

/// <summary>Задвижка.</summary>
/// <param name="Id">Номер больше нуля, уникальный среди труб и оборудования.</param>
/// <param name="From">Узел начала.</param>
/// <param name="To">Узел конца.</param>
/// <param name="Diameter">Диаметр проходного сечения, м.</param>
/// <param name="OpenResistance">Безразмерный коэффициент местного сопротивления полностью открытой задвижки.</param>
/// <param name="Name">Имя или <see langword="null"/>.</param>
public sealed record ValveDescription(long Id, long From, long To, double Diameter,
    double OpenResistance = 0.05, string? Name = null) : EquipmentDescription(Id, From, To, Name);
