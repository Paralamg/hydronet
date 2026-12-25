namespace HydroNet.Projects.Description;

/// <summary>Условие на границе сети: заданы либо давление, либо расход.</summary>
/// <param name="Quantity">Заданная величина.</param>
/// <param name="Value">
/// Абсолютное давление, Па, или неотрицательная величина подачи либо отбора: кг/с или м³/с согласно
/// <paramref name="Quantity"/>.
/// </param>
/// <param name="Supply">Подаваемая нефть: обязательна у подачи, <see langword="null"/> у отбора.</param>
public sealed record BoundaryCondition(BoundaryQuantity Quantity, double Value, SupplyDescription? Supply = null);
