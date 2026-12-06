# Архитектура модулей экосистемы Alive

Все модули ниже — **равноправные внешние пакеты поверх `Alive.Core`**. Ни один из них не имеет скрытых привилегий, и любой из них можно удалить или заменить собственной реализацией проекта.

---

## 1. Базовая композиция (`Alive.Composition`)

Минимальный «клей» для сборки любых поведений без привязки к тяжёлым парадигмам:

- **`SequenceDefinition`**: последовательно исполняет дочерние `IActivityDefinition`; останавливается на первом `Failed` (или с настраиваемой политикой). Корректно прокидывает `RequestStop` → `Stopping` и `ForceAbort` текущему активному ребёнку.
- **`ParallelDefinition`**: запускает дочерние активности одновременно с настраиваемой `ParallelCompletionPolicy` (`WaitAll`, `FirstCompleted`, `FirstSucceeded`, `CancelOthersOnPrimaryDone`). Идеален для «бежать + стрелять + держать сенсоры + фоновый LLM».
- **`LayeredStackDefinition` (Subsumption)**: упорядоченный по приоритету стек слоёв (`(ICondition, IActivityDefinition)`). Верхний активный слой вытесняет нижний через мягкий `RequestStop` (или жёсткий `ForceAbort` для аварийного рефлекса вроде «уворот от гранаты / смерть»).
- **`RepeatDefinition` / `LoopWhileDefinition`**: бесконечный цикл (например, «ходить по кругу и бить») или цикл по условию/счётчику.
- **`GuardDefinition` / `ReactiveAbortDefinition`**: оборачивает любую активность предикатом или `R3`-подпиской на `FactReader<T>` / `SignalKey<T>`, мгновенно инициируя `RequestStop` или `ForceAbort` при нарушении условия.
- **`DelayDefinition` / `CooldownDefinition` / `TimeoutDefinition`**: временные примитивы на `SimulationTime`, выставляющие `WakeHint.At(...)` для сна без нагрузки на CPU.
- **`InlineActionDefinition`**: лёгкий мост для 5-строчных прототипных действий прямо из C#-лямбды.

---

## 2. Модули парадигм принятия решений

Каждый модуль живёт в отдельном пакете и не зависит от других парадигм, но **принимает любую `IActivityDefinition` в качестве исполняемого содержимого** — это обеспечивает рекурсивную композицию произвольной глубины.

### 2.1 `Alive.FSM` (Конечные и иерархические автоматы)

- **Состояние (`FsmState`)**: `StateId` + любая `IActivityDefinition` (простое действие, вложенная FSM, BT, Utility-селектор и т.д.).
- **Переходы (`FsmTransition`)**:
  - `ConditionTransition`: проверка `ICondition` (на `FactReader<T>` / `Capabilities`);
  - `SignalTransition`: реактивный переход по `SignalKey<T>` через `R3` (работает даже когда автомат в `WakeHint.UntilSignal`!);
  - `CompletionTransition`: переход при завершении активности состояния (`Succeeded`, `Failed` или конкретный `OutcomeTag`).
- **Уважение `Stopping`**: при срабатывании обычного перехода FSM вызывает `current.RequestStop()`. Пока текущее состояние находится в `Stopping` (доигрывает прыжок/анимацию выхода), FSM ждёт его завершения и только затем вызывает `next.Enter()`. Переходы с флагом `InterruptMode.ImmediateAbort` (например, «получил смертельный урон / оглушён») вызывают `ForceAbort()`.
- **Наблюдаемость & Save/Load**: эмитит `FsmTransitionTrace(from, to, trigger)` и реализует `ISnapshotable` (сохраняет `CurrentStateId`).

### 2.2 `Alive.BehaviorTree` (Деревья поведения)

- Классические композиты: `BtSequence`, `BtSelector`, `BtFallback`, `BtParallel`, `BtRandomSelector` (на `IRandomSource`).
- **Реактивные Observer Aborts (`LowerPriority`, `Self`, `Both`)**: строятся не через дорогое перепроверки всего дерева сверху вниз каждый тик, а через подписку на `FactReader<T>.Version` / `R3.Changed` — если условие левой ветки внезапно стало истинным, правая ветка корректно сворачивается (`RequestStop` или `ForceAbort`).
- **Полная совместимость исходов**: `Succeeded` и `Failed` из `ActivityOutcome` трактуются нативно; бесконечная дочерняя FSM внутри ветки BT работает ровно пока её не прервёт декоратор или родитель.
- **Трассировка**: эмитит `BtNodeEnteredTrace` / `BtNodeCompletedTrace` / `BtAbortTrace`.

### 2.3 `Alive.Utility` (Утилитарный ИИ)

- **Опция (`UtilityOption`)**:
  - `OptionId`;
  - набор `IConsideration` (каждая возвращает нормализованный вклад `0..1` через `IResponseCurve`: линейная, квадратичная, логистическая, ступенчатая или пользовательская) + заменяемый `IScoreAggregator` (компенсированное произведение Dave Mark, среднее, минимум, кастомный);
  - `Bonus/Inertia` (гистерезис против «дёрганья» между двумя почти равными опциями) и `MinCommitmentDuration` / `Cooldown`;
  - любая целевая `IActivityDefinition`.
- **Поведение переключения**: когда другая опция уверенно обгоняет текущую (с учётом гистерезиса), селектор вызывает `current.RequestStop()` → дожидается окончания `Stopping` → запускает победителя.
- **Трассировка**: публикует `UtilityEvaluationTrace` — таблицу всех опций, разложение скоров по каждой `IConsideration` и причину выбора/удержания (золотой стандарт отладки AAA Utility AI!).

### 2.4 `Alive.GOAP` (Целевое планирование действий)

- **Модель мира (`IWorldStateCodec`)**: проецирует релевантные факты из `KnowledgeScope` в компактное состояние планировщика (bitmask / struct-вектор для zero-GC поиска A*).
- **Действия (`GoapActionDefinition`)**: `Preconditions`, `Effects`, динамическая `Cost` + любая исполняемая `IActivityDefinition` (включая поддеревья BT или SmartObject-активности!).
- **Цели (`GoapGoal`)**: `DesiredState` + приоритет (может вычисляться через `IConsideration` из `Alive.Utility`!).
- **Исполнение и асинхронный поиск**: тяжёлый A*-поиск может выполняться либо синхронно с time-slice лимитом узлов/тик, либо в фоновом потоке с доставкой готового плана через `IAsyncInbox`. При `Failed` одного из шагов планировщик анализирует `OutcomeTag` и перепланирует.

### 2.5 `Alive.LLM` (Когнитивный асинхронный агентный слой)

Спроектирован так, чтобы **LLM никогда не тормозил 60 Гц игру** и работал в связке с детерминированным «спинным мозгом»:

- **Паттерн «Две скорости мышления» (System 1 + System 2)**:
  - `ParallelDefinition` запускает рядом:
    - *System 1 (60 Гц)*: реактивный слой (Utility/BT/FSM/рефлексы, движение, уклонение, бой, следование текущей директиве из `Knowledge`);
    - *System 2 (0.2–0.5 Гц / по сигналам)*: `LlmCognitionDefinition` (`Alive.LLM`).
- **Узкие порты `Alive.LLM`**:
  - `ILlmClient`: транспорт к любому провайдеру (OpenAI-compatible / Gemini / Anthropic / локальный llama.cpp / Mock для тестов) с поддержкой стриминга и `CancellationToken`.
  - `IContextProjector`: собирает компактный структурированный срез из `KnowledgeScope` (только помеченные/выбранные факты, память событий, доступные цели) — никогда не дампит всю сырую память без фильтра.
  - `IAgentTool`: типизированный инструмент с JSON-схемой (через `Newtonsoft.Json`), который при вызове от LLM либо записывает высокоуровневую директиву/цель в `KnowledgeScope` (`FactWriter<T>`), либо публикует `Signal`, либо запускает `IActivityDefinition` через `IDynamicActivityHost`.
- **Потокобезопасность и защита от устаревшего ответа**:
  - При старте запроса фиксируется `ContextEpoch` (версия ключевых фактов, например «в бою ли агент»);
  - HTTP/инференс идёт полностью в фоне (через `Task` или `UniTask` в Unity-адаптере) с привязанным `CancellationToken` от `ActivityInstance` (смерть агента немедленно рвёт HTTP-запрос!);
  - Ответ (и чанки стрима речи в канал `Speech`) доставляется на симуляционный поток через `IAsyncInbox`;
  - Перед применением тулов `IStalenessGuard` проверяет, не устарел ли ответ за те 2 секунды, пока LLM думал (например, за это время начался бой — мирная реплика отбрасывается).

---

## 3. Ортогональные слои агента

### 3.1 `Alive.Intents` (Открытые каналы тела и политики арбитрации)

Решает многоканальное управление телом (ноги + руки + взгляд + речь + турели) без единого зашитого `enum`:

```csharp
public sealed class ChannelKey<TIntent> : IChannelKey
{
    public string Id { get; }
    public ChannelKey(string id) => Id = id;
}

public readonly struct IntentSubmission<TIntent>
{
    public TIntent Payload { get; }
    public float Priority { get; }
    public float Weight { get; }
    public NodePath Source { get; }
    public bool RequestExclusiveLease { get; }
}

public interface IArbitrationPolicy<TIntent>
{
    bool TryResolve(
        ReadOnlySpan<IntentSubmission<TIntent>> submissions,
        in SimulationTime time,
        out TIntent resolved,
        out NodePath winnerSource);
}

public interface IChannelActuator<TIntent>
{
    void Apply(in TIntent intent, in SimulationTime time);
    void OnIdle(in SimulationTime time);
}
```

- **Штатные заменяемые политики**:
  - `HighestPriorityPolicy<T>` (побеждает максимальный приоритет; рефлекс перебивает патруль);
  - `WeightedBlendPolicy<T>` (требует `IIntentBlender<T>` — идеально для смешивания steering-векторов движения или взгляда);
  - `QueueArbitrationPolicy<T>` (реплики речи или последовательные жесты встают в очередь и не обрывают друг друга);
  - `ExclusiveLeasePolicy<T>` (активность с `Lease` удерживает канал, пока не отпустит его или не будет `ForceAbort`нута).
- Активности получают `IIntentWriter<TIntent>` как обычную `Capability` на фазе `Bind` и вызывают `Submit(...)` в `Tick()` (пишется в переиспользуемый буфер без аллокаций).
- В конце `AgentRuntime.Step()` пост-тик хук `IntentArbitrator.Flush()` разрешает все каналы, передаёт результат в `IChannelActuator<TIntent>`, очищает буферы и при активном `ITraceSink` записывает победителя и проигравших.

### 3.2 `Alive.Perception` (Восприятие и субъективная память)

- **Сенсоры (`ISensor`)** — обычные активности (могут работать в параллельном слое или управляться собственным расписанием/LOD!).
- **Стимулы (`IStimulus<T>`)** — открытые типизированные события (зрение, слух, урон, запах, радар, магия).
- **Память (`PerceptionMemory`)**: хранит субъективные записи (`PerceivedTarget`: последняя известная позиция, уверенность `Confidence 0..1`, время последнего контакта, политика затухания `IMemoryDecayPolicy`) и публикует агрегированные факты в `KnowledgeScope` (`FactWriter<T>`) + импульсы «заметил нового врага / потерял из виду» в `ISignalBus`.

### 3.3 `Alive.Scheduling` (Планирование обновлений, AI LOD, Time-Slicing)

Внешний заменяемый оркестратор для десятков и сотен агентов:
- **`ManualDriver`**: просто `agent.Step(time)` — ноль накладных расходов для 1–10 агентов или юнит-тестов.
- **`AiLodScheduler`**: опирается на `ILodEvaluator` (дистанция до камеры/игрока, видимость, важность):
  - *LOD 0 (Close)*: каждый кадр (60 Гц);
  - *LOD 1 (Mid)*: 10 Гц (с накопленным честным `DeltaSeconds`);
  - *LOD 2 (Far)*: 1–2 Гц или только по `WakeHint` / `Signals`;
  - *LOD 3 (Offscreen / Simulated)*: абстрактная фоновая симуляция расписания без физики и NavMesh!
- **`TimeSlicedScheduler`**: жёсткий бюджет (например, 1.0 мс на кадр) с round-robin + priority queue, гарантирующий стабильный frame time даже при пиках перепланирования.
- **Уважение `WakeHint`**: спящие агенты (`UntilSignal`, `At(t)`) пропускаются за O(1) и мгновенно возвращаются в активную очередь при приходе `Signal` или доставки в `AsyncInbox`.

---

## 4. Макро-модули для AAA-сценариев

### 4.1 `Alive.Coordination` (Отряды, роли, тактические токены и AI Director)

- **Виртуальный агент-координатор**: отряд, взвод, фракция или AI Director — это такой же `AgentRuntime` (без телесных capabilities!), которому принадлежит `GroupKnowledgeScope`. Он использует те же `Utility` / `FSM` / `BT` / `LLM` для оценки обстановки, назначения ролей и отправки приказов через `Signals` и групповые факты.
- **Тактические токены (`TokenPool`)**: открытые типизированные пулы (`TokenKey`, например `MeleeAttackToken` с лимитом 2, `GrenadeToken` с лимитом 1 и кулдауном 8с). Агент берёт токен через `TryAcquire(out TokenLease)` → `TokenLease` является `IDisposable` и привязывается к активности, **гарантированно освобождаясь при `Completed` или `ForceAbort` (смерти бойца)**!

### 4.2 `Alive.SmartObjects` (Умные объекты мира и бронирования)

- **Инверсия знаний**: стул, кровать, верстак, костёр, укрытие, пулемётная точка или запертая дверь реализуют `ISmartObject` и объявляют `SmartObjectSlot`:
  - открытые теги (`TagId`: `"rest"`, `"craft.smithing"`, `"cover.high"`, `"guard.post"`);
  - требования к агенту (какие `Capabilities` или факты нужны);
  - **готовый `IActivityDefinition`** (как именно воспользоваться этим объектом!).
- **Бронирование (`ReservationLease`)**:
  - Агент находит свободный слот по тегам, бронирует его (`TryReserve` → `ReservationLease`), подходит и монтирует `slot.InteractionActivity` через `IDynamicActivityHost.Mount(...)`.
  - Если агента прерывают мягко (`RequestStop`), активность Smart Object корректно доигрывает «встать со стула» в фазе `Stopping`, а затем отпускает `ReservationLease`.
  - Если агента убивают (`ForceAbort`), `ReservationLease` освобождается мгновенно в том же кадре — объект никогда не зависает «вечно занятым».

### 4.3 `Alive.SpatialQuery` (Модульный аналог Unreal EQS)

Полностью движково-независимый дженерик-конвейер `SpatialQueryDefinition<TItem>`:
1. **`ISpatialGenerator<TItem>`**: порождает кандидатов (точки на NavMesh в кольце, точки вокруг цели, известные укрытия, доступные Smart Objects, тайлы 2D-сетки).
2. **`ISpatialFilter<TItem>`**: быстрые булевы отсечения (дистанция, наличие пути, отсутствие гранат рядом, незанятость).
3. **`ISpatialScorer<TItem>`**: выставление веса (линия видимости, укрытие от врагов, высота, близость к союзникам) через кривые нормализации.
- Поддерживает **time-slicing** (проверка 60 кандидатов разбивается на 3 кадра по 20 raycast'ов) и легко вызывается как обычная `IActivityDefinition`, записывая победителя в `FactWriter<TItem>`!

---

## 5. Сериализация, Unity-адаптеры и швы редактора

### 5.1 `Alive.Serialization.Json` (`Newtonsoft.Json`) и `Alive.Serialization.MemoryPack` (`MemoryPack`)

- Оба пакета работают исключительно через явный `ITypeCatalog` (никакого `TypeNameHandling.All` с уязвимостями и поломками при переименовании C#-классов — только стабильные `TypeId`!).
- **`Alive.Serialization.Json`**:
  - `IBlueprintSerializer` для чтения/записи `IActivityDefinition` в JSON (читаемые диффы в Git, hot-reload, генерация планов от LLM);
  - `ISnapshotCodec` для человекочитаемых debug-снапшотов.
- **`Alive.Serialization.MemoryPack`**:
  - `ISnapshotCodec` для сверхбыстрых бинарных Save/Load-снапшотов в продакшене и сетевых дампов состояния.

### 5.2 Unity-слой (`Alive.Unity`, `Alive.Async.UniTask`, `Alive.DI.VContainer`, `Alive.Unity.*`)

- **`Alive.Unity`**:
  - `AliveAgentHost` (`MonoBehaviour`) — тонкий хост, связывающий `GameObject`, локальные `Capabilities`, `AgentRuntime` и `IScheduler`; автоматически вызывает `ForceAbort` и `Dispose` в `OnDestroy()`.
  - **Authoring в Inspector**: `AliveBlueprintAsset` (`ScriptableObject`) с полиморфным `[SerializeReference]`-деревом DTO-моделей, которые компилируются в те же неизменяемые `IActivityDefinition` из `Alive.Core` (поддержка подграфов-ссылок на другие `AliveBlueprintAsset`).
  - **Scene View Gizmos**: модульный отрисовщик, который читает `IDiagnosticInspectable` и `ITraceSink` (укрытия, EQS-точки с цветами скоров, текущая цель, вектора `Intents`, статус `SmartObject`-броней).
- **`Alive.Async.UniTask`**: базовый класс `UniTaskActivityInstance` — позволяет писать асинхронные действия и LLM-клиенты через zero-alloc `async UniTask`, автоматически связывая `CancellationToken` и приземляя результат через `IAsyncInbox`.
- **`Alive.DI.VContainer`**: `IContainerBuilder` расширения (`RegisterAliveCatalog`, `RegisterAliveModule<T>`, `RegisterAliveScheduler`, резолвинг `Capabilities` из `IObjectResolver` на фазе `Bind`).
- **`Alive.Unity.Navigation` & `Alive.Unity.Physics`**: готовые `IChannelActuator<MoveIntent>` для `NavMeshAgent` / `CharacterController`, сенсоры зрения/слуха на `Physics.OverlapSphereNonAlloc` / `RaycastCommand` (Jobs), и генераторы/фильтры для `Alive.SpatialQuery`.

### 5.3 Швы для будущего Node-Graph редактора (`Alive.Editor` / `Alive.Editor.Graph`)

По правилам `open-world-architecture-guard` редактор **не знает жёсткого списка парадигм и узлов**:
- Каждый модуль (или игра) в своей Editor-сборке регистрирует **Editor Contributions** по `TypeId`:
  - `INodeInspectorRenderer` (как рисовать узел в Inspector и GraphView);
  - `ITracePayloadRenderer` (как красиво показать `UtilityScoreTrace` графиком, `FsmTransitionTrace` стрелкой, а `LlmPromptTrace` — карточкой диалога в Live Debugger!);
- Визуальные координаты графа (позиции, группы, заметки, цвета) хранятся в **отдельном sidecar-слое** `GraphLayoutMetadata` с привязкой к стабильному `NodeId`, так что `Alive.Core` и рантайм-билд никогда не тащат мусор редактора.
