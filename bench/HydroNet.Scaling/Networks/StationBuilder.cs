namespace HydroNet.Scaling.Networks;

/// <summary>Собирает площадку НПС без резервуарного парка: фильтры, насосная из четырёх агрегатов, регуляторы.</summary>
/// <remarks>
/// Три насоса работают последовательно, четвёртый в резерве; у фильтров и регуляторов по одной рабочей и резервной
/// нитке. Каждая резервная нитка закрыта одной задвижкой на выходе, чтобы не отсекать часть сети без заданного
/// давления. Всего закрытых задвижек на станции семь. Вся площадка на одной отметке.
/// </remarks>
public static class StationBuilder
{
    private const double ValveXi = 0.15;
    private const double FilterXi = 2;
    private const double RegulatorXi = 20;
    private const double CollectorWall = 0.012;
    private const double UnitWall = 0.009;
    private const double UnitDiameterRatio = 702.0 / 996.0;
    private const double SuctionGuess = 0.8e6;
    private const double DischargeGuess = 5.8e6;
    internal const int Units = 4;
    internal const int RunningUnits = 3;

    /// <summary>Собирает промежуточную НПС.</summary>
    /// <param name="b">Построитель сети.</param>
    /// <param name="height">Отметка площадки, м.</param>
    /// <param name="diameter">Внутренний диаметр коллекторов, м.</param>
    /// <param name="headDistance">Расстояние станции от головы сети, км.</param>
    /// <returns>Входной и выходной узлы для подключения магистрали.</returns>
    public static (long Inlet, long Outlet) Intermediate(NetworkBuilder b, double height, double diameter,
        double headDistance = 0)
    {
        var inlet = b.Junction(height, SuctionGuess);
        return (inlet, Build(b, inlet, height, diameter, headDistance));
    }

    /// <summary>Собирает головную НПС с подпором из резервуарного парка.</summary>
    /// <param name="b">Построитель сети.</param>
    /// <param name="height">Отметка площадки, м.</param>
    /// <param name="tankPressure">Абсолютное давление подпора, Па.</param>
    /// <param name="diameter">Внутренний диаметр коллекторов, м.</param>
    /// <param name="headDistance">Расстояние станции от головы сети, км.</param>
    /// <returns>Выходной узел станции.</returns>
    public static long Head(NetworkBuilder b, double height, double tankPressure, double diameter,
        double headDistance = 0) =>
        Build(b, b.Supply(height, tankPressure), height, diameter, headDistance);

    private static long Build(NetworkBuilder b, long inlet, double height, double diameter, double headDistance)
    {
        var unitDiameter = diameter * UnitDiameterRatio;
        long Node(double guess) => b.Junction(height, guess);
        void Collector(long from, long to, double length) =>
            b.Pipe(from, to, length, diameter, CollectorWall, height, height, headDistance);
        void Spool(long from, long to) =>
            b.Pipe(from, to, 8, unitDiameter, UnitWall, height, height, headDistance);

        var entry = Node(SuctionGuess);
        var filterInlet = Node(SuctionGuess);
        Collector(inlet, entry, 40);
        b.Valve(entry, filterInlet, diameter, ValveXi);

        var filterOutlet = Node(SuctionGuess);
        Lines(b, filterInlet, filterOutlet, height, diameter, FilterXi, SuctionGuess);

        var suction = Node(SuctionGuess);
        Collector(filterOutlet, suction, 20);
        for (var unit = 1; unit <= Units; unit++)
        {
            var running = unit <= RunningUnits;
            var low = SuctionGuess + Math.Min(unit - 1, RunningUnits) * (DischargeGuess - SuctionGuess) / RunningUnits;
            var high = SuctionGuess + Math.Min(unit, RunningUnits) * (DischargeGuess - SuctionGuess) / RunningUnits;
            var suctionValve = Node(low);
            var pumpInlet = Node(low);
            var pumpOutlet = Node(high);
            var dischargeValve = Node(high);
            var next = Node(high);
            b.Valve(suction, suctionValve, unitDiameter, ValveXi);
            Spool(suctionValve, pumpInlet);
            b.Pump(pumpInlet, pumpOutlet);
            Spool(pumpOutlet, dischargeValve);
            b.Valve(dischargeValve, next, unitDiameter, ValveXi, closed: !running);
            b.Valve(suction, next, unitDiameter, ValveXi, closed: running);
            suction = next;
        }

        var regulatorInlet = Node(DischargeGuess);
        var regulatorOutlet = Node(DischargeGuess);
        var exit = Node(DischargeGuess);
        var outlet = Node(DischargeGuess);
        Collector(suction, regulatorInlet, 20);
        Lines(b, regulatorInlet, regulatorOutlet, height, diameter, RegulatorXi, DischargeGuess);
        b.Valve(regulatorOutlet, exit, diameter, ValveXi);
        Collector(exit, outlet, 40);

        var bypass = Node(SuctionGuess);
        b.Valve(entry, bypass, diameter, ValveXi);
        b.Valve(bypass, exit, diameter, ValveXi, closed: true);
        b.MarkStation();
        return outlet;
    }

    // Two parallel lines "valve - resistance - valve"; the second one is closed only at its outlet.
    private static void Lines(NetworkBuilder b, long from, long to, double height, double diameter, double xi,
        double guess)
    {
        foreach (var standby in new[] { false, true })
        {
            var first = b.Junction(height, guess);
            var second = b.Junction(height, guess);
            b.Valve(from, first, diameter, ValveXi);
            b.Valve(first, second, diameter, xi);
            b.Valve(second, to, diameter, ValveXi, closed: standby);
        }
    }
}
