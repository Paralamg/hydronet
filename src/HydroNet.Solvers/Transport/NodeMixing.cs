using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Solvers.Initialization;
using HydroNet.Solvers.Numerics;

namespace HydroNet.Solvers.Transport;

/// <summary>Смешение положительных притоков по массовым долям и удельной энтальпии.</summary>
internal sealed class NodeMixing(IFluidPropertiesModel model)
{
    private const double FractionSumTolerance = 1e-12;
    private const double Roundoff = 32 * 2.220446049250313e-16;

    internal static IFluidMixture Normalize(IFluidPropertiesModel model, IFluidMixture mixture)
    {
        // До перехода к идентификаторам проверяем исходные паспорта, включая данные поставщика.
        model.Validate(mixture);
        var source = mixture.Fractions;
        var fractions = NormalizeFractions(source);
        return ReferenceEquals(fractions, source) ? mixture : model.CreateMixture(fractions);
    }

    internal static IReadOnlyDictionary<long, double> NormalizeFractions(IReadOnlyDictionary<long, double> fractions)
    {
        var sum = new CompensatedSum();
        foreach (var fraction in fractions.Values)
        {
            Guard.IsTrue(double.IsFinite(fraction) && fraction >= 0, nameof(fractions),
                "Массовые доли должны быть конечными и неотрицательными.");
            sum.Add(fraction);
        }

        var total = sum.Value;
        Guard.IsTrue(total >= 1 - FractionSumTolerance && total <= 1 + FractionSumTolerance,
            nameof(fractions), "Сумма массовых долей должна находиться в пределах 1 ± 10⁻¹².");
        return total == 1 ? fractions : fractions.ToDictionary(pair => pair.Key, pair => pair.Value / total);
    }

    /// <summary>
    /// Смешивает притоки в кг/с с нормированным составом и общей опорой энтальпии 293,15 К.
    /// Время линейно по числу долей на входах, память — по числу разных партий.
    /// </summary>
    public InitialFill Combine(IEnumerable<(double Mass, IFluidState State, IFluidMixture Mixture)> inputs)
    {
        var mass = new CompensatedSum();
        var energy = new CompensatedSum();
        var components = new Dictionary<long, CompensatedSum>();
        IFluidMixture? single = null;
        int count = 0;
        foreach (var (rate, state, mixture) in inputs)
        {
            Guard.IsTrue(double.IsFinite(rate) && rate > 0, nameof(inputs));
            model.Validate(mixture);
            mass.Add(rate);
            energy.Add(rate * state.SpecificEnthalpy);
            AddComponents(components, rate, mixture);
            single = mixture;
            count++;
        }

        Guard.IsTrue(count > 0 && double.IsFinite(mass.Value) && double.IsFinite(energy.Value), nameof(inputs));
        var blend = count == 1 ? single! : model.CreateMixture(NormalizeFractions(
            components.ToDictionary(pair => pair.Key, pair => pair.Value.Value / mass.Value)));
        var temperature = model.Temperature(blend, energy.Value / mass.Value);
        Guard.IsTrue(double.IsFinite(temperature) && temperature > 0, nameof(temperature));
        return new InitialFill(blend, temperature);
    }

    /// <summary>
    /// Проверяет потоки каждой партии в кг/с и энергии в Вт по восстановленной температуре.
    /// Массовый баланс до и после отсечения проверяет <see cref="FlowOrientation.Build"/>.
    /// </summary>
    public static void CheckBalance(long nodeId,
        IEnumerable<(double Mass, IFluidState State, IFluidMixture Mixture)> inputs,
        Flow node, double outflow, double tolerance)
    {
        var components = new Dictionary<long, CompensatedSum>();
        var energy = new CompensatedSum();
        var inflow = new CompensatedSum();
        var outlet = node.State;
        var outletH = outlet.SpecificEnthalpy;
        var maxH = Math.Max(1, Math.Abs(outletH));
        foreach (var (rate, state, mixture) in inputs)
        {
            inflow.Add(rate);
            AddComponents(components, rate, mixture);
            var enthalpy = state.SpecificEnthalpy;
            energy.Add(rate * enthalpy);
            maxH = Math.Max(maxH, Math.Abs(enthalpy));
        }

        double massScale = Math.Max(inflow.Value, outflow);
        if (!double.IsFinite(massScale))
            throw new InvalidOperationException($"Неконечный суммарный расход узла {nodeId}.");

        AddComponents(components, -outflow, node.Mixture!);
        foreach (var (id, residual) in components)
            if (!(Math.Abs(residual.Value) <= tolerance + Roundoff * massScale))
                throw new InvalidOperationException(
                    $"Невязка баланса партии {id} в узле {nodeId} равна {residual.Value:G17} кг/с.");

        energy.Add(-outflow * outletH);
        // Вблизи опорной температуры округление при восстановлении T даёт ошибку h порядка ε·T·c.
        double scale = Math.Max(maxH, node.Temperature * outlet.HeatCapacity);
        double energyTolerance = tolerance * maxH + Roundoff * massScale * scale;
        if (!double.IsFinite(energyTolerance) || !(Math.Abs(energy.Value) <= energyTolerance))
            throw new InvalidOperationException($"Невязка баланса энергии в узле {nodeId} равна {energy.Value:G17} Вт.");
    }

    private static void AddComponents(Dictionary<long, CompensatedSum> totals, double rate, IFluidMixture mixture)
    {
        foreach (var (id, fraction) in mixture.Fractions)
        {
            var total = totals.GetValueOrDefault(id);
            total.Add(rate * fraction);
            totals[id] = total;
        }
    }
}
