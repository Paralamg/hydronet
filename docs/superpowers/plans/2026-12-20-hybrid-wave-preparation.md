# Hybrid Wave Preparation Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ускорить Step(1) на неоднородной сети и проверить сетку 500 м отдельно на каждой контрольной сети.

**Architecture:** WavePipe сохраняет профили и формулы. DynamicSolver при инициализации группирует соседние совместимые трубы и делит длинные на диапазоны. После параллельного прохода он завершает подготовку граничных точек до МГГ.

**Tech Stack:** C#, .NET 10, TPL, NUnit, HydroBench.

**Spec:** [Утверждённый дизайн](../specs/2026-12-20-hybrid-wave-preparation-design.md)

## Global Constraints

- Сохранить последовательный путь, порядок двухполюсников, МГГ, атомарность, побитовое совпадение и совместимость IWaveArc.
- Измерять полный шаг, память справочно. Сетки 1000, 500, 250, 125 м. Цель ≥ 1,5× для ring3 при 125 м.
- Русская XML-документация, Guard в модулях с Diagnostics. Коммиты по путям файлов соответствующей задачи.

## Review Focus

- Последний диапазон из одной ячейки не теряет граничную точку.
- Стык Прейсмана остаётся вне разбиения МХ.
- Повторная Initialize заменяет старое расписание.
- Сторонний двухполюсник между группами сохраняет очередность вызовов.
- Ошибка в пропущенной точке имеет приоритет перед ошибкой правее неё.

### 1. Подготовка диапазона трубы

**Files:** создать `src/HydroNet.Abstractions/Solvers/IRangedWaveArc.cs`, изменить `src/HydroNet.Models/WavePipe.cs`, тесты в `tests/HydroNet.Models.Tests/WavePipeTests.cs`.

**Interfaces:** `IRangedWaveArc : IWaveArc` с методами `void BeginPreparation()`, `void PrepareRange(int start, int end)`, `void PrepareBoundary(int point)`, `WaveEnds FinishPreparation()`. Только PrepareRange допускает одновременные вызовы на непересекающихся диапазонах.

- [ ] Добавить тест RangePreparationMatchesSerial с разрезами [0,1), [1,N−1), [N−1,N), N≥3. Для прямого и обратного расхода с остаточным сегментом и без него сравнить законы концов и профили после CompleteStep через `Assert.That(BitConverter.DoubleToInt64Bits(actual), Is.EqualTo(BitConverter.DoubleToInt64Bits(expected)))`. Проверить N=0,1 без разрезов.
- [ ] Запустить `dotnet test HydroNet.slnx --filter FullyQualifiedName~RangePreparationMatchesSerial`. Ожидается отсутствие IRangedWaveArc.
- [ ] Выделить из PrepareStep проверку готовности, расчёт источников [start,end), точек (start,end) и завершение. PrepareBoundary вызывает ту же функцию записи точки. Последовательный путь использует один диапазон при N>0.
- [ ] Повторить запуск с фильтром WavePipeTests. Все тесты проходят.
- [ ] Коммит `Extract independent wave preparation ranges`.

### 2. Расписание и интеграция

**Files:** создать `src/HydroNet.Solvers/Network/WavePreparationPlan.cs`, изменить `src/HydroNet.Solvers/{DynamicSolver,WaveOptions}.cs`, `src/HydroNet.Solvers/Network/WaveTwoPort.cs`, создать `tests/HydroNet.Solvers.Tests/WavePreparationTests.cs`.

**Interfaces:** `int WaveOptions.MaxDegreeOfParallelism` (0 автоматически, 1 последовательно, положительное значение ограничивает потоки). `WavePreparationPlan.Build(ITwoPortArc[] ports, WaveGrid[] grids, int maxDegree, int minimumCells = 4096, bool splitLongPipes = true)` возвращает WavePreparationPlan, `void BeginStep(double inner, CancellationToken token)` исполняет его. Внутренние параметры minimumCells и splitLongPipes нужны для сравнения режимов. `WaveTwoPort.SetPreparedEnds(WaveEnds ends)` также сохраняет значения концов модели.

- [ ] Добавить тесты ScheduleCoversCellsOnce для [0,1,8193,2], MixedPortsKeepOrder, ReinitializeReplacesPlan, InvalidDegree. Проверить `Assert.That(visits, Is.All.EqualTo(1))`, `Assert.That(calls, Is.EqualTo(expectedOrder))` для границ групп, отсутствие вызовов прежних труб и отказ при −1.
- [ ] Добавить SerialAndHybridMatch для 1, 2, 4, 6 потоков, одной длинной трубы и смеси длин. На каждом шаге сравнить биты времени, профилей, концов и предупреждений, проверить фактическое наличие разрезов на большой сетке.
- [ ] Запустить `dotnet test HydroNet.slnx --filter FullyQualifiedName~WavePreparationTests`. Ожидается отсутствие параметра и плана.
- [ ] При Initialize построить план по CharacteristicSegments, отделив несовместимые порты. Для группы взять целевой размер ceil(число ячеек / (2 × число потоков)), сгруппировать целые трубы, длинные делить поровну. При малой группе, одном потоке или одном задании сохранить исходный цикл. Заменять план при успешной инициализации.
- [ ] Выполнять Parallel.For один раз на группу, без вложенности. Дождаться задач, обработать границы по возрастанию, вызвать FinishPreparation и SetPreparedEnds. CompleteStep оставить последовательным.
- [ ] Повторить фильтр WavePreparationTests, ожидать успеха.
- [ ] Коммит `Schedule hybrid wave preparation across pipes and ranges`.

### 3. Отказ и отмена

**Files:** изменить `src/HydroNet.Solvers/Network/WavePreparationPlan.cs`, `tests/HydroNet.Solvers.Tests/WavePreparationTests.cs`. Использовать BeginStep из задачи 2 и существующий откат DynamicSolver.Step.

- [ ] Добавить FirstFailureFollowsPipeAndPointOrder с двумя сбоями в разных заданиях и ошибкой на предшествующей границе. Проверить `Assert.That(thrown, Is.SameAs(firstError))`. В CancelAndRetry и FailSecondInnerStepAndRetry проверить `Assert.That(activeWorkers, Is.Zero)`, исходные биты состояния и повтор против чистого запуска.
- [ ] Запустить фильтр WavePreparationTests. Ожидается ошибка выбора исключения.
- [ ] Сохранять исключение и позицию первого отказа каждого задания через ExceptionDispatchInfo. После ожидания пройти диапазоны в порядке труб, проверяя предшествующие границы только при готовности обоих источников. Передать исходное исключение в существующий catch. При отмене дождаться работников перед возвратом OperationCanceledException с исходным токеном.
- [ ] Выполнить `dotnet build HydroNet.slnx` и `dotnet test HydroNet.slnx`. Ожидается ноль ошибок и падений.
- [ ] Коммит `Preserve deterministic wave failures and rollback`.

### 4. Замеры и выбор порога

**Files:** создать `docs/research/hybrid-wave-results.md`. Использовать изолированную копию `../HydroNet-Research/stage-4.1/step-performance` в /private/tmp. Адаптировать в копии `tools/feature_timing.sh` и точку создания WaveOptions в стенде. Сохранить команды и изменения стенда в отчёте. При настройке изменить WavePreparationPlan.cs из задачи 2.

- [ ] Собрать Release для 24e58a4, одного потока, целых труб, гибрида и авто. Для принудительных режимов в копии выставить minimumCells=0, для целых труб также splitLongPipes=false. Использовать одинаковые лимиты 2, 4, 6 для обоих параллельных вариантов.
- [ ] Заменить цикл старого сценария на `for dx in 1000 500 250 125`. Запустить `zsh tools/feature_timing.sh` с отдельными результатами каждого режима. Для ring3 использовать redistribution, для line600 — freq. Добавить вариант линии с одной трубой на 90% длины и тем же общим километражем. По три чередующихся повтора, --T 1 --warmup 60 --tend 120, лимит 300 с на запуск.
- [ ] Проверить одинаковые контрольные суммы внутри каждой пары сеть/сетка. Показать медиану и разброс времени Step(1), ускорение, число ячеек, режим и выделения. Отдельно вывести 500 м для ring3 и line600 даже при последовательном автовыборе. Выбрать порог по области устойчивого выигрыша, перепроверить авто на всех сетках.
- [ ] Повторить сборку и полный набор тестов из задачи 3. Зафиксировать достижение цели или фактическое отклонение, проверить малые сети на регрессию.
- [ ] Коммит `Benchmark hybrid wave preparation and tune automatic scheduling`.
