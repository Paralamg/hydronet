using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Pipes;
using HydroNet.Abstractions.Waves;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Models.Pipes.Wave;
using HydroNet.Network;
using HydroNet.Solvers.Hydraulic;
using NUnit.Framework;

namespace HydroNet.Models.Tests.Pipes.Wave;

public class WavePipeTests
{
    private const double Diameter = 0.5, Roughness = 1e-4, Viscosity = 1e-5, Density = 850, BulkModulus = 1.5e9;
    private const double ReferencePressure = 101325, Temperature = 300;
    private static readonly PipeWall Wall = new(0.008, 2e11, 0.28);
    private static readonly OilPassport Oil = new(1, 1, Density, ReferencePressure, BulkModulus,
        new ViscosityData.Constant(Viscosity), 2000, 260, 100);
    private static readonly OilPassport RigidOil = Oil with { BulkModulus = null };

    // The steady profile is solved to 1e-6 Pa; equilibrium must hold to ten times that.
    private static readonly HydraulicOptions Tight = new()
    {
        PressureAccuracy = 1e-6, FlowRateAccuracy = 1e-12, RelativeAccuracy = 0, MaxIterations = 100
    };
    private const double PressureTolerance = 10 * 1e-6;
    private static readonly double Area = Math.PI * Diameter * Diameter / 4;

    [Test]
    public void RangePreparationMatchesSerial([Values(0.5, 1.0, 1.5, 8.0, 8.5)] double lengthInCells,
        [Values(50.0, -50.0)] double flow)
    {
        var (_, pipe) = Steady(Horizontal(1000, 100), flow, Oil, Wall);
        var serial = pipe.NewWave();
        var ranged = (IRangedWaveArc)pipe.NewWave();
        var step = pipe.Length / lengthInCells / serial.EstimateWaveSpeed();
        serial.Build(step);
        var grid = ranged.Build(step);
        var n = grid.CharacteristicSegments;
        Assert.That(n, Is.EqualTo((int)lengthInCells));
        Assert.That(grid.RemainderLength > 0, Is.EqualTo(lengthInCells > n));

        serial.Activate();
        var expected = serial.PrepareStep();
        serial.CompleteStep(5.1e6, flow + 1, 5e6, flow);
        var pressures = pipe.Pressures;
        var flows = pipe.MassFlowRates;

        ranged.Activate();
        ranged.BeginPreparation();
        if (n >= 3)
        {
            ranged.PrepareRange(0, 1);
            ranged.PrepareRange(1, n - 1);
            ranged.PrepareRange(n - 1, n);
            ranged.PrepareBoundary(1);
            ranged.PrepareBoundary(n - 1);
        }
        else if (n > 0)
            ranged.PrepareRange(0, n);
        var actual = ranged.FinishPreparation();
        AssertBits(actual.InletFlow, expected.InletFlow);
        AssertBits(actual.InletByInlet, expected.InletByInlet);
        AssertBits(actual.InletByOutlet, expected.InletByOutlet);
        AssertBits(actual.OutletFlow, expected.OutletFlow);
        AssertBits(actual.OutletByInlet, expected.OutletByInlet);
        AssertBits(actual.OutletByOutlet, expected.OutletByOutlet);

        ranged.CompleteStep(5.1e6, flow + 1, 5e6, flow);
        var actualPressures = pipe.Pressures;
        var actualFlows = pipe.MassFlowRates;
        for (var i = 0; i < pressures.Count; i++)
        {
            AssertBits(actualPressures[i], pressures[i]);
            AssertBits(actualFlows[i], flows[i]);
        }

        static void AssertBits(double actual, double expected) =>
            Assert.That(BitConverter.DoubleToInt64Bits(actual), Is.EqualTo(BitConverter.DoubleToInt64Bits(expected)));
    }

    [Test]
    public void SpeedCheckAllocatesNothingForPureOil()
    {
        var (_, pipe) = Steady(Horizontal(1000, 100), 50, Oil, Wall);
        var wave = pipe.NewWave();
        wave.Build(0.5);
        wave.CurrentWaveSpeed();

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
            wave.CurrentWaveSpeed();
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
    }

    [Test]
    public void WaveSpeedFormula()
    {
        var model = new OilPropertiesModel([Oil]);
        var density = model.EvaluateDensity(new OilMixture([(Oil, 1)]), ReferencePressure, Temperature);

        // At the reference pressure ρ = 850 and β_ρ = 1/K exactly.
        var betaWall = 0.5 * (1 - 0.28 * 0.28) / (2e11 * 0.008);
        var expected = 1 / Math.Sqrt(850 * (1 / 1.5e9 + betaWall));

        Assert.That(WaveSpeed.Compute(density, Diameter, Wall), Is.EqualTo(expected).Within(1e-9).Percent);
        Assert.That(expected, Is.EqualTo(1110).Within(5));
        Assert.That(WaveSpeed.Compute(density, Diameter, null),
            Is.EqualTo(Math.Sqrt(1.5e9 / 850)).Within(1e-9).Percent);
    }

    [Test]
    public void WaveRequiresWallOrCompressibility()
    {
        var rigid = new OilPropertiesModel([RigidOil]).EvaluateDensity(new OilMixture([(RigidOil, 1)]), 1e6, Temperature);
        Assert.Throws<InvalidOperationException>(() => WaveSpeed.Compute(rigid, Diameter, null));
        Assert.That(WaveSpeed.Compute(rigid, Diameter, Wall), Is.GreaterThan(0));

        var (_, pipe) = Steady(Horizontal(1000, 100), 50, RigidOil, wall: null);
        var wavePipe = pipe.NewWave();
        Assert.Throws<InvalidOperationException>(() => wavePipe.Build(0.1));
        Assert.That(wavePipe.IsFrozen, Is.False);
    }

    [Test]
    public void BuildRequiresProfile()
    {
        var pipe = new PipeModel(7, Horizontal(1000, 100), PipeMode.Wave, Wall);
        var wavePipe = pipe.NewWave();
        Assert.That(wavePipe.IsWave, Is.True);
        Assert.Throws<InvalidOperationException>(() => wavePipe.EstimateWaveSpeed());
        Assert.Throws<InvalidOperationException>(() => wavePipe.Build(0.01));
        Assert.Throws<InvalidOperationException>(wavePipe.Activate);
        Assert.Throws<InvalidOperationException>(() => wavePipe.PrepareStep());

        var (_, steady) = Steady(Horizontal(1000, 100), 50, Oil, Wall, PipeMode.QuasiSteady);
        Assert.That(steady.CreateCalculation(CalculationKind.Wave), Is.Not.InstanceOf<IWaveArc>());
    }

    [TestCase(0.0)]
    [TestCase(-1.0)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    public void BuildRejectsInvalidTimeStep(double timeStep)
    {
        var (_, pipe) = Steady(Horizontal(1000, 100), 50, Oil, Wall);
        Assert.Throws<ArgumentOutOfRangeException>(() => pipe.NewWave().Build(timeStep));
    }

    [Test]
    public void ActivateAndDeactivate()
    {
        var (_, pipe) = Steady(Horizontal(1000, 100), 50, Oil, Wall);
        var wavePipe = pipe.NewWave();
        wavePipe.Build(0.05);
        Assert.That(wavePipe.IsFrozen, Is.False, "a built pipe is not the profile source yet");
        Assert.That(pipe.HasWaveProfile, Is.False);
        wavePipe.Activate();
        Assert.That(wavePipe.IsFrozen, Is.True);
        Assert.That(pipe.HasWaveProfile, Is.True);

        var other = pipe.NewWave();
        other.Build(0.05);
        other.Activate();
        Assert.That(wavePipe.IsFrozen, Is.False, "another wave pipe of the description takes over");

        var flows = Enumerable.Range(0, pipe.SegmentCount).Select(pipe.Steady().GetSegmentMassFlowRate).ToArray();
        var pressures = Enumerable.Range(0, pipe.SegmentCount + 1).Select(pipe.Steady().GetPointPressure).ToArray();
        pipe.SetSteadyProfile(pressures, flows);
        Assert.That(other.IsFrozen, Is.False);
        Assert.Throws<InvalidOperationException>(() => other.PrepareStep());

        other.Activate();
        pipe.ClearProfile();
        Assert.That(other.IsFrozen, Is.False);
    }

    [Test]
    public void GridMatchesLayout()
    {
        var (_, pipe) = Steady(Horizontal(12_300, 1000), 300, Oil, Wall);
        var wavePipe = pipe.NewWave();
        var speed = wavePipe.EstimateWaveSpeed();
        var grid = wavePipe.Build(0.5);
        var layout = WaveGridLayout.Create(12_300, speed, 0.5);
        Assert.Multiple(() =>
        {
            Assert.That(grid, Is.EqualTo(new WaveGrid(7, speed, layout.CellLength, layout.CharacteristicSegments,
                layout.RemainderLength)));
            Assert.That(grid.RemainderLength, Is.GreaterThan(0));
            Assert.That(wavePipe.HasDecoupledEnds, Is.True);
        });
    }

    [Test]
    public void CommensuratePipeHasNoRemainder()
    {
        var (_, pipe) = Steady(Horizontal(10_000, 1000), 300, Oil, Wall);
        var wavePipe = pipe.NewWave();
        var grid = wavePipe.Build(1000 / wavePipe.EstimateWaveSpeed());
        Assert.That(grid.CharacteristicSegments, Is.EqualTo(10));
        Assert.That(grid.RemainderLength, Is.Zero);
    }

    [Test]
    public void ShortPipeIsSingleBoxSegment()
    {
        var (_, pipe) = Steady(Horizontal(150, 50), 300, Oil, Wall);
        var wavePipe = pipe.NewWave();
        var grid = wavePipe.Build(0.5);
        wavePipe.Activate();
        var ends = wavePipe.PrepareStep();
        Assert.Multiple(() =>
        {
            Assert.That(grid.CharacteristicSegments, Is.Zero);
            Assert.That(grid.RemainderLength, Is.EqualTo(150));
            Assert.That(wavePipe.HasDecoupledEnds, Is.False);
            Assert.That(ends.InletByOutlet, Is.Not.Zero);
            Assert.That(ends.OutletByInlet, Is.Not.Zero);
            Assert.That(pipe.ProfileCoordinates, Is.EqualTo(new[] { 0.0, 150.0 }));
        });
    }

    [Test]
    public void RemainderKeepsEndsDecoupled()
    {
        var (_, pipe) = Steady(Horizontal(12_300, 1000), 300, Oil, Wall);
        var wavePipe = pipe.NewWave();
        wavePipe.Build(0.5);
        wavePipe.Activate();
        var ends = wavePipe.PrepareStep();
        Assert.That(ends.InletByOutlet, Is.Zero);
        Assert.That(ends.OutletByInlet, Is.Zero);
        Assert.That(ends.InletByInlet, Is.GreaterThan(0));
        Assert.That(ends.OutletByOutlet, Is.LessThan(0));
    }

    [Test]
    public void SteadyViewSegmentsFollowWaveGrid()
    {
        var (_, pipe) = Steady(Horizontal(12_300, 1000), 300, Oil, Wall);
        var wavePipe = pipe.NewWave();
        var grid = wavePipe.Build(0.5);
        var view = wavePipe.SteadyView;
        Assert.Multiple(() =>
        {
            Assert.That(view.HasProfile, Is.True);
            Assert.That(view.SegmentCount, Is.EqualTo(grid.CharacteristicSegments + 1), "cells and the remainder");
            Assert.That(view.GetPointPressure(0), Is.EqualTo(pipe.Pressures[0]));
            Assert.That(view.GetSegmentMassFlowRate(0), Is.EqualTo(300).Within(1e-9));
        });

        // The frozen law of a segment: dp − ρgΔz − friction, with ∂/∂p_in = 1 and ∂/∂p_out = −1.
        var law = view.SolveSegment(0, 5e6, 4.99e6, 300);
        Assert.Multiple(() =>
        {
            Assert.That(law.InletPressureDerivative, Is.EqualTo(1));
            Assert.That(law.OutletPressureDerivative, Is.EqualTo(-1));
            Assert.That(law.FlowRateDerivative, Is.LessThan(0));
            Assert.That(view.SolveSegment(0, 5e6, 5e6, 0).FlowRateDerivative, Is.LessThan(0));
        });
    }

    [Test]
    public void SteadyViewProfileWritesWaveLayerNotDescription()
    {
        var (_, pipe) = Steady(Horizontal(12_300, 1000), 300, Oil, Wall);
        var description = pipe.Pressures.ToArray();
        var wavePipe = pipe.NewWave();
        wavePipe.Build(0.5);
        var view = wavePipe.SteadyView;
        var count = view.SegmentCount;
        var pressures = Enumerable.Range(0, count + 1).Select(i => 5e6 - 10.0 * i).ToArray();
        var flows = Enumerable.Repeat(250.0, count).ToArray();

        view.SetSteadyProfile(pressures, flows);

        Assert.Multiple(() =>
        {
            Assert.That(pipe.HasWaveProfile, Is.False);
            Assert.That(pipe.Pressures, Is.EqualTo(description));
            Assert.That(Enumerable.Range(0, count + 1).Select(view.GetPointPressure), Is.EqualTo(pressures));
            Assert.That(view.GetSegmentMassFlowRate(count - 1), Is.EqualTo(250));
            Assert.Throws<NotSupportedException>(view.ClearProfile);
        });
        wavePipe.Activate();
        Assert.That(pipe.Pressures[0], Is.EqualTo(5e6));
        Assert.That(pipe.MassFlowRates[^1], Is.EqualTo(250));
    }

    [Test]
    public void SteadyReadsWaveCellsAndRemainderWithoutPerPointAllocations()
    {
        var (_, pipe) = Steady(Horizontal(1000, 100), 0, Oil, Wall);
        var wave = pipe.NewWave();
        wave.Build(400 / wave.EstimateWaveSpeed());
        wave.SteadyView.SetSteadyProfile([1000, 1400, 1000, 2000], [0, 20, 60]);
        wave.Activate();
        var steady = pipe.Steady();
        var pressures = new double[11];
        var flows = new double[10];
        _ = steady.GetPointPressure(0);
        _ = steady.GetSegmentMassFlowRate(0);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var k = 10; k >= 0; k--)
        {
            pressures[k] = steady.GetPointPressure(k);
            if (k < 10)
                flows[k] = steady.GetSegmentMassFlowRate(k);
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.That(pressures, Is.EqualTo(new double[] { 1000, 1100, 1200, 1300, 1400, 1300, 1200, 1100, 1000, 1500, 2000 }).Within(1e-10));
        // Wave point flows are 0, 10, 40, 60 kg/s. Each steady segment uses its endpoint mean.
        Assert.That(flows, Is.EqualTo(new[] { 1.25, 3.75, 6.25, 8.75, 13.75, 21.25, 28.75, 36.25, 45, 55 }).Within(1e-10));
        Assert.That(allocated, Is.Zero);
    }

    [Test]
    public void ProfileCoordinatesFollowWaveGrid()
    {
        var (_, pipe) = Steady(Horizontal(12_300, 1000), 300, Oil, Wall);
        Assert.That(pipe.ProfileCoordinates, Is.EqualTo(pipe.Coordinates));
        var wavePipe = pipe.NewWave();
        var grid = wavePipe.Build(0.5);
        wavePipe.Activate();
        var coordinates = pipe.ProfileCoordinates;
        Assert.Multiple(() =>
        {
            Assert.That(coordinates, Has.Count.EqualTo(grid.CharacteristicSegments + 2));
            Assert.That(coordinates[1], Is.EqualTo(grid.SegmentLength));
            Assert.That(coordinates[^2], Is.EqualTo(grid.CharacteristicSegments * grid.SegmentLength).Within(1e-9));
            Assert.That(coordinates[^1], Is.EqualTo(12_300));
            Assert.That(pipe.Pressures, Has.Count.EqualTo(coordinates.Count));
            Assert.That(pipe.MassFlowRates, Has.Count.EqualTo(coordinates.Count));
        });
    }

    [TestCase(1e-3)]
    [TestCase(1e-6)]
    public void TinyRemainderStaysFinite(double fraction)
    {
        var (_, pipe) = Steady(Horizontal(10_000, 1000), 300, Oil, Wall);
        var wavePipe = pipe.NewWave();
        var dt = 10_000 / ((10 + fraction) * wavePipe.EstimateWaveSpeed());
        var grid = wavePipe.Build(dt);
        wavePipe.Activate();
        Assert.That(grid.CharacteristicSegments, Is.EqualTo(10));
        Assert.That(grid.RemainderLength, Is.GreaterThan(0));
        var (inlet, outletFlow) = (pipe.Pressures[0], 300.0);

        for (var step = 0; step < 20; step++)
        {
            StepWithInletPressureAndOutletFlow(wavePipe, inlet, step < 5 ? outletFlow : 0);
            Assert.That(pipe.Pressures, Is.All.Matches<double>(p => double.IsFinite(p) && p > 0), $"step {step}");
            Assert.That(pipe.MassFlowRates, Is.All.Matches<double>(double.IsFinite), $"step {step}");
        }
    }

    [Test]
    public void EquilibriumHorizontalWithFlow() =>
        AssertEquilibrium(Steady(Horizontal(10_000, 1000), 300, Oil, Wall).Pipe);

    [Test]
    public void EquilibriumInclinedAtRest()
    {
        var geometry = new PipeGeometry(5000, Diameter, Roughness, 500,
            [new ElevationPoint(0, 0), new ElevationPoint(5000, 80)]);
        var (_, pipe) = Steady(geometry, 0, Oil, Wall);
        Assert.That(pipe.MassFlowRates, Is.All.EqualTo(0).Within(1e-10));
        AssertEquilibrium(pipe);
    }

    [Test]
    public void EquilibriumUnevenSlopes()
    {
        var geometry = new PipeGeometry(10_000, Diameter, Roughness, 700,
        [
            new ElevationPoint(0, 0), new ElevationPoint(2300, 40), new ElevationPoint(5100, -25),
            new ElevationPoint(8000, 10), new ElevationPoint(10_000, 5)
        ]);
        AssertEquilibrium(Steady(geometry, 250, Oil, Wall).Pipe);
    }

    [Test]
    public void EquilibriumWithReverseFlow()
    {
        var geometry = new PipeGeometry(8000, Diameter, Roughness, 1000,
            [new ElevationPoint(0, 0), new ElevationPoint(3000, 15), new ElevationPoint(8000, -20)]);
        var (_, pipe) = Steady(geometry, -200, Oil, Wall);
        Assert.That(pipe.MassFlowRates, Is.All.LessThan(0));
        AssertEquilibrium(pipe);
    }

    [Test]
    public void EquilibriumSingleSegment()
    {
        var (_, pipe) = Steady(Horizontal(1000, 2000), 300, Oil, Wall);
        Assert.That(pipe.SegmentCount, Is.EqualTo(1));
        AssertEquilibrium(pipe);
    }

    [Test]
    public void NegativePressureRejected()
    {
        // Uphill pipe: the outlet static pressure is low, so the rarefaction from closing the inlet
        // drives the upper points below zero while the inlet itself stays positive.
        var geometry = new PipeGeometry(10_000, Diameter, Roughness, 1000,
            [new ElevationPoint(0, 0), new ElevationPoint(10_000, 150)]);
        var (_, pipe) = Steady(geometry, 100, Oil, Wall, inletPressure: 15e5);
        var wavePipe = BuildOnGeometryGrid(pipe);
        var outletPressure = pipe.Pressures[^1];

        for (var step = 0; step < 3 * pipe.SegmentCount; step++)
        {
            var pressures = pipe.Pressures.ToArray();
            var flows = pipe.MassFlowRates.ToArray();
            var inlet = pipe.InletFlow;
            WaveEnds ends;
            try
            {
                ends = wavePipe.PrepareStep();
            }
            catch (InvalidOperationException)
            {
                Assert.That(step, Is.GreaterThan(0));
                Assert.That(pipe.Pressures, Is.EqualTo(pressures));
                Assert.That(pipe.MassFlowRates, Is.EqualTo(flows));
                Assert.That(pipe.InletFlow, Is.EqualTo(inlet));
                Assert.That(wavePipe.IsFrozen, Is.True);
                return;
            }

            // Closed inlet: zero flow fixes the inlet pressure through the inlet law.
            var inletPressure = -ends.InletFlow / ends.InletByInlet;
            var outletFlow = ends.OutletFlow + ends.OutletByOutlet * outletPressure;
            wavePipe.CompleteStep(inletPressure, 0, outletPressure, outletFlow);
        }

        Assert.Fail("The rarefaction wave did not produce a non-positive pressure.");
    }

    [TestCase(0.5)] // Re ≈ 150, laminar branch of λ(Re)
    [TestCase(10.0)] // Re ≈ 3000, transition branch
    public void EquilibriumLaminarAndTransition(double massFlowRate) =>
        AssertEquilibrium(Steady(Horizontal(10_000, 1000), massFlowRate, Oil, Wall).Pipe);

    [Test]
    public void PrepareStepMatchesDirectCellSourcesBitwise()
    {
        var geometry = new PipeGeometry(6000, Diameter, Roughness, 1000,
            [new ElevationPoint(0, 0), new ElevationPoint(2000, 12), new ElevationPoint(5000, -3),
                new ElevationPoint(6000, 5)]);
        var (_, pipe) = Steady(geometry, 50, Oil, Wall);
        var wave = pipe.NewWave();
        var dt = 1000 / wave.EstimateWaveSpeed();
        var grid = wave.Build(dt);
        wave.Activate();
        Assert.That(grid.RemainderLength, Is.Zero);

        var steady = wave.SteadyView;
        // Point flows 2, 0, 10, 30, -10, -2, 54 kg/s cover both directions and all three regimes.
        steady.SetSteadyProfile(pipe.Pressures, [2, -2, 22, 38, -58, 54]);
        var pressure = pipe.Pressures;
        var flow = pipe.MassFlowRates;
        var impedance = grid.WaveSpeed / pipe.Area;
        var half = dt / 2;
        var last = grid.CharacteristicSegments;
        var gravity = Enumerable.Range(0, last).Select(k => Source(k, 0).Value).ToArray();

        var ends = wave.PrepareStep();
        var inlet = Characteristic(0, 1);
        var outlet = Characteristic(last, last - 1);
        EqualBits(ends.InletFlow, -(pressure[1] - inlet.Impulse) / inlet.Resistance, nameof(ends.InletFlow));
        EqualBits(ends.InletByInlet, 1 / inlet.Resistance, nameof(ends.InletByInlet));
        EqualBits(ends.InletByOutlet, 0, nameof(ends.InletByOutlet));
        EqualBits(ends.OutletFlow, (pressure[last - 1] + outlet.Impulse) / outlet.Resistance, nameof(ends.OutletFlow));
        EqualBits(ends.OutletByOutlet, -1 / outlet.Resistance, nameof(ends.OutletByOutlet));
        EqualBits(ends.OutletByInlet, 0, nameof(ends.OutletByInlet));

        wave.CompleteStep(pressure[0], ends.InletFlow + ends.InletByInlet * pressure[0],
            pressure[last], ends.OutletFlow + ends.OutletByOutlet * pressure[last]);
        var actualPressures = pipe.Pressures;
        var actualFlows = pipe.MassFlowRates;
        for (var i = 1; i < last; i++)
        {
            var (p, g) = Interior(i);
            EqualBits(actualPressures[i], p, $"Pressure at {i}");
            EqualBits(actualFlows[i], g, $"Mass flow at {i}");
        }

        (double Value, double Slope) Source(int cell, double g)
        {
            // The steady view uses MassFlowLaws.Pipe directly with the frozen cell state.
            var law = steady.SolveSegment(cell, pressure[cell], pressure[cell], g);
            var scale = pipe.Area / grid.SegmentLength;
            return (scale * law.Factor, scale * law.FlowRateDerivative);
        }

        (double Impulse, double Resistance) Characteristic(int point, int foot)
        {
            var cell = Math.Min(point, foot);
            var (source, slope) = Source(cell, flow[point]);
            var impulse = flow[foot] + half * Source(cell, flow[foot]).Value + half * (source - slope * flow[point]);
            return (impedance * impulse, impedance * (1 - half * slope));
        }

        // Reference MOC step before caching: evaluate the pipe law six times per interior point.
        (double Pressure, double Flow) Interior(int i)
        {
            var plus = pressure[i - 1] + impedance * (flow[i - 1] + half * Source(i - 1, flow[i - 1]).Value);
            var minus = pressure[i + 1] - impedance * (flow[i + 1] + half * Source(i, flow[i + 1]).Value);
            var (s1, d1) = Source(i - 1, flow[i]);
            var (s2, d2) = Source(i, flow[i]);
            var forward = plus + impedance * half * (s1 - d1 * flow[i]);
            var backward = minus - impedance * half * (s2 - d2 * flow[i]);
            var left = impedance * (1 - half * d1);
            var right = impedance * (1 - half * d2);
            var predicted = (forward - backward) / (left + right);
            var square = predicted * Math.Abs(predicted);
            if (square == 0)
                return ((right * forward + left * backward) / (left + right), predicted);

            var k1 = (Source(i - 1, predicted).Value - gravity[i - 1]) / square;
            var k2 = (Source(i, predicted).Value - gravity[i]) / square;
            var friction = -half * (k1 + k2) / 2;
            var q = ((plus - minus) / impedance + half * (gravity[i - 1] + gravity[i])) / 2;
            var g = friction > 0 ? 2 * q / (1 + Math.Sqrt(1 + 4 * friction * Math.Abs(q))) : q;
            return (plus - impedance * (g - half * (gravity[i - 1] + k1 * g * Math.Abs(g))), g);
        }

        static void EqualBits(double actual, double expected, string label) =>
            Assert.That(BitConverter.DoubleToInt64Bits(actual), Is.EqualTo(BitConverter.DoubleToInt64Bits(expected)), label);
    }

    [Test]
    public void ClosureResistanceMatchesFrictionSlope()
    {
        const double segmentLength = 1000, epsilon = 1e-3;
        var (_, pipe) = Steady(Horizontal(10_000, segmentLength), 300, Oil, Wall);
        var steady = pipe.Steady();
        var pressures = pipe.Pressures.ToArray();
        var flows = pipe.MassFlowRates.ToArray();
        var wavePipe = pipe.NewWave();
        var speed = wavePipe.EstimateWaveSpeed();
        var dt = segmentLength / speed;
        wavePipe.Build(dt);
        wavePipe.Activate();
        var ends = wavePipe.PrepareStep();
        var last = pipe.SegmentCount;

        // R = (c/S)·(1 − ½Δt·s′): the inlet law is G = (p − C⁻)/R, the outlet law G = (C⁺ − p)/R.
        Check(1 / ends.InletByInlet, 0, flows[0]);
        Check(-1 / ends.OutletByOutlet, last - 1, flows[last]);

        void Check(double resistance, int segment, double flow)
        {
            var wave = speed / Area;
            var (p0, p1) = (pressures[segment], pressures[segment + 1]);
            var slope = (steady.SolveSegment(segment, p0, p1, flow + epsilon).Factor -
                         steady.SolveSegment(segment, p0, p1, flow - epsilon).Factor) / (2 * epsilon);
            var source = Area / segmentLength * slope;
            Assert.That(resistance, Is.GreaterThan(wave), $"friction raises the resistance of segment {segment}");
            Assert.That(resistance, Is.EqualTo(wave * (1 - 0.5 * dt * source)).Within(1e-6).Percent,
                $"segment {segment}");
        }
    }

    [Test]
    public void TrapezoidFrictionErrorFallsAtSecondOrderOnCoarseGrids()
    {
        // Smooth outlet closure 300 → 0 kg/s over 5 s on a 5 km pipe; outlet pressure at 10 s against 640 cells.
        // The cells are cΔt (Cr = 1), so there is no foot interpolation and the friction scheme sets the error.
        var reference = OutletPressureAfterClosure(640, 10, 5);
        var errors = new[] { 10, 20, 40, 80 }.Select(n => Math.Abs(OutletPressureAfterClosure(n, 10, 5) - reference))
            .ToArray();
        TestContext.Out.WriteLine($"errors, Pa: {string.Join(", ", errors)}");

        Assert.That(errors[0] / errors[2], Is.GreaterThanOrEqualTo(12));
        Assert.That(errors[3], Is.LessThan(errors[2]), "the error keeps falling below 125 m");
    }

    [Test]
    public void InstantClosureWithReversalStaysBounded()
    {
        const double length = 5000;
        var (_, pipe) = Steady(Horizontal(length, 125), 300, Oil, Wall);
        var wavePipe = BuildOnGeometryGrid(pipe);
        var joukowsky = wavePipe.EstimateWaveSpeed() / Area * 300;
        var (inlet, initialOutlet) = (pipe.Pressures[0], pipe.Pressures[^1]);
        var steps = (int)Math.Ceiling(6 * pipe.SegmentCount * 1.001);
        var (peak, reversed) = (initialOutlet, false);

        for (var step = 0; step < steps; step++)
        {
            var ends = wavePipe.PrepareStep();
            var outlet = -ends.OutletFlow / ends.OutletByOutlet;
            wavePipe.CompleteStep(inlet, ends.InletFlow + ends.InletByInlet * inlet, outlet, 0);
            peak = Math.Max(peak, outlet);
            reversed |= pipe.MassFlowRates[0] < 0;
            Assert.That(pipe.Pressures, Is.All.Matches<double>(double.IsFinite), $"step {step}");
            Assert.That(pipe.MassFlowRates, Is.All.Matches<double>(double.IsFinite), $"step {step}");
        }

        Assert.That(reversed, Is.True, "the reflected wave reverses the inlet flow");
        Assert.That(peak - initialOutlet, Is.GreaterThan(0.9 * joukowsky).And.LessThanOrEqualTo(1.2 * joukowsky));
    }

    /// <summary>
    /// Horizontal 5 km pipe of <paramref name="segments"/> cells: inlet held at its steady pressure, outlet flow
    /// 300·(1 − σ(t/<paramref name="closure"/>)) with σ(s) = s²(3 − 2s); outlet pressure at <paramref name="time"/>,
    /// linear between the two layers around it.
    /// </summary>
    private static double OutletPressureAfterClosure(int segments, double time, double closure)
    {
        const double length = 5000;
        var (_, pipe) = Steady(Horizontal(length, length / segments), 300, Oil, Wall);
        var wavePipe = pipe.NewWave();
        var dt = length / segments / wavePipe.EstimateWaveSpeed();
        wavePipe.Build(dt);
        wavePipe.Activate();
        var inlet = pipe.Pressures[0];
        var (t, previous) = (0.0, pipe.Pressures[^1]);
        while (true)
        {
            var s = Math.Clamp((t + dt) / closure, 0, 1);
            var flow = 300 * (1 - s * s * (3 - 2 * s));
            var ends = wavePipe.PrepareStep();
            var outlet = (flow - ends.OutletFlow) / ends.OutletByOutlet;
            wavePipe.CompleteStep(inlet, ends.InletFlow + ends.InletByInlet * inlet, outlet, flow);
            if (t + dt >= time)
                return previous + (outlet - previous) * (time - t) / dt;
            (t, previous) = (t + dt, outlet);
        }
    }

    [Test]
    public void CompleteStepUpdatesEnds()
    {
        var (_, pipe) = Steady(Horizontal(10_000, 1000), 300, Oil, Wall);
        var wavePipe = BuildOnGeometryGrid(pipe);
        var mixture = pipe.InletFlow.Mixture;
        var ends = wavePipe.PrepareStep();
        Assert.That(1 / ends.InletByInlet, Is.GreaterThan(5000).And.LessThan(6000));

        wavePipe.CompleteStep(2e6, 310, 1.5e6, 290);

        Assert.That(pipe.Pressures[0], Is.EqualTo(2e6));
        Assert.That(pipe.MassFlowRates[0], Is.EqualTo(310));
        Assert.That(pipe.Pressures[^1], Is.EqualTo(1.5e6));
        Assert.That(pipe.MassFlowRates[^1], Is.EqualTo(290));
        Assert.That(pipe.InletFlow.Pressure, Is.EqualTo(2e6));
        Assert.That(pipe.InletFlow.MassFlowRate, Is.EqualTo(310));
        Assert.That(pipe.OutletFlow.Pressure, Is.EqualTo(1.5e6));
        Assert.That(pipe.OutletFlow.MassFlowRate, Is.EqualTo(290));
        Assert.That(pipe.InletFlow.Mixture, Is.SameAs(mixture));
        Assert.That(pipe.InletFlow.Temperature, Is.EqualTo(Temperature));
        Assert.Throws<InvalidOperationException>(() => wavePipe.CompleteStep(2e6, 310, 1.5e6, 290));
    }

    [Test]
    public void PressuresAndFlowsAreSnapshotsUnaffectedBySteps()
    {
        var (_, pipe) = Steady(Horizontal(10_000, 1000), 300, Oil, Wall);
        var wavePipe = BuildOnGeometryGrid(pipe);
        var pressures = pipe.Pressures;
        var flows = pipe.MassFlowRates;
        var pressuresBefore = pressures.ToArray();
        var flowsBefore = flows.ToArray();

        for (var step = 0; step < 3; step++)
        {
            wavePipe.PrepareStep();
            wavePipe.CompleteStep(2e6, 310, 1.5e6, 290);
        }

        Assert.That(pipe.Pressures, Is.Not.EqualTo(pressuresBefore));
        Assert.That(pressures, Is.EqualTo(pressuresBefore));
        Assert.That(flows, Is.EqualTo(flowsBefore));
    }

    [Test]
    public void TooManySegmentsRejected()
    {
        var geometry = new PipeGeometry(1000, Diameter, Roughness, 1e-9,
            [new ElevationPoint(0, 0), new ElevationPoint(1000, 0)]);
        Assert.Throws<ArgumentException>(() => new PipeModel(1, geometry, PipeMode.Wave, Wall));
    }

    /// <summary>Builds and activates a wave pipe whose cells coincide with the geometry segments (Cr = 1).</summary>
    private static IWaveArc BuildOnGeometryGrid(PipeModel pipe)
    {
        var wavePipe = pipe.NewWave();
        wavePipe.Build(pipe.Coordinates[1] / wavePipe.EstimateWaveSpeed());
        wavePipe.Activate();
        return wavePipe;
    }

    /// <summary>One step with the inlet pressure and the outlet mass flow given, through the end law.</summary>
    private static void StepWithInletPressureAndOutletFlow(IWaveArc wavePipe, double inletPressure, double outletFlow)
    {
        var e = wavePipe.PrepareStep();
        var outletPressure = (outletFlow - e.OutletFlow - e.OutletByInlet * inletPressure) / e.OutletByOutlet;
        var inletFlow = e.InletFlow + e.InletByInlet * inletPressure + e.InletByOutlet * outletPressure;
        wavePipe.CompleteStep(inletPressure, inletFlow, outletPressure, outletFlow);
    }

    /// <summary>
    /// Runs 200 steps on cells that coincide with the geometry segments, with both ends held at their unchanged
    /// steady pressures through the end law, and checks that the profile does not move.
    /// </summary>
    private static void AssertEquilibrium(PipeModel pipe)
    {
        var pressures = pipe.Pressures.ToArray();
        var flows = pipe.MassFlowRates.ToArray();
        var wavePipe = BuildOnGeometryGrid(pipe);
        Assert.That(pipe.ProfileCoordinates, Has.Count.EqualTo(pipe.SegmentCount + 1), "cells match the geometry");
        var (inlet, outlet) = (pressures[0], pressures[^1]);
        var flowTolerance = 0.0;

        for (var step = 0; step < 200; step++)
        {
            var e = wavePipe.PrepareStep();
            flowTolerance = PressureTolerance * Math.Max(e.InletByInlet, -e.OutletByOutlet);
            wavePipe.CompleteStep(inlet, e.InletFlow + e.InletByInlet * inlet,
                outlet, e.OutletFlow + e.OutletByOutlet * outlet);
        }

        for (var i = 0; i <= pipe.SegmentCount; i++)
        {
            Assert.That(pipe.Pressures[i], Is.EqualTo(pressures[i]).Within(PressureTolerance), $"p at point {i}");
            Assert.That(pipe.MassFlowRates[i], Is.EqualTo(flows[i]).Within(flowTolerance), $"G at point {i}");
        }
    }

    private static PipeGeometry Horizontal(double length, double segmentLength) =>
        new(length, Diameter, Roughness, segmentLength, [new ElevationPoint(0, 0), new ElevationPoint(length, 0)]);

    /// <summary>
    /// Pressure source at the inlet and a fixed mass flow at the outlet (withdrawal for positive
    /// <paramref name="massFlowRate"/>, injection for negative), solved with <see cref="Tight"/> tolerances.
    /// </summary>
    private static (Graph Graph, PipeModel Pipe) Steady(PipeGeometry geometry, double massFlowRate, OilPassport oil,
        PipeWall? wall, PipeMode mode = PipeMode.Wave, double inletPressure = 5e6)
    {
        var properties = new OilPropertiesModel([oil]);
        var mixture = new OilMixture([(oil, 1)]);
        var inlet = ProducerModel.FromPressure(1, inletPressure, mixture, Temperature);
        INodeModel outlet = massFlowRate >= 0
            ? ConsumerModel.FromMassFlowRate(2, massFlowRate)
            : ProducerModel.FromMassFlowRate(2, -massFlowRate, mixture, Temperature, inletPressure);
        var graph = new Graph();
        graph.AddNode(inlet);
        graph.AddNode(outlet);
        var pipe = new PipeModel(7, geometry, mode, wall);
        graph.AddArc(pipe, 1, 2);
        inlet.CalcFlow = inlet.Flow.Bind(properties);
        outlet.CalcFlow = new Flow(inletPressure, outlet.Flow.MassFlowRate, Temperature, mixture).Bind(properties);
        pipe.InletFlow = new Flow(inletPressure, 0, Temperature, mixture).Bind(properties);
        pipe.OutletFlow = pipe.InletFlow;

        new HydraulicSolver().Solve(graph, Tight);
        return (graph, pipe);
    }
}
