using HydroNet.Abstractions.Fluids;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Pipes;

namespace HydroNet.Solvers.Tests.TwoPort;

/// <summary>
/// Research model: a horizontal pipe with constant density, wave speed and Darcy friction factor, discretized by the
/// implicit Preissmann box scheme and coupled to the nodal solver as a two-port with eliminated interior unknowns.
/// </summary>
/// <remarks>
/// Points k = 0…S carry p_k and G_k. Each segment gives two equations, scaled to pressure units, Pa:
/// continuity ½(δp_k + δp_{k+1}) + c²Δt/(SΔx)·[θ(G_{k+1} − G_k) + (1 − θ)(Ğ_{k+1} − Ğ_k)] = 0 and momentum
/// Δx/(2SΔt)·(δG_k + δG_{k+1}) + θ(p_{k+1} − p_k) + (1 − θ)(p̆_{k+1} − p̆_k) + Δx/S·[θ f̄ + (1 − θ) f̆] = 0, where
/// δ is the change over the step, ˘ the accepted layer, f(G) = λG|G|/(2DρS) and f̄ the mean over the segment ends.
/// With the end pressures given, the 2S unknowns are G_0, p_1, G_1, …, p_{S−1}, G_{S−1}, G_S. One local Newton
/// step at frozen end pressures and the two sensitivity columns share one factorization of the local Jacobian:
/// that is the whole contract. Nothing is clipped or limited at zero flow: the storage and inertia terms keep the
/// local Jacobian regular for any flow when Δt is finite. The model also has the steady law
/// F = p_вх − p_вых − L·f(G)/S for the initial steady solve. Dense LU, O(S³): research code only.
/// </remarks>
internal sealed class BoxPipe : IArcModel, IHydraulicSolver, ITwoPortArc, IRestorableArc
{
    private readonly int _segments;
    private readonly double _length, _dx, _area, _diameter, _speed, _density, _lambda, _theta;
    private double[] _pressures, _flows, _workPressures, _workFlows;
    private readonly double[,] _jacobian;
    private readonly double[] _residual, _step, _byInlet, _byOutlet;
    private readonly int[] _pivots;
    private PortLinearization _last;
    private double _timeStep;

    /// <summary>Creates the pipe.</summary>
    /// <param name="id">Arc identifier.</param>
    /// <param name="length">Length, m.</param>
    /// <param name="segments">Number of segments S ≥ 1.</param>
    /// <param name="diameter">Inner diameter, m.</param>
    /// <param name="waveSpeed">Wave speed c, m/s.</param>
    /// <param name="density">Density ρ, kg/m³.</param>
    /// <param name="frictionFactor">Darcy friction factor λ.</param>
    /// <param name="theta">Time weight θ in [0.5, 1].</param>
    public BoxPipe(long id, double length, int segments, double diameter, double waveSpeed, double density,
        double frictionFactor, double theta = 0.5)
    {
        Id = id;
        _segments = segments;
        _length = length;
        _dx = length / segments;
        _diameter = diameter;
        _area = Math.PI * diameter * diameter / 4;
        _speed = waveSpeed;
        _density = density;
        _lambda = frictionFactor;
        _theta = theta;
        _pressures = new double[segments + 1];
        _flows = new double[segments + 1];
        _workPressures = new double[segments + 1];
        _workFlows = new double[segments + 1];
        var size = 2 * segments;
        _jacobian = new double[size, size];
        _residual = new double[size];
        _step = new double[size];
        _byInlet = new double[size];
        _byOutlet = new double[size];
        _pivots = new int[size];
    }

    public long Id { get; }
    public Flow InletFlow { get; set; }
    public Flow OutletFlow { get; set; }
    public IFluidMixture GetOutletMixture(IFluidMixture inletMixture) => inletMixture;
    public double GetOutletTemperature(double inletTemperature) => inletTemperature;

    /// <summary>Accepted layer: pressures, Pa.</summary>
    public IReadOnlyList<double> Pressures => _pressures;

    /// <summary>Accepted layer: mass flow rates, kg/s.</summary>
    public IReadOnlyList<double> Flows => _flows;

    /// <summary>Cross-section S, m².</summary>
    public double Area => _area;

    /// <summary>Segment length Δx, m.</summary>
    public double SegmentLength => _dx;

    /// <summary>Liquid mass in the pipe up to a constant: Σ S·Δx·p̄_k/c², kg; the scheme conserves it exactly.</summary>
    public double StoredMass()
    {
        var sum = 0.0;
        for (var k = 0; k < _segments; k++)
            sum += 0.5 * (_pressures[k] + _pressures[k + 1]);
        return _area * _dx * sum / (_speed * _speed);
    }

    /// <summary>Local residuals of the scheme on every segment for the given new layer, Pa (largest absolute).</summary>
    public double LayerResidual(IReadOnlyList<double> pressures, IReadOnlyList<double> flows,
        IReadOnlyList<double> oldPressures, IReadOnlyList<double> oldFlows, double timeStep)
    {
        var worst = 0.0;
        for (var k = 0; k < _segments; k++)
        {
            var (c, m) = Equations(k, pressures, flows, oldPressures, oldFlows, timeStep);
            worst = Math.Max(worst, Math.Max(Math.Abs(c), Math.Abs(m)));
        }

        return worst;
    }

    /// <summary>Sets the steady profile of the current end states: G uniform, linear pressure drop.</summary>
    public void InitializeSteady()
    {
        var flow = InletFlow.MassFlowRate;
        var drop = _dx * Friction(flow) / _area;
        for (var k = 0; k <= _segments; k++)
        {
            _pressures[k] = InletFlow.Pressure - k * drop;
            _flows[k] = flow;
        }
    }

    /// <summary>Residuals of the local equations at the last <see cref="Linearize"/>, for the convergence history.</summary>
    public List<double> History { get; } = [];

    // ---- Steady law for the initial solve ----

    public ArcParameters SolveHydraulic()
    {
        var flow = InletFlow.MassFlowRate;
        return new ArcParameters(InletFlow.Pressure - OutletFlow.Pressure - _length * Friction(flow) / _area, 1, -1,
            -_length * FrictionDerivative(flow) / _area);
    }

    // ---- Two-port contract ----

    public bool HasDecoupledEnds => false;

    /// <summary>Test hook run at the start of every <see cref="BeginStep"/> with the 1-based call number.</summary>
    public Action<int>? OnBeginStep
    {
        get;
        set
        {
            field = value;
            _beginSteps = 0;
        }
    }

    private int _beginSteps;

    public void BeginStep(double timeStep)
    {
        OnBeginStep?.Invoke(++_beginSteps);
        _timeStep = timeStep;
        Array.Copy(_pressures, _workPressures, _pressures.Length);
        Array.Copy(_flows, _workFlows, _flows.Length);
        History.Clear();
    }

    public PortLinearization Linearize(double inletPressure, double outletPressure)
    {
        _workPressures[0] = inletPressure;
        _workPressures[_segments] = outletPressure;
        Assemble();

        var worst = 0.0;
        for (var i = 0; i < _residual.Length; i++)
        {
            worst = Math.Max(worst, Math.Abs(_residual[i]));
            _step[i] = -_residual[i];
        }

        // ∂r/∂p_0 and ∂r/∂p_S: only the first and the last segment see the end pressures.
        Array.Clear(_byInlet);
        Array.Clear(_byOutlet);
        _byInlet[0] = -0.5;
        _byInlet[1] = _theta;
        _byOutlet[^2] = -0.5;
        _byOutlet[^1] = -_theta;

        Factorize();
        Solve(_step);
        Solve(_byInlet);
        Solve(_byOutlet);

        var last = _residual.Length - 1;
        History.Add(worst);
        _last = new PortLinearization(
            _workFlows[0] + _step[0], _workFlows[_segments] + _step[last],
            _byInlet[0], _byOutlet[0], _byInlet[last], _byOutlet[last], worst);
        return _last;
    }

    public void Correct(double inletPressureCorrection, double outletPressureCorrection)
    {
        var (a, b) = (inletPressureCorrection, outletPressureCorrection);
        for (var k = 1; k < _segments; k++)
        {
            _workPressures[k] += _step[2 * k - 1] + _byInlet[2 * k - 1] * a + _byOutlet[2 * k - 1] * b;
            _workFlows[k] += _step[2 * k] + _byInlet[2 * k] * a + _byOutlet[2 * k] * b;
        }

        // End flows by the same expression as the nodal solver: ĝ + Y·δp.
        var l = _last;
        _workFlows[0] = l.InletFlow + l.InletByInlet * a + l.InletByOutlet * b;
        _workFlows[_segments] = l.OutletFlow + l.OutletByInlet * a + l.OutletByOutlet * b;
        _workPressures[0] += a;
        _workPressures[_segments] += b;
    }

    public object SaveAcceptedState() => ((double[])_pressures.Clone(), (double[])_flows.Clone());

    public void RestoreAcceptedState(object state)
    {
        var (pressures, flows) = ((double[], double[]))state;
        Array.Copy(pressures, _pressures, _pressures.Length);
        Array.Copy(flows, _flows, _flows.Length);
    }

    public void CompleteStep()
    {
        (_pressures, _workPressures) = (_workPressures, _pressures);
        (_flows, _workFlows) = (_workFlows, _flows);
        InletFlow = InletFlow with { Pressure = _pressures[0], MassFlowRate = _flows[0] };
        OutletFlow = OutletFlow with { Pressure = _pressures[^1], MassFlowRate = _flows[^1] };
    }

    // ---- Local system ----

    private double Friction(double flow) => _lambda * flow * Math.Abs(flow) / (2 * _diameter * _density * _area);

    private double FrictionDerivative(double flow) => _lambda * Math.Abs(flow) / (_diameter * _density * _area);

    private (double Continuity, double Momentum) Equations(int k, IReadOnlyList<double> p, IReadOnlyList<double> g,
        IReadOnlyList<double> oldP, IReadOnlyList<double> oldG, double dt)
    {
        var th = _theta;
        var continuity = 0.5 * (p[k] + p[k + 1] - oldP[k] - oldP[k + 1]) +
                         _speed * _speed * dt / (_area * _dx) *
                         (th * (g[k + 1] - g[k]) + (1 - th) * (oldG[k + 1] - oldG[k]));
        var momentum = _dx / (2 * _area * dt) * (g[k] + g[k + 1] - oldG[k] - oldG[k + 1]) +
                       th * (p[k + 1] - p[k]) + (1 - th) * (oldP[k + 1] - oldP[k]) +
                       _dx / _area * (th * 0.5 * (Friction(g[k]) + Friction(g[k + 1])) +
                                      (1 - th) * 0.5 * (Friction(oldG[k]) + Friction(oldG[k + 1])));
        return (continuity, momentum);
    }

    /// <summary>Unknown index of G_k: 0 for k = 0, 2k for interior points, 2S − 1 for k = S.</summary>
    private int FlowIndex(int k) => k == _segments ? 2 * _segments - 1 : 2 * k;

    private void Assemble()
    {
        Array.Clear(_jacobian);
        var th = _theta;
        var storage = _speed * _speed * _timeStep / (_area * _dx);
        var inertia = _dx / (2 * _area * _timeStep);
        for (var k = 0; k < _segments; k++)
        {
            var (c, m) = Equations(k, _workPressures, _workFlows, _pressures, _flows, _timeStep);
            var (rc, rm) = (2 * k, 2 * k + 1);
            _residual[rc] = c;
            _residual[rm] = m;

            // Pressures of interior points only; the end pressures are the two-port's inputs.
            if (k > 0)
            {
                _jacobian[rc, 2 * k - 1] += 0.5;
                _jacobian[rm, 2 * k - 1] -= th;
            }

            if (k + 1 < _segments)
            {
                _jacobian[rc, 2 * (k + 1) - 1] += 0.5;
                _jacobian[rm, 2 * (k + 1) - 1] += th;
            }

            var (left, right) = (FlowIndex(k), FlowIndex(k + 1));
            _jacobian[rc, left] -= storage * th;
            _jacobian[rc, right] += storage * th;
            var half = _dx / _area * th * 0.5;
            _jacobian[rm, left] += inertia + half * FrictionDerivative(_workFlows[k]);
            _jacobian[rm, right] += inertia + half * FrictionDerivative(_workFlows[k + 1]);
        }
    }

    /// <summary>In-place LU with partial pivoting of the local Jacobian.</summary>
    private void Factorize()
    {
        var n = _residual.Length;
        var a = _jacobian;
        for (var col = 0; col < n; col++)
        {
            var pivot = col;
            for (var row = col + 1; row < n; row++)
                if (Math.Abs(a[row, col]) > Math.Abs(a[pivot, col]))
                    pivot = row;
            if (a[pivot, col] == 0)
                throw new InvalidOperationException($"Local Jacobian of pipe {Id} is singular.");
            _pivots[col] = pivot;
            if (pivot != col)
                for (var j = 0; j < n; j++)
                    (a[col, j], a[pivot, j]) = (a[pivot, j], a[col, j]);
            for (var row = col + 1; row < n; row++)
            {
                var factor = a[row, col] /= a[col, col];
                if (factor == 0)
                    continue;
                for (var j = col + 1; j < n; j++)
                    a[row, j] -= factor * a[col, j];
            }
        }
    }

    /// <summary>Solves J·x = b in place with the stored factors; b is the right side −r or −∂r/∂p.</summary>
    private void Solve(double[] b)
    {
        var n = b.Length;
        var a = _jacobian;
        for (var col = 0; col < n; col++)
        {
            var pivot = _pivots[col];
            if (pivot != col)
                (b[col], b[pivot]) = (b[pivot], b[col]);
        }

        // Factorize swaps entire rows, including L. Apply the full permutation before solving L·y = P·b.
        for (var col = 0; col < n; col++)
            for (var row = col + 1; row < n; row++)
                b[row] -= a[row, col] * b[col];

        for (var row = n - 1; row >= 0; row--)
        {
            var sum = b[row];
            for (var j = row + 1; j < n; j++)
                sum -= a[row, j] * b[j];
            b[row] = sum / a[row, row];
        }
    }
}
