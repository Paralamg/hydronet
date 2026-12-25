using HydroNet.Projects.Description;

namespace HydroNet.Projects.Steady;

/// <summary>Стационарный режим в СИ. Объекты каждого списка упорядочены по номеру.</summary>
/// <param name="Regime">Имя режима.</param>
/// <param name="AtmosphericPressure">Атмосферное давление, Па. Все давления результата, кроме значений в точках данных, абсолютные.</param>
/// <param name="Nodes">Узлы описания.</param>
/// <param name="Pipes">Трубы.</param>
/// <param name="Equipment">Насосы, задвижки, клапаны и местные сопротивления.</param>
/// <param name="DataPoints">Расчётные значения в точках данных.</param>
/// <param name="Notes">Что в расчёте не учтено, и предупреждения проекта.</param>
public sealed record SteadyResult(
    string Regime,
    double AtmosphericPressure,
    IReadOnlyList<NodeState> Nodes,
    IReadOnlyList<PipeState> Pipes,
    IReadOnlyList<EquipmentState> Equipment,
    IReadOnlyList<DataPointValue> DataPoints,
    IReadOnlyList<string> Notes);

/// <summary>Состояние узла.</summary>
/// <param name="Id">Номер.</param>
/// <param name="Name">Имя или <see langword="null"/>.</param>
/// <param name="Pressure">Абсолютное давление, Па.</param>
/// <param name="Temperature">Температура после смешения, К.</param>
/// <param name="ExternalMassFlowRate">Внешний массовый расход, кг/с: подача в сеть положительна, отбор отрицателен.</param>
public sealed record NodeState(long Id, string? Name, double Pressure, double Temperature, double ExternalMassFlowRate);

/// <summary>Состояние трубы.</summary>
/// <param name="Id">Номер.</param>
/// <param name="Name">Имя или <see langword="null"/>.</param>
/// <param name="MassFlowRate">Массовый расход, кг/с, положительный от начала к концу.</param>
/// <param name="WorkingVolumeFlowRate">Объёмный расход при давлении и температуре в начале трубы, м³/с, с тем же знаком.</param>
/// <param name="InletPressure">Абсолютное давление в начале, Па.</param>
/// <param name="OutletPressure">Абсолютное давление в конце, Па.</param>
/// <param name="MinPressure">Наименьшее абсолютное давление в точках расчётной сетки и профиля, Па.</param>
/// <param name="MinPressurePosition">
/// Место наименьшего давления по шкале <see cref="ProfileDescription.Points"/>, м.
/// </param>
public sealed record PipeState(long Id, string? Name, double MassFlowRate, double WorkingVolumeFlowRate, double InletPressure,
    double OutletPressure, double MinPressure, double MinPressurePosition);

/// <summary>Состояние оборудования.</summary>
/// <param name="Id">Номер.</param>
/// <param name="Name">Имя или <see langword="null"/>.</param>
/// <param name="MassFlowRate">Массовый расход, кг/с, положительный от начала к концу.</param>
/// <param name="PressureChange">Давление в конце минус давление в начале, Па: у работающего насоса положительно.</param>
/// <param name="IsClosed">Насос остановлен, задвижка или обратный клапан закрыты.</param>
public sealed record EquipmentState(long Id, string? Name, double MassFlowRate, double PressureChange, bool IsClosed);

/// <summary>Расчётное значение в точке данных.</summary>
/// <param name="Id">Номер.</param>
/// <param name="Name">Имя или <see langword="null"/>.</param>
/// <param name="Quantity">Величина; от неё зависит, избыточное давление или абсолютное.</param>
/// <param name="Value">
/// Значение в СИ. Расход положителен от начала дуги к концу.
/// </param>
public sealed record DataPointValue(long Id, string? Name, DataPointQuantity Quantity, double Value);
