using System.Globalization;
using HydroNet.Scaling.Networks;
using HydroNet.Solvers.Hydraulic;

namespace HydroNet.Scaling.Measure;

/// <summary>Итог холодных стартов с одного начального расхода.</summary>
/// <param name="Start">Начальный расход всех дуг, кг/с, или random — свой на каждую дугу в пределах ±3000 кг/с.</param>
/// <param name="Failures">Число сетей, стационар которых не найден.</param>
/// <param name="MeanIterations">Среднее число итераций МГГ найденных стационаров.</param>
/// <param name="MaxIterations">Наибольшее число итераций МГГ найденных стационаров.</param>
public sealed record StartResult(string Start, int Failures, double MeanIterations, long MaxIterations);

/// <summary>Сходимость стационара синтетической сети из разных начальных расходов.</summary>
public static class ColdStarts
{
    private const double SegmentLength = 2000;
    private static readonly double[] UniformFlows = [0, 1, 0.001, -300, 5000];

    /// <summary>Решает стационар сетей с зёрнами 1…<paramref name="seeds"/> из шести начальных расходов.</summary>
    /// <param name="scale">Масштаб синтетической сети.</param>
    /// <param name="seeds">Число зёрен.</param>
    public static IEnumerable<StartResult> Run(int scale, int seeds)
    {
        foreach (var flow in UniformFlows)
            yield return Solve(flow.ToString(CultureInfo.InvariantCulture), scale, seeds, _ => () => flow);

        yield return Solve("random", scale, seeds, seed =>
        {
            var random = new Random(1000 + seed);
            return () => 6000 * random.NextDouble() - 3000;
        });
    }

    private static StartResult Solve(string start, int scale, int seeds, Func<int, Func<double>> massFlow)
    {
        var iterations = new List<long>();
        for (var seed = 1; seed <= seeds; seed++)
        {
            var network = Synthetic.Build(scale, seed, SegmentLength, [Scenario.HydraulicOil]);
            Scenario.SetInitialFlow(network, massFlow(seed));
            var solver = new HydraulicSolver();
            solver.Diagnostics.Enabled = true;
            try
            {
                Scenario.SolveSteady(network, solver);
                iterations.Add(solver.Diagnostics.Iterations);
            }
            catch (InvalidOperationException)
            {
                // Counted as a failure below.
            }
        }

        return new StartResult(start, seeds - iterations.Count, iterations.DefaultIfEmpty().Average(),
            iterations.DefaultIfEmpty().Max());
    }
}
