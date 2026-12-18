using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Solvers.Network;

/// <summary>Расчётная арка <see cref="ComputationalNetwork"/> с источником закона.</summary>
/// <param name="start">Индекс начального расчётного узла.</param>
/// <param name="end">Индекс конечного расчётного узла.</param>
/// <param name="arcId">Идентификатор дуги графа, которой принадлежит арка; используется в сообщениях.</param>
/// <remarks>Массовый расход, кг/с, положителен от начала арки к концу. Давления абсолютные, Па.</remarks>
internal abstract class Branch(int start, int end, long arcId)
{
    /// <summary>Индекс начального расчётного узла.</summary>
    public int Start { get; } = start;

    /// <summary>Индекс конечного расчётного узла.</summary>
    public int End { get; } = end;

    /// <summary>Идентификатор дуги графа, которой принадлежит арка.</summary>
    public long ArcId { get; } = arcId;

    /// <summary>Вычисляет невязку закона арки и её производные.</summary>
    /// <param name="startPressure">Давление в начальном узле, Па.</param>
    /// <param name="endPressure">Давление в конечном узле, Па.</param>
    /// <param name="massFlowRate">Массовый расход от начала к концу, кг/с.</param>
    public abstract ArcParameters Solve(double startPressure, double endPressure, double massFlowRate);

    /// <summary>
    /// Возвращает наклон секущей невязки по расходу около нуля, Па·с/кг,
    /// или <see langword="null"/>, если арка не предоставляет линеаризацию.
    /// </summary>
    /// <param name="startPressure">Давление в начальном узле, Па.</param>
    /// <param name="endPressure">Давление в конечном узле, Па.</param>
    /// <param name="pressureScale">Положительный характерный перепад давления, Па.</param>
    public virtual double? ZeroFlowSlope(double startPressure, double endPressure, double pressureScale) => null;
}

/// <summary>Арка элемента графа из одной расчётной арки: закон <see cref="IHydraulicSolver"/> модели.</summary>
/// <remarks>
/// Перед вычислением закона пишет давления концов и расход в <see cref="IArcModel.InletFlow"/> и
/// <see cref="IArcModel.OutletFlow"/>, как прежде делал решатель, поэтому закон элемента не меняется.
/// </remarks>
internal sealed class ModelBranch : Branch
{
    private readonly IHydraulicSolver _equation;

    /// <summary>Создаёт арку для модели дуги графа.</summary>
    /// <param name="start">Индекс начального расчётного узла.</param>
    /// <param name="end">Индекс конечного расчётного узла.</param>
    /// <param name="model">Модель дуги с <see cref="IHydraulicSolver"/>.</param>
    /// <exception cref="ArgumentException">Модель не поддерживает <see cref="IHydraulicSolver"/>.</exception>
    public ModelBranch(int start, int end, IArcModel model) : base(start, end, model.Id)
    {
        Model = model;
        _equation = model as IHydraulicSolver
                    ?? throw new ArgumentException($"Модель дуги {model.Id} не поддерживает стационарный расчёт.");
    }

    /// <summary>Модель дуги графа.</summary>
    public IArcModel Model { get; }

    /// <inheritdoc/>
    public override ArcParameters Solve(double startPressure, double endPressure, double massFlowRate)
    {
        Write(startPressure, endPressure, massFlowRate);
        return _equation.SolveHydraulic();
    }

    /// <inheritdoc/>
    /// <remarks>Модель читает собственное состояние, записанное последним вызовом <see cref="Solve"/>.</remarks>
    public override double? ZeroFlowSlope(double startPressure, double endPressure, double pressureScale) =>
        Model is IZeroFlowLinearization linearization ? linearization.GetZeroFlowSlope(pressureScale) : null;

    /// <summary>Записывает давления концов и общий расход в состояния концов модели.</summary>
    public void Write(double startPressure, double endPressure, double massFlowRate)
    {
        Model.InletFlow = Model.InletFlow with { Pressure = startPressure, MassFlowRate = massFlowRate };
        Model.OutletFlow = Model.OutletFlow with { Pressure = endPressure, MassFlowRate = massFlowRate };
    }
}

/// <summary>Арка сегмента трубы <see cref="ISegmentedArc"/>.</summary>
/// <remarks>Давления и расход передаются в закон сегмента явно; состояния концов трубы не меняются.</remarks>
/// <param name="start">Индекс начального расчётного узла.</param>
/// <param name="end">Индекс конечного расчётного узла.</param>
/// <param name="arcId">Идентификатор дуги трубы в графе.</param>
/// <param name="pipe">Труба.</param>
/// <param name="segment">Номер сегмента от 0 до <see cref="ISegmentedArc.SegmentCount"/> − 1.</param>
internal sealed class SegmentBranch(int start, int end, long arcId, ISegmentedArc pipe, int segment)
    : Branch(start, end, arcId)
{
    /// <summary>Труба.</summary>
    public ISegmentedArc Pipe { get; } = pipe;

    /// <summary>Номер сегмента.</summary>
    public int Segment { get; } = segment;

    /// <inheritdoc/>
    public override ArcParameters Solve(double startPressure, double endPressure, double massFlowRate) =>
        Pipe.SolveSegment(Segment, startPressure, endPressure, massFlowRate);

    /// <inheritdoc/>
    public override double? ZeroFlowSlope(double startPressure, double endPressure, double pressureScale) =>
        Pipe.GetSegmentZeroFlowSlope(Segment, startPressure, endPressure, pressureScale);
}

/// <summary>Линейная арка F = p_нач − p_кон − R·G.</summary>
internal sealed class LinearBranch : Branch
{
    /// <summary>Создаёт линейную арку.</summary>
    /// <param name="start">Индекс начального расчётного узла.</param>
    /// <param name="end">Индекс конечного расчётного узла.</param>
    /// <param name="arcId">Идентификатор дуги графа, которой принадлежит арка.</param>
    /// <param name="resistance">Положительное конечное сопротивление R, Па·с/кг.</param>
    public LinearBranch(int start, int end, long arcId, double resistance) : base(start, end, arcId) =>
        Resistance = resistance;

    /// <summary>Сопротивление R, Па·с/кг, положительное и конечное: производная по расходу не равна нулю.</summary>
    public double Resistance
    {
        get;
        set
        {
            Guard.IsTrue(double.IsFinite(value) && value > 0, nameof(value));
            field = value;
        }
    }

    /// <inheritdoc/>
    public override ArcParameters Solve(double startPressure, double endPressure, double massFlowRate) =>
        new(startPressure - endPressure - Resistance * massFlowRate, 1, -1, -Resistance);
}
