namespace HydroNet.Abstractions.Solvers;

/// <summary>Единица начального заполнения трубы.</summary>
public enum WaveFillUnit
{
    /// <summary>Доля длины трубы, безразмерная.</summary>
    LengthFraction,
    /// <summary>Масса, кг, до масштабирования к запасу трубы.</summary>
    Mass
}

/// <summary>Часть начального заполнения.</summary>
/// <param name="Fluid">Состав и температура, К.</param>
/// <param name="Amount">Положительное количество в единицах <see cref="WaveFill.Unit"/>.</param>
public sealed record WaveFillPart(WaveFluid Fluid, double Amount);

/// <summary>Начальное заполнение трубы от начала к концу дуги.</summary>
/// <param name="Unit">Единица количества для всех частей.</param>
/// <param name="Parts">Части в порядке координат. Сумма долей длины равна единице с допуском 1e-12.</param>
public sealed record WaveFill(WaveFillUnit Unit, IReadOnlyList<WaveFillPart> Parts);
