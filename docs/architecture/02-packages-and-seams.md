# Карта пакетов, швов (Seams) и границ зависимостей

Архитектура **Alive** спроектирована как набор **глубоких модулей** (малый стабильный интерфейс + насыщенная реализация за чётким швом) и **полностью независимых UPM-пакетов / `.asmdef`-сборок**.

---

## 1. Правило нулевых привилегий (Zero-Privilege Rule)

Любой официальный пакет (`Alive.FSM`, `Alive.BehaviorTree`, `Alive.Utility`, `Alive.Intents`, `Alive.Unity` и т.д.) подчиняется трём жёстким инвариантам:

1. **Никакого `InternalsVisibleTo`** из `Alive.Core` к модулям парадигм, Unity-адаптерам или сериализаторам (исключение допустимо исключительно для тестовой сборки `Alive.Core.Tests`).
2. **Никаких обратных ссылок**: `Alive.Core` не знает о существовании `Alive.FSM`, `Alive.BehaviorTree`, `Alive.Utility`, `Alive.LLM`, `Alive.Intents`, `Alive.Unity` или любых других пакетов.
3. **Любой пакет можно удалить из проекта**: если в игре не нужны GOAP, LLM и Smart Objects — они вообще не устанавливаются и не компилируются; если в игре нужна собственная реализация FSM или Blackboard — штатная выбрасывается и заменяется без правки остальных пакетов.

---

## 2. Карта пакетов и граф зависимостей

```mermaid
flowchart LR
    subgraph PureNet["Pure .NET Standard 2.1 (0 зависимостей от UnityEngine)"]
        Core["com.alive.core\n(Alive.Core)\n+ R3"]
        Comp["com.alive.composition\n(Alive.Composition)"]
        FSM["com.alive.fsm\n(Alive.FSM)"]
        BT["com.alive.behaviortree\n(Alive.BehaviorTree)"]
        Util["com.alive.utility\n(Alive.Utility)"]
        GOAP["com.alive.goap\n(Alive.GOAP)"]
        LLM["com.alive.llm\n(Alive.LLM)"]
        Perc["com.alive.perception\n(Alive.Perception)"]
        Int["com.alive.intents\n(Alive.Intents)"]
        Sched["com.alive.scheduling\n(Alive.Scheduling)"]
        Coord["com.alive.coordination\n(Alive.Coordination)"]
        SO["com.alive.smartobjects\n(Alive.SmartObjects)"]
        EQS["com.alive.spatialquery\n(Alive.SpatialQuery)"]
        SerJ["com.alive.serialization.json\n(Newtonsoft.Json)"]
        SerM["com.alive.serialization.memorypack\n(MemoryPack)"]
    end

    subgraph UnityLayer["Unity-слой (Unity 2022.3 LTS / Unity 6+)"]
        UCore["com.alive.unity\n(Host / Inspector / Gizmos)"]
        UAsync["com.alive.async.unitask\n(UniTask)"]
        UDI["com.alive.di.vcontainer\n(VContainer)"]
        UNav["com.alive.unity.navigation\n(Unity.AI.Navigation)"]
        UPhys["com.alive.unity.physics\n(Physics / Physics2D)"]
        UEdit["com.alive.unity.editor\n(Live Debugger / Inspector / Graph)"]
    end

    Comp --> Core
    FSM --> Core
    BT --> Core
    Util --> Core
    GOAP --> Core
    LLM --> Core
    Perc --> Core
    Int --> Core
    Sched --> Core
    Coord --> Core
    SO --> Core
    EQS --> Core
    SerJ --> Core
    SerM --> Core

    UCore --> Core
    UAsync --> Core
    UDI --> Core
    UDI --> UCore
    UNav --> UCore
    UNav --> Int
    UPhys --> UCore
    UPhys --> Perc
    UPhys --> EQS
    UEdit --> UCore
```

> [!IMPORTANT]
> Обрати внимание на направление стрелок: **ни один модуль парадигмы (`FSM`, `BT`, `Utility`, `GOAP`, `LLM`) не зависит от другого модуля парадигмы!** При этом они свободно вкладываются друг в друга на любую глубину, потому что все говорят на едином языке `IActivityDefinition` из `Alive.Core`.

---

## 3. Граница сторонних библиотек

В соответствии с принятой политикой зависимостей:

| Слой | Разрешённые сторонние библиотеки | Назначение и заменяемость |
|---|---|---|
| **`Alive.Core` (Pure .NET)** | **`R3`** (Cysharp, pure `.NET Standard 2.1`) | Реактивные потоки для изменений в `Knowledge`, доставки `Signals` и подписки на `ITraceSink`; ноль привязки к `UnityEngine`, работает в чистом `.NET` и Unity. Синхронный hot-path (`TryGet` / `Version`) не требует подписок `R3`. |
| **`Alive.Serialization.Json` (Pure .NET)** | **`Newtonsoft.Json`** | Читаемая полиморфная сериализация `ActivityDefinition` (Blueprints), JSON-снапшотов и JSON-схем для LLM-инструментов за швом `IBlueprintSerializer` / `ISnapshotCodec`. |
| **`Alive.Serialization.MemoryPack` (Pure .NET)** | **`MemoryPack`** | Высокоскоростная zero/low-alloc бинарная сериализация для Save/Load снапшотов и сетевого обмена за тем же швом `ISnapshotCodec`. |
| **`Alive.Async.UniTask` (Unity)** | **`UniTask`** | Zero-alloc `UniTask`-обёртки для написания асинхронных активностей и LLM-клиентов поверх `IAsyncInbox` + `CancellationToken` из `Alive.Core`. Легко заменяется на `Task` или Unity 6 `Awaitable`. |
| **`Alive.DI.VContainer` (Unity)** | **`VContainer`** | Регистрация `ITypeCatalog`, `IScheduler`, `IAliveModule`, `Capabilities` и фабрик `AgentRuntime` в VContainer. Легко заменяется на `Zenject`, `Reflex` или ручной Composition Root. |

> [!NOTE]
> `Newtonsoft.Json` и `MemoryPack` сознательно вынесены в отдельные pure `.NET` пакеты, а не вшиты в `Alive.Core`. Так проект, использующий только `MemoryPack` (или собственный `System.Text.Json`), не тянет лишних зависимостей и не ломает ядро.

---

## 4. Каталог швов (Seams) и адаптеров

По правилу **codebase-design**: *«один адаптер — гипотетический шов; два и более разных адаптера — реальный шов»*. Каждый шов в Alive обоснован минимум двумя принципиально разными адаптерами уже на уровне архитектуры:

| Шов (Interface) | Что скрыто за швом (Depth) | Реальные адаптеры (≥ 2 разных) |
|---|---|---|
| **`IActivityDefinition` / `IActivityInstance`** | Вся внутренняя логика, память, переходы, скоринг, планирование или асинхронный цикл конкретной парадигмы | 1) `StateMachineDefinition` (`Alive.FSM`)<br>2) `BehaviorTreeDefinition` (`Alive.BehaviorTree`)<br>3) `UtilitySelectorDefinition` (`Alive.Utility`)<br>4) `GoapPlannerDefinition` (`Alive.GOAP`)<br>5) `LlmAgentDefinition` (`Alive.LLM`)<br>6) Пользовательское простое действие |
| **`IKnowledgeScope`** | Хранение типизированных слотов без boxing'а, иерархия наследования, версионирование, ленивый `R3`, снапшотинг | 1) `DefaultKnowledgeScope` (плотные типизированные слоты)<br>2) `ReadOnlyProjectedScope` (изолированный срез для LLM/подграфа)<br>3) `NullKnowledgeScope` (нулевой скоуп для примитивных агентов) |
| **`ICapabilityResolver`** | Поиск и валидация узких телесных/мировых портов агента на фазе `Bind` | 1) `MapCapabilityResolver` (чистый C# билдер)<br>2) `CompositeCapabilityResolver` (объединение Agent + World портов)<br>3) `UnityComponentCapabilityResolver` / `VContainerCapabilityResolver` |
| **`IScheduler`** | Частота обновлений, AI LOD по дистанции, бюджет мс на кадр, спящие агенты (`WakeHint`) | 1) `ManualTickDriver` (прямой `agent.Tick(clock)`)<br>2) `AiLodScheduler` (кольца дистанции + пробуждение по сигналам)<br>3) `TimeSlicedScheduler` (фиксированный бюджет мс/кадр) |
| **`IArbitrationPolicy<TIntent>`** | Правила разрешения конкурирующих намерений в одном открытом канале тела | 1) `HighestPriorityPolicy<T>`<br>2) `WeightedBlendPolicy<T>` (steering / look blend)<br>3) `QueueArbitrationPolicy<T>` (речь / последовательные приказы)<br>4) `ExclusiveLeasePolicy<T>` (непрерываемые фазы) |
| **`IBlueprintSerializer` & `ISnapshotCodec`** | Полиморфная сериализация графов и версионированных снапшотов поверх `ITypeCatalog` | 1) `JsonBlueprintSerializer` / `JsonSnapshotCodec` (`Newtonsoft.Json`)<br>2) `MemoryPackSnapshotCodec` (`MemoryPack`)<br>3) `UnityInspectorBlueprintAdapter` (`[SerializeReference]` / `ScriptableObject`) |
| **`IAsyncBridge` / `IAsyncInbox`** | Запуск, отмена и потокобезопасное приземление долгих операций | 1) `DotNetTaskAsyncAdapter` (`System.Threading.Tasks.Task` в чистом `.NET`)<br>2) `UniTaskAsyncAdapter` (`Cysharp.Threading.Tasks.UniTask` в Unity)<br>3) `DeterministicTestAsyncAdapter` (управляемое завершение по шагам в тестах) |
| **`ITraceSink`** | Сбор, фильтрация, буферизация и отображение структурированной истории решений | 1) `NullTraceSink` (нулевая цена)<br>2) `RingBufferTraceSink` (перемотка истории / Visual Logger)<br>3) `R3LiveTraceSink` (стрим в Unity Live Debugger)<br>4) `TestAssertionTraceSink` (проверка последовательности решений в тестах) |
| **`ILlmClient`** (в `Alive.LLM`) | Транспорт, ретраи, стриминг, tool-calling конкретного провайдера | 1) `OpenAiCompatibleClient` (OpenAI / Ollama / vLLM / llama.cpp)<br>2) `GeminiClient` / `AnthropicClient`<br>3) `ScriptedMockLlmClient` (детерминированные тесты и оффлайн-разработка) |
| **`ISpatialGenerator` / `ISpatialTest`** (в `Alive.SpatialQuery`) | Источник геометрии и проверки пространства | 1) `UnityNavMeshGenerator` + `PhysicsRaycastVisibilityTest`<br>2) `Grid2DGenerator` + `TileLosTest` (для 2D/тактических игр)<br>3) `InMemorySpatialWorldAdapter` (чистые `.NET` тесты) |

---

## 5. Модель регистрации и расширяемости без синглтонов

Чтобы в одном процессе можно было запускать несколько независимых симуляций (например, параллельные юнит-тесты или разные игровые миры) без утечек глобального состояния, **Alive не использует глобальные static-реестры**.

Каждый пакет (как официальный, так и пользовательский) экспортирует модуль вида `IAliveModule`:

```csharp
public interface IAliveModule
{
    string ModuleId { get; }
    void Register(IAliveCatalogBuilder builder);
}
```

При инициализации мира/сцены (в `VContainer` `LifetimeScope`, в `MonoBehaviour` Composition Root или в тесте) разработчик явно собирает неизменяемый `ITypeCatalog`:

```csharp
var catalog = new AliveCatalogBuilder()
    .AddModule(new CompositionModule())
    .AddModule(new FsmModule())
    .AddModule(new BehaviorTreeModule())
    .AddModule(new UtilityModule())
    .AddModule(new MyGameCombatModule()) // абсолютно равноправный модуль проекта
    .Build();
```

Для удобства в `Alive.Unity.Editor` предоставляется опциональный хелпер `UnityTypeCacheModuleScanner` (на базе `UnityEditor.TypeCache`), который автоматически обнаруживает пользовательские `[AliveNode]` / `IAliveModule` для выпадающих меню Inspector и будущего Graph Editor — но в рантайме всё по-прежнему проходит через явный неизменяемый `ITypeCatalog`.
