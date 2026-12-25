# HydroNet

[English](#english) · [Русский](#русский)

## English

HydroNet is a C# solver under development for steady-state and transient flow in pipeline networks. It uses a modified Global Gradient Method (GGM) to compute nodal pressures and flow rates.

Each pipe, pump, and valve provides its own hydraulic equations. The solver combines them with the nodal flow balances. During transient simulations, long pipes use the method of characteristics with separate inlet and outlet flow rates. Short pipes and lumped components use steady-state equations within the same time step.

The initial focus is a CPU implementation with analytical derivatives, sparse linear systems, and validation against analytical solutions and reference cases.

### Steady oil flow

`StaticSolver` initializes the network once, then alternates hydraulic and transport solves. It checks the hydraulic residuals again with the updated oil properties. On cancellation or failure it restores the original node and pipe states.

Use absolute pressure in Pa, temperature in K, density in kg/m³, kinematic viscosity in m²/s and specific enthalpy in J/kg. Mass flow in kg/s is positive into the network at a supply and from start to end along an arc. Mixtures use mass fractions.

The [C# example](#example) supplies 1 kg/s to a pipe with a fixed outlet pressure. Run the coupled test cases with .NET 10 from the repository root.

```sh
dotnet test tests/HydroNet.Solvers.Tests/HydroNet.Solvers.Tests.csproj --filter "FullyQualifiedName~CoupledSteadyTests"
```

### Example

```csharp
using System;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Initialization;
using HydroNet.Solvers.Transport;

var batch = new OilPassport(1, 1, 850, 1e6, null,
    new ViscosityData.Constant(1e-4), 2000, 260, 100);
var properties = new OilPropertiesModel([batch]);
var oil = new OilMixture([(batch, 1)]);
var source = ProducerModel.FromMassFlowRate(1, 1, oil, 293.15);
var graph = new Graph();
graph.AddNode(source);
graph.AddNode(ConsumerModel.FromPressure(2, 1e6));
graph.AddArc(new PipeModel(1, 100, 0.1, 0, 0), 1, 2);

var solver = new StaticSolver(new GraphInitializer(properties),
    new HydraulicSolver(), new TransportSolver(properties));
solver.Solve(graph);
Console.WriteLine($"{source.CalcFlow.Pressure} Pa");
```

### Pipeline projects

Two projects sit on top of the solver core. The core does not depend on them.

| Project | Responsibility |
|---|---|
| `HydroNet.Projects` | Pipeline description, units, files, validation, steady calculation by object names |
| `HydroNet.Cli` | The `hydronet` command: keys, printing, exit code |

A pipeline is a folder of YAML and CSV files with Russian keys and engineering units; [examples/uchastok](examples/uchastok) is a fictional one. `check` validates the files, `steady` solves one operating regime. Both write Markdown and JSON reports.

```sh
dotnet run --project src/HydroNet.Cli -- check examples/uchastok
dotnet run --project src/HydroNet.Cli -- steady examples/uchastok --режим зимний
```

The exit code is 0 on success, 1 on a data error and 2 when the calculation fails. The file format and [the same calculation from C#](#то-же-из-c) are described in the [Russian section](#описание-трубопровода-файлами).

### Transient oil batches

Start with a graph that has a steady hydraulic profile, a wave pipe with arc ID 7, and a producer `source`. Register both oil passports in the graph's `OilPropertiesModel` before the steady solve. The initial fill below places `firstOil` over the first quarter of the pipe and `secondOil` over the rest. Both oils are `OilMixture` instances.

```csharp
using System;
using System.Collections.Generic;
using HydroNet.Abstractions.Waves;
using HydroNet.Solvers.Dynamic;
using HydroNet.Solvers.Hydraulic;

var solver = new DynamicSolver(new HydraulicSolver());
solver.Initialize(graph, new WaveOptions
{
    MaxSegmentLength = 100,
    InitialBatches = new Dictionary<long, WaveFill>
    {
        [7] = new(WaveFillUnit.LengthFraction,
        [
            new(new WaveFluid(firstOil, 293.15), 0.25),
            new(new WaveFluid(secondOil, 293.15), 0.75)
        ])
    }
});

solver.Step(1);
source.SetSupply(secondOil, 293.15);
solver.Step(1);

var profile = solver.GetBatchProfile(7);
foreach (var position in profile.Batches)
    Console.WriteLine($"{position.Start}–{position.End} m: {position.Batch.Mass} kg");
Console.WriteLine($"Hydraulic mass: {profile.HydraulicMass} kg, relative error: {profile.RelativeMassError}");
var waveSpeedWarnings = solver.WaveSpeedWarnings;
```

Continue with `Step(1)` on the same solver. To continue on the same graph with new grid options, call `Initialize(graph, new WaveOptions { MaxSegmentLength = 50 }, solver.Time)`. The wave pipe retains its accepted batches. A rejected step retains the previously accepted time and profiles.

For a hydraulic-only run, set `EnableBatchTracking = false` in `WaveOptions` when calling `Initialize`. Each wave pipe uses the composition and temperature at its geometric start when initialized. Changes in supplied fluid do not propagate. Leave `InitialBatches` empty. Switching tracking off discards the batch queues and makes `GetBatchProfile` unavailable. Tracking defaults to enabled.

With the default oil model, the solver caches specific enthalpy at standard pressure for each batch used in cell mixing. A change in composition or temperature invalidates that entry. After injection, pipes can update their cells in parallel. `WaveOptions.MaxDegreeOfParallelism` also limits this stage. The default uses up to four workers for batch updates. Set it to 1 for sequential execution. Custom property models must explicitly opt in via `SupportsConcurrentEvaluation` and `CanCacheSpecificEnthalpy` independently.

Both end mass flow rates are positive from the start of the arc to its end, in kg/s. Producer supply is positive into the network. At each discharging end, `OutletFlow` at the end or `InletFlow` at the start during reverse flow, the reported composition represents all oil discharged over the latest internal step. This can combine several batches and differ from the oil remaining in the adjacent cell. The batch profile describes the oil currently in the pipe, with coordinates in metres from the start. `GetBatchProfile` takes time proportional to the number of cells and batches.

The model uses sharp fronts, a fixed grid during stepping, and one frozen wave speed per pipe. It omits dispersion, heat exchange, and arrival forecasts.

### Control actions

An action changes one setting of one node or arc. Pass a list of actions together with the step they start at:

```csharp
using HydroNet.Models.Actions;

solver.Step(1, [new SetOpeningAction(7, 0.4), new SetFrequencyAction(12, 0.95)]);
```

| Action | Object | Value |
|---|---|---|
| `SetOpeningAction` | `ValveModel` | opening h/d from 0 to 1; 0 and values below 1e-9 close the valve |
| `SetResistanceAction` | `LocalResistanceModel` | loss coefficient ξ > 0 |
| `SetFrequencyAction` | `PumpModel` | relative speed > 0, set at once; values below 0.01 stop the pump |
| `StopPumpAction` | `PumpModel` | time to run down to zero speed, s; 0 stops at once |
| `StartPumpAction` | `PumpModel` | time to reach the target speed, s, and the relative speed (1 by default) |
| `SetPressureAction` | producer or consumer | absolute pressure, Pa |
| `SetMassFlowRateAction` | producer or consumer | supply or withdrawal ≥ 0, kg/s |
| `SetSupplyAction` | `ProducerModel` | mixture and temperature, K; no effect on dynamic steps when `EnableBatchTracking` is off |

Actions apply in order before the first internal step and stay in effect afterwards. If the step fails or is cancelled, the solver restores both the accepted state and the settings changed by the list; pass the list again to retry. Values assigned to the models directly are not rolled back. Boundary actions do not change the boundary type.

Before a steady solve, apply the same list to the graph. It returns the inverse actions, and either the whole list applies or none of it:

```csharp
var undo = graph.Apply(actions);
```

For your own models, derive from `ArcAction<TModel>` or `NodeAction<TModel>`.

The resistance of a gate valve follows from its opening: ξ = ξ₀ + (1/(ε·n) − 1)², where n is the open share of the pipe area, ε = 0.57 + 0.043/(1.1 − n) is the Altshul jet contraction, and ξ₀ is the resistance of the fully open valve (0.05 by default). Use `LocalResistanceModel` to set ξ directly.

### Check valves and pump trips

`CheckValveModel` passes oil only from its start to its end. Its arguments are the arc ID, the diameter in metres, and the loss coefficient ξ of the open valve. Place it in parallel with a pump, from suction to discharge, and the flow bypasses the unit after a trip:

```csharp
graph.AddArc(new CheckValveModel(30, 0.5, 3), 1, 2); // bypass of pump 12 between nodes 1 and 2

solver.Step(1, [new StopPumpAction(12, 10)]);        // run down within 10 s
solver.Step(60);
solver.Step(1, [new StartPumpAction(12, 10)]);
```

After each solution the solver checks the valves, switches the wrong ones, and solves the same internal step again, so the accepted result contains no reverse flow. Steady solves work the same way. If the positions do not settle, the solve fails with the valve IDs, and the step rolls back.

The pump speed changes linearly at every internal step. A new command starts from the current speed. A steady solve does not advance the ramp and uses the current speed.

Simplifications:

- A valve switches instantly. Disc inertia and damping are not modelled.
- A stopped pump passes no oil in either direction. Without a bypass the flow breaks off at once when the pump stops, which overestimates the surge.
- The moment of inertia of the unit is not modelled; you set the ramp time.

### Performance

`Flow.State` creates a new state on every read and evaluates its properties again: keep it in a local variable when you need several of them. Hydraulic iterations use `Flow.DensityAt` and `Flow.PropertiesAt`, which allocate nothing for a single oil with the standard model. A custom `IFluidPropertiesModel` works without changes, but creates a state per evaluation until it implements `EvaluateDensity` and `EvaluateProperties`.

`WaveOptions.MaxDegreeOfParallelism` limits the wave pipe preparation, the batch updates and, during a step, the factorization of independent blocks in the linear solver. With 0, the default, large networks factorize blocks in parallel automatically. With 1 the whole step runs on the calling thread and is slower on large networks.

The library does not configure the garbage collector. For large networks the host application may turn off background collection, which reduces the number of short pauses at the cost of longer full collections:

```xml
<PropertyGroup>
  <ConcurrentGarbageCollection>false</ConcurrentGarbageCollection>
</PropertyGroup>
```

### Scaling bench

`bench/HydroNet.Scaling` measures how solver time grows with network size. It generates two families: a conditional Druzhba system (four truncation levels, 50 pumping stations at the top level) and a synthetic network with branches and rings (scale `s`, doubling the size). Every point runs in its own process, three repeats, within 15 minutes per point and 3 hours per run.

```bash
dotnet run -c Release --project bench/HydroNet.Scaling -- all --out <dir>
```

Series: `druzhba`, `synthetic`, `grid` (cell refinement), `batches` (with oil batches) and `threads`. Results go to `raw.csv`, `summary.csv` and `report.md` with log-log slopes per stage; `report --out <dir>` rebuilds the report from existing CSV, `check <druzhba|synthetic> <level|scale>` builds one network and solves it in steady state.

## Русский

HydroNet — разрабатываемый на C# решатель для стационарных и нестационарных расчётов трубопроводных сетей. Давления в узлах и расходы определяются модифицированным методом глобального градиента (МГГ).

Трубы, насосы и клапаны задают собственные гидравлические уравнения. Решатель объединяет их с балансами расходов в узлах. При нестационарном расчёте длинные трубы моделируются методом характеристик с отдельными расходами на входе и выходе. Короткие трубы и сосредоточенные объекты рассчитываются по стационарным уравнениям в рамках того же шага по времени.

На первом этапе разрабатывается реализация для CPU с аналитическими производными, разреженными системами линейных уравнений и проверкой по аналитическим решениям и эталонным задачам.

### Стационарный расчёт нефти

`StaticSolver` один раз заполняет сеть, затем чередует расчёт гидравлики и перенос. После переноса он повторно проверяет гидравлические невязки с обновлёнными свойствами нефти. При отмене или ошибке решатель восстанавливает исходное состояние узлов и дуг.

Абсолютное давление задаётся в Па, температура в К, плотность в кг/м³, кинематическая вязкость в м²/с, удельная энтальпия в Дж/кг. Массовый расход в кг/с положителен при подаче в сеть и в направлении от начала дуги к концу. Состав смеси задаётся массовыми долями.

В [примере на C#](#пример) в трубу с фиксированным давлением на выходе подаётся 1 кг/с. Контрольные расчёты запускаются из корня репозитория с .NET 10.

```sh
dotnet test tests/HydroNet.Solvers.Tests/HydroNet.Solvers.Tests.csproj --filter "FullyQualifiedName~CoupledSteadyTests"
```

### Пример

```csharp
using System;
using HydroNet.Fluids.Oil;
using HydroNet.Models.Nodes;
using HydroNet.Models.Pipes;
using HydroNet.Network;
using HydroNet.Solvers.Hydraulic;
using HydroNet.Solvers.Initialization;
using HydroNet.Solvers.Transport;

var batch = new OilPassport(1, 1, 850, 1e6, null,
    new ViscosityData.Constant(1e-4), 2000, 260, 100);
var properties = new OilPropertiesModel([batch]);
var oil = new OilMixture([(batch, 1)]);
var source = ProducerModel.FromMassFlowRate(1, 1, oil, 293.15);
var graph = new Graph();
graph.AddNode(source);
graph.AddNode(ConsumerModel.FromPressure(2, 1e6));
graph.AddArc(new PipeModel(1, 100, 0.1, 0, 0), 1, 2);

var solver = new StaticSolver(new GraphInitializer(properties),
    new HydraulicSolver(), new TransportSolver(properties));
solver.Solve(graph);
Console.WriteLine($"{source.CalcFlow.Pressure} Pa");
```


### Описание трубопровода файлами

Поверх расчётного ядра стоят два проекта. Ядро от них не зависит.

| Проект | Ответственность |
|---|---|
| `HydroNet.Projects` | Описание трубопровода, единицы, файлы, проверка, стационарный расчёт с именами объектов |
| `HydroNet.Cli` | Команда `hydronet`: ключи, печать, код завершения |

Трубопровод описывается папкой. Начните с копии вымышленного участка [examples/uchastok](examples/uchastok).

```text
участок/
  схема.yaml        узлы, трубы, насосы, задвижки, обратные клапаны, сопротивления
  профиль/*.csv     километр;отметка
  нефти.yaml        паспорта нефтей
  датчики.yaml      место, величина, единица и погрешность датчика; файл необязателен
  режимы/*.yaml     границы и положение оборудования; имя файла — имя режима
```

```sh
dotnet run --project src/HydroNet.Cli -- check examples/uchastok
dotnet run --project src/HydroNet.Cli -- steady examples/uchastok --режим зимний
```

`check` проверяет файлы и показывает все ошибки сразу в виде `файл:строка: объект: причина`. `steady` рассчитывает режим и показания датчиков. Обе команды пишут отчёты Markdown и JSON в папку `отчёты` проекта, другую папку задаёт ключ `--отчёт`. Код завершения: 0 — успех, 1 — ошибка данных, 2 — расчёт не выполнен.

```yaml
# схема.yaml
атмосферное давление: 101325 Па       # необязательно
узлы: [НПС-1/вход, НПС-1/выход, НПС-2/вход]
трубы:
  НПС-1 – НПС-2:
    от: НПС-1/выход
    до: НПС-2/вход
    внутренний диаметр: 1000 мм
    шероховатость: 0.1 мм
    профиль: НПС-1 – НПС-2.csv        # из папки профиль/
    шаг: 500 м                        # необязательно, по умолчанию 500 м
    множитель трения: 1.0             # необязательно, по умолчанию 1
насосы:
  НПС-1/МНА-1: { от: НПС-1/вход, до: НПС-1/выход, напор: [250, 0, -4.0e-6], обточка: 0 % }
задвижки: {}                          # от, до, диаметр, сопротивление открытой (0.05)
обратные клапаны: {}                  # от, до, диаметр, сопротивление
сопротивления: {}                     # от, до, диаметр, сопротивление
```

```yaml
# нефти.yaml
Лёгкая:
  плотность: 850 кг/м³
  опорное давление: 101325 Па         # абсолютное, необязательно
  модуль упругости: 1500 МПа          # необязательно: нет — несжимаемая
  вязкость: { 0 °C: 30 сСт, 20 °C: 12 сСт, 50 °C: 5 сСт }
  теплоёмкость: 2000 Дж/(кг·К)        # необязательно: нет — по формуле Крэга
  температура застывания: -10 °C
```

```yaml
# режимы/зимний.yaml
границы:
  НПС-1/вход: { подача: Лёгкая, температура: 20 °C, давление избыточное: 0.6 МПа }
  НПС-2/вход: { отбор: 2500 м³/ч, расход: рабочий }
оборудование:
  НПС-1/МНА-1: { частота: 100 % }     # или «остановлен»; у задвижки «открытие: 0–100 %»
```

```yaml
# датчики.yaml
PT-1:
  труба: НПС-1 – НПС-2                # или узел: НПС-1/выход, тогда без километра
  километр: 40
  величина: давление избыточное
  единица: МПа
  погрешность: 0.015                  # в единицах датчика или в % показания
  файл: PT-1.csv                      # необязательно, пока не читается
```

- Единица обязательна у каждой размерной величины. Допустимы Па, кПа, МПа, бар, кгс/см²; мм, см, м, км; м³/ч, м³/с; кг/с, кг/ч, т/ч; °C, К; сСт, мм²/с, м²/с; кг/м³; Дж/(кг·К), кДж/(кг·К); %, доля. Вместо `²` и `³` можно писать `2` и `3`.
- Дробь отделяется точкой или запятой. Внутри `{ }` и `[ ]` запятая разделяет элементы: пишите там точку. В списке `напор` программа не отличит `250,5` от двух чисел.
- `напор` — коэффициенты H(Q) по возрастанию степени, Q в м³/ч, H в м.
- `вязкость` — одно значение, две точки (закон Филонова — Рейнольдса) или ровно 0, 20 и 50 °C.
- На границе задаётся ровно одно: `давление избыточное`, `давление абсолютное` или расход. Расход подачи пишется в ключе `величина`, расход отбора — в ключе `отбор`; отбор с заданным давлением — `отбор: по давлению`. Для объёмного расхода укажите `расход: рабочий` или `расход: приведённый` (20 °C, 101 325 Па).
- Режим, в котором узел отбора подаёт нефть в сеть или работающий насос пропускает её назад, считается неосуществимым: код 2.
- В режиме нужны хотя бы одна подача и одно заданное давление. Оборудование, не названное в режиме, работает: насос на 100 %, задвижка открыта.
- Длина трубы — разность крайних километров профиля, километр датчика отсчитывается по той же шкале. Наименьшее давление ищется в точках расчётной сетки и во всех точках профиля.
- Датчики измеряют `давление избыточное`, `давление абсолютное`, `массовый расход`, `объёмный расход рабочий`, `объёмный расход приведённый`, `температура`, `плотность`, `вязкость`. Расходомер в узле показывает расход через узел, на трубе — расход трубы со знаком от начала к концу.
- Файлы сохраняйте в UTF-8, в Excel — «CSV UTF-8».

Теплообмен с грунтом и присадка пока не учитываются, отчёт об этом напоминает.

### То же из C#

Файлы не обязательны: команды — оболочка над библиотекой `HydroNet.Projects`. В коде все величины в СИ, давления абсолютные.

```csharp
using System;
using System.Collections.Generic;
using HydroNet.Fluids.Oil;
using HydroNet.Projects;
using HydroNet.Projects.Description;
using HydroNet.Projects.Steady;

var description = new PipelineDescription(
    Nodes: ["вход", "выход", "конец"],
    Pipes: [new PipeDescription("труба", "выход", "конец", InnerDiameter: 1, Roughness: 1e-4,
        Profile: [new(0, 100), new(60_000, 250), new(100_000, 100)])],
    Equipment: [new PumpDescription("насос", "вход", "выход", Head: [250, 0, -4e-6])],
    Oils: [new OilDescription("Лёгкая", 850, new ViscosityData.Constant(12e-6), PourPoint: 263.15, BulkModulus: 1.5e9)],
    Sensors: [new SensorDescription("PT-1", new SensorLocation.OnPipe("труба", 40_000),
        SensorQuantity.GaugePressure, "МПа", Error: 15_000, IsErrorRelative: false)]);
var regime = new OperatingRegime("зимний", new Dictionary<string, BoundaryCondition>
{
    ["вход"] = new(BoundaryQuantity.AbsolutePressure, 701_325, new SupplyDescription("Лёгкая", 293.15)),
    ["конец"] = new(BoundaryQuantity.WorkingVolumeFlowRate, 2500 / 3600.0)
}, new Dictionary<string, double>());

var project = new PipelineProject(description, [regime]);   // ProjectException со всеми ошибками описания
var result = SteadyCalculation.Run(project, "зимний");      // SteadyCalculationException, если режим неосуществим
Console.WriteLine(SteadyReport.ToMarkdown(result));
```

`PipelineProject.Load("участок")` читает папку, `PipelineProject.Check("участок")` возвращает замечания без исключения, `CheckReport` строит из них отчёт. `PipelineNetwork.Build` даёт граф для собственных расчётов и связь номеров с именами.

### Партии при нестационарном расчёте

В [примере на C#](#transient-oil-batches) используется граф со стационарным профилем, волновой дугой 7 и поставщиком `source`. До стационарного расчёта зарегистрируйте оба паспорта в `OilPropertiesModel` графа. Первую четверть трубы занимает `firstOil`, остальную часть — `secondOil`. Составы задаются экземплярами `OilMixture`. После первого шага `source.SetSupply(secondOil, 293.15)` задаёт состав и температуру подачи в К для следующего шага.

Продолжайте расчёт вызовами `Step(1)` на том же решателе. Для продолжения на том же графе с другими параметрами сетки вызовите `Initialize(graph, new WaveOptions { MaxSegmentLength = 50 }, solver.Time)`. Волновая труба сохраняет принятые партии. При отклонении шага сохраняются время и профили принятого слоя.

Для расчёта только гидравлики отключите перенос партий при инициализации.

```csharp
solver.Initialize(graph, new WaveOptions { MaxSegmentLength = 500, EnableBatchTracking = false });
solver.Step(1);
```

В этом режиме каждая волновая труба использует состав и температуру в начале дуги на момент инициализации. Изменения состава и температуры подачи по сети не распространяются. Оставьте `InitialBatches` пустым. При повторной инициализации с отключённым переносом прежние очереди теряются, а `GetBatchProfile` становится недоступен. По умолчанию перенос включён.

Со штатной моделью нефти решатель сохраняет удельную энтальпию при стандартном давлении для каждой партии, участвующей в смешении внутри ячейки. При изменении состава или температуры партии значение сбрасывается. После добавления притоков трубы могут обновлять ячейки параллельно. Параметр `WaveOptions.MaxDegreeOfParallelism` ограничивает и эту стадию. По умолчанию для обновления партий используется до четырёх потоков. Значение 1 задаёт последовательный расчёт. Пользовательская модель свойств разрешает параллельные вызовы и кэширование независимо через `SupportsConcurrentEvaluation` и `CanCacheSpecificEnthalpy`.

Оба массовых расхода на концах дуги положительны от начала к концу, в кг/с. Расход поставщика положителен при подаче в сеть. Если нефть выходила через конец трубы, её состав за последний внутренний шаг записан в `OutletFlow`, если через начало — в `InletFlow`. Этот состав может объединять несколько партий и отличаться от состава нефти, оставшейся в крайней ячейке. Снимок `GetBatchProfile(7)` показывает текущее содержимое трубы с координатами границ в метрах от начала. Стоимость построения снимка пропорциональна числу ячеек и партий. `HydraulicMass` показывает гидравлический запас в кг, `RelativeMassError` — относительное расхождение запасов, `WaveSpeedWarnings` — предупреждения об отклонении скорости волны.

Модель использует резкий фронт, неизменную при пошаговом расчёте сетку и одну замороженную скорость волны на трубу. Дисперсия, теплообмен и прогноз прихода фронта выходят за рамки этапа.

### Управляющие действия

Действие меняет одну настройку одного узла или дуги. Список действий передаётся вместе с шагом, с начала которого они действуют:

```csharp
using HydroNet.Models.Actions;

solver.Step(1, [new SetOpeningAction(7, 0.4), new SetFrequencyAction(12, 0.95)]);
```

| Действие | Объект | Значение |
|---|---|---|
| `SetOpeningAction` | `ValveModel` | открытие h/d от 0 до 1; при 0 и значениях меньше 1e-9 задвижка закрыта |
| `SetResistanceAction` | `LocalResistanceModel` | коэффициент сопротивления ξ > 0 |
| `SetFrequencyAction` | `PumpModel` | относительная частота > 0, меняется сразу; при значениях меньше 0,01 насос остановлен |
| `StopPumpAction` | `PumpModel` | время снижения частоты до нуля, с; 0 — сразу |
| `StartPumpAction` | `PumpModel` | время выхода на заданную частоту, с, и относительная частота (по умолчанию 1) |
| `SetPressureAction` | поставщик или потребитель | абсолютное давление, Па |
| `SetMassFlowRateAction` | поставщик или потребитель | подача или отбор ≥ 0, кг/с |
| `SetSupplyAction` | `ProducerModel` | состав и температура, К; при отключённом `EnableBatchTracking` не влияет на нестационарные шаги |

Действия применяются по порядку до первого внутреннего шага и остаются в силе после него. При отказе или отмене шага решатель возвращает и принятое состояние, и настройки, изменённые списком; для повтора передайте список снова. Значения, присвоенные моделям напрямую, не откатываются. Тип границы действия не меняют.

Перед стационарным расчётом примените тот же список к графу. Метод возвращает обратные действия; список применяется целиком или не применяется совсем:

```csharp
var undo = graph.Apply(actions);
```

Для собственных моделей наследуйте `ArcAction<TModel>` или `NodeAction<TModel>`.

Сопротивление задвижки определяется её открытием: ξ = ξ₀ + (1/(ε·n) − 1)², где n — открытая доля сечения трубы, ε = 0,57 + 0,043/(1,1 − n) — сжатие струи по Альтшулю, ξ₀ — сопротивление полностью открытой задвижки (по умолчанию 0,05). Чтобы задавать ξ напрямую, используйте `LocalResistanceModel`.

### Обратные клапаны и отключение насоса

`CheckValveModel` пропускает нефть только от своего начала к концу. Его аргументы: ID дуги, диаметр в метрах и коэффициент сопротивления ξ открытого клапана. Поставьте его параллельно насосу, от всасывания к нагнетанию, и после отключения агрегата поток пойдёт в обход:

```csharp
graph.AddArc(new CheckValveModel(30, 0.5, 3), 1, 2); // обвод насоса 12 между узлами 1 и 2

solver.Step(1, [new StopPumpAction(12, 10)]);        // останов за 10 с
solver.Step(60);
solver.Step(1, [new StartPumpAction(12, 10)]);
```

После каждого решения решатель проверяет клапаны, переключает те, чьё положение неверно, и решает тот же внутренний шаг заново, поэтому в принятом результате нет обратного потока. Стационарный расчёт работает так же. Если положения не установились, расчёт завершается ошибкой с ID клапанов, а шаг откатывается.

Частота насоса меняется линейно на каждом внутреннем шаге. Новая команда начинает с текущей частоты. Стационарный расчёт ход не продвигает и использует текущую частоту.

Упрощения:

- Клапан переключается мгновенно, инерция диска и демпфер не учитываются.
- Остановленный насос не пропускает нефть ни в одну сторону. Без обвода поток при останове обрывается сразу, и скачок давления завышен.
- Момент инерции агрегата не учитывается, время хода задаёте вы.

### Производительность

`Flow.State` при каждом обращении создаёт новое состояние и заново вычисляет свойства: если нужно несколько свойств, сохраните состояние в локальной переменной. Гидравлические итерации используют `Flow.DensityAt` и `Flow.PropertiesAt`: для одной нефти со штатной моделью они не выделяют память. Пользовательская `IFluidPropertiesModel` работает без изменений, но создаёт состояние при каждом вычислении, пока не реализует `EvaluateDensity` и `EvaluateProperties`.

`WaveOptions.MaxDegreeOfParallelism` ограничивает подготовку волновых труб, обновление партий и факторизацию независимых блоков линейным решателем на шаге. При 0 (по умолчанию) в больших сетях блоки факторизуются параллельно автоматически. При 1 весь шаг выполняется в вызывающем потоке, и большие сети считаются медленнее.

Библиотека не настраивает сборщик мусора. Для больших сетей приложение может отключить фоновую сборку: коротких пауз станет меньше, но полные сборки будут длиннее:

```xml
<PropertyGroup>
  <ConcurrentGarbageCollection>false</ConcurrentGarbageCollection>
</PropertyGroup>
```

### Стенд масштабирования

`bench/HydroNet.Scaling` измеряет, как время расчёта растёт с размером сети. Он строит два семейства: условную «Дружбу» (четыре уровня обрезки, 50 НПС на верхнем) и синтетическую сеть с ветвлениями и кольцами (масштаб `s`, удвоение размера). Каждая точка считается в отдельном процессе, три повтора, не дольше 15 минут на точку и 3 часов на прогон.

```bash
dotnet run -c Release --project bench/HydroNet.Scaling -- all --out <каталог>
```

Ряды: `druzhba`, `synthetic`, `grid` (мельчение ячеек), `batches` (с партиями нефти) и `threads`. Результаты пишутся в `raw.csv`, `summary.csv` и `report.md` с наклонами в логарифмических осях по стадиям; `report --out <каталог>` пересобирает отчёт из готовых CSV, `check <druzhba|synthetic> <уровень|масштаб>` строит одну сеть и решает стационар.
