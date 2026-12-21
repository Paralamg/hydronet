using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Waves;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Dynamic;

public class WaveBatchAcceptanceTests
{
    private const double Length = 2120;
    private static readonly OilPassport Light = Oil with { BulkModulus = null };
    private static readonly OilPassport Twin = Light with { Id = 2 };
    private static readonly OilPassport Heavy = Twin with { Density = 960, Viscosity = new ViscosityData.Constant(.002) };

    private static WaveFluid Pure(OilPassport passport) => new(new OilMixture([(passport, 1)]), Temperature);

    private static double Speed(double rho) =>
        Math.Sqrt(Wall.YoungModulus * Wall.Thickness / (rho * Diameter * (1 - Wall.PoissonRatio * Wall.PoissonRatio)));

    private sealed class Line
    {
        public readonly DynamicSolver Solver = new(new HydraulicSolver());
        public readonly Graph Graph = new();
        public readonly PipeModel Pipe;
        public readonly ProducerModel Left;
        public readonly INodeModel Right;
        public WaveBatchProfile Profile => Solver.GetBatchProfile(7);

        public Line(double dx, double? rate = null, bool layered = false)
        {
            var a = layered ? Light with { Viscosity = new ViscosityData.Constant(.001) } : Light;
            var b = layered ? Heavy : Twin;
            var model = new OilPropertiesModel([a, b]);
            Left = ProducerModel.FromPressure(1, Pin, Pure(a).Mixture, Temperature);
            Right = rate.HasValue ? ConsumerModel.FromMassFlowRate(2, rate.Value)
                : ProducerModel.FromPressure(2, Pin, Pure(a).Mixture, Temperature);
            Graph.AddNode(Left);
            Graph.AddNode(Right);
            // Совмещаем границу нефтей с узлом волновой сетки при Δt = 1/210 с.
            var half = Speed((Density + Heavy.Density) / 2) / 210;
            var geometry = layered
                ? new PipeGeometry(2 * half, Diameter, Roughness, half, [new ElevationPoint(0, 0), new ElevationPoint(2 * half, 2)])
                : Horizontal(Length, dx);
            Pipe = new PipeModel(7, geometry, PipeMode.Wave, Wall);
            Graph.AddArc(Pipe, 1, 2);
            var initial = new Flow(Pin, rate ?? 0, Temperature, Left.Flow.Mixture).Bind(model);
            Left.CalcFlow = Right.CalcFlow = Pipe.InletFlow = Pipe.OutletFlow = initial;
            new HydraulicSolver().Solve(Graph, Tight);
            Solver.Initialize(Graph, new()
            {
                MaxSegmentLength = dx, Hydraulic = Tight, WaveSpeedTolerance = 0,
                InitialBatches = new Dictionary<long, WaveFill>
                {
                    [7] = new(WaveFillUnit.LengthFraction, layered
                        ? [new(Pure(a), .5), new(Pure(b), .5)] : [new(Pure(b), 1)])
                }
            });
        }
    }

    private sealed class Balance(Line line)
    {
        // В массовой координате исходная нефть B неподвижна. Концы трубы движутся
        // относительно неё, а выбывшая часть при реверсе замещается нефтью A.
        private double _start, _bStart;
        private double _end = Density * Area * Length;
        private double _bEnd = Density * Area * Length;
        private double _network = Density * Area * Length;
        private double _scale = Density * Area * Length;
        private int _steps;
        private double _max, _time;

        public void Advance()
        {
            var pipe = line.Pipe;
            var dt = line.Solver.TimeStep;
            var left = pipe.InletFlow.MassFlowRate;
            var right = pipe.OutletFlow.MassFlowRate;
            var leftReaction = line.Left.CalcFlow.MassFlowRate;
            var rightReaction = line.Right.CalcFlow.MassFlowRate;
            line.Solver.Step(dt, Tight);
            _steps++;
            var profile = line.Profile;
            var fromLeft = dt * (left + pipe.InletFlow.MassFlowRate) / 2;
            var fromRight = -dt * (right + pipe.OutletFlow.MassFlowRate) / 2;
            _scale += Math.Abs(fromLeft) + Math.Abs(fromRight);
            var roundoff = 64 * Math.ScaleB(1, -52) * (_steps + 1) * Math.Max(1, _scale);

            void CheckPort(double input, double first, double last, Flow port)
            {
                if (input == 0)
                    return;
                var exportedB = Math.Max(0, Math.Min(_bEnd, last) - Math.Max(_bStart, first));
                var mass = Math.Abs(input);
                var fractions = port.Mixture!.Fractions;
                Assert.That(mass * fractions.GetValueOrDefault(2L), Is.EqualTo(exportedB).Within(roundoff));
                Assert.That(mass * fractions.GetValueOrDefault(1L), Is.EqualTo(mass - exportedB).Within(roundoff));
            }

            CheckPort(fromLeft, _start, _start - fromLeft, pipe.InletFlow);
            CheckPort(fromRight, _end + fromRight, _end, pipe.OutletFlow);
            _start -= fromLeft;
            _end += fromRight;
            _bStart = Math.Max(_bStart, _start);
            _bEnd = Math.Min(_bEnd, _end);
            var b = Math.Max(0, _bEnd - _bStart);
            var total = _end - _start;
            double[] expected = [total, total - b, b];

            var leftExternal = dt * (leftReaction + line.Left.CalcFlow.MassFlowRate) / 2;
            var rightExternal = dt * (rightReaction + line.Right.CalcFlow.MassFlowRate) / 2;
            Assert.That(leftExternal, Is.EqualTo(fromLeft).Within(roundoff));
            Assert.That(rightExternal, Is.EqualTo(fromRight).Within(roundoff));
            _network += leftExternal + rightExternal;
            Assert.That(total, Is.EqualTo(_network).Within(roundoff));
            for (int id = 0; id <= 2; id++)
            {
                var stored = profile.Batches.Sum(x => x.Batch.Mass *
                    (id == 0 ? 1 : x.Batch.Fluid.Mixture.Fractions.GetValueOrDefault(id)));
                Assert.That(stored, Is.EqualTo(expected[id]).Within(roundoff), $"step {_steps}, passport {id}");
            }
            // Для несжимаемой нефти в фиксированном объёме Mh постоянно.
            var capacity = Density * Area * Length;
            Assert.That(profile.HydraulicMass, Is.EqualTo(capacity).Within(roundoff));
            Assert.That(profile.RelativeMassError,
                Is.EqualTo(Math.Abs(expected[0] - capacity) / capacity).Within(roundoff / capacity));
            if (profile.RelativeMassError > _max)
                (_max, _time) = (profile.RelativeMassError, line.Solver.Time);
        }

        public void Check(double limit)
        {
            TestContext.Out.WriteLine($"{TestContext.CurrentContext.Test.Name} max={_max:R} at {_time:R} s, final={line.Profile.RelativeMassError:R}");
            Assert.That(_max, Is.LessThanOrEqualTo(limit));
        }
    }

    [TestCase(530, 0)]
    [TestCase(265, 0)]
    [TestCase(530, .0625)]
    [TestCase(265, .0625)]
    public void FrontArrival(double dx, double offset)
    {
        var velocity = Length / (212 + offset);
        var line = new Line(dx, velocity * Density * Area);
        var balance = new Balance(line);
        var dt = line.Solver.TimeStep;
        Assert.That(dt, Is.EqualTo(dx == 530 ? .25 : .125));
        var mixed = 0;
        double? arrival = null;
        while (line.Solver.Time < Length / velocity + 2 * dt)
        {
            balance.Advance();
            var fraction = line.Pipe.OutletFlow.Mixture!.Fractions.GetValueOrDefault(1L);
            if (fraction > 1e-9)
            {
                arrival ??= line.Solver.Time - dt;
                if (fraction < 1 - 1e-9)
                    mixed++;
            }
        }
        Assert.That(arrival, Is.EqualTo(Length / velocity).Within(dt));
        Assert.That(mixed, Is.EqualTo(offset == 0 ? 0 : 1));
        Assert.That(line.Pipe.OutletFlow.Mixture!.Fractions[1], Is.EqualTo(1));
        balance.Check(1e-12);
    }

    [TestCase(530)]
    [TestCase(265)]
    public void TwoFeeds(double dx)
    {
        var line = new Line(dx);
        var balance = new Balance(line);
        var mass = line.Profile.Batches.Single().Batch.Mass;
        line.Left.SetBoundary(Pin + 1e5);
        ((ProducerModel)line.Right).SetBoundary(Pin + 1e5);
        while (line.Solver.Time < .5)
        {
            balance.Advance();
            Assert.That(line.Profile.Batches, Has.Count.EqualTo(3));
            Assert.That(line.Profile.Batches[1].Batch.Mass, Is.EqualTo(mass));
        }
        balance.Check(1.2 * 2.402058e-5);
    }

    [TestCase(530)]
    [TestCase(265)]
    public void TwoWithdrawals(double dx)
    {
        var line = new Line(dx);
        var balance = new Balance(line);
        line.Left.SetBoundary(Pin - 1e5);
        ((ProducerModel)line.Right).SetBoundary(Pin - 1e5);
        while (line.Solver.Time < .5)
        {
            var mass = line.Profile.Batches.Single().Batch.Mass;
            balance.Advance();
            Assert.That(line.Pipe.InletFlow.MassFlowRate, Is.Negative);
            Assert.That(line.Pipe.OutletFlow.MassFlowRate, Is.Positive);
            Assert.That(line.Profile.Batches.Single().Batch.Mass, Is.LessThan(mass));
        }
        balance.Check(1.2 * 2.402058e-5);
    }

    [TestCase(530)]
    [TestCase(265)]
    public void Reverse(double dx)
    {
        var line = new Line(dx);
        var balance = new Balance(line);
        line.Left.SetBoundary(Pin + 1e5);
        while (line.Solver.Time < .5)
            balance.Advance();
        var front = line.Profile.Batches[0].End;
        line.Left.SetBoundary(Pin - 1e5);
        while (line.Solver.Time < 1)
            balance.Advance();
        Assert.That(line.Profile.Batches[0].End, Is.LessThan(front));
        balance.Check(1.2 * 1.201019e-5);
    }

    [TestCase(1)]
    [TestCase(2)]
    public void StationaryFrontSurvivesInitialization(int refinement)
    {
        var half = Speed((Density + Heavy.Density) / 2) / 210;
        var line = new Line(half, 0, true);
        var before = line.Profile;
        var dt = line.Solver.TimeStep;

        line.Solver.Initialize(line.Graph, new() { MaxSegmentLength = half / refinement });

        Assert.That(line.Solver.TimeStep, Is.EqualTo(dt / refinement));
        Assert.That(line.Profile.Batches.Select(x => x.Batch), Is.EqualTo(before.Batches.Select(x => x.Batch)));
        Assert.That(line.Profile.Batches[0].End, Is.EqualTo(half).Within(1e-11));
        Assert.That(line.Profile.HydraulicMass, Is.EqualTo(before.HydraulicMass).Within(1e-10));
    }

    [TestCase(1)]
    [TestCase(1.4)]
    public void MovingFrontAndNextLayerMatchUninterruptedRun(double factor)
    {
        var dx = factor * Speed((Density + Heavy.Density) / 2) / 210;
        var line = new Line(dx, 200, true);
        var clean = new Line(dx, 200, true);
        var dt = line.Solver.TimeStep;
        line.Solver.Step(dt, Tight);
        clean.Solver.Step(dt, Tight);
        var before = line.Profile;

        var resumed = new DynamicSolver(new HydraulicSolver());
        resumed.Initialize(line.Graph, new() { MaxSegmentLength = dx }, line.Solver.Time);
        Assert.That(resumed.GetBatchProfile(7).Batches, Is.EqualTo(before.Batches));
        Assert.That(resumed.GetBatchProfile(7).HydraulicMass, Is.EqualTo(before.HydraulicMass));
        resumed.Step(dt, Tight);
        clean.Solver.Step(dt, Tight);
        Assert.That(Bits(line.Graph, resumed), Is.EqualTo(Bits(clean.Graph, clean.Solver)));
        Assert.That(resumed.GetBatchProfile(7).Batches[0].End, Is.EqualTo(clean.Profile.Batches[0].End));
        Assert.That(line.Profile.Batches, Is.EqualTo(before.Batches));
    }

    [Test]
    public void LayeredHeadLoss()
    {
        const double rate = 200;
        var line = new Line(Speed((Density + Heavy.Density) / 2) / 210, rate, true);
        double Drop() => line.Pipe.InletFlow.Pressure - line.Pipe.OutletFlow.Pressure;
        double Half(double nu, double rho) => 128 * nu * (Speed((Density + Heavy.Density) / 2) / 210) * rate / (Math.PI * Math.Pow(Diameter, 4)) + rho * 9.81;
        var initial = Drop();
        Assert.That(initial, Is.EqualTo(Half(.001, Density) + Half(.002, Heavy.Density)).Within(1e-4));
        var grid = line.Solver.Grids.Single();
        line.Solver.Step(1);
        var warning = line.Solver.WaveSpeedWarnings.Single();
        Assert.That(warning.FrozenWaveSpeed, Is.EqualTo(grid.WaveSpeed));
        var mass = line.Profile.Batches.Sum(x => x.Batch.Mass);
        var volume = line.Profile.Batches[0].Batch.Mass / Density + line.Profile.Batches[1].Batch.Mass / Heavy.Density;
        Assert.That(warning.CurrentWaveSpeed, Is.EqualTo(Speed(mass / volume)).Within(1e-8));
        line.Solver.Step(24);
        Assert.That(line.Profile.Batches, Has.Count.EqualTo(1));
        Assert.That(line.Profile.Batches.Single().Batch.Fluid.Mixture.Fractions[1], Is.EqualTo(1));
        Assert.That(Drop(), Is.LessThan(initial));
        Assert.That(line.Solver.Grids.Single(), Is.EqualTo(grid));
    }
}
