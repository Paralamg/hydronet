using CommunityToolkit.Diagnostics;
using HydroNet.Models.Arcs;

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

    // One row per section. Stations counts the pumping stations of the section; unless the section ends at a terminal,
    // the last one stands at its far end. A second string is 200 mm smaller than the first and shares station nodes.
    private sealed record Section(int Level, string From, string To, double LengthKm, int DiameterMm, int Strings,
        int Stations, double HeightStart, double HeightEnd);

    private static readonly Section[] Sections =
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

    private const double TankPressure = 0.8e6;
    private const double TargetSuction = 1.5e6;
    private const double PressureGuess = 3e6;
    private const double Density = 860;
    private const double Viscosity = 10e-6;
    private const double Roughness = 0.15e-3;
    private const double Gravity = 9.81;
    private const double Wall = 0.012;
    private const double ValveXi = 0.15;
    // Approximate total local resistance of a station referred to the velocity in its collectors.
    private const double StationXi = 28;
    private const double LineValveSpacingKm = 30;
    private const double ScenarioSpacingKm = 1000;
    private const double OfftakeLength = 1000;
    private const double ProfileAmplitude = 50;
    private const double ProfileWavelengthKm = 200;
    private const int UnitsPerStation = 4;
    private const int RunningUnits = 3;

    private sealed class Station(double diameter, double flow, double distanceKm)
    {
        public double Diameter { get; } = diameter;
        public double Flow { get; } = flow;
        public double DistanceKm { get; } = distanceKm;
        public double Suction { get; set; }
        public long Outlet { get; set; }
        // The first pump of a scenario station keeps the nominal speed.
        public bool IsScenario { get; set; }
        // Legs leaving the station: estimated pressure drop and the next station, if any.
        public List<(double Drop, Station? Next)> Legs { get; } = [];
    }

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

        var b = new NetworkBuilder(maxSegmentLength, oils);
        var sections = Sections.Where(section => section.Level <= level).ToArray();
        var hubs = new Dictionary<string, Station>();
        var stations = new List<Station>();

        var first = sections[0];
        var head = new Station(InnerDiameter(first.DiameterMm), Flow(first.From), 0) { Suction = TankPressure };
        head.Outlet = StationBuilder.Head(b, first.HeightStart, TankPressure, head.Diameter);
        stations.Add(head);
        // Route length between stations built so far; a scenario pump is taken at every next 1000 km mark.
        var routeKm = 0.0;
        var mark = ScenarioSpacingKm / 2;
        hubs.Add(first.From, head);

        foreach (var section in sections)
        {
            var terminal = !Sections.Any(next => next.From == section.To);
            var legs = terminal ? section.Stations + 1 : section.Stations;
            var legKm = section.LengthKm / legs;
            var flow = Flow(section.To);
            var diameters = Enumerable.Range(0, section.Strings)
                .Select(index => InnerDiameter(section.DiameterMm - 200 * index)).ToArray();
            var station = hubs[section.From];

            for (var leg = 0; leg < legs; leg++)
            {
                var start = leg * legKm;
                var end = start + legKm;
                var rise = Height(section, end) - Height(section, start);
                var drop = FrictionDrop(flow, legKm * 1000, diameters) + Density * Gravity * rise;

                Station? next = null;
                long target;
                if (terminal && leg == legs - 1)
                {
                    target = b.Delivery(Height(section, end), Demands[section.To]);
                }
                else
                {
                    next = new Station(diameters[0], flow, station.DistanceKm + legKm);
                    (target, next.Outlet) = StationBuilder.Intermediate(b, Height(section, end), next.Diameter,
                        next.DistanceKm);
                    stations.Add(next);
                    routeKm += legKm;
                    if (routeKm >= mark)
                    {
                        mark += ScenarioSpacingKm;
                        next.IsScenario = true;
                        b.MarkScenarioPump(b.PumpIds[^UnitsPerStation]);
                    }
                }

                foreach (var diameter in diameters)
                    Line(b, section, station.Outlet, target, start, end, diameter, station.DistanceKm);

                station.Legs.Add((drop, next));
                if (next is not null)
                    station = next;
            }

            if (!terminal)
                hubs.TryAdd(section.To, station);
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
            b.Pipe(hub.Outlet, b.Delivery(height, demand), OfftakeLength, hub.Diameter, Wall, height, height,
                hub.DistanceKm);
            hub.Legs.Add((FrictionDrop(demand, OfftakeLength, [hub.Diameter]), null));
        }

        var network = b.Build();
        SetFrequencies(network, stations);
        return network;
    }

    // Number of legs laid in two strings; each of them closes exactly one ring.
    internal static int TwoStringLegs(int level) =>
        Sections.Where(section => section.Level <= level && section.Strings == 2)
            .Sum(section => Sections.Any(next => next.From == section.To) ? section.Stations : section.Stations + 1);

    // Design mass flow arriving at a point: its own offtake and everything downstream on all levels.
    private static double Flow(string point) =>
        Demands.GetValueOrDefault(point) +
        Sections.Where(section => section.From == point).Sum(section => Flow(section.To));

    private static double InnerDiameter(int outerMm) => outerMm / 1000.0 - 2 * Wall;

    // Linear profile with a smooth sinusoid that vanishes at both ends of the section.
    private static double Height(Section section, double km)
    {
        var share = km / section.LengthKm;
        var waves = Math.Max(1, Math.Round(section.LengthKm / ProfileWavelengthKm));
        return section.HeightStart + (section.HeightEnd - section.HeightStart) * share +
               ProfileAmplitude * Math.Sin(2 * Math.PI * waves * share);
    }

    // One string of a leg, split by open line valves at least every 30 km.
    private static void Line(NetworkBuilder b, Section section, long from, long to, double startKm, double endKm,
        double diameter, double headDistance)
    {
        var pieces = (int)Math.Ceiling((endKm - startKm) / LineValveSpacingKm);
        var pieceKm = (endKm - startKm) / pieces;
        var node = from;
        for (var piece = 0; piece < pieces; piece++)
        {
            var low = startKm + piece * pieceKm;
            var high = low + pieceKm;
            var last = piece == pieces - 1;
            var end = last ? to : b.Junction(Height(section, high), PressureGuess);
            b.Pipe(node, end, pieceKm * 1000, diameter, Wall, Height(section, low), Height(section, high),
                headDistance + piece * pieceKm);
            if (last)
                return;

            node = b.Junction(Height(section, high), PressureGuess);
            b.Valve(end, node, diameter, ValveXi);
        }
    }

    // Darcy-Weisbach drop of parallel strings with the Altshul friction factor.
    private static double FrictionDrop(double massFlow, double length, double[] diameters)
    {
        // With equal drops the flow of a string is proportional to sqrt(D^5 / lambda).
        var total = massFlow / Density;
        var shares = diameters.Select(d => Math.Pow(d, 2.5)).ToArray();
        var velocity = 0.0;
        var lambda = 0.0;
        for (var iteration = 0; iteration < 4; iteration++)
        {
            var sum = shares.Sum();
            for (var index = 0; index < diameters.Length; index++)
            {
                var d = diameters[index];
                velocity = total * shares[index] / sum / (Math.PI * d * d / 4);
                lambda = 0.11 * Math.Pow(Roughness / d + 68 * Viscosity / (velocity * d), 0.25);
                shares[index] = Math.Sqrt(Math.Pow(d, 5) / lambda);
            }
        }

        return lambda * length / diameters[^1] * Density * velocity * velocity / 2;
    }

    // Walks the stations from the head, choosing pump speeds that bring the next suction to the target.
    private static void SetFrequencies(BuiltNetwork network, List<Station> stations)
    {
        // StationBuilder adds four pumps per station, so arcs follow the station order; the fourth one is standby.
        var pumps = network.Graph.Arcs.Select(arc => arc.Model).OfType<PumpModel>().Chunk(UnitsPerStation).ToArray();

        // Parents precede children, so the suction of a station is known when it is visited.
        for (var index = 0; index < stations.Count; index++)
        {
            var station = stations[index];
            var flow = station.Flow / Density * 3600;
            var required = station.Legs.Max(leg => TargetSuction + leg.Drop) - station.Suction;
            var velocity = station.Flow / Density / (Math.PI * station.Diameter * station.Diameter / 4);
            var losses = StationXi * Density * velocity * velocity / 2;
            var head = (required + losses) / (Density * Gravity);

            var isScenario = station.IsScenario;
            var fixedHead = isScenario ? PumpHead(1, flow) : 0.0;

            var tuned = isScenario ? RunningUnits - 1 : RunningUnits;
            // The lower bound keeps the head non-negative: a pump must not work as a throttle.
            var lowest = Math.Max(0.3, Math.Sqrt(1.1e-6 * flow * flow / 260));
            var frequency = Math.Clamp(
                Math.Sqrt(Math.Max(0, ((head - fixedHead) / tuned + 1.1e-6 * flow * flow) / 260)), lowest, 1.1);
            for (var unit = isScenario ? 1 : 0; unit < UnitsPerStation; unit++)
                pumps[index][unit].RelativeFrequency = frequency;

            var discharge = station.Suction + Density * Gravity * (fixedHead + tuned * PumpHead(frequency, flow)) -
                            losses;
            foreach (var (drop, next) in station.Legs)
                if (next is not null)
                    next.Suction = discharge - drop;
        }
    }

    // HM-7000 head in metres at a volume flow in m3/h.
    private static double PumpHead(double frequency, double flow) =>
        260 * frequency * frequency - 1.1e-6 * flow * flow;
}
