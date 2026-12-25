namespace HydroNet.Projects.Description;

/// <summary>Точка данных: величина, которую измеряют на трубопроводе.</summary>
/// <param name="Id">Номер больше нуля, уникальный среди точек данных.</param>
/// <param name="Location">Место: узел для давления и свойств нефти, дуга для расхода.</param>
/// <param name="Quantity">Величина.</param>
/// <param name="Error">
/// Погрешность больше нуля: в единицах СИ величины или, если <paramref name="IsErrorRelative"/>, доля показания.
/// </param>
/// <param name="IsErrorRelative">Показывает, что погрешность задана долей показания.</param>
/// <param name="Name">Имя, например тег SCADA, или <see langword="null"/>.</param>
public sealed record DataPointDescription(long Id, DataPointLocation Location, DataPointQuantity Quantity, double Error,
    bool IsErrorRelative, string? Name = null);
