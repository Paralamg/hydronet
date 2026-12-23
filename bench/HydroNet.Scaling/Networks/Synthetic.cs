using CommunityToolkit.Diagnostics;

namespace HydroNet.Scaling.Networks;

/// <summary>Генератор выдуманной разветвлённой сети с кольцами, размер которой растёт пропорционально масштабу.</summary>
/// <remarks>
/// Масштаб задаёт число одинаковых по составу регионов. Регион — три головные станции, от каждой дерево магистралей с
/// отводами глубины до трёх; первый участок каждого дерева двухниточный. Деревья соединены двумя перемычками, в узле
/// переработки среднего дерева ещё одна перемычка замыкает региональное кольцо. Соседние регионы соединены
/// перемычкой, а при трёх и более регионах последний соединён с первым. Перемычки подключены к приёмам станций с
/// равным расчётным давлением и несут малый расход.
/// </remarks>
public static class Synthetic
{
    private const int HeadDiameterMm = 1220;
    private const string HeadPoint = "H";
    private const int LinkDiameterMm = 720;
    private const double LinkLengthKm = 150;
    private const double HeightJitter = 20;
    private const double MinAmplitude = 35;
    private const double MaxAmplitude = 55;
    // Links and unequal branches make the actual flows differ slightly from the design ones.
    private const double ZeroHeadMargin = 1.05;
    // Initial flow of the steady solution, kg/s. It converges from any start (see ColdStarts); the value is kept so that
    // the series stay comparable with the earlier ones.
    private const double InitialMassFlow = 300;

    // One tree of a region; a section is listed after the one that reaches its start.
    private static readonly Section[] Tree =
    [
        new("H", "K", 800, 1220, 2, 8, 150, 100),
        new("K", "L", 900, 1020, 1, 9, 100, 180),
        new("L", "T1", 800, 820, 1, 8, 180, 60),
        new("L", "T2", 500, 720, 1, 5, 180, 200),
        new("K", "M", 700, 1020, 1, 7, 100, 120),
        new("M", "X", 300, 720, 1, 3, 120, 140),
        new("M", "Y", 300, 720, 1, 3, 120, 140),
        new("X", "T3", 300, 720, 1, 2, 140, 80),
        new("Y", "T4", 300, 720, 1, 2, 140, 80),
    ];

    // Offtakes in kg/s; a point without further sections is a delivery terminal.
    private static readonly Dictionary<string, double> Demands = new()
    {
        ["K"] = 100, ["L"] = 100, ["M"] = 100, ["T1"] = 500, ["T2"] = 300, ["T3"] = 300, ["T4"] = 300,
    };

    private const int Trees = 3;
    // The tree whose refinery hub M is surrounded by the regional ring M - X - Y - M.
    private const int RingTree = 1;

    /// <summary>Строит сеть заданного масштаба.</summary>
    /// <param name="scale">Число регионов, не меньше 1.</param>
    /// <param name="seed">Зерно случайных высот профиля и порядка отводов; число элементов от него не зависит.</param>
    /// <param name="maxSegmentLength">Наибольший шаг сетки труб, м.</param>
    /// <param name="oils">Сорта нефти; первый — сорт по умолчанию.</param>
    /// <returns>Сеть, у насосов которой подобраны частоты под расчётные отборы.</returns>
    /// <remarks>
    /// Частоты подбираются по оценке потерь давления для нефти 860 кг/м³, 10 сСт; у насосов сценария частота равна 1.
    /// Затраты O(N + M).
    /// </remarks>
    public static BuiltNetwork Build(int scale, int seed, double maxSegmentLength, IReadOnlyList<Oil> oils)
    {
        Guard.IsGreaterThanOrEqualTo(scale, 1);

        var layout = new TrunkLayout(new NetworkBuilder(maxSegmentLength, oils, InitialMassFlow),
            ZeroHeadMargin);
        var random = new Random(seed);
        var regions = Enumerable.Range(0, scale).Select(_ => Region(layout, random)).ToArray();

        // A chain of regions, closed into a ring from three regions on.
        var links = scale >= 3 ? scale : scale - 1;
        for (var index = 0; index < links; index++)
            Link(layout, regions[index][Trees - 1]["L"], regions[(index + 1) % scale][0]["L"]);

        return layout.Build();
    }

    // Lays one region and returns the stations at the named points of each of its trees.
    private static Dictionary<string, TrunkLayout.Station>[] Region(TrunkLayout layout, Random random)
    {
        var trees = Enumerable.Range(0, Trees).Select(_ => LayTree(layout, random)).ToArray();
        for (var tree = 1; tree < Trees; tree++)
            Link(layout, trees[tree - 1]["K"], trees[tree]["K"]);

        Link(layout, trees[RingTree]["X"], trees[RingTree]["Y"]);
        return trees;
    }

    private static Dictionary<string, TrunkLayout.Station> LayTree(TrunkLayout layout, Random random)
    {
        var heights = new Dictionary<string, double>();
        double Height(string point, double mean)
        {
            if (!heights.TryGetValue(point, out var height))
                heights.Add(point, height = mean + HeightJitter * (2 * random.NextDouble() - 1));
            return height;
        }

        var sections = Tree.Select(section => section with
        {
            HeightStart = Height(section.From, section.HeightStart),
            HeightEnd = Height(section.To, section.HeightEnd),
            Amplitude = MinAmplitude + (MaxAmplitude - MinAmplitude) * random.NextDouble(),
        }).ToArray();

        var hubs = new Dictionary<string, TrunkLayout.Station>
        {
            [HeadPoint] = layout.Head(heights[HeadPoint], HeadDiameterMm, Flow(HeadPoint)),
        };

        var points = new Queue<string>([HeadPoint]);
        while (points.TryDequeue(out var point))
        {
            var branches = sections.Where(section => section.From == point).ToArray();
            random.Shuffle(branches);
            foreach (var section in branches)
            {
                var terminal = !Tree.Any(next => next.From == section.To);
                var last = layout.Lay(section, hubs[point], Flow(section.To), terminal, Demand(section.To));
                if (terminal)
                    continue;

                hubs.Add(section.To, last);
                points.Enqueue(section.To);
                if (Demand(section.To) > 0)
                    layout.Offtake(last, section.HeightEnd, Demand(section.To));
            }
        }

        return hubs;
    }

    private static void Link(TrunkLayout layout, TrunkLayout.Station from, TrunkLayout.Station to) =>
        layout.Link(from, to, LinkLengthKm, LinkDiameterMm);

    private static double Demand(string point) => Demands.GetValueOrDefault(point);

    // Design mass flow arriving at a point: its own offtake and everything downstream.
    private static double Flow(string point) =>
        Demand(point) + Tree.Where(section => section.From == point).Sum(section => Flow(section.To));
}
