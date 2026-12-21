using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Arcs;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Initialization;
using HydroNet.Solvers.Transport;
using NUnit.Framework;

namespace HydroNet.Solvers.Tests.Hydraulic;

public class CoupledSteadyTests
{
    private const double Pressure = 1e6;
    private static readonly OilPassport A = new(1, 1, 800, Pressure, null,
        new ViscosityData.Constant(1e-4), 2000, 260, 100);
    private static readonly OilPassport B = A with
    {
        Id = 2, SourceId = 2, Density = 900, HeatCapacity = 3000, Viscosity = new ViscosityData.Constant(2e-4)
    };
    private static readonly OilPropertiesModel Properties = new([A, B]);
    private static readonly OilMixture First = new([(A, 1)]);
    private static readonly OilMixture Second = new([(B, 1)]);

    [Test]
    public void ConvergeAndRestore()
    {
        using var cts = new CancellationTokenSource();
        var graph = NetworkWithMixer(byPressure: false);
        var pipe = (TestPipe)graph.Arcs[2].Model!;
        var sink = graph.Nodes[3].Model!;
        sink.CalcFlow = new Flow(Pressure, -8, 320, Second).Bind(Properties);
        pipe.InletFlow = new Flow(Pressure + 50, 8, 290, First).Bind(Properties);
        var initialState = sink.CalcFlow.State;
        var originalDensity = initialState.Density;
        var before = Flows(graph);
        var hydraulic = new HydraulicSolver();
        var solver = new StaticSolver(new GraphInitializer(Properties), hydraulic, new TransportSolver(Properties));
        var options = new StaticOptions();
        pipe.OnTransport = () =>
        {
            Assert.That(sink.CalcFlow.MassFlowRate, Is.EqualTo(-1700).Within(1e-8));
            cts.Cancel();
        };

        Assert.Throws<OperationCanceledException>(() => solver.Solve(graph, options, cts.Token));
        var after = Flows(graph);
        Assert.That(after, Is.EqualTo(before));
        var restored = sink.CalcFlow;
        Assert.That(restored.State.Density, Is.EqualTo(originalDensity));
        Assert.That(restored.State, Is.Not.SameAs(initialState));
        Assert.That(pipe.InletFlow.State.Density, Is.EqualTo(800).Within(1e-9));
        Assert.That(pipe.OutletFlow.PropertiesModel, Is.Null);
        Assert.That(() => pipe.OutletFlow.State, Throws.InvalidOperationException);

        pipe.OnTransport = null;
        var error = Assert.Throws<InvalidOperationException>(() => solver.Solve(graph, new() { MaxIterations = 1 }));
        TestContext.WriteLine(error!.Message);
        Assert.That(error.Message, Does.Contain("1").And.Contain("Па").And.Contain("кг/с")
            .And.Contain("К").And.Contain("дол").And.Contain("невяз"));
        Assert.That(Flows(graph), Is.EqualTo(before));
        Assert.That(sink.CalcFlow.State.Density, Is.EqualTo(originalDensity));
        Assert.That(sink.CalcFlow.State, Is.Not.SameAs(restored.State));
        Assert.That(pipe.OutletFlow.PropertiesModel, Is.Null);

        var result = solver.Solve(graph, options);
        var mixedDensity = sink.CalcFlow.State.Density;
        Assert.That(result.UnfedNodes, Is.Empty);
        Assert.That(mixedDensity, Is.EqualTo(850).Within(1e-8));
        Assert.That(sink.CalcFlow.MassFlowRate, Is.EqualTo(-1700).Within(1e-8));
        Assert.That(sink.CalcFlow.Temperature, Is.EqualTo(293.15 + 54000d / 4300).Within(1e-8));
        Assert.That(sink.CalcFlow.Mixture!.Fractions[A.Id], Is.EqualTo(8d / 17).Within(1e-12));
        Assert.That(hydraulic.CheckResiduals(graph, options.Hydraulic), Is.True);
        LogSolution(graph);
    }

    [Test]
    public void RedistributesLaminarInflowsAndRechecksNewMixture()
    {
        var graph = NetworkWithMixer(byPressure: true);
        var hydraulic = new HydraulicSolver();
        var solver = new StaticSolver(new GraphInitializer(Properties), hydraulic, new TransportSolver(Properties));
        // Даже при заведомо малых относительно допусков поправках первый перенос меняет сопротивления.
        var loose = new StaticOptions
        {
            PressureAccuracy = 1e6, MassFlowAccuracy = 100, TemperatureAccuracy = 100, FractionAccuracy = 1,
            MaxIterations = 1
        };
        var error = Assert.Throws<InvalidOperationException>(() => solver.Solve(graph, loose));
        Assert.That(error!.Message, Does.Contain("невяз"));
        TestContext.WriteLine(error.Message);

        solver.Solve(graph);
        double r1 = 128 * 1e-4 * 100 / (Math.PI * Math.Pow(0.1, 4));
        double r2 = 2 * r1;
        double w1 = r2 / (r1 + r2);
        double phi1 = (w1 / 800) / (w1 / 800 + (1 - w1) / 900);
        double nu = Math.Pow(phi1 * Math.Cbrt(1e-4) + (1 - phi1) * Math.Cbrt(2e-4), 3);
        double total = 10_000 / (r1 * r2 / (r1 + r2) + r1 * nu / 1e-4);
        var flows = graph.Arcs.Select(arc => arc.Model!.InletFlow).ToArray();
        Assert.That(flows[0].MassFlowRate / flows[1].MassFlowRate, Is.EqualTo(2).Within(1e-10));
        Assert.That(flows[2].MassFlowRate, Is.EqualTo(total).Within(1e-10));
        Assert.That(flows[2].Mixture!.Fractions[A.Id], Is.EqualTo(w1).Within(1e-10));
        Assert.That(flows[2].State.KinematicViscosity, Is.EqualTo(nu).Within(1e-14));
        foreach (var flow in flows)
        {
            double re = 4 * flow.MassFlowRate / (Math.PI * 0.1 * flow.State.Density * flow.State.KinematicViscosity);
            Assert.That(re, Is.InRange(1.001, 1999.999));
            TestContext.WriteLine($"Re = {re:G17}");
        }
        Assert.That(hydraulic.CheckResiduals(graph, new()), Is.True);
        LogSolution(graph);

        var arc = graph.Arcs[0].Model!;
        arc.InletFlow = arc.InletFlow with { Mixture = Second };
        arc.OutletFlow = arc.OutletFlow with { Mixture = Second };
        var before = Flows(graph);
        Assert.That(hydraulic.CheckResiduals(graph, new()), Is.False);
        Assert.That(Flows(graph), Is.EqualTo(before));
    }

    [Test]
    public void ChecksOriginalMassAndCompensatesFixedPressureFlow()
    {
        var graph = new Graph();
        var source = ProducerModel.FromPressure(1, Pressure, First, 300);
        var sink = ConsumerModel.FromPressure(2, Pressure);
        graph.AddNode(source);
        graph.AddNode(sink);
        foreach (double rate in new[] { 1e9, 2e-8, -1e9 })
            graph.AddArc(new BalancedArc(graph.Arcs.Count + 1, rate), 1, 2);
        var hydraulic = new HydraulicSolver();

        hydraulic.Solve(graph);

        Assert.That(source.CalcFlow.MassFlowRate, Is.EqualTo(2e-8));
        Assert.That(sink.CalcFlow.MassFlowRate, Is.EqualTo(-2e-8));
        Assert.That(hydraulic.CheckResiduals(graph, new()), Is.True);
        var wrong = new Graph();
        var zero = ConsumerModel.FromMassFlowRate(1, 0, Pressure);
        zero.CalcFlow = source.CalcFlow;
        wrong.AddNode(zero);
        wrong.AddNode(sink);
        foreach (var arc in graph.Arcs)
            wrong.AddArc(arc.Model!, 1, 2);
        Assert.That(hydraulic.CheckResiduals(wrong, new()), Is.False);
        Assert.That(zero.CalcFlow.MassFlowRate, Is.EqualTo(2e-8));
    }

    [Test]
    public void DetectsStaleJunctionPressureWithoutUpdatingPipeEnds()
    {
        var graph = NetworkWithMixer(byPressure: true);
        var hydraulic = new HydraulicSolver();
        new StaticSolver(new GraphInitializer(Properties), hydraulic, new TransportSolver(Properties)).Solve(graph);
        var junction = graph.Nodes[2].Model!;
        junction.CalcFlow = junction.CalcFlow with { Pressure = junction.CalcFlow.Pressure + 10 };
        var before = Flows(graph);

        Assert.That(hydraulic.CheckResiduals(graph, new()), Is.False);
        Assert.That(Flows(graph), Is.EqualTo(before));
    }

    [Test]
    public void ReportsFullPressureResidualWhenArcEndsDisagreeInMass()
    {
        var graph = NetworkWithMixer(byPressure: true);
        var hydraulic = new HydraulicSolver();
        new StaticSolver(new GraphInitializer(Properties), hydraulic, new TransportSolver(Properties)).Solve(graph);
        var first = graph.Arcs[0].Model!;
        first.OutletFlow = first.OutletFlow with { MassFlowRate = first.OutletFlow.MassFlowRate + 1 };
        var last = graph.Arcs[2].Model!;
        last.OutletFlow = last.OutletFlow with { Pressure = last.OutletFlow.Pressure + 7 };

        var residuals = HydraulicSolver.MeasureResiduals(graph);

        Assert.That(residuals.Mass, Is.EqualTo(double.PositiveInfinity));
        Assert.That(residuals.Pressure, Is.GreaterThanOrEqualTo(7));
        Assert.That(hydraulic.CheckResiduals(graph, new()), Is.False);

        last.OutletFlow = last.OutletFlow with { Temperature = last.OutletFlow.Temperature + 1 };
        Assert.That(() => hydraulic.CheckResiduals(graph, new()), Throws.ArgumentException);
    }

    [Test]
    public void MeasuresMissingFractionsAtBothEndsAndNodes()
    {
        var graph = NetworkWithMixer(byPressure: true);
        var pipe = graph.Arcs[0].Model!;
        var third = A with { Id = 3 };
        var blend = new OilMixture([(A, 0.5), (B, 0.5)]);
        pipe.InletFlow = new Flow(Pressure, 1, 300, blend);
        pipe.OutletFlow = new Flow(Pressure, 1, 300, First);
        var before = GraphSnapshot.Capture(graph);
        pipe.InletFlow = new Flow(Pressure + 3, 1, 300, new OilMixture([(third, 1)]));
        pipe.OutletFlow = pipe.OutletFlow with { MassFlowRate = -5 };
        var source = graph.Nodes[0].Model!;
        source.CalcFlow = source.CalcFlow with { Temperature = source.CalcFlow.Temperature + 2 };
        Assert.That(before.MaxChanges(graph), Is.EqualTo((3d, 6d, 2d, 1d)));
        var after = GraphSnapshot.Capture(graph);
        before.Restore(graph);
        Assert.That(after.MaxChanges(graph), Is.EqualTo((3d, 6d, 2d, 1d)));
    }

    [Test]
    public void UsesHydraulicToleranceForDiscardedMass()
    {
        // Two pairs of discarded counterflows of 7.5e-8 kg/s pass 1.5e-7 kg/s through each node.
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromMassFlowRate(1, 0, First, 300));
        graph.AddNode(ConsumerModel.FromPressure(2, Pressure));
        graph.AddArc(new BalancedArc(1, 7.5e-8), 1, 2);
        graph.AddArc(new BalancedArc(2, 7.5e-8), 1, 2);
        graph.AddArc(new BalancedArc(3, -7.5e-8), 1, 2);
        graph.AddArc(new BalancedArc(4, -7.5e-8), 1, 2);
        var solver = new StaticSolver(new GraphInitializer(Properties), new HydraulicSolver(), new TransportSolver(Properties));
        var before = Flows(graph);
        var options = new StaticOptions
        {
            Hydraulic = new() { FlowRateAccuracy = 1e-7 },
            Transport = new(ZeroFlow: 1e-7, BalanceTolerance: 1)
        };
        Assert.That(() => solver.Solve(graph, options),
            Throws.InvalidOperationException.With.Message.Contains("исключённый расход"));
        Assert.That(Flows(graph), Is.EqualTo(before));
        solver.Solve(graph, new()
        {
            Hydraulic = new() { FlowRateAccuracy = 2e-7 }, Transport = new(ZeroFlow: 1e-7)
        });
        Assert.That(graph.Nodes[1].Model!.CalcFlow.MassFlowRate, Is.Zero);
    }

    [TestCase(3_000, 3)]
    [TestCase(10_000, 150)]
    [TestCase(-10_000, 3)]
    [TestCase(25_000, 150)]
    [TestCase(77_777, 3)]
    [TestCase(123_456, 150)]
    public void IgnoresNoiseFlowInIdleDeadEndBranchWithDefaultOptions(double drop, double resistance)
    {
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pressure, First, 293.15));
        graph.AddNode(new JunctionModel(2));
        graph.AddNode(ConsumerModel.FromPressure(3, Pressure - drop));
        graph.AddNode(ConsumerModel.FromMassFlowRate(4, 0));
        graph.AddNode(ProducerModel.FromMassFlowRate(5, 2, Second, 313.15));
        graph.AddArc(new PipeModel(1, 1000, 0.4, 0.000125, 0), 1, 2);
        graph.AddArc(new PipeModel(2, 1000, 0.4, 0.000125, 0), 2, 3);
        var valve = new ValveModel(3, 0.5, resistance);
        graph.AddArc(valve, 2, 4);
        graph.AddArc(new PipeModel(4, 100, 0.2, 0.000125, 0), 5, 2);
        var hydraulic = new HydraulicSolver();
        var solver = new StaticSolver(new GraphInitializer(Properties), hydraulic, new TransportSolver(Properties));

        var result = solver.Solve(graph);

        Assert.That(valve.InletFlow.MassFlowRate, Is.Zero.Within(new HydraulicOptions().FlowRateAccuracy));
        Assert.That(result.UnfedNodes, Is.Empty);
        Assert.That(hydraulic.CheckResiduals(graph, new()), Is.True);
        // The junction mixes the second oil with the main stream regardless of the main flow direction.
        var junction = graph.Nodes[1].Model!.CalcFlow.Mixture!.Fractions;
        Assert.That(junction, Has.Count.EqualTo(2).And.ContainKey(B.Id));
        Assert.That(junction.Values.Sum(), Is.EqualTo(1).Within(1e-12));
    }

    [Test]
    public void ConvergesWithPumpBypassRecirculation()
    {
        const double fed = 30;
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, Pressure, First, 293.15));
        graph.AddNode(new JunctionModel(2));
        graph.AddNode(new JunctionModel(3));
        graph.AddNode(ConsumerModel.FromPressure(4, Pressure));
        graph.AddNode(ProducerModel.FromMassFlowRate(5, fed, Second, 313.15));
        graph.AddArc(new PipeModel(1, 500, 0.3, 0.000125, 0), 1, 2);
        graph.AddArc(new PumpModel(2, [60, -0.02, -1e-4]), 2, 3);
        var bypass = new ValveModel(3, 0.15, 20);
        graph.AddArc(bypass, 3, 2);
        graph.AddArc(new PipeModel(4, 2000, 0.3, 0.000125, 0), 3, 4);
        graph.AddArc(new PipeModel(5, 100, 0.2, 0.000125, 0), 5, 2);
        var hydraulic = new HydraulicSolver();
        var solver = new StaticSolver(new GraphInitializer(Properties), hydraulic, new TransportSolver(Properties));

        var result = solver.Solve(graph);

        Assert.That(result.UnfedNodes, Is.Empty);
        Assert.That(hydraulic.CheckResiduals(graph, new()), Is.True);
        var main = graph.Arcs[0].Model!.InletFlow.MassFlowRate;
        var recycle = bypass.InletFlow.MassFlowRate;
        var pump = graph.Arcs[1].Model!.InletFlow;
        var outlet = graph.Arcs[3].Model!.InletFlow;
        Assert.That(main, Is.GreaterThan(0));
        Assert.That(recycle, Is.GreaterThan(0.1 * outlet.MassFlowRate));
        Assert.That(pump.MassFlowRate, Is.EqualTo(main + fed + recycle).Within(1e-6));
        Assert.That(outlet.MassFlowRate, Is.EqualTo(main + fed).Within(1e-6));

        // Every batch leaves the recirculation loop at the rate it was fed, and so does the enthalpy.
        var fractions = outlet.Mixture!.Fractions;
        Assert.That(fractions[A.Id] * outlet.MassFlowRate, Is.EqualTo(main).Within(1e-6));
        Assert.That(fractions[B.Id] * outlet.MassFlowRate, Is.EqualTo(fed).Within(1e-6));
        double hA = Properties.CreateState(First, Pressure, 293.15).SpecificEnthalpy;
        double hB = Properties.CreateState(Second, Pressure, 313.15).SpecificEnthalpy;
        Assert.That(outlet.State.SpecificEnthalpy * outlet.MassFlowRate,
            Is.EqualTo(hA * main + hB * fed).Within(1e-6 * (Math.Abs(hA * main) + Math.Abs(hB * fed))));
        Assert.That(pump.Mixture!.Fractions[A.Id], Is.EqualTo(fractions[A.Id]).Within(1e-12));
        Assert.That(pump.Temperature, Is.EqualTo(outlet.Temperature).Within(1e-9));
        TestContext.WriteLine($"G = {main:G17}, {fed:G17}, рецикл {recycle:G17}, насос {pump.MassFlowRate:G17} кг/с, " +
            $"T = {outlet.Temperature:G17} К, w₁ = {fractions[A.Id]:G17}");
    }

    // Without demand the hydraulic solver leaves circulation noise of about 1e-9..1e-8 kg/s in a closed loop.
    // Each noise flow is below the zero-flow threshold, but two of them at one node add up above it.
    [TestCase(114)]
    [TestCase(152)]
    [TestCase(192)]
    public void AcceptsNoiseCirculationInStagnantLoop(int variant)
    {
        double drop = variant * 0.173;
        double diameter = 0.1 + 0.002 * variant;
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromPressure(1, 2e6, CompressibleFirst, 300));
        graph.AddNode(new JunctionModel(2));
        graph.AddNode(ConsumerModel.FromPressure(3, 1e6));
        graph.AddNode(new JunctionModel(4));
        graph.AddNode(new JunctionModel(5));
        graph.AddNode(new JunctionModel(6));
        graph.AddArc(new PipeModel(1, 1000, 0.3, 1e-4, 0), 1, 2);
        graph.AddArc(new PipeModel(2, 1000, 0.3, 1e-4, 0), 2, 3);
        graph.AddArc(new PipeModel(3, 500, diameter, 1e-4, 0), 2, 4);
        graph.AddArc(new PipeModel(4, 500, diameter, 1e-4, 0), 4, 5);
        graph.AddArc(new PipeModel(5, 700, diameter, 1e-4, drop), 5, 6);
        graph.AddArc(new PipeModel(6, 300, diameter, 1e-4, -drop), 6, 4);
        var hydraulic = new HydraulicSolver();
        var solver = new StaticSolver(new GraphInitializer(CompressibleProperties), hydraulic,
            new TransportSolver(CompressibleProperties));

        solver.Solve(graph);

        Assert.That(hydraulic.CheckResiduals(graph, new()), Is.True);
        foreach (var arc in graph.Arcs.Skip(2))
            Assert.That(arc.Model!.InletFlow.MassFlowRate, Is.Zero.Within(new HydraulicOptions().FlowRateAccuracy));
        Assert.That(graph.Nodes[2].Model!.CalcFlow.MassFlowRate,
            Is.EqualTo(-graph.Arcs[0].Model!.InletFlow.MassFlowRate).Within(1e-6));
    }

    // A low feed through a pump with a wide-open bypass gives a recirculation ratio of about 4e4,
    // so the cycle system returns fraction sums off by roughly 1e-12 from pure rounding.
    [Test]
    public void ConvergesWithHighRecirculationRatioAtLowFeed()
    {
        const double feed = 0.001;
        var graph = new Graph();
        graph.AddNode(ProducerModel.FromMassFlowRate(1, feed, CompressibleFirst, 300));
        graph.AddNode(new JunctionModel(2));
        graph.AddNode(new JunctionModel(3));
        graph.AddNode(ConsumerModel.FromPressure(4, 1e6));
        graph.AddNode(ProducerModel.FromMassFlowRate(5, feed, CompressibleSecond, 320));
        graph.AddArc(new PipeModel(1, 10, 0.2, 1e-4, 0), 1, 2);
        graph.AddArc(new PipeModel(5, 10, 0.2, 1e-4, 0), 5, 2);
        graph.AddArc(new PumpModel(2, [100.0, -0.01, -1e-3]), 2, 3);
        var bypass = new ValveModel(3, 0.2, 0.1);
        graph.AddArc(bypass, 3, 2);
        graph.AddArc(new PipeModel(4, 10, 0.2, 1e-4, 0), 3, 4);
        var solver = new StaticSolver(new GraphInitializer(CompressibleProperties), new HydraulicSolver(),
            new TransportSolver(CompressibleProperties));

        var result = solver.Solve(graph);

        Assert.That(result.UnfedNodes, Is.Empty);
        Assert.That(bypass.InletFlow.MassFlowRate, Is.GreaterThan(1e4 * feed));
        var outlet = graph.Arcs[4].Model!.InletFlow;
        Assert.That(outlet.MassFlowRate, Is.EqualTo(2 * feed).Within(1e-9));
        Assert.That(outlet.Mixture!.Fractions.Values.Sum(), Is.EqualTo(1).Within(1e-15));
        Assert.That(outlet.Mixture.Fractions[CompressibleA.Id], Is.EqualTo(0.5).Within(1e-6));
    }

    private static readonly OilPassport CompressibleA = new(11, 11, 850, 1e6, 1.5e9,
        new ViscosityData.Constant(1e-5), null, 260, 100);
    private static readonly OilPassport CompressibleB = CompressibleA with
    {
        Id = 12, SourceId = 12, Density = 900, Viscosity = new ViscosityData.Constant(5e-5)
    };
    private static readonly OilPropertiesModel CompressibleProperties = new([CompressibleA, CompressibleB]);
    private static readonly OilMixture CompressibleFirst = new([(CompressibleA, 1)]);
    private static readonly OilMixture CompressibleSecond = new([(CompressibleB, 1)]);

    [Test]
    public void RejectsInvalidAndInconsistentTolerances()
    {
        var solver = new StaticSolver(new GraphInitializer(Properties), new HydraulicSolver(), new TransportSolver(Properties));
        var graph = NetworkWithMixer(byPressure: true);
        var before = Flows(graph);
        foreach (var options in new StaticOptions[]
        {
            new() { MaxIterations = 0 }, new() { PressureAccuracy = double.PositiveInfinity },
            new() { TemperatureAccuracy = double.NaN }, new() { FractionAccuracy = 0 },
            new() { MassFlowAccuracy = 1e-9 }, new() { Transport = new(ZeroFlow: 1e-7) },
            new() { Hydraulic = new() { FlowRateAccuracy = double.NaN } },
            new() { Transport = new(ZeroFlow: double.NaN) }, new() { Transport = new(ZeroFlow: -1e-9) }
        })
            Assert.That(() => solver.Solve(graph, options), Throws.InstanceOf<ArgumentException>());
        Assert.That(Flows(graph), Is.EqualTo(before));

        // The coupled solver always replaces the transport balance tolerance with the hydraulic one.
        Assert.That(() => solver.Solve(graph, new() { Transport = new(BalanceTolerance: double.NaN) }), Throws.Nothing);
    }

    private static Graph NetworkWithMixer(bool byPressure)
    {
        var graph = new Graph();
        graph.AddNode(byPressure ? ProducerModel.FromPressure(1, Pressure + 10_000, First, 293.15)
            : ProducerModel.FromMassFlowRate(1, 800, First, 293.15));
        graph.AddNode(byPressure ? ProducerModel.FromPressure(2, Pressure + 10_000, Second, 313.15)
            : ProducerModel.FromMassFlowRate(2, 900, Second, 313.15));
        graph.AddNode(ConsumerModel.FromMassFlowRate(3, 0));
        graph.AddNode(ConsumerModel.FromPressure(4, Pressure));
        double diameter = byPressure ? 0.1 : 1;
        graph.AddArc(new PipeModel(1, 100, diameter, 0, 0), 1, 3);
        graph.AddArc(new PipeModel(2, 100, diameter, 0, 0), 2, 3);
        var outlet = new PipeModel(3, 100, diameter, 0, 0);
        graph.AddArc(byPressure ? outlet : new TestPipe(outlet), 3, 4);
        return graph;
    }

    private static Flow[] Flows(Graph graph) =>
        [.. graph.Nodes.Select(n => n.Model!.CalcFlow),
         .. graph.Arcs.SelectMany(a => new[] { a.Model!.InletFlow, a.Model.OutletFlow })];

    private static void LogSolution(Graph graph)
    {
        var sink = graph.Nodes[3].Model!.CalcFlow;
        var residuals = HydraulicSolver.MeasureResiduals(graph);
        TestContext.WriteLine($"G = {string.Join(", ", graph.Arcs.Select(a => a.Model!.InletFlow.MassFlowRate))} кг/с, " +
            $"p = {graph.Nodes[2].Model!.CalcFlow.Pressure:G17} Па, T = {sink.Temperature:G17} К, " +
            $"ρ = {sink.State.Density:G17}, ν = {sink.State.KinematicViscosity:G17}, " +
            $"w₁ = {sink.Mixture!.Fractions[A.Id]:G17}, невязки {residuals.Pressure:G17} Па, {residuals.Mass:G17} кг/с");
    }

    private sealed class TestPipe(PipeModel pipe) : IArcModel, IHydraulicSolver
    {
        public Action? OnTransport { get; set; }
        public long Id => pipe.Id;
        public Flow InletFlow { get => pipe.InletFlow; set => pipe.InletFlow = value; }
        public Flow OutletFlow { get => pipe.OutletFlow; set => pipe.OutletFlow = value; }
        public ArcParameters SolveHydraulic() => pipe.SolveSingleSegment();
        public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;
        public double GetOutletTemperature(double inletTemperature)
        {
            OnTransport?.Invoke();
            return inletTemperature;
        }
    }

    private sealed class BalancedArc(long id, double rate) : IArcModel, IHydraulicSolver
    {
        public long Id => id;
        public Flow InletFlow { get; set; } = new(Pressure, rate);
        public Flow OutletFlow { get; set; } = new(Pressure, rate);
        public ArcParameters SolveHydraulic() => new(0, 1, -1, -1);
        public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;
        public double GetOutletTemperature(double inletTemperature) => inletTemperature;
    }
}
