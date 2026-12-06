# Контракты ядра `Alive.Core`

> Целевой таргет: **`netstandard2.1` / `C# 9.0`**, 0 зависимостей от `UnityEngine`. Единственная допустимая внешняя зависимость ядра — чистая `.NET`-библиотека **`R3`** для ленивых реактивных подписок.

В этом документе зафиксированы интерфейсы, инварианты, жизненный цикл и performance-требования ядра `Alive.Core`. В соответствии с `codebase-design`, «интерфейс» включает не только C#-сигнатуры, но и правила порядка вызовов, гарантии отмены и аллокаций.

---

## 1. Идентификация узлов (`NodeId`, `NodePath`)

Каждый узел в `IActivityDefinition` имеет локально-стабильный `NodeId`. Это единый адрес для `Trace Sink`, `Snapshot` (Save/Load), валидации на `Bind Phase` и будущего Node-Graph редактора.

```csharp
namespace Alive.Core
{
    public readonly struct NodeId : IEquatable<NodeId>
    {
        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public NodeId(string value) => Value = value ?? string.Empty;
        // Equals / GetHashCode / ToString / implicit helpers
    }

    /// <summary>
    /// Неизменяемый путь от корня графа к текущему экземпляру,
    /// вычисляемый один раз на фазе Bind (zero-alloc на горячем пути).
    /// Пример: "root/combat_fsm/attack_bt/move_to_cover"
    /// </summary>
    public readonly struct NodePath : IEquatable<NodePath>
    {
        public string FullPath { get; }
        public NodeId LocalId { get; }
        public int StableHash { get; }
    }
}
```

---

## 2. Поведенческая единица (`IActivityDefinition` / `IActivityInstance`)

### 2.1 Автомат фаз жизненного цикла

```mermaid
stateDiagram-v2
    [*] --> Idle : Bind(IBindContext)
    Idle --> Running : Enter(tick) [returns Running]
    Idle --> Completed : Enter(tick) [instant complete]

    Running --> Running : Tick(tick) [Running]
    Running --> Completed : Tick(tick) [Completed]
    Running --> Stopping : RequestStop(tick) [commit window active]
    Running --> Completed : RequestStop(tick) [immediate stop -> Stopped]
    Running --> Completed : ForceAbort(tick) [always immediate -> Aborted]

    Stopping --> Stopping : Tick(tick) [finishing commit]
    Stopping --> Completed : Tick(tick) [commit done -> Stopped/Succeeded/Failed]
    Stopping --> Completed : ForceAbort(tick) [always immediate -> Aborted]

    Completed --> Idle : Reset (on next Enter)
    Idle --> [*] : Dispose()
    Completed --> [*] : Dispose()
```

### 2.2 Статус, исходы и открытые причины

```csharp
namespace Alive.Core
{
    public enum ActivityPhase : byte
    {
        Idle = 0,
        Running = 1,
        Stopping = 2,
        Completed = 3
    }

    public enum CompletionKind : byte
    {
        Succeeded = 0,
        Failed = 1,
        Stopped = 2,
        Aborted = 3
    }

    /// <summary>
    /// Открытый типизированный дескриптор прикладной причины завершения или отказа.
    /// Модули и игры определяют собственные теги без изменения ядра.
    /// Пример: public static readonly OutcomeTag PathBlocked = new("nav.path_blocked");
    /// </summary>
    public readonly struct OutcomeTag : IEquatable<OutcomeTag>
    {
        public static readonly OutcomeTag None = default;
        public string Id { get; }
        public bool IsSet => !string.IsNullOrEmpty(Id);

        public OutcomeTag(string id) => Id = id ?? string.Empty;
    }

    public readonly struct ActivityOutcome : IEquatable<ActivityOutcome>
    {
        public CompletionKind Kind { get; }
        public OutcomeTag Tag { get; }

        public ActivityOutcome(CompletionKind kind, OutcomeTag tag = default)
        {
            Kind = kind;
            Tag = tag;
        }

        public static ActivityOutcome Succeeded(OutcomeTag tag = default) => new(CompletionKind.Succeeded, tag);
        public static ActivityOutcome Failed(OutcomeTag tag = default)    => new(CompletionKind.Failed, tag);
        public static ActivityOutcome Stopped(OutcomeTag tag = default)   => new(CompletionKind.Stopped, tag);
        public static ActivityOutcome Aborted(OutcomeTag tag = default)   => new(CompletionKind.Aborted, tag);
    }

    public readonly struct ActivityStatus : IEquatable<ActivityStatus>
    {
        public ActivityPhase Phase { get; }
        public ActivityOutcome Outcome { get; }

        public bool IsRunning   => Phase == ActivityPhase.Running;
        public bool IsStopping  => Phase == ActivityPhase.Stopping;
        public bool IsActive    => Phase == ActivityPhase.Running || Phase == ActivityPhase.Stopping;
        public bool IsCompleted => Phase == ActivityPhase.Completed;

        public static ActivityStatus Running  => new(ActivityPhase.Running, default);
        public static ActivityStatus Stopping => new(ActivityPhase.Stopping, default);
        public static ActivityStatus Completed(ActivityOutcome outcome) => new(ActivityPhase.Completed, outcome);
    }
}
```

### 2.3 Контракты Definition и Instance

```csharp
namespace Alive.Core
{
    /// <summary>
    /// Неизменяемое описание поведения. Безопасно разделяется между множеством агентов.
    /// </summary>
    public interface IActivityDefinition
    {
        NodeId Id { get; }
        IActivityInstance Bind(IBindContext context);
    }

    /// <summary>
    /// Мутабельный экземпляр поведения, привязанный к конкретному агенту.
    /// Переиспользуется на повторных Enter() без аллокаций.
    /// </summary>
    public interface IActivityInstance : IDisposable
    {
        NodePath Path { get; }
        ActivityPhase Phase { get; }

        /// <summary>
        /// Запускает активность из состояния Idle или Completed.
        /// Может завершиться мгновенно за 0 тиков.
        /// </summary>
        ActivityStatus Enter(in TickContext tick);

        /// <summary>
        /// Выполняет один синхронный шаг. Вызывается только в фазах Running или Stopping.
        /// </summary>
        ActivityStatus Tick(in TickContext tick);

        /// <summary>
        /// Мягкий запрос остановки. Если активность не в непрерываемой фазе,
        /// она обязана освободить ресурсы и вернуть Completed(Stopped) в тот же вызов.
        /// Если в непрерываемой фазе — возвращает Stopping и завершается в ближайшем Tick().
        /// </summary>
        ActivityStatus RequestStop(in TickContext tick, OutcomeTag reason = default);

        /// <summary>
        /// Жёсткая принудительная отмена (смерть, оглушение, удаление агента).
        /// ИНВАРИАНТ: обязана синхронно освободить все Lease/токены, отменить
        /// CancellationToken фоновых задач и перевести Phase в Completed(Aborted).
        /// Не имеет права оставаться в Running/Stopping и не должна бросать исключений.
        /// </summary>
        void ForceAbort(in TickContext tick, OutcomeTag reason = default);
    }
}
```

### 2.4 Удобный базовый класс `ActivityInstanceBase` (нулевой boilerplate для простых действий)

Чтобы автор простого действия не писал один и тот же конечный автомат фаз, `Alive.Core` предоставляет необязательный базовый класс `ActivityInstanceBase`:
- автоматически ведёт `Phase` и защищает инварианты переходов;
- по умолчанию реализует `RequestStop` как мгновенный вызов `OnExit(tick, ActivityOutcome.Stopped(reason))`;
- активности с непрерываемым окном переопределяют `OnRequestStop` (возвращают `ActivityStatus.Stopping` и доигрывают выход в `OnTick`);
- автоматически управляет жизненным циклом `CancellationTokenSource` для фоновых задач (создаётся лениво только при первом обращении к `CancellationToken`, отменяется на `ForceAbort` и при завершении!).

### 2.5 Динамическое монтирование подграфов (`IDynamicActivityHost`)

Для **Smart Objects**, **GOAP-планов** и **LLM-инструментов**, где `IActivityDefinition` становится известен только в рантайме, ядро предоставляет узкий контракт динамического монтирования:

```csharp
public interface IDynamicActivityHost
{
    /// <summary>
    /// Создаёт дочерний BindContext (опционально с локальным KnowledgeScope и
    /// дополнительными Capabilities, например слотом SmartObject) и биндит Definition.
    /// Вызывающий обязан вызвать Dispose() у возвращённого экземпляра по окончании использования.
    /// </summary>
    IActivityInstance Mount(
        IActivityDefinition definition,
        NodeId mountSlotId,
        IKnowledgeScope? localScopeOverride = null,
        ICapabilityResolver? extraCapabilities = null);
}
```

---

## 3. Фаза привязки (`IBindContext`) и три ортогональных канала

### 3.1 `IBindContext` и защита от Service Locator

`IBindContext` передаётся **исключительно** в `IActivityDefinition.Bind(IBindContext)` и **отсутствует в `TickContext`**. Все зависимости разрешаются один раз при сборке и валидируются до первого тика.

```csharp
public interface IBindContext
{
    AgentId AgentId { get; }
    NodePath CurrentPath { get; }
    ICapabilityResolver Capabilities { get; }
    IKnowledgeScope Knowledge { get; }
    ISignalBus Signals { get; }
    IAsyncInbox AsyncInbox { get; }
    IDynamicActivityHost DynamicHost { get; }
    ITypeCatalog Catalog { get; }

    /// <summary>
    /// Создаёт дочерний контекст для вложенного узла с обновлённым NodePath
    /// и опциональным локальным KnowledgeScope (например, параметры подграфа).
    /// </summary>
    IBindContext ForChild(NodeId childId, IKnowledgeScope? localScope = null);

    /// <summary>
    /// Регистрирует нефатальную или фатальную проблему валидации привязки,
    /// чтобы собрать полный отчёт за один проход (а не падать на первой ошибке).
    /// </summary>
    void ReportDiagnostic(BindDiagnostic diagnostic);
}
```

### 3.2 Канал 1: Capabilities (`ICapabilityResolver`)

```csharp
public interface ICapabilityResolver
{
    bool TryResolve<TCapability>(out TCapability capability) where TCapability : class;

    /// <summary>
    /// Возвращает узкий порт или фиксирует диагностическую ошибку Bind с указанием NodePath
    /// и отсутствующего типа TCapability.
    /// </summary>
    TCapability Require<TCapability>() where TCapability : class;
}
```

- `Alive.Core` **не объявляет ни одного конкретного интерфейса `Capability`** (ни `IMover`, ни `IHealth`, ни `IWeapon`). Их определяют модули или сам игровой проект.
- В простом проекте можно передать 1–2 интерфейса напрямую в `new CapabilityMap().Add<IMover>(mover)`. В крупном Unity-проекте `Alive.DI.VContainer` / `UnityComponentCapabilityResolver` собирает их автоматически.

### 3.3 Канал 2: Typed Knowledge (`FactKey<T>`, `IKnowledgeScope`, `FactReader<T>`, `FactWriter<T>`)

```csharp
public enum FactPersistence : byte
{
    Transient = 0,   // не попадает в Save/Load Snapshot
    Persistent = 1   // сохраняется и восстанавливается в Snapshot
}

public enum ScopeLookup : byte
{
    SelfOrAncestors = 0, // Local -> Agent -> Group -> World
    LocalOnly = 1,       // строго в текущем скоупе
    RootOnly = 2         // строго в корневом скоупе (World)
}

/// <summary>
/// Иммутабельный типизированный дескриптор факта. Не хранит глобального состояния.
/// Пример: public static readonly FactKey<TargetInfo> PrimaryTarget = new("combat.primary_target");
/// </summary>
public sealed class FactKey<T> : IFactKey
{
    public string Id { get; }
    public Type ValueType => typeof(T);
    public FactPersistence Persistence { get; }

    public FactKey(string id, FactPersistence persistence = FactPersistence.Transient) { ... }
}

public interface IKnowledgeScope
{
    string ScopeName { get; }
    IKnowledgeScope? Parent { get; }

    /// <summary>
    /// Вызывается один раз на фазе Bind. Возвращает zero-boxing ручку
    /// с прямой ссылкой на типизированный слот FactSlot<T>.
    /// </summary>
    FactReader<T> BindRead<T>(FactKey<T> key, ScopeLookup lookup = ScopeLookup.SelfOrAncestors);
    FactWriter<T> BindWrite<T>(FactKey<T> key, ScopeLookup lookup = ScopeLookup.LocalOnly);

    /// <summary>
    /// Создаёт дочерний скоуп (например, Agent поверх Group, или Local Subgraph поверх Agent).
    /// </summary>
    IKnowledgeScope CreateChild(string scopeName);

    /// <summary>
    /// Интроспекция слотов для Live Debugger, LLM Context Projector и Save/Load.
    /// </summary>
    IReadOnlyCollection<IFactSlotView> EnumerateSlots(bool includeAncestors = false);
}

public readonly struct FactReader<T>
{
    public bool HasValue { get; }
    public int Version { get; }               // инкрементируется при каждой записи — идеально для дешёвого кэша
    public bool TryGet(out T value);
    public T GetOrDefault(T fallback = default!);

    /// <summary>
    /// Ленивый реактивный поток R3. Внутренний Subject аллоцируется ТОЛЬКО если
    /// на это свойство реально кто-то подписался.
    /// </summary>
    public R3.Observable<FactChange<T>> Changed { get; }
}

public readonly struct FactWriter<T>
{
    public void Set(in T value);
    public void Clear();
    public bool TryGet(out T value);
}
```

**Инварианты `Knowledge`**:
- **Zero-boxing**: внутренний слот `FactSlot<T>` хранит поле `T _value` напрямую (для `struct` нет boxing'а в `object`).
- **O(1) без словарей в `Tick`**: `FactReader<T>` / `FactWriter<T>` хранят прямую ссылку на `FactSlot<T>`, разрешённую на фазе `Bind`.
- **Детерминированная видимость**: запись по умолчанию идёт в `LocalOnly` (чтобы локальная ветка случайно не перезаписала глобальный факт отряда или мира без явного `ScopeLookup.SelfOrAncestors`).

### 3.4 Канал 3: Typed Signals (`SignalKey<T>`, `ISignalBus`)

```csharp
public sealed class SignalKey<T> : ISignalKey
{
    public string Id { get; }
    public Type PayloadType => typeof(T);
    public SignalKey(string id) { ... }
}

public interface ISignalBus
{
    void Publish<T>(SignalKey<T> key, in T payload);
    R3.Observable<T> Observe<T>(SignalKey<T> key);
}
```

- Подписка на `ISignalBus.Observe` происходит на фазе `Bind` (с сохранением `IDisposable` в `R3.DisposableBag`, который освобождается в `Dispose()`).
- При публикации любого сигнала на спящем агенте (`WakeHint.UntilSignal`) шина уведомляет `AgentRuntime` → агент помечается как «требующий пробуждения» для внешнего `IScheduler`.

---

## 4. Время, детерминизм, `WakeHint` и `Async Inbox`

```csharp
public readonly struct SimulationTime
{
    public double ElapsedSeconds { get; }
    public float DeltaSeconds { get; }
    public long TickIndex { get; }
}

public interface IRandomSource
{
    float NextFloat();                 // [0, 1)
    int NextInt(int minInclusive, int maxExclusive);
}

public readonly struct WakeHint
{
    public WakeMode Mode { get; }      // Immediate, AtTime, UntilSignal
    public double WakeAtElapsedSeconds { get; }

    public static WakeHint Immediate => ...;
    public static WakeHint UntilSignal => ...;
    public static WakeHint At(double elapsedSeconds) => ...;
    public static WakeHint Min(WakeHint a, WakeHint b) => ...; // композитор берёт ближайшее пробуждение детей
}

public readonly struct TickContext
{
    public AgentId AgentId { get; }
    public SimulationTime Time { get; }
    public IRandomSource Random { get; }
    public ITraceSink? Trace { get; }          // null -> 0 аллокаций и 0 работы

    /// <summary>
    /// Позволяет активности попросить планировщик разбудить агента позже
    /// (например, по окончании таймера или до прихода сигнала).
    /// </summary>
    public void RequestWake(WakeHint hint);
}
```

### Потокобезопасный `IAsyncInbox`

```csharp
public interface IAsyncDelivery
{
    void DeliverOnSimulationThread();
}

/// <summary>
/// Единственная точка входа фоновых потоков в состояние агента.
/// </summary>
public interface IAsyncInbox
{
    /// <summary>
    /// Потокобезопасный вызов из любого потока (HTTP/LLM, ThreadPool, UniTask).
    /// Не мутирует агента немедленно — ставит доставку в lock-free очередь и будит агента.
    /// </summary>
    void Enqueue(IAsyncDelivery delivery);

    /// <summary>
    /// Вызывается AgentRuntime в начале тика на потоке симуляции.
    /// </summary>
    int Drain(int maxItems = int.MaxValue);
}
```

---

## 5. Наблюдаемость (`ITraceSink`, `IDiagnosticInspectable`)

```csharp
/// <summary>
/// Маркер открытой диагностической записи. Каждая парадигма определяет свои payload-типы
/// (UtilityScoreTrace, FsmTransitionTrace, BtAbortTrace, LlmPromptTrace, IntentArbitrationTrace).
/// </summary>
public interface ITracePayload
{
    string EventKind { get; }
}

public readonly struct TraceRecord
{
    public AgentId AgentId { get; }
    public long TickIndex { get; }
    public double ElapsedSeconds { get; }
    public NodePath Source { get; }
    public ITracePayload Payload { get; }
}

public interface ITraceSink
{
    bool IsEnabled { get; }
    void Record(in TraceRecord record);
}

/// <summary>
/// Опциональный контракт для живой интроспекции активного экземпляра в отладчике.
/// </summary>
public interface IDiagnosticInspectable
{
    void WriteDiagnostics(IDiagnosticWriter writer);
}
```

> [!TIP]
> **Правило нулевой цены**: в коде модулей перед созданием `ITracePayload` всегда стоит guard `if (tick.Trace is { IsEnabled: true } trace)`. В релизной сборке при `Trace == null` это одна проверка ссылки, 0 аллокаций и ~1 нс.

---

## 6. Опциональное сохранение состояния (`ISnapshotable`, `ISnapshotCodec`)

```csharp
public interface ISnapshotable
{
    int SchemaVersion { get; }
    void CaptureSnapshot(ISnapshotWriter writer);
    void RestoreSnapshot(ISnapshotReader reader, int capturedSchemaVersion);
}

public enum SnapshotMismatchBehavior : byte
{
    ResetBranch = 0,     // безопасный перезапуск несовместимого узла/ветки (по умолчанию)
    SkipNode = 1,        // пропустить восстановление узла, сохранить остальное
    FailLoad = 2         // строгий режим (для тестов/детерминированных реплеев)
}

public sealed class AgentSnapshot
{
    public int FormatVersion { get; init; }
    public string RootDefinitionId { get; init; } = string.Empty;
    public IReadOnlyList<FactSnapshotEntry> PersistentFacts { get; init; }
    public IReadOnlyDictionary<string, NodeSnapshotEntry> NodeStates { get; init; }
}

public interface ISnapshotCodec
{
    byte[] Serialize(AgentSnapshot snapshot);
    AgentSnapshot Deserialize(ReadOnlySpan<byte> data);
}
```

**Как работает graceful fallback при обновлении графа в патче игры**:
1. Все персистентные факты `KnowledgeScope` (`FactPersistence.Persistent`) восстанавливаются по `FactKey.Id` (удалённые ключи пропускаются с предупреждением).
2. `AgentRuntime` обходит дерево `IActivityInstance`: для узлов, реализующих `ISnapshotable`, ищет запись по стабильному `NodePath.FullPath`.
3. Если узел найден и версия совместима — вызывает `RestoreSnapshot`. Если граф изменился и ветки больше нет — применяется `SnapshotMismatchBehavior` (по умолчанию `ResetBranch`), не ломая загрузку сохранения.

---

## 7. `AgentRuntime` — глубокая точка входа для любого масштаба

`AgentRuntime` объединяет жизненный цикл корня, `AsyncInbox`, `Knowledge`, `Signals`, `WakeHint`, `Trace` и `Snapshot` за минимальным интерфейсом:

```csharp
public sealed class AgentRuntime : IDisposable
{
    public AgentId Id { get; }
    public IKnowledgeScope Knowledge { get; }
    public ISignalBus Signals { get; }
    public IAsyncInbox AsyncInbox { get; }
    public WakeHint NextWakeHint { get; }
    public bool HasPendingWake { get; }

    public static AgentRuntime Create(AgentBuildOptions options);

    /// <summary>
    /// 1. Дренирует AsyncInbox (результаты фоновых/LLM задач).
    /// 2. Выполняет Enter (если Idle) или Tick корневой активности.
    /// 3. Прогоняет опциональные пост-тик хуки (например, IntentArbitrator.Flush()).
    /// 4. Обновляет NextWakeHint для внешнего IScheduler.
    /// </summary>
    public ActivityStatus Step(in SimulationTime time);

    public ActivityStatus RequestStop(in SimulationTime time, OutcomeTag reason = default);
    public void ForceAbort(in SimulationTime time, OutcomeTag reason = default);

    public AgentSnapshot CaptureSnapshot();
    public SnapshotRestoreReport RestoreSnapshot(AgentSnapshot snapshot, SnapshotMismatchBehavior onMismatch = SnapshotMismatchBehavior.ResetBranch);
}
```

- Для **простого врага** достаточно вызвать `AgentRuntime.Create(...)` с одним `IActivityDefinition` и `agent.Step(time)` в `Update()`.
- Для **AAA-агента** `AgentRuntime` регистрируется во внешнем `IScheduler`, получает родительский `KnowledgeScope` отряда/мира, пост-тик фазу `IntentArbitrator` и живой `ITraceSink`.
