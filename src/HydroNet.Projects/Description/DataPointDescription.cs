namespace HydroNet.Projects.Description;

/// <summary>Точка данных: величина, которую измеряют на трубопроводе.</summary>
/// <param name="Id">Номер больше нуля, уникальный среди точек данных.</param>
/// <param name="Location">Место: узел для давления и свойств нефти, дуга для расхода и положения оборудования.</param>
/// <param name="Quantity">Величина.</param>
/// <param name="Error">
/// Погрешность больше нуля: в единицах СИ величины или, если <paramref name="IsErrorRelative"/>, доля показания.
/// У положения оборудования погрешности нет: значение равно нулю.
/// </param>
/// <param name="IsErrorRelative">Показывает, что погрешность задана долей показания.</param>
/// <param name="Name">Имя, например тег SCADA, или <see langword="null"/>.</param>
/// <param name="MaxGap">
/// Допустимое молчание в архиве измерений, с. <see langword="null"/> — <see cref="PipelineDescription.DefaultMaxGap"/>,
/// а для положения оборудования — без ограничения.
/// </param>
/// <param name="Min">Наименьшее возможное значение в СИ или <see langword="null"/> — по виду величины.</param>
/// <param name="Max">Наибольшее возможное значение в СИ или <see langword="null"/> — по виду величины.</param>
public sealed record DataPointDescription(long Id, DataPointLocation Location, DataPointQuantity Quantity, double Error,
    bool IsErrorRelative, string? Name = null, double? MaxGap = null, double? Min = null, double? Max = null);
