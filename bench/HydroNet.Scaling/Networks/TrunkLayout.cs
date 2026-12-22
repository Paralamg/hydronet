using HydroNet.Models.Arcs;

namespace HydroNet.Scaling.Networks;

// One row of a generator's section table. Stations counts the pumping stations of the section; unless the section ends
// at a terminal, the last one stands at its far end. A second string is 200 mm smaller than the first and shares
// station nodes.
internal record Section(string From, string To, double LengthKm, int DiameterMm, int Strings, int Stations,
    double HeightStart, double HeightEnd, double Amplitude = 50);

// Lays trunk pipelines with pumping stations section by section and tunes the pump speeds to the design flows.
// zeroHeadMargin raises the lowest speed above the zero-head speed at the design flow; a generator whose actual flows
// deviate from the design ones needs it to keep pumps from working as throttles.
internal sealed class TrunkLayout(NetworkBuilder b, double zeroHeadMargin = 1.0)
{
    private const double TankPressure = 0.8e6;
    private const double TargetSuction = 1.5e6;
    private const double PressureGuess = 3e6;
    private const double Density = 860;
    private const double Viscosity = 10e-6;
    private const double Gravity = 9.81;
    private const double Wall = 0.012;
    private const double ValveXi = 0.15;
    // Approximate total local resistance of a station referred to the velocity in its collectors.
    private const double StationXi = 28;
    private const double LineValveSpacingKm = 30;
    private const double ScenarioSpacingKm = 1000;
    private const double OfftakeLength = 1000;
    private const double ProfileWavelengthKm = 200;

    internal sealed class Station(double diameter, double flow, double distanceKm, double height)
    {
        public double Diameter { get; } = diameter;
        public double Flow { get; } = flow;
        public double DistanceKm { get; } = distanceKm;
        public double Height { get; } = height;
        public double Suction { get; set; }
        // Suction node; a head station is fed by its supply and has none.
        public long Inlet { get; set; }
        public long Outlet { get; set; }
        // The first pump of a scenario station keeps the nominal speed.
        public bool IsScenario { get; set; }
        // Legs leaving the station: estimated pressure drop and the next station, if any.
        public List<(double Drop, Station? Next)> Legs { get; } = [];
    }

    // In the order of construction: parents precede children and the pumps of the network follow the same order.
    private readonly List<Station> _stations = [];
    // Route length between stations built since the last head; a scenario pump is taken at every next 1000 km mark.
    // Counting per head loads equal trees equally: a nominal-speed pump raises the pressure downstream of it, and
    // unequal trees would push large flows through the links between them.
    private double _routeKm;
    private double _mark = ScenarioSpacingKm / 2;

    public Station Head(double height, int diameterMm, double flow)
    {
        var head = new Station(InnerDiameter(diameterMm), flow, 0, height) { Suction = TankPressure };
        _routeKm = 0;
        _mark = ScenarioSpacingKm / 2;
        head.Outlet = StationBuilder.Head(b, height, TankPressure, head.Diameter);
        _stations.Add(head);
        return head;
    }

    // Lays a section from the station at its start and returns the last station built (the start one if there is none).
    // A terminal section ends in a delivery point taking the given mass flow.
    public Station Lay(Section section, Station station, double flow, bool terminal, double demand)
    {
        var legs = terminal ? section.Stations + 1 : section.Stations;
        var legKm = section.LengthKm / legs;
        var diameters = Enumerable.Range(0, section.Strings)
            .Select(index => InnerDiameter(section.DiameterMm - 200 * index)).ToArray();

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
                target = b.Delivery(Height(section, end), demand);
            }
            else
            {
                next = new Station(diameters[0], flow, station.DistanceKm + legKm, Height(section, end));
                (next.Inlet, next.Outlet) = StationBuilder.Intermediate(b, next.Height, next.Diameter,
                    next.DistanceKm);
                target = next.Inlet;
                _stations.Add(next);
                _routeKm += legKm;
                if (_routeKm >= _mark)
                {
                    _mark += ScenarioSpacingKm;
                    next.IsScenario = true;
                    b.MarkScenarioPump(b.PumpIds[^StationBuilder.Units]);
                }
            }

            foreach (var diameter in diameters)
                Line(section, station.Outlet, target, start, end, diameter, station.DistanceKm);

            station.Legs.Add((drop, next));
            if (next is not null)
                station = next;
        }

        return station;
    }

    // A short branch from a station to a delivery point at the same height.
    public void Offtake(Station station, double height, double demand)
    {
        b.Pipe(station.Outlet, b.Delivery(height, demand), OfftakeLength, station.Diameter, Wall, height, height,
            station.DistanceKm);
        station.Legs.Add((FrictionDrop(demand, OfftakeLength, [station.Diameter]), null));
    }

    // A crossover between the suctions of two intermediate stations. Their design pressures are equal, so it carries
    // little flow and does not take part in the tuning. It has no line valves: the law of a valve is quadratic, and at a
    // flow close to zero its vanishing derivative makes the nodal matrix numerically singular.
    public void Link(Station from, Station to, double lengthKm, int diameterMm)
    {
        var section = new Section("", "", lengthKm, diameterMm, 1, 0, from.Height, to.Height, 0);
        Line(section, from.Inlet, to.Inlet, 0, lengthKm, InnerDiameter(diameterMm), from.DistanceKm, valves: false);
    }

    public BuiltNetwork Build()
    {
        var network = b.Build();
        SetFrequencies(network);
        return network;
    }

    private static double InnerDiameter(int outerMm) => outerMm / 1000.0 - 2 * Wall;

    // Linear profile with a smooth sinusoid that vanishes at both ends of the section.
    private static double Height(Section section, double km)
    {
        var share = km / section.LengthKm;
        var waves = Math.Max(1, Math.Round(section.LengthKm / ProfileWavelengthKm));
        return section.HeightStart + (section.HeightEnd - section.HeightStart) * share +
               section.Amplitude * Math.Sin(2 * Math.PI * waves * share);
    }

    // One string of a leg, split into pipes of at most 30 km, by default with open line valves between them.
    private void Line(Section section, long from, long to, double startKm, double endKm, double diameter,
        double headDistance, bool valves = true)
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

            if (!valves)
            {
                node = end;
                continue;
            }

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
                lambda = 0.11 * Math.Pow(NetworkBuilder.Roughness / d + 68 * Viscosity / (velocity * d), 0.25);
                shares[index] = Math.Sqrt(Math.Pow(d, 5) / lambda);
            }
        }

        return lambda * length / diameters[^1] * Density * velocity * velocity / 2;
    }

    // Walks the stations from the heads, choosing pump speeds that bring the next suction to the target.
    private void SetFrequencies(BuiltNetwork network)
    {
        // StationBuilder adds its pumps together, so arcs follow the station order; the last one is standby.
        var pumps = network.Graph.Arcs.Select(arc => arc.Model).OfType<PumpModel>()
            .Chunk(StationBuilder.Units).ToArray();

        // Parents precede children, so the suction of a station is known when it is visited.
        for (var index = 0; index < _stations.Count; index++)
        {
            var station = _stations[index];
            var flow = station.Flow / Density * 3600;
            var required = station.Legs.Max(leg => TargetSuction + leg.Drop) - station.Suction;
            var velocity = station.Flow / Density / (Math.PI * station.Diameter * station.Diameter / 4);
            var losses = StationXi * Density * velocity * velocity / 2;
            var head = (required + losses) / (Density * Gravity);

            var isScenario = station.IsScenario;
            var fixedHead = isScenario ? PumpHead(1, flow) : 0.0;

            var tuned = isScenario ? StationBuilder.RunningUnits - 1 : StationBuilder.RunningUnits;
            // The lower bound keeps the head non-negative: a pump must not work as a throttle.
            var lowest = Math.Max(0.3, zeroHeadMargin * Math.Sqrt(NetworkBuilder.PumpResistance * flow * flow /
                                                                  NetworkBuilder.PumpShutoffHead));
            var frequency = Math.Clamp(
                Math.Sqrt(Math.Max(0, ((head - fixedHead) / tuned + NetworkBuilder.PumpResistance * flow * flow) /
                                      NetworkBuilder.PumpShutoffHead)), lowest, 1.1);
            for (var unit = isScenario ? 1 : 0; unit < StationBuilder.Units; unit++)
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
        NetworkBuilder.PumpShutoffHead * frequency * frequency - NetworkBuilder.PumpResistance * flow * flow;
}
