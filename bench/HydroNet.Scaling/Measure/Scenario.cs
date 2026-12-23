using HydroNet.Abstractions.Waves;
using HydroNet.Scaling.Networks;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;

namespace HydroNet.Scaling.Measure;

/// <summary>Сценарий стенда: нефти, допуски МГГ, начальное заполнение и изменение частоты насосов.</summary>
public static class Scenario
{
    private const double Temperature = 285.15;
    private const double RampStart = 10;
    private const double RampEnd = 40;
    private const double FinalFrequency = 0.95;
    private const double BatchLengthKm = 50;

    /// <summary>Нефть ряда гидравлики: 860 кг/м³, 10 сСт.</summary>
    public static Oil HydraulicOil { get; } = new(1, 860, 10e-6);

    /// <summary>
    /// Два сорта рядов с партиями: 870 кг/м³ / 15 сСт (сорт поставщиков и первые 50 км) и 840 кг/м³ / 6 сСт.
    /// </summary>
    /// <remarks>
    /// Тяжёлый сорт первым: при лёгком сорте у поставщиков и в голове напор насосов в паскалях ниже, и стационар
    /// с партиями на Druzhba(1) не находится (поправка МГГ уводит давление в узле слияния ниток в ноль).
    /// </remarks>
    // Heavy oil first (ruling R6): with the light oil at the supplies the steady batch refinement on Druzhba(1)
    // drives the pressure of the string junction to zero.
    public static IReadOnlyList<Oil> BatchOils { get; } = [new(1, 870, 15e-6), new(2, 840, 6e-6)];

    /// <summary>Допуски МГГ стенда: 200 итераций, остальное по умолчанию.</summary>
    public static HydraulicOptions HydraulicOptions { get; } = new() { MaxIterations = 200 };

    /// <summary>Решает стационар сети с допусками <see cref="HydraulicOptions"/>.</summary>
    /// <param name="network">Построенная сеть.</param>
    /// <param name="solver">Решатель; новый, если не задан.</param>
    public static void SolveSteady(BuiltNetwork network, HydraulicSolver? solver = null) =>
        (solver ?? new HydraulicSolver()).Solve(network.Graph, HydraulicOptions);

    /// <summary>Параметры волнового расчёта точки ряда.</summary>
    /// <param name="network">Сеть, построенная с <see cref="BatchOils"/>, если <paramref name="batches"/>.</param>
    /// <param name="dx">Наибольшая длина ячейки, м.</param>
    /// <param name="batches">
    /// Перенос партий с заполнением по <see cref="BuiltNetwork.Pipes"/>: сорта <see cref="BatchOils"/> чередуются
    /// через каждые 50 км расстояния от головы сети. Без партий перенос отключён.
    /// </param>
    /// <param name="threads">Верхняя граница числа потоков.</param>
    public static WaveOptions WaveOptions(BuiltNetwork network, double dx, bool batches, int threads) => new()
    {
        MaxSegmentLength = dx,
        EnableBatchTracking = batches,
        InitialBatches = batches ? Fill(network) : new Dictionary<long, WaveFill>(),
        MaxDegreeOfParallelism = threads,
        Hydraulic = HydraulicOptions
    };

    /// <summary>Задаёт частоту насосов сценария на время <paramref name="time"/>, с.</summary>
    /// <param name="network">Сеть.</param>
    /// <param name="time">Модельное время начала шага, с.</param>
    /// <remarks>До 10 с частота 1, с 10 по 40 с линейно падает до 0,95, дальше 0,95. Вызывать перед каждым шагом.</remarks>
    public static void Apply(BuiltNetwork network, double time)
    {
        var frequency = time < RampStart ? 1
            : time <= RampEnd ? 1 - (1 - FinalFrequency) * (time - RampStart) / (RampEnd - RampStart)
            : FinalFrequency;
        foreach (var pump in network.ScenarioPumps)
            pump.RelativeFrequency = frequency;
    }

    /// <summary>Задаёт начальное приближение расхода стационара на обоих концах каждой дуги.</summary>
    /// <param name="network">Сеть.</param>
    /// <param name="massFlow">Расход, кг/с; вызывается один раз на дугу в порядке их добавления.</param>
    public static void SetInitialFlow(BuiltNetwork network, Func<double> massFlow)
    {
        foreach (var arc in network.Graph.Arcs)
        {
            var model = arc.Model!;
            var flow = massFlow();
            model.InletFlow = model.InletFlow with { MassFlowRate = flow };
            model.OutletFlow = model.OutletFlow with { MassFlowRate = flow };
        }
    }

    private static Dictionary<long, WaveFill> Fill(BuiltNetwork network)
    {
        var fluids = BatchOils.Select(oil => new WaveFluid(
            network.Properties.CreateMixture(new Dictionary<long, double> { [oil.Id] = 1 }), Temperature)).ToArray();
        var fills = new Dictionary<long, WaveFill>();
        foreach (var (id, (pipe, head)) in network.Pipes)
        {
            var lengthKm = pipe.Coordinates[^1] / 1000;
            var parts = new List<WaveFillPart>();
            var position = head;
            var end = head + lengthKm;
            while (position < end)
            {
                var index = (long)Math.Floor(position / BatchLengthKm + 1e-12);
                var boundary = Math.Min(end, (index + 1) * BatchLengthKm);
                var fraction = (boundary - position) / lengthKm;
                if (fraction > 1e-9)
                    parts.Add(new WaveFillPart(fluids[index % 2], fraction));
                position = boundary;
            }
            // Fractions must sum to one within 1e-12; the last part absorbs the rounding.
            var rest = 1 - parts.Take(parts.Count - 1).Sum(part => part.Amount);
            parts[^1] = parts[^1] with { Amount = rest };
            fills.Add(id, new WaveFill(WaveFillUnit.LengthFraction, parts));
        }
        return fills;
    }
}
