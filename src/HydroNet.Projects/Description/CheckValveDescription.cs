namespace HydroNet.Projects.Description;

/// <summary>Обратный клапан, пропускающий нефть только от начала к концу. Положение определяет расчёт.</summary>
/// <param name="Id">Номер больше нуля, уникальный среди труб и оборудования.</param>
/// <param name="From">Узел начала.</param>
/// <param name="To">Узел конца.</param>
/// <param name="Diameter">Диаметр проходного сечения, м.</param>
/// <param name="Resistance">Безразмерный коэффициент местного сопротивления открытого клапана.</param>
/// <param name="Name">Имя или <see langword="null"/>.</param>
public sealed record CheckValveDescription(long Id, long From, long To, double Diameter, double Resistance,
    string? Name = null) : EquipmentDescription(Id, From, To, Name);
