using System.Collections.ObjectModel;
using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;

namespace HydroNet.Fluids.Oil;

/// <summary>Неизменяемая смесь партий нефти с разреженным хранением массовых долей.</summary>
public sealed class OilMixture : IFluidMixture
{
    private const double SumTolerance = 1e-12;

    /// <summary>
    /// Создаёт смесь, суммируя массовые доли партий с одинаковыми <see cref="OilPassport.Id"/>.
    /// </summary>
    /// <param name="entries">Пары из паспорта партии и безразмерной массовой доли.</param>
    /// <exception cref="ArgumentException">
    /// Доля отрицательна или неконечна, паспорта одного идентификатора расходятся
    /// или сумма долей выходит за пределы 1 ± 10⁻¹².
    /// </exception>
    /// <remarks>
    /// Ожидаемое время построения линейно по числу входных пар.
    /// Дополнительная память пропорциональна числу различных идентификаторов.
    /// </remarks>
    public OilMixture(IEnumerable<(OilPassport Passport, double Weight)> entries)
    {
        Guard.IsNotNull(entries);

        var batches = new Dictionary<long, (OilPassport Passport, FractionSum Weight)>();
        foreach (var (passport, weight) in entries)
        {
            Guard.IsNotNull(passport);
            Guard.IsTrue(double.IsFinite(weight) && weight >= 0, nameof(entries),
                "Массовая доля должна быть конечной и неотрицательной.");

            if (batches.TryGetValue(passport.Id, out var batch))
                Guard.IsTrue(batch.Passport == passport, nameof(entries),
                    $"Для партии {passport.Id} переданы разные паспорта.");
            else
                batch = (passport, default);

            batch.Weight.Add(weight);
            batches[passport.Id] = batch;
        }

        var total = new FractionSum();
        var fractions = new Dictionary<long, double>();
        var passports = new Dictionary<long, OilPassport>();
        foreach (var (id, (passport, weight)) in batches)
        {
            if (weight.Value == 0)
                continue;

            total.Add(weight.Value);
            fractions.Add(id, weight.Value);
            passports.Add(id, passport);
        }

        Guard.IsTrue(total.Value >= 1 - SumTolerance && total.Value <= 1 + SumTolerance,
            nameof(entries), "Сумма массовых долей должна находиться в пределах 1 ± 10⁻¹².");

        Components = [.. fractions.Select(pair => (passports[pair.Key], pair.Value))];
        Fractions = new ReadOnlyDictionary<long, double>(fractions);
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<long, double> Fractions { get; }

    // The entries in the order of Fractions: enumerating the read-only dictionary allocates.
    internal (OilPassport Oil, double Weight)[] Components { get; }

    private struct FractionSum
    {
        private double _correction;

        public double Value { get; private set; }

        public void Add(double fraction)
        {
            // Суммирование Кэхэна сохраняет вклад мелких долей при большом числе слагаемых.
            var corrected = fraction - _correction;
            var next = Value + corrected;
            _correction = (next - Value) - corrected;
            Value = next;
        }
    }
}
