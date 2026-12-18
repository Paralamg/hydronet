using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;
using HydroNet.Fluids.Oil;
using HydroNet.Network;
using HydroNet.Solvers;
using NUnit.Framework;

namespace HydroNet.Models.Tests;

public class PipeModelTests
{
    private static readonly TestOil Oil = new(KinematicViscosity);

    private const double Diameter = 0.4;
    private const double KinematicViscosity = 20e-6;
    private const double InletPressure = 1_000_000;
    private const double OutletPressure = 750_000;

    // Эталонные перепады получены из dunlop_combiner<isaev> и формулы импульса victorsouth/pde_solvers.
    [TestCase(0.0, 100062.0)]
    [TestCase(0.5, 100062.048875)]
    [TestCase(1.0, 100062.1955)]
    [TestCase(1000.0, 100257.5)]
    [TestCase(2000.0, 100453.0)]
    [TestCase(3000.0, 100969.84151952853)]
    [TestCase(-3000.0, 99154.158480471466)]
    [TestCase(4000.0, 102040.56521795999)]
    [TestCase(80000.0, 491156.90418178495)]
    [TestCase(-80000.0, -291032.90418178495)]
    public void PressureDropMatchesYuzhaninReference(double reynolds, double expectedDrop)
    {
        var pipe = CreatePipe(FlowAt(reynolds));

        var equation = pipe.SolveHydraulic();
        var pressureDrop = InletPressure - OutletPressure - equation.Factor;

        Assert.That(pressureDrop, Is.EqualTo(expectedDrop).Within(1e-8));
    }

    [TestCase(0.5)]
    [TestCase(1000)]
    [TestCase(3000)]
    [TestCase(-3000)]
    [TestCase(80000)]
    [TestCase(-80000)]
    public void AnalyticalDerivativesMatchCentralDifferences(double reynolds)
    {
        var flowRate = FlowAt(reynolds);
        var pipe = CreatePipe(flowRate);
        var equation = pipe.SolveHydraulic();

        var flowStep = Math.Abs(flowRate) * 1e-4;
        // Гидростатический перепад компенсирован, чтобы не терять точность при малом трении.
        var plus = CreatePipe(flowRate + flowStep, InletPressure - 100062).SolveHydraulic().Factor;
        var minus = CreatePipe(flowRate - flowStep, InletPressure - 100062).SolveHydraulic().Factor;
        var flowDerivative = (plus - minus) / (2 * flowStep);

        pipe.InletFlow = pipe.InletFlow with { Pressure = InletPressure + 1 };
        var inletPlus = pipe.SolveHydraulic().Factor;
        pipe.InletFlow = pipe.InletFlow with { Pressure = InletPressure - 1 };
        var inletMinus = pipe.SolveHydraulic().Factor;
        pipe.InletFlow = pipe.InletFlow with { Pressure = InletPressure };

        pipe.OutletFlow = pipe.OutletFlow with { Pressure = OutletPressure + 1 };
        var outletPlus = pipe.SolveHydraulic().Factor;
        pipe.OutletFlow = pipe.OutletFlow with { Pressure = OutletPressure - 1 };
        var outletMinus = pipe.SolveHydraulic().Factor;

        Assert.That(flowDerivative, Is.EqualTo(equation.FlowRateDerivative).Within(1e-4).Percent);
        Assert.That((inletPlus - inletMinus) / 2, Is.EqualTo(equation.InletPressureDerivative).Within(1e-9));
        Assert.That((outletPlus - outletMinus) / 2, Is.EqualTo(equation.OutletPressureDerivative).Within(1e-9));
    }

    [Test]
    public void ZeroFlowHasHydrostaticDropAndZeroFlowDerivative()
    {
        var pipe = CreatePipe(0);

        Assert.That(pipe.SolveHydraulic().FlowRateDerivative, Is.Zero);
        Assert.That(pipe.InletFlow, Is.EqualTo(Oil.At(InletPressure, 0)));
        Assert.That(pipe.OutletFlow, Is.EqualTo(Oil.At(OutletPressure, 0)));
    }

    [Test]
    public void ConstructorRejectsZeroDiameter()
    {
        Assert.Catch<ArgumentException>(() => new PipeModel(1, 1000, 0, 0.000125, 12));
    }

    [Test]
    public void StaticSolverFindsOutletPressureForPrescribedFlow()
    {
        var flowRate = FlowAt(3000);
        var inlet = new NodeModel(2, NodeBorderType.Pressure, new(InletPressure, 0));
        var outlet = new NodeModel(3, NodeBorderType.MassFlowRate, new(OutletPressure, -flowRate));
        var graph = new Graph();
        graph.AddNode(inlet);
        graph.AddNode(outlet);
        graph.AddArc(CreatePipe(flowRate), inlet.Id, outlet.Id);

        Oil.Fill(graph);
        new HydraulicSolver().Solve(graph, new HydraulicOptions { MaxIterations = 1 });

        Assert.That(outlet.CalcFlow.Pressure, Is.EqualTo(InletPressure - 100969.84151952853).Within(1e-8));
        Assert.That(inlet.CalcFlow.MassFlowRate, Is.EqualTo(flowRate).Within(1e-12));
    }

    // Условия из IncreasesPressureLoss_WithIncreasingFlowRate (pde_solvers/testing/test_iso_nonbaro_hydro.h).
    // Эталон в Па рассчитан на функции сопротивления Южанина с девятью шагами Эйлера.
    [TestCase(0.1, 3715.9844428617507)]
    [TestCase(0.3, 30804.362319812179)]
    [TestCase(0.5, 83794.752854534425)]
    [TestCase(0.7, 162661.85581929144)]
    public void StaticSolverPressureDropMatchesYuzhaninReference(double flowRate, double expectedDrop)
    {
        var oil = new TestOil(1e-6);
        flowRate *= 850;
        const double inletPressure = 5_000_000;
        const double pressureTolerance = 1e-8;
        var producer = ProducerModel.FromPressure(1, inletPressure, oil.Mixture, 300);
        var consumer = ConsumerModel.FromMassFlowRate(2, flowRate);
        var pipe = new PipeModel(id: 3, length: 1000, diameter: 0.5, equivalentRoughness: 0.125e-3,
            elevationDifference: 0)
        {
            InletFlow = new Flow(inletPressure, flowRate),
            OutletFlow = new Flow(inletPressure, flowRate)
        };
        var graph = new Graph();
        graph.AddNode(producer);
        graph.AddNode(consumer);
        graph.AddArc(pipe, producer.Id, consumer.Id);

        oil.Fill(graph);
        new HydraulicSolver().Solve(graph, new HydraulicOptions
        {
            PressureAccuracy = pressureTolerance,
            FlowRateAccuracy = 1e-12
        });

        var pressureDrop = producer.CalcFlow.Pressure - consumer.CalcFlow.Pressure;
        Assert.That(pressureDrop, Is.EqualTo(expectedDrop).Within(pressureTolerance));
    }

    private static readonly OilPassport SegLight = new(1, 1, 800, 1e6, 1e9,
        new ViscosityData.Constant(1e-5), 2000, 260, 100);
    private static readonly OilPassport SegHeavy = new(2, 1, 900, 1e6, 2e9,
        new ViscosityData.Constant(8e-5), 2000, 260, 100);
    private static readonly OilPropertiesModel SegProperties = new([SegLight, SegHeavy]);
    private static readonly OilMixture SegMix = new([(SegLight, 8d / 17), (SegHeavy, 9d / 17)]);

    private static PipeModel CreateSegmented(double segmentLength, double length = 1000,
        IReadOnlyList<ElevationPoint>? elevations = null, double multiplier = 1.15)
    {
        var geometry = new PipeGeometry(length, 0.1, 0.0001, segmentLength,
            elevations ?? [new(0, 0), new(length, 12)]);
        var pipe = new PipeModel(1, geometry, PipeMode.QuasiSteady, null, multiplier);
        var flow = new Flow(1e6, 0, 293.15, SegMix).Bind(SegProperties);
        pipe.InletFlow = flow;
        pipe.OutletFlow = flow;
        return pipe;
    }

    [TestCase(100.0, 10, 100.0)]
    [TestCase(300.0, 4, 250.0)]
    [TestCase(2000.0, 1, 1000.0)]
    [TestCase(1000.0, 1, 1000.0)]
    public void SegmentCountEdges(double requested, int count, double step)
    {
        var pipe = CreateSegmented(requested);

        Assert.That(pipe.SegmentCount, Is.EqualTo(count));
        Assert.That(pipe.Coordinates, Has.Count.EqualTo(count + 1));
        Assert.That(pipe.Coordinates[1] - pipe.Coordinates[0], Is.EqualTo(step).Within(1e-9));
        Assert.That(pipe.Coordinates[^1], Is.EqualTo(1000).Within(1e-9));
    }

    [Test]
    public void HeightsInterpolated()
    {
        var pipe = CreateSegmented(250, 1000, [new(0, 0), new(500, 10), new(1000, -10)]);

        Assert.That(pipe.Heights, Has.Count.EqualTo(5));
        Assert.That(pipe.Heights, Is.EqualTo(new[] { 0.0, 5, 10, 0, -10 }).Within(1e-12));
    }

    [TestCase(1.0)]
    [TestCase(-3.0)]
    [TestCase(0.0)]
    public void SegmentLawMatchesPipeLaw(double g)
    {
        var pipe = CreateSegmented(250, 1000, [new(0, 0), new(500, 10), new(1000, -10)]);
        var state = SegProperties.CreateState(SegMix, 1.1e6, 293.15);

        var actual = pipe.SolveSegment(1, 1.2e6, 1.0e6, g);

        var expected = MassFlowLaws.Pipe(0.2e6, g, state, 0.1, 250, 0.0001, 5, 1.15);
        Assert.That(actual, Is.EqualTo(expected));
    }

    [TestCase(2.25)]
    [TestCase(-2.25)]
    [TestCase(22.5)]
    public void SegmentTangents(double g)
    {
        var pipe = CreateSegmented(250);
        const double pin = 1.2e6, pout = 0.8e6;
        var actual = pipe.SolveSegment(2, pin, pout, g);
        double Step(double x) => 1e-5 * Math.Max(1, Math.Abs(x));
        double Diff(Func<double, double> f, double x) => (f(x + Step(x)) - f(x - Step(x))) / (2 * Step(x));

        var dG = Diff(x => pipe.SolveSegment(2, pin, pout, x).Factor, g);
        var dIn = Diff(x => pipe.SolveSegment(2, x, pout, g).Factor, pin);
        var dOut = Diff(x => pipe.SolveSegment(2, pin, x, g).Factor, pout);

        Assert.That(actual.FlowRateDerivative, Is.EqualTo(dG).Within(Step(dG)));
        Assert.That(actual.InletPressureDerivative, Is.EqualTo(dIn).Within(Step(dIn)));
        Assert.That(actual.OutletPressureDerivative, Is.EqualTo(dOut).Within(Step(dOut)));
    }

    [Test]
    public void SingleSegmentMatchesLegacyLaw()
    {
        var pipe = CreateSegmented(5000, 1000);
        pipe.InletFlow = pipe.InletFlow with { Pressure = 1.2e6, MassFlowRate = 5 };
        pipe.OutletFlow = pipe.OutletFlow with { Pressure = 0.9e6, MassFlowRate = 5 };

        Assert.That(pipe.SolveSegment(0, 1.2e6, 0.9e6, 5), Is.EqualTo(pipe.SolveHydraulic()));
        Assert.That(((IZeroFlowLinearization)pipe).GetZeroFlowSlope(1e5),
            Is.EqualTo(pipe.GetSegmentZeroFlowSlope(0, 1.2e6, 0.9e6, 1e5)));
    }

    [Test]
    public void MultiSegmentPipeRejectsWholePipeSolve()
    {
        var pipe = CreateSegmented(250);

        Assert.Throws<InvalidOperationException>(() => pipe.SolveHydraulic());
        Assert.Throws<InvalidOperationException>(() => ((IZeroFlowLinearization)pipe).GetZeroFlowSlope(1e5));
    }

    [Test]
    public void LegacyConstructorUnchanged()
    {
        var pipe = CreatePipe(1);

        Assert.That(pipe.SegmentCount, Is.EqualTo(1));
        Assert.That(pipe.Mode, Is.EqualTo(PipeMode.QuasiSteady));
        Assert.That(pipe.Wall, Is.Null);
        Assert.That(pipe.Heights, Is.EqualTo(new[] { 0.0, 12 }));
        Assert.That(pipe.HasProfile, Is.False);
        Assert.That(pipe.Pressures, Is.Empty);
        Assert.That(pipe.MassFlowRates, Is.Empty);
    }

    [Test]
    public void SteadyProfileStored()
    {
        var pipe = CreateSegmented(250);

        pipe.SetSteadyProfile([5e6, 4e6, 3e6, 2e6, 1e6], [10, 20, 40, 30]);

        Assert.That(pipe.HasProfile, Is.True);
        Assert.That(pipe.Pressures, Is.EqualTo(new[] { 5e6, 4e6, 3e6, 2e6, 1e6 }));
        Assert.That(pipe.MassFlowRates, Is.EqualTo(new[] { 10.0, 15, 30, 35, 30 }));
        Assert.That(pipe.GetPointPressure(2), Is.EqualTo(3e6));
        Assert.That(pipe.GetSegmentMassFlowRate(2), Is.EqualTo(40));
    }

    [Test]
    public void ClearProfileReturnsToNoProfile()
    {
        var pipe = CreateSegmented(250);
        pipe.SetSteadyProfile([5e6, 4e6, 3e6, 2e6, 1e6], [10, 20, 40, 30]);

        pipe.ClearProfile();

        Assert.That(pipe.HasProfile, Is.False);
        Assert.That(pipe.Pressures, Is.Empty);
        Assert.That(pipe.MassFlowRates, Is.Empty);
        Assert.Throws<InvalidOperationException>(() => pipe.GetPointPressure(0));
        Assert.Throws<InvalidOperationException>(() => pipe.GetSegmentMassFlowRate(0));
        Assert.That(pipe.ClearProfile, Throws.Nothing);
        pipe.SetSteadyProfile([5e6, 4e6, 3e6, 2e6, 1e6], [1, 1, 1, 1]);
        Assert.That(pipe.HasProfile, Is.True);
    }

    [Test]
    public void SteadyProfileValidated()
    {
        var pipe = CreateSegmented(500);

        Assert.Throws<InvalidOperationException>(() => pipe.GetPointPressure(0));
        Assert.Catch<ArgumentException>(() => pipe.SetSteadyProfile([5e6, 4e6], [1, 2]));
        Assert.Catch<ArgumentException>(() => pipe.SetSteadyProfile([5e6, 4e6, 3e6], [1]));
        Assert.Catch<ArgumentException>(() => pipe.SetSteadyProfile([5e6, double.NaN, 3e6], [1, 2]));
        Assert.Catch<ArgumentException>(() => pipe.SetSteadyProfile([5e6, 0, 3e6], [1, 2]));
        Assert.Catch<ArgumentException>(() => pipe.SetSteadyProfile([5e6, 4e6, 3e6], [1, double.PositiveInfinity]));
        Assert.That(pipe.HasProfile, Is.False);
    }

    [Test]
    public void InvalidGeometry()
    {
        PipeModel Make(double dx, params ElevationPoint[] points) =>
            new PipeModel(1, new PipeGeometry(1000, 0.1, 0.0001, dx, points));

        Assert.Catch<ArgumentException>(() => Make(100, new(1, 0), new(1000, 0)));
        Assert.Catch<ArgumentException>(() => Make(100, new(0, 0), new(900, 0)));
        Assert.Catch<ArgumentException>(() => Make(100, new(0, 0), new(500, 0), new(500, 1), new(1000, 0)));
        Assert.Catch<ArgumentException>(() => Make(100, new(0, 0), new(600, 0), new(500, 1), new(1000, 0)));
        Assert.Catch<ArgumentException>(() => Make(0, new(0, 0), new(1000, 0)));
        Assert.Catch<ArgumentException>(() => Make(-5, new(0, 0), new(1000, 0)));
        Assert.Catch<ArgumentException>(() => Make(100, new ElevationPoint(0, 0)));
        Assert.Catch<ArgumentException>(() => Make(100, new(0, 0), new(1000, double.NaN)));
        Assert.DoesNotThrow(() => Make(100, new(0, 0), new(1000, 0)));
    }

    [Test]
    public void InvalidWall()
    {
        var geometry = new PipeGeometry(1000, 0.1, 0.0001, 100, [new(0, 0), new(1000, 0)]);

        Assert.Catch<ArgumentException>(() => new PipeModel(1, geometry, PipeMode.Wave, new PipeWall(0, 2e11, 0.3)));
        Assert.Catch<ArgumentException>(() => new PipeModel(1, geometry, PipeMode.Wave, new PipeWall(0.01, 0, 0.3)));
        Assert.Catch<ArgumentException>(() => new PipeModel(1, geometry, PipeMode.Wave, new PipeWall(0.01, 2e11, 0.6)));
        Assert.Catch<ArgumentException>(() => new PipeModel(1, geometry, (PipeMode)0));
        Assert.DoesNotThrow(() => new PipeModel(1, geometry, PipeMode.Wave, new PipeWall(0.01, 2e11, 0.3)));
    }

    private static double FlowAt(double reynolds) =>
        850 * reynolds * KinematicViscosity * (Math.PI * Diameter * Diameter / 4) / Diameter;

    private static PipeModel CreatePipe(double flowRate, double outletPressure = OutletPressure) =>
        new(id: 1, length: 1000, diameter: Diameter, equivalentRoughness: 0.000125,
            elevationDifference: 12,
            resistanceMultiplier: 1.15)
        {
            InletFlow = Oil.At(InletPressure, flowRate),
            OutletFlow = Oil.At(outletPressure, flowRate)
        };

    private sealed class NodeModel(long id, NodeBorderType borderType, Flow flow) : INodeModel
    {
        public long Id { get; } = id;
        public bool IsProducer => false;
        public NodeBorderType BorderType { get; } = borderType;
        public Flow Flow { get; } = flow;
        public Flow CalcFlow { get; set; }
    }
}
