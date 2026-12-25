namespace HydroNet.Projects.Description;

/// <summary>Обратный клапан, пропускающий нефть только от начала к концу. Положение определяет расчёт.</summary>
/// <param name="Name">Имя, уникальное среди труб и оборудования.</param>
/// <param name="From">Узел начала.</param>
/// <param name="To">Узел конца.</param>
/// <param name="Diameter">Диаметр проходного сечения, м.</param>
/// <param name="Resistance">Безразмерный коэффициент местного сопротивления открытого клапана.</param>
public sealed record CheckValveDescription(string Name, string From, string To, double Diameter, double Resistance)
    : EquipmentDescription(Name, From, To);
