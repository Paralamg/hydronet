namespace HydroNet.Projects.Description;

/// <summary>Датчик.</summary>
/// <param name="Tag">Тег, уникальный среди датчиков.</param>
/// <param name="Location">Место установки.</param>
/// <param name="Quantity">Измеряемая величина.</param>
/// <param name="Unit">Единица, в которой записан архив датчика, например <c>МПа</c>.</param>
/// <param name="Error">
/// Погрешность больше нуля: в единицах СИ величины или, если <paramref name="IsErrorRelative"/>, доля показания.
/// </param>
/// <param name="IsErrorRelative">Показывает, что погрешность задана долей показания.</param>
/// <param name="File">Имя файла с архивом датчика или <see langword="null"/>.</param>
public sealed record SensorDescription(
    string Tag,
    SensorLocation Location,
    SensorQuantity Quantity,
    string Unit,
    double Error,
    bool IsErrorRelative,
    string? File = null);
