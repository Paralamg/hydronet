using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Waves;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Actions;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Acceptance;

/// <summary>
/// Trip of one unit of a pumping station: source 2 MPa — 20 km — three units in series, each with a bypass check
/// valve — 100 km — sink 5 MPa.
/// </summary>
[Category("Acceptance")]
public class PumpTripAcceptanceTests
{
    private const long Suction = 1, Discharge = 2;

    // 1e-12 kg/s of the other dynamic tests is below the round-off of the 8 m pipes, even without a trip.
    private static readonly HydraulicOptions Accurate = new()
    {
        PressureAccuracy = 1e-6, FlowRateAccuracy = 1e-10, RelativeAccuracy = 0, MaxIterations = 100
    };

    private static readonly OilPassport Light = Oil with { BulkModulus = null };
    private static readonly OilPassport Second = Light with { Id = 2 };

    private sealed class Station
    {
        public readonly Graph Graph = new();
        public readonly DynamicSolver Solver = new(new HydraulicSolver());
        public readonly PumpModel[] Pumps = new PumpModel[3];
        public readonly CheckValveModel[] Valves = new CheckValveModel[3];
        public readonly List<PipeModel> Pipes = [];
        public readonly INodeModel Inlet = new JunctionModel(2), Outlet;

        public Station(bool batches)
        {
            var properties = new OilPropertiesModel([Light, Second]);
            var mix = new OilMixture([(Light, 1)]);
            Graph.AddNode(ProducerModel.FromPressure(1, 2e6, mix, Temperature));
            Graph.AddNode(Inlet);
            AddPipe(Suction, Horizontal(20_000, 1000), 1, 2);
            long node = 2;
            for (var i = 0; i < 3; i++)
            {
                for (var k = 1; k <= 3; k++)
                    Graph.AddNode(new JunctionModel(node + k));
                AddPipe(10 + i, Horizontal(8, 8), node, node + 1);
                Pumps[i] = new PumpModel(20 + i, [250.739, -0.013956, -2.1523e-6, -2.6927e-10]);
                Graph.AddArc(Pumps[i], node + 1, node + 2);
                AddPipe(30 + i, Horizontal(8, 8), node + 2, node + 3);
                Valves[i] = new CheckValveModel(40 + i, Diameter, 3);
                Graph.AddArc(Valves[i], node, node + 3);
                node += 3;
            }

            Outlet = Graph.Nodes[^1].Model!;
            Graph.AddNode(ConsumerModel.FromPressure(100, 5e6));
            AddPipe(Discharge, Horizontal(100_000, 1000), node, 100);

            var initial = new Flow(5e6, 0, Temperature, mix).Bind(properties);
            foreach (var each in Graph.Nodes)
                each.Model!.CalcFlow = initial;
            foreach (var arc in Graph.Arcs)
                arc.Model!.InletFlow = arc.Model.OutletFlow = initial;
            new HydraulicSolver().Solve(Graph, Accurate);
            Solver.Initialize(Graph, new WaveOptions
            {
                MaxSegmentLength = 1000, Hydraulic = Accurate, EnableBatchTracking = batches, WaveSpeedTolerance = 1,
                InitialBatches = batches
                    ? new Dictionary<long, WaveFill>
                    {
                        [Suction] = new(WaveFillUnit.LengthFraction,
                        [
                            new(new WaveFluid(mix, Temperature), 0.95),
                            new(new WaveFluid(new OilMixture([(Second, 1)]), Temperature), 0.05)
                        ])
                    }
                    : new Dictionary<long, WaveFill>()
            });
        }

        public double FlowRate => Pipes[^1].InletFlow.MassFlowRate;

        private void AddPipe(long id, PipeGeometry geometry, long start, long end)
        {
            var pipe = WavePipe(id, geometry);
            Pipes.Add(pipe);
            Graph.AddArc(pipe, start, end);
        }

        /// <summary>Stored mass of an oil in a pipe, kg; oil 0 is the total.</summary>
        public double Mass(PipeModel pipe, long oil) => Solver.GetBatchProfile(pipe.Id).Batches.Sum(position =>
            position.Batch.Mass * (oil == 0 ? 1 : position.Batch.Fluid.Mixture.Fractions.GetValueOrDefault(oil)));
    }

    [TestCase(0)]
    [TestCase(10)]
    public void MiddleUnitTrip(double duration)
    {
        var station = new Station(batches: false);
        Assert.That(station.Valves.Select(valve => valve.IsClosed), Is.All.True);
        Assert.That(station.FlowRate, Is.Positive);
        var (suction, discharge) = (station.Inlet.CalcFlow.Pressure, station.Outlet.CalcFlow.Pressure);
        var waves = false;

        for (var second = 0; second < 60; second++)
        {
            station.Solver.Step(1, second == 0 ? [new StopPumpAction(21, duration)] : [], Accurate);

            Assert.That(station.Valves.Select(valve => valve.InletFlow.MassFlowRate), Is.All.GreaterThanOrEqualTo(0));
            var (rise, drop) = (station.Inlet.CalcFlow.Pressure - suction, discharge - station.Outlet.CalcFlow.Pressure);
            if (waves || Math.Max(Math.Abs(rise), Math.Abs(drop)) < 1e3)
                continue;
            waves = true;
            Assert.That(rise, Is.Positive, "suction pressure rises");
            Assert.That(drop, Is.Positive, "discharge pressure falls");
        }

        Assert.That(waves, Is.True);
        Assert.That(station.Valves.Select(valve => valve.IsClosed), Is.EqualTo(new[] { true, false, true }));
        Assert.That(station.Valves[1].InletFlow.MassFlowRate, Is.Positive);
        Assert.That(station.Pumps[1].InletFlow.MassFlowRate, Is.Zero);
    }

    [Test]
    public void RestartReturnsToSteadyState()
    {
        var station = new Station(batches: false);
        double[] Values() => [station.FlowRate, station.Inlet.CalcFlow.Pressure, station.Outlet.CalcFlow.Pressure];
        var before = Values();
        station.Solver.Step(60, [new StopPumpAction(21, 10)], Accurate);
        Assert.That(station.Valves[1].IsClosed, Is.False);

        station.Solver.Step(3600, [new StartPumpAction(21, 10)], Accurate);

        Assert.That(station.Valves.Select(valve => valve.IsClosed), Is.All.True);
        var after = Values();
        for (var i = 0; i < before.Length; i++)
            Assert.That(after[i], Is.EqualTo(before[i]).Within(1).Percent);
    }

    [Test]
    public void NetworkMassBalance()
    {
        var station = new Station(batches: true);
        var dt = station.Solver.TimeStep;
        var stored = station.Pipes.Select(pipe => station.Mass(pipe, 0)).ToArray();
        var scale = stored.ToArray();
        var steps = (int)Math.Round(60 / dt);
        for (var step = 0; step < steps; step++)
        {
            var rates = Rates();
            station.Solver.Step(dt, step == 0 ? [new StopPumpAction(21, 10)] : [], Accurate);
            var next = Rates();
            for (var i = 0; i < stored.Length; i++)
            {
                var inlet = dt * (rates[i].In + next[i].In) / 2;
                var outlet = dt * (rates[i].Out + next[i].Out) / 2;
                stored[i] += inlet - outlet;
                scale[i] += Math.Abs(inlet) + Math.Abs(outlet);
                Assert.That(station.Mass(station.Pipes[i], 0),
                    Is.EqualTo(stored[i]).Within(Roundoff(step + 1, scale[i])),
                    $"pipe {station.Pipes[i].Id}, step {step}");
            }
        }

        (double In, double Out)[] Rates() =>
            [.. station.Pipes.Select(pipe => (pipe.InletFlow.MassFlowRate, pipe.OutletFlow.MassFlowRate))];
    }

    [Test]
    public void BatchesSurviveTrip()
    {
        var station = new Station(batches: true);
        var (source, sink) = (station.Pipes[0], station.Pipes[^1]);
        var dt = station.Solver.TimeStep;
        double[] Stored() => [.. new long[] { 1, 2 }.Select(oil => station.Pipes.Sum(pipe => station.Mass(pipe, oil)))];
        var expected = Stored();
        var scale = expected.Sum();
        Assert.That(expected[1], Is.Positive);
        var steps = (int)Math.Round(600 / dt);

        for (var step = 0; step < steps; step++)
        {
            var (inflow, outflow) = (source.InletFlow.MassFlowRate, sink.OutletFlow.MassFlowRate);
            station.Solver.Step(dt, step == 0 ? [new StopPumpAction(21, 10)] : [], Accurate);
            // Only the first oil enters: the source never takes flow back and the second oil does not reach the sink.
            Assert.That(source.InletFlow.MassFlowRate, Is.Positive);
            Assert.That(sink.OutletFlow.Mixture!.Fractions.GetValueOrDefault(2L), Is.Zero);
            var supplied = dt * (inflow + source.InletFlow.MassFlowRate) / 2;
            var withdrawn = dt * (outflow + sink.OutletFlow.MassFlowRate) / 2;
            expected[0] += supplied - withdrawn;
            scale += Math.Abs(supplied) + Math.Abs(withdrawn);
        }

        var stored = Stored();
        for (var i = 0; i < 2; i++)
            Assert.That(stored[i], Is.EqualTo(expected[i]).Within(Roundoff(steps, scale)), $"oil {i + 1}");
        Assert.That(station.Mass(sink, 2), Is.Positive, "the second oil passed the station through the bypass");
        Assert.That(station.Valves[1].IsClosed, Is.False);
    }

    private static double Roundoff(int steps, double scale) => 64 * Math.ScaleB(1, -52) * (steps + 1) * scale;
}
