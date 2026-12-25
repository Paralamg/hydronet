namespace HydroNet.Projects.Description;

/// <summary>Насос, подающий от начала к концу.</summary>
/// <param name="Id">Номер больше нуля, уникальный среди труб и оборудования.</param>
/// <param name="From">Узел всасывания.</param>
/// <param name="To">Узел нагнетания.</param>
/// <param name="Head">
/// Коэффициенты напорной характеристики H(Q) по возрастанию степени; Q в м³/с, H в м.
/// Хотя бы один коэффициент при ненулевой степени должен отличаться от нуля.
/// </param>
/// <param name="ImpellerReduction">Обточка: доля уменьшения диаметра рабочего колеса в диапазоне [0, 1).</param>
/// <param name="Name">Имя или <see langword="null"/>.</param>
public sealed record PumpDescription(long Id, long From, long To, IReadOnlyList<double> Head,
    double ImpellerReduction = 0, string? Name = null) : EquipmentDescription(Id, From, To, Name);
