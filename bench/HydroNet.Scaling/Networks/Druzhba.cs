using CommunityToolkit.Diagnostics;

namespace HydroNet.Scaling.Networks;

/// <summary>Генератор условной нефтепроводной системы «Дружба» с четырьмя уровнями обрезки.</summary>
/// <remarks>
/// Сеть не является моделью настоящего трубопровода: длины, диаметры и отборы взяты округлённо из открытых данных.
/// Уровень 1 — Альметьевск — Самара — Унеча — Мозырь; уровень 2 добавляет ветку до Шведта; уровень 3 — ветку до
/// Сазхаломбатты с отводом на Кралупы; уровень 4 — БТС-2 до Усть-Луги с ответвлением на Кириши. Отборы
/// отсутствующих веток переносятся в их начальный пункт, поэтому загрузка общих участков не зависит от уровня.
/// </remarks>
public static class Druzhba
{
    /// <summary>Наибольший уровень обрезки — полная сеть.</summary>
    public const int MaxLevel = 4;

    private sealed record LevelSection(int Level, string From, string To, double LengthKm, int DiameterMm, int Strings,
        int Stations, double HeightStart, double HeightEnd)
        : Section(From, To, LengthKm, DiameterMm, Strings, Stations, HeightStart, HeightEnd);

    private static readonly LevelSection[] Sections =
    [
        // Wikipedia "Druzhba pipeline"
        new(1, "Almetyevsk", "Samara", 300, 1220, 2, 3, 200, 80),
        // GEM "Druzhba Oil Pipeline"
        new(1, "Samara", "Unecha", 1250, 1220, 2, 12, 80, 180),
        // GEM "Druzhba Oil Pipeline"
        new(1, "Unecha", "Mozyr", 320, 1220, 2, 3, 180, 140),
        // Wikipedia "Druzhba pipeline"
        new(2, "Mozyr", "Brest", 440, 1020, 2, 4, 140, 140),
        // Wikipedia "Druzhba pipeline"
        new(2, "Brest", "Plock", 240, 1020, 2, 2, 140, 100),
        // GEM "Druzhba Oil Pipeline"
        new(2, "Plock", "Schwedt", 430, 820, 1, 3, 100, 20),
        // Wikipedia "Druzhba pipeline"
        new(3, "Mozyr", "Brody", 420, 720, 2, 4, 140, 220),
        // Wikipedia "Druzhba pipeline"
        new(3, "Brody", "Uzhhorod", 330, 720, 2, 3, 220, 130),
        // GEM "Druzhba Oil Pipeline"
        new(3, "Uzhhorod", "Sahy", 300, 720, 1, 3, 130, 150),
        // GEM "Druzhba Oil Pipeline"
        new(3, "Sahy", "Szazhalombatta", 130, 530, 1, 0, 150, 110),
        // 1prime 2019
        new(3, "Sahy", "Kralupy", 480, 530, 1, 3, 150, 180),
        // GEM "Baltic Pipeline System 2"
        new(4, "Unecha", "Andreapol", 500, 1020, 1, 4, 180, 230),
        // GEM "Baltic Pipeline System 2"
        new(4, "Andreapol", "UstLuga", 520, 1020, 1, 4, 230, 10),
        // GEM "Baltic Pipeline System 2"
        new(4, "Andreapol", "Kirishi", 200, 720, 1, 1, 230, 30),
    ];

    // Offtakes in kg/s, rounded shares of the capacities (Wikipedia "Druzhba pipeline").
    private static readonly Dictionary<string, double> Demands = new()
    {
        ["Mozyr"] = 300, ["Plock"] = 300, ["Schwedt"] = 350, ["Szazhalombatta"] = 150, ["Kralupy"] = 120,
        ["UstLuga"] = 700, ["Kirishi"] = 250,
    };

    /// <summary>Строит сеть выбранного уровня.</summary>
    /// <param name="level">Уровень обрезки от 1 до <see cref="MaxLevel"/>.</param>
    /// <param name="maxSegmentLength">Наибольший шаг сетки труб, м.</param>
    /// <param name="oils">Сорта нефти; первый — сорт по умолчанию.</param>
    /// <returns>Сеть, у насосов которой подобраны частоты под расчётные отборы.</returns>
    /// <remarks>
    /// Частоты подбираются по оценке потерь давления для нефти 860 кг/м³, 10 сСт; у насосов сценария частота равна 1.
    /// Затраты O(N + M).
    /// </remarks>
    public static BuiltNetwork Build(int level, double maxSegmentLength, IReadOnlyList<Oil> oils)
    {
        Guard.IsBetweenOrEqualTo(level, 1, MaxLevel);

        var layout = new TrunkLayout(new NetworkBuilder(maxSegmentLength, oils));
        var sections = Sections.Where(section => section.Level <= level).ToArray();
        var hubs = new Dictionary<string, TrunkLayout.Station>();

        var first = sections[0];
        hubs.Add(first.From, layout.Head(first.HeightStart, first.DiameterMm, Flow(first.From)));

        foreach (var section in sections)
        {
            var terminal = !Sections.Any(next => next.From == section.To);
            var last = layout.Lay(section, hubs[section.From], Flow(section.To), terminal,
                Demands.GetValueOrDefault(section.To));
            if (!terminal)
                hubs.TryAdd(section.To, last);
        }

        foreach (var (name, hub) in hubs)
        {
            // Offtake of the point itself and of the branches cut off by the level.
            var demand = Demands.GetValueOrDefault(name) +
                         Sections.Where(section => section.From == name && section.Level > level)
                             .Sum(section => Flow(section.To));
            if (demand <= 0)
                continue;

            var height = sections.First(section => section.To == name).HeightEnd;
            layout.Offtake(hub, height, demand);
        }

        return layout.Build();
    }

    // Number of legs laid in two strings; each of them closes exactly one ring.
    internal static int TwoStringLegs(int level) =>
        Sections.Where(section => section.Level <= level && section.Strings == 2)
            .Sum(section => Sections.Any(next => next.From == section.To) ? section.Stations : section.Stations + 1);

    // Design mass flow arriving at a point: its own offtake and everything downstream on all levels.
    private static double Flow(string point) =>
        Demands.GetValueOrDefault(point) +
        Sections.Where(section => section.From == point).Sum(section => Flow(section.To));
}
