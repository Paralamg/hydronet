using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Models;
using HydroNet.Abstractions.Solvers;

namespace HydroNet.Solvers.Network;

/// <summary>Расчётная арка <see cref="ComputationalNetwork"/>: двухполюсник между двумя расчётными узлами.</summary>
/// <param name="start">Индекс начального расчётного узла.</param>
/// <param name="end">Индекс конечного расчётного узла.</param>
/// <param name="arcId">Идентификатор дуги графа, которой принадлежит арка; используется в сообщениях.</param>
/// <remarks>
/// Массовые расходы концов, кг/с, положительны от начала арки к концу. Давления абсолютные, Па. Арка с законом
/// (<see cref="LawBranch"/>) имеет один расход на оба конца, <see cref="TwoPortBranch"/> — два.
/// </remarks>
internal abstract class Branch(int start, int end, long arcId)
{
    /// <summary>Индекс начального расчётного узла.</summary>
    public int Start { get; } = start;

    /// <summary>Индекс конечного расчётного узла.</summary>
    public int End { get; } = end;

    /// <summary>Идентификатор дуги графа, которой принадлежит арка.</summary>
    public long ArcId { get; } = arcId;

    /// <summary>
    /// Концы развязаны при любом состоянии: узловая матрица не содержит связи начала с концом через эту арку.
    /// </summary>
    public abstract bool HasDecoupledEnds { get; }
}

/// <summary>Арка с законом МГГ F(p_нач, p_кон, G) = 0 и одним расходом на оба конца.</summary>
/// <remarks>
/// Узловой решатель видит её как двухполюсник через адаптер: ĝ = G − F/F_G, Y = −[F_нач, F_кон]/F_G для
/// обоих концов (<see cref="HydraulicSolver"/>).
/// </remarks>
internal abstract class LawBranch(int start, int end, long arcId) : Branch(start, end, arcId)
{
    /// <inheritdoc/>
    public override bool HasDecoupledEnds => false;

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

/// <summary>Арка элемента <see cref="ITwoPortArc"/>: два концевых расхода, внутренние неизвестные исключены в элементе.</summary>
/// <param name="start">Индекс начального расчётного узла.</param>
/// <param name="end">Индекс конечного расчётного узла.</param>
/// <param name="arcId">Идентификатор дуги графа.</param>
/// <param name="element">Элемент.</param>
internal sealed class TwoPortBranch(int start, int end, long arcId, ITwoPortArc element) : Branch(start, end, arcId)
{
    /// <summary>Элемент.</summary>
    public ITwoPortArc Element { get; } = element;

    /// <inheritdoc/>
    public override bool HasDecoupledEnds => Element.HasDecoupledEnds;
}

/// <summary>Арка элемента графа из одной расчётной арки: закон <see cref="IHydraulicSolver"/> модели.</summary>
/// <remarks>
/// Перед вычислением закона пишет давления концов и расход в <see cref="IArcModel.InletFlow"/> и
/// <see cref="IArcModel.OutletFlow"/>, как прежде делал решатель, поэтому закон элемента не меняется.
/// </remarks>
internal sealed class ModelBranch : LawBranch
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
    : LawBranch(start, end, arcId)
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
internal sealed class LinearBranch : LawBranch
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
