using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Pipes;
using HydroNet.Abstractions.Waves;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Network;
using NUnit.Framework;
using static HydroNet.Solvers.Tests.Dynamic.DynamicSolverTests;

namespace HydroNet.Solvers.Tests.Dynamic;

public class WavePreparationTests
{
    [TestCase(2)]
    [TestCase(int.MaxValue)]
    public void ScheduleCoversCellsOnce(int degree)
    {
        int[] counts = [0, 1, 8193, 2];
        var probes = counts.Select(n => new Probe(n)).ToArray();
        WavePreparationPlan.Build(probes.Select(p => p.Port()).ToArray(),
            probes.Select(p => p.Grid).ToArray(), degree).BeginStep(1, default);

        foreach (var probe in probes)
        {
            var visits = probe.Visits;
            Assert.That(visits, Is.All.EqualTo(1));
            Assert.That(probe.Finished, Is.True);
            Assert.That(probe.Boundaries, Is.EqualTo(probe.Starts.Where(i => i > 0).Order()));
        }
        Assert.That(probes[2].Boundaries, Is.Not.Empty);
    }

    [Test]
    public void MixedPortsKeepOrder()
    {
        var calls = new List<string>();
        var a = new Probe(8, calls, "A");
        var b = new Probe(9, calls, "B");
        WavePreparationPlan.Build([a.Port(), new OtherPort(calls), b.Port()], [a.Grid, b.Grid], 2, 1)
            .BeginStep(1, default);
        string[] expectedOrder = ["begin A", "finish A", "other", "begin B", "finish B"];
        Assert.That(calls, Is.EqualTo(expectedOrder));
    }

    [Test]
    public void OrdinaryWaveBetweenGroupsConsumesItsOwnGrid()
    {
        var calls = new List<string>();
        var a = new Probe(8, calls, "A");
        var ordinary = new OrdinaryProbe(3, calls);
        var b = new Probe(13, calls, "B");
        WavePreparationPlan.Build([a.Port(), ordinary.Port(), b.Port()], [a.Grid, ordinary.Grid, b.Grid], 2, 1)
            .BeginStep(1, default);

        string[] expected = ["begin A", "finish A", "ordinary", "begin B", "finish B"];
        Assert.That(calls, Is.EqualTo(expected));
        Assert.That(a.Visits, Is.All.EqualTo(1));
        Assert.That(b.Visits, Is.All.EqualTo(1));
    }

    [Test]
    public void InvalidDegree()
    {
        var solver = new DynamicSolver(new HydraulicSolver());
        Assert.Catch<ArgumentException>(() => solver.Initialize(Line(false).Graph, Options(-1)));
    }

    [Test]
    public void ReinitializeReplacesPlan()
    {
        var solver = new DynamicSolver(new HydraulicSolver());
        var old = ObservedLine(true);
        solver.Initialize(old.Graph, Options(2));
        var before = old.Pipe.ProfileBits();
        var state = Bits(old.Graph, solver);
        var next = ObservedLine();
        solver.Initialize(next.Graph, Options(4));
        next.Outlet.SetBoundary(0);
        solver.Step(solver.TimeStep);
        Assert.That(old.Pipe.Preparations, Is.Zero);
        Assert.That(next.Pipe.Preparations, Is.EqualTo(1));
        Assert.That(old.Pipe.ProfileBits(), Is.EqualTo(before));
        Assert.That(Bits(old.Graph, solver)[..^1], Is.EqualTo(state[..^1]));
        Assert.That(solver.Grids, Has.Count.EqualTo(1));
    }

    [Test]
    public void FirstFailureFollowsPipeAndPointOrder()
    {
        var firstError = new InvalidOperationException("boundary");
        var failures = 0;
        var a = new Probe(8)
        {
            OnRange = start =>
            {
                if (start > 0)
                {
                    Interlocked.Increment(ref failures);
                    throw new InvalidOperationException("interior");
                }
            },
            OnBoundary = _ => throw firstError
        };
        var b = new Probe(4) { OnBegin = () => throw new InvalidOperationException("later pipe") };
        var plan = WavePreparationPlan.Build([a.Port(), b.Port()], [a.Grid, b.Grid], 2, 1);
        var thrown = Assert.Catch(() => plan.BeginStep(1, default));
        Assert.That(thrown, Is.SameAs(firstError));
        Assert.That(failures, Is.EqualTo(2));
    }

    [Test]
    public void FirstInteriorFailureWinsAfterSuccessfulBoundaries()
    {
        var firstError = new InvalidOperationException("point 5");
        var laterError = new InvalidOperationException("point 7");
        var failures = 0;
        var probe = new Probe(8)
        {
            OnRange = start =>
            {
                if (start is 4 or 6)
                {
                    Interlocked.Increment(ref failures);
                    throw start == 4 ? firstError : laterError;
                }
            }
        };
        var plan = WavePreparationPlan.Build([probe.Port()], [probe.Grid], 2, 1);
        var thrown = Assert.Catch(() => plan.BeginStep(1, default));
        Assert.That(failures, Is.EqualTo(2));
        Assert.That(probe.Boundaries, Is.EqualTo(new[] { 2, 4 }));
        Assert.That(thrown, Is.SameAs(firstError));
    }

    [Test]
    public void SourceFailureSkipsUnreadyBoundary()
    {
        var failure = new InvalidOperationException();
        var probe = new Probe(8)
        {
            OnSources = start =>
            {
                if (start > 0)
                    throw failure;
            }
        };
        var plan = WavePreparationPlan.Build([probe.Port()], [probe.Grid], 2, 1);
        Assert.That(Assert.Catch(() => plan.BeginStep(1, default)), Is.SameAs(failure));
        Assert.That(probe.Boundaries, Is.Empty);
    }

    [Test]
    public void CancellationWaitsForWorkersBeforeRestoringLayer()
    {
        var line = ObservedLine();
        var solver = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(line.Graph, Options(2));
        Assert.That(solver.PreparationBoundaryCount, Is.Positive);
        using var source = new CancellationTokenSource();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(10);
        var first = 0;
        var released = false;
        line.Pipe.OnRange = _ =>
        {
            if (Interlocked.Exchange(ref first, 1) != 0)
                return;
            entered.Set();
            released = release.Wait(timeout);
        };
        var cancel = Task.Factory.StartNew(() =>
        {
            if (!entered.Wait(timeout))
                throw new TimeoutException();
            try
            {
                source.Cancel();
            }
            finally
            {
                release.Set();
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        var thrown = Assert.Catch(() => solver.Step(solver.TimeStep, token: source.Token));
        Assert.That(cancel.Wait(timeout), Is.True);
        Assert.That(released, Is.True);
        Assert.That(thrown, Is.TypeOf<OperationCanceledException>());
        Assert.That(line.Pipe.WorkersAtRestore, Is.Zero);
    }

    [Test]
    public void CancelAndRetry() => CheckRetry(true);

    [Test]
    public void FailSecondInnerStepAndRetry() => CheckRetry(false);

    private static void CheckRetry(bool cancel)
    {
        var line = ObservedLine();
        var clean = ObservedLine();
        var solver = new DynamicSolver(new HydraulicSolver());
        var reference = new DynamicSolver(new HydraulicSolver());
        solver.Initialize(line.Graph, Options(2));
        reference.Initialize(clean.Graph, Options(2));
        line.Outlet.SetBoundary(0);
        clean.Outlet.SetBoundary(0);
        var before = Bits(line.Graph, solver);
        var profile = line.Pipe.ProfileBits();
        var duration = 2 * solver.TimeStep;
        using var source = new CancellationTokenSource();
        var failure = new InvalidOperationException();
        line.Pipe.OnRange = start =>
        {
            if (start != 0 || line.Pipe.Preparations != 2)
                return;
            if (cancel)
                source.Cancel();
            else
                throw failure;
        };

        var thrown = Assert.Catch(() => solver.Step(duration, token: source.Token));
        if (cancel)
        {
            Assert.That(thrown, Is.TypeOf<OperationCanceledException>());
            Assert.That(((OperationCanceledException)thrown!).CancellationToken, Is.EqualTo(source.Token));
        }
        else
            Assert.That(thrown, Is.SameAs(failure));
        Assert.That(line.Pipe.ActiveWorkers, Is.Zero);
        Assert.That(Bits(line.Graph, solver), Is.EqualTo(before));
        Assert.That(line.Pipe.ProfileBits(), Is.EqualTo(profile));

        solver.Step(duration);
        reference.Step(duration);
        Assert.That(Bits(line.Graph, solver), Is.EqualTo(Bits(clean.Graph, reference)));
        Assert.That(line.Pipe.ProfileBits(), Is.EqualTo(clean.Pipe.ProfileBits()));
        Assert.That(WarningBits(solver), Is.EqualTo(WarningBits(reference)));
    }

    [Test]
    public void SerialAndHybridMatch([Values(1, 2, 4, 6)] int degree, [Values] bool mixed)
    {
        var reference = Line(mixed);
        var actual = Line(mixed);
        var serial = new DynamicSolver(new HydraulicSolver());
        var hybrid = new DynamicSolver(new HydraulicSolver());
        serial.Initialize(reference.Graph, Options(1));
        hybrid.Initialize(actual.Graph, Options(degree));
        Assert.That(hybrid.PreparationBoundaryCount > 0, Is.EqualTo(degree > 1));
        reference.Outlet.SetBoundary(0);
        actual.Outlet.SetBoundary(0);
        for (var i = 0; i < 4; i++)
        {
            serial.Step(serial.TimeStep);
            hybrid.Step(hybrid.TimeStep);
            Assert.That(Bits(actual.Graph, hybrid), Is.EqualTo(Bits(reference.Graph, serial)));
            Assert.That(WarningBits(hybrid), Is.EqualTo(WarningBits(serial)));
        }
    }

    private static IEnumerable<long> WarningBits(DynamicSolver solver) =>
        solver.WaveSpeedWarnings.SelectMany(w => new[] { w.ArcId,
            BitConverter.DoubleToInt64Bits(w.FrozenWaveSpeed), BitConverter.DoubleToInt64Bits(w.CurrentWaveSpeed) });

    private static WaveOptions Options(int degree) =>
        new() { MaxSegmentLength = 2, MaxDegreeOfParallelism = degree, WaveSpeedTolerance = 0 };

    private static (Graph Graph, ConsumerModel Outlet) Line(bool mixed, ObservedPipe? observed = null)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pin, Mix, Temperature));
        double[] lengths = mixed ? [1, 3, 10000, 50] : [10000];
        for (var i = 0; i < lengths.Length; i++)
        {
            var outlet = ConsumerModel.FromMassFlowRate(i + 2, 10);
            graph.AddNode(outlet);
            IPipeArc pipe = lengths[i] == 10000 && observed is not null
                ? observed
                : WavePipe(i + 10, Horizontal(lengths[i], lengths[i]));
            graph.AddArc(pipe, 1, i + 2);
        }
        Bind(graph);
        new HydraulicSolver().Solve(graph, Tight);
        return (graph, (ConsumerModel)graph.Nodes[^1].Model!);
    }

    private static (Graph Graph, ConsumerModel Outlet, ObservedPipe Pipe) ObservedLine(bool mixed = false)
    {
        var pipe = new ObservedPipe(WavePipe(mixed ? 12 : 10, Horizontal(10000, 10000)));
        var (graph, outlet) = Line(mixed, pipe);
        return (graph, outlet, pipe);
    }

    private sealed class ObservedPipe(PipeModel pipe) : IPipeArc, IRangedWaveArc
    {
        private IRangedWaveArc _wave = null!;
        private int _activeWorkers;
        public int ActiveWorkers => Volatile.Read(ref _activeWorkers);
        public int Preparations { get; private set; }
        public Action<int>? OnRange { get; set; }
        public long[] ProfileBits() =>
            pipe.Pressures.Concat(pipe.MassFlowRates).Select(BitConverter.DoubleToInt64Bits).ToArray();

        public object CreateCalculation(CalculationKind kind)
        {
            var calculation = pipe.CreateCalculation(kind);
            if (calculation is not IRangedWaveArc wave)
                return calculation;
            _wave = wave;
            return this;
        }

        public void BeginPreparation()
        {
            Preparations++;
            _wave.BeginPreparation();
        }

        public void PrepareRange(int start, int end, out bool sourcesReady)
        {
            Interlocked.Increment(ref _activeWorkers);
            try
            {
                _wave.PrepareRange(start, end, out sourcesReady);
                OnRange?.Invoke(start);
            }
            finally
            {
                Interlocked.Decrement(ref _activeWorkers);
            }
        }

        public long Id => pipe.Id;
        public Flow InletFlow { get => pipe.InletFlow; set => pipe.InletFlow = value; }
        public Flow OutletFlow { get => pipe.OutletFlow; set => pipe.OutletFlow = value; }
        public bool HasProfile => pipe.HasProfile;
        public bool HasWaveProfile => pipe.HasWaveProfile;
        public IFluidMixture GetOutletMixture(IFluidMixture mixture) => pipe.GetOutletMixture(mixture);
        public double GetOutletTemperature(double temperature) => pipe.GetOutletTemperature(temperature);
        public bool IsWave => _wave.IsWave;
        public bool IsFrozen => _wave?.IsFrozen == true;
        public bool HasDecoupledEnds => _wave.HasDecoupledEnds;
        public double EstimateWaveSpeed() => _wave.EstimateWaveSpeed();
        public WaveGrid Build(double timeStep) => _wave.Build(timeStep);
        public ISegmentedArc SteadyView => _wave.SteadyView;
        public void SaveLayer() => _wave.SaveLayer();
        public int? WorkersAtRestore { get; private set; }

        public void RestoreLayer()
        {
            WorkersAtRestore ??= ActiveWorkers;
            _wave.RestoreLayer();
        }

        public double CurrentWaveSpeed() => _wave.CurrentWaveSpeed();
        public void Activate() => _wave.Activate();
        public WaveEnds PrepareStep() => _wave.PrepareStep();
        public void CompleteStep(double p, double g, double q, double h) => _wave.CompleteStep(p, g, q, h);
        public void PrepareBoundary(int point) => _wave.PrepareBoundary(point);
        public WaveEnds FinishPreparation() => _wave.FinishPreparation();
    }

    private sealed class OtherPort(List<string> calls) : ITwoPortArc
    {
        public void BeginStep(double timeStep) => calls.Add("other");
        public bool HasDecoupledEnds => false;
        public PortLinearization Linearize(double p, double q) => throw new NotSupportedException();
        public void Correct(double p, double q) => throw new NotSupportedException();
        public void CompleteStep() => throw new NotSupportedException();
    }

    private class OrdinaryProbe(int count, List<string>? calls) : IWaveArc
    {
        public WaveGrid Grid => new(1, 1, 1, count, 0);
        protected List<string>? Calls { get; } = calls;

        public WaveTwoPort Port()
        {
            var (graph, _) = Line(false);
            return new WaveTwoPort(graph.Arcs[0].Model!, this);
        }

        public bool IsWave => true;
        public bool IsFrozen => true;
        public bool HasDecoupledEnds => true;
        public double EstimateWaveSpeed() => 1;
        public WaveGrid Build(double timeStep) => Grid;
        public ISegmentedArc SteadyView => throw new NotSupportedException();
        public void SaveLayer() => throw new NotSupportedException();
        public void RestoreLayer() => throw new NotSupportedException();
        public double CurrentWaveSpeed() => 1;
        public void Activate() => throw new NotSupportedException();
        public virtual WaveEnds PrepareStep()
        {
            Calls?.Add("ordinary");
            return default;
        }

        public void CompleteStep(double p, double g, double q, double h) => throw new NotSupportedException();
    }

    private sealed class Probe(int count, List<string>? calls = null, string name = "")
        : OrdinaryProbe(count, calls), IRangedWaveArc
    {
        public override WaveEnds PrepareStep() => throw new NotSupportedException();
        public int[] Visits { get; } = new int[count];
        public List<int> Boundaries { get; } = [];
        public System.Collections.Concurrent.ConcurrentBag<int> Starts { get; } = [];
        public bool Finished { get; private set; }

        public Action? OnBegin { get; init; }
        public Action<int>? OnSources { get; init; }
        public Action<int>? OnRange { get; init; }
        public Action<int>? OnBoundary { get; init; }

        public void BeginPreparation()
        {
            OnBegin?.Invoke();
            Calls?.Add($"begin {name}");
        }

        public void PrepareRange(int start, int end, out bool sourcesReady)
        {
            sourcesReady = false;
            OnSources?.Invoke(start);
            sourcesReady = true;
            OnRange?.Invoke(start);
            Starts.Add(start);
            for (var i = start; i < end; i++)
                Interlocked.Increment(ref Visits[i]);
        }

        public void PrepareBoundary(int point)
        {
            OnBoundary?.Invoke(point);
            Boundaries.Add(point);
        }

        public WaveEnds FinishPreparation()
        {
            Calls?.Add($"finish {name}");
            Finished = true;
            return default;
        }
    }
}
