using CommunityToolkit.Diagnostics;
using HydroNet.Abstractions.Hydraulics;
using HydroNet.Abstractions.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Initialization;
using HydroNet.Solvers.Transport;

namespace HydroNet.Solvers.Hydraulic;

/// <summary>Согласует давления, массовые расходы, температуры и составы в стационарном режиме.</summary>
public sealed class StaticSolver
{
    private readonly IGraphInitializer _initializer;
    private readonly HydraulicSolver _hydraulic;
    private readonly TransportSolver _transport;

    /// <summary>Создаёт решатель для последовательных расчётов.</summary>
    /// <param name="initializer">Инициализация сети перед первой итерацией.</param>
    /// <param name="hydraulic">Гидравлика при текущих температурах и составах.</param>
    /// <param name="transport">Перенос при текущих расходах с той же моделью среды, что у инициализатора.</param>
    public StaticSolver(IGraphInitializer initializer, HydraulicSolver hydraulic, TransportSolver transport)
    {
        Guard.IsNotNull(initializer);
        Guard.IsNotNull(hydraulic);
        Guard.IsNotNull(transport);
        _initializer = initializer;
        _hydraulic = hydraulic;
        _transport = transport;
    }

    /// <summary>Выполняет совместный расчёт и при ошибке или отмене восстанавливает состояние до инициализации.</summary>
    /// <param name="graph">
    /// Сеть с абсолютными давлениями в Па, температурами в К и массовыми расходами в кг/с.
    /// Положительный расход означает подачу в сеть или движение от начала дуги к концу.
    /// </param>
    /// <param name="options">Параметры расчёта и допуски максимальных изменений за итерацию.</param>
    /// <param name="token">Токен отмены расчёта.</param>
    /// <returns>Результат переноса на последней итерации.</returns>
    /// <remarks>
    /// На каждой итерации после <see cref="HydraulicSolver.Solve"/> и <see cref="TransportSolver.Solve"/>
    /// повторно вычисляются уравнения дуг. Снимки требуют O(N + M) памяти для N узлов и M дуг.
    /// Сравнение состояний дополнительно обходит массовые доли узлов и концов дуг.
    /// Если профиль описания трубы — принятый слой волновой расчётной трубы (<see cref="IPipeArc.HasWaveProfile"/>),
    /// стационарный расчёт записывает описанию новый профиль, и волновая труба перестаёт быть замороженной: это новое
    /// начальное состояние, и <see cref="DynamicSolver.Step(double, HydraulicOptions?, CancellationToken)"/> бросает
    /// <see cref="InvalidOperationException"/> до повторного <see cref="DynamicSolver.Initialize"/>.
    /// При отказе расчёта прежний источник волнового профиля восстанавливается, если стационарная расчётная
    /// труба реализует <see cref="IRestorableArc"/>.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// Недопустимые допуски или данные сети, которые отклоняют <see cref="HydraulicSolver.Solve"/>,
    /// <see cref="TransportSolver.Solve"/> или инициализатор.
    /// </exception>
    /// <exception cref="InvalidOperationException">Не достигнута сходимость или нарушен баланс.</exception>
    /// <exception cref="OperationCanceledException">Расчёт отменён через <paramref name="token"/>.</exception>
    public TransportResult Solve(Graph graph, StaticOptions? options = null, CancellationToken token = default)
    {
        Guard.IsNotNull(graph);
        token.ThrowIfCancellationRequested();
        options ??= new StaticOptions();
        options.Validate();
        var transport = options.GetCoupledTransport();
        var original = GraphSnapshot.Capture(graph, includeWaveSources: true);
        try
        {
            _initializer.Initialize(graph);
            var fill = _initializer.Fill;
            for (int iteration = 1; ; iteration++)
            {
                token.ThrowIfCancellationRequested();
                var previous = GraphSnapshot.Capture(graph);
                _hydraulic.Solve(graph, options.Hydraulic, token);
                var result = _transport.Solve(graph, fill, transport, token);
                var delta = previous.MaxChanges(graph);
                var residuals = HydraulicResiduals.Measure(graph);
                token.ThrowIfCancellationRequested();
                if (delta.Pressure <= options.PressureAccuracy && delta.Mass <= options.MassFlowAccuracy &&
                    delta.Temperature <= options.TemperatureAccuracy && delta.Fraction <= options.FractionAccuracy &&
                    residuals.Within(options.Hydraulic))
                    return result;

                if (iteration == options.MaxIterations)
                    throw new InvalidOperationException(
                        $"Стационарный расчёт не сошёлся. Достигнут предел итераций ({iteration}). " +
                        $"Максимальные изменения давления {delta.Pressure:G17} Па, расхода {delta.Mass:G17} кг/с, " +
                        $"температуры {delta.Temperature:G17} К, доли {delta.Fraction:G17}. " +
                        $"Максимальные невязки {residuals.Pressure:G17} Па и {residuals.Mass:G17} кг/с.");
            }
        }
        catch
        {
            original.Restore(graph);
            throw;
        }
    }
}
