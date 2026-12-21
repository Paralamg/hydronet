using HydroNet.Abstractions.Fluids;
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

public class WaveBatchRollbackTests
{
    private static readonly OilPassport Heavy = Oil with { Id = 2, Density = 960, Viscosity = new ViscosityData.Constant(2e-5) };

    private sealed class Probe : IFluidPropertiesModel
    {
        private readonly OilPropertiesModel _model = new([Oil, Heavy]);
        public bool SupportsConcurrentEvaluation => true;
        public bool CanCacheSpecificEnthalpy => true;
        public Action<IFluidMixture, double>? OnState;
        public void Validate(IFluidMixture mixture) => _model.Validate(mixture);
        public IFluidMixture CreateMixture(IReadOnlyDictionary<long, double> fractions) => _model.CreateMixture(fractions);
        public double Temperature(IFluidMixture mixture, double h) => _model.Temperature(mixture, h);

        public IFluidState CreateState(IFluidMixture mixture, double p, double t)
        {
            OnState?.Invoke(mixture, p);
            return _model.CreateState(mixture, p, t);
        }
    }

    private sealed class Run
    {
        public readonly Probe Model = new();
        public readonly Graph Graph = new();
        public readonly DynamicSolver Solver = new(new HydraulicSolver());
        public readonly PipeModel[] Pipes;

        public Run(int degree)
        {
            Graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
            Graph.AddNode(ConsumerModel.FromMassFlowRate(2, 20));
            Pipes = [new(7, Horizontal(10000, 100), PipeMode.Wave, Wall),
                new(8, Horizontal(11000, 100), PipeMode.Wave, Wall)];
            foreach (var pipe in Pipes)
                Graph.AddArc(pipe, 1, 2);
            Bind(Graph);
            new HydraulicSolver().Solve(Graph, Tight);
            foreach (var pipe in Pipes)
            {
                pipe.InletFlow = pipe.InletFlow.Bind(Model);
                pipe.OutletFlow = pipe.OutletFlow.Bind(Model);
            }
            foreach (var node in Graph.Nodes)
                node.Model!.CalcFlow = node.Model.CalcFlow.Bind(Model);
            var heavy = new WaveFluid(new OilMixture([(Heavy, 1)]), Temperature + 2);
            var fill = new WaveFill(WaveFillUnit.Mass, [new(heavy, 1)]);
            Solver.Initialize(Graph, new()
            {
                MaxSegmentLength = degree == 1 ? 500 : 10,
                MaxDegreeOfParallelism = degree, WaveSpeedTolerance = 0,
                InitialBatches = new Dictionary<long, WaveFill> { [7] = fill, [8] = fill }
            });
            Solver.Step(Solver.TimeStep);
        }

        public long[] Bits()
        {
            var values = new List<double> { Solver.Time, Solver.TimeStep };
            void Add(Flow flow)
            {
                values.AddRange([flow.Pressure, flow.MassFlowRate, flow.Temperature]);
                foreach (var pair in flow.Mixture!.Fractions.OrderBy(p => p.Key))
                    values.AddRange([pair.Key, pair.Value]);
            }
            foreach (var node in Graph.Nodes)
                Add(node.Model!.CalcFlow);
            foreach (var pipe in Pipes)
            {
                Add(pipe.InletFlow);
                Add(pipe.OutletFlow);
                values.AddRange(pipe.ProfileCoordinates);
                values.AddRange(pipe.Pressures);
                values.AddRange(pipe.MassFlowRates);
                values.AddRange(ProfileValues(Solver.GetBatchProfile(pipe.Id)));
            }
            foreach (var warning in Solver.WaveSpeedWarnings)
                values.AddRange([warning.ArcId, warning.FrozenWaveSpeed, warning.CurrentWaveSpeed]);
            return values.Select(BitConverter.DoubleToInt64Bits).ToArray();
        }
    }

    private static IEnumerable<double> ProfileValues(WaveBatchProfile profile)
    {
        yield return profile.HydraulicMass;
        yield return profile.RelativeMassError;
        foreach (var position in profile.Batches)
        {
            yield return position.Start;
            yield return position.End;
            yield return position.Batch.Mass;
            yield return position.Batch.Fluid.Temperature;
            foreach (var pair in position.Batch.Fluid.Mixture.Fractions.OrderBy(p => p.Key))
            {
                yield return pair.Key;
                yield return pair.Value;
            }
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ParallelRefreshJoinsWorkersBeforeRollback(bool cancel)
    {
        var run = new Run(2);
        var clean = new Run(2);
        var before = run.Bits();
        using var source = new CancellationTokenSource();
        using var barrier = new Barrier(2);
        var arrived = 0;
        var exited = 0;
        run.Model.OnState = (mixture, pressure) =>
        {
            if (pressure <= StandardConditions.Pressure || mixture.Fractions.Count != 2 ||
                Interlocked.Increment(ref arrived) > 2)
                return;
            if (!barrier.SignalAndWait(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("Трубы обновлялись последовательно.");
            Interlocked.Increment(ref exited);
            if (cancel)
                source.Cancel();
            else
                throw new ArithmeticException("Ошибка при обновлении ячейки");
        };
        void Attempt() => run.Solver.Step(2 * run.Solver.TimeStep, token: source.Token);
        if (cancel)
            Assert.Throws<OperationCanceledException>(Attempt);
        else
            Assert.Throws<ArithmeticException>(Attempt);
        run.Model.OnState = null;
        Assert.That(exited, Is.EqualTo(2));
        Assert.That(run.Bits(), Is.EqualTo(before));
        run.Solver.Step(2 * run.Solver.TimeStep);
        clean.Solver.Step(2 * clean.Solver.TimeStep);
        Assert.That(run.Bits(), Is.EqualTo(clean.Bits()));
    }

    [TestCase(1, false)]
    [TestCase(1, true)]
    [TestCase(2, false)]
    [TestCase(2, true)]
    public void RollbackAfterTransport(int degree, bool cancel)
    {
        var run = new Run(degree);
        var clean = new Run(degree);
        var solver = run.Solver;
        var dt = solver.TimeStep;
        Assert.That(solver.WaveSpeedWarnings, Has.Count.EqualTo(2));
        if (degree > 1)
        {
            Assert.That(solver.Grids.Sum(g => g.CharacteristicSegments), Is.GreaterThanOrEqualTo(1536));
            Assert.That(solver.Grids.All(g => g.RemainderLength > 0), Is.True);
        }
        var snapshot = solver.GetBatchProfile(7);
        var held = ProfileValues(snapshot).Select(BitConverter.DoubleToInt64Bits).ToArray();
        var before = run.Bits();
        using var source = new CancellationTokenSource();
        var index = cancel ? 1 : 0;
        var target = run.Pipes[index];
        var previousMass = solver.GetBatchProfile(target.Id).Batches[0].Batch.Mass;
        var rate = target.InletFlow.MassFlowRate;
        // При сборе предупреждений модель получает среднее давление всего профиля.
        run.Model.OnState = (mixture, pressure) =>
        {
            if (mixture.Fractions.Count != 2 || pressure != target.Pressures.Average())
                return;
            var addedMass = solver.GetBatchProfile(target.Id).Batches[0].Batch.Mass - previousMass;
            Assert.That(addedMass, Is.GreaterThan(1.5 * dt * rate));
            if (cancel)
                source.Cancel();
            else
                throw new ArithmeticException("Ошибка свойств средней смеси");
        };
        void Attempt() => solver.Step(2 * dt, token: source.Token);
        if (cancel)
            Assert.Throws<OperationCanceledException>(Attempt);
        else
            Assert.Throws<ArithmeticException>(Attempt);
        run.Model.OnState = null;
        Assert.That(run.Bits(), Is.EqualTo(before));
        for (var i = 0; i < 2; i++)
        {
            solver.Step(dt);
            clean.Solver.Step(dt);
            Assert.That(run.Bits(), Is.EqualTo(clean.Bits()));
        }
        Assert.That(ProfileValues(snapshot).Select(BitConverter.DoubleToInt64Bits), Is.EqualTo(held));
    }
}
