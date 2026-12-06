# Alive — Инженерные заметки и спецификация архитектуры

> Ищете практические руководства по работе с Alive? Начните с двуязычной документации:
> **[English Guides](../en/getting-started.md)** · **[Русские руководства](../ru/getting-started.md)** · **[README](../../README.md)**

В этой папке собраны глубокие внутренние заметки по контрактам, границам пакетов и истории принятия решений (ADR).

Ключевая идея: **любой ИИ — от элементарного «ходить по кругу и бить» до AAA-агента с расписанием дня, отрядной тактикой, стелсом, Smart Objects, EQS и асинхронным LLM-слоем — собирается из маленьких равноправных частиц.** Даже сами парадигмы принятия решений (FSM, Behaviour Tree, Utility AI, GOAP, HTN, LLM, кастомные контроллеры) — это взаимозаменяемые композитные частицы, которые свободно вкладываются друг в друга и работают параллельными слоями.

---

## Фундаментальные принципы

1. **Zero-Privilege Extensibility**: ни один штатный модуль (`Alive.FSM`, `Alive.BehaviorTree`, `Alive.Utility`, `Alive.Intents`, `Alive.Unity`) не имеет скрытых прав или внутренних хуков в `Alive.Core`. Всё, что делает официальная поставка, на 100% доступно пользовательскому коду проекта.
2. **Pure C# Core**: `Alive.Core` не зависит от `UnityEngine`. ИИ тестируется в чистом `.NET` за миллисекунды, работает на headless-серверах и в EditMode без сцен. Вся интеграция с Unity — это равноправный слой адаптеров.
3. **Рекурсивная композиция + ортогональные слои**: в ядре живёт минимальный протокол исполняемой активности (`Activity Definition → Bind → Activity Instance`). Все парадигмы мозга вкладываются друг в друга на любую глубину, а `Perception`, `Intents/Channels`, `Coordination`, `SmartObjects`, `SpatialQuery` и `Scheduling` подключаются только там, где нужны.
4. **Нулевой «налог на простоту»**: простой враг собирается за ~15 строк без Blackboard, без арбитра каналов, без DI-контейнера и без планировщика.
5. **Zero-GC на горячем пути**: однократная фаза `Bind` резолвит `Capabilities`, типизированные слоты `Knowledge` (без boxing'а) и подписки `Signals`; повторные `Enter / Tick / Stop` не аллоцируют память.
6. **Первоклассная асинхронность без блокировки симуляции**: долгие операции (LLM, сеть, фоновое планирование) работают неблокирующе с привязанным `CancellationToken` и приземляют результаты на симуляционном тике через потокобезопасный `Async Inbox`.
7. **Полная наблюдаемость и управляемость**: открытый zero-overhead протокол трассировки (`Trace Sink`), детерминированное явное время и RNG, двухфазная остановка (`RequestStop` / `ForceAbort`) и опциональные снапшоты Save/Load с graceful fallback.

---

## Общая карта системы

```mermaid
flowchart TB
    subgraph Authoring["Внешние фронтенды сборки (Authoring)"]
        CodeFirst["Code-First C# Fluent API"]
        Inspector["Unity Inspector (SerializeReference / SO)"]
        JsonDsl["JSON / DSL Blueprints"]
        GraphEditor["Node-Graph Editor (UI Toolkit)"]
        LlmGen["Dynamic Plan / LLM Generator"]
    end

    Authoring -->|"строят неизменяемые"| Def["Activity Definition (Blueprint)"]

    subgraph Core["Alive.Core (Pure .NET Standard 2.1, zero Unity)"]
        Def -->|"Bind(IBindContext)"| Runtime["AgentRuntime + Activity Instance Tree"]
        Caps["Capabilities (узкие порты на Bind)"] --> Runtime
        Know["Typed Knowledge Scopes (World -> Group -> Agent -> Local) + R3"] <--> Runtime
        Sig["Typed Signals + R3"] <--> Runtime
        Inbox["Async Inbox (Thread-Safe + Cancellation)"] --> Runtime
        Clock["SimulationClock + IRandomSource + WakeHint"] --> Runtime
        Runtime --> Trace["ITraceSink (zero-overhead when null)"]
        Runtime <--> Snap["ISnapshotable (Save/Load)"]
    end

    subgraph Paradigms["Равноправные модули парадигм (вкладываются друг в друга)"]
        Comp["Alive.Composition"]
        FSM["Alive.FSM"]
        BT["Alive.BehaviorTree"]
        Util["Alive.Utility"]
        GOAP["Alive.GOAP"]
        LLM["Alive.LLM"]
    end

    subgraph Layers["Ортогональные слои и AAA-модули"]
        Perc["Alive.Perception"]
        Int["Alive.Intents (Open Channels + Policies)"]
        Sched["Alive.Scheduling (AI LOD / Time-Slicing)"]
        Coord["Alive.Coordination (Squads / Tokens)"]
        SO["Alive.SmartObjects (Leases + Activities)"]
        EQS["Alive.SpatialQuery (Gen -> Filter -> Score)"]
    end

    subgraph Adapters["Сериализация и Unity-адаптеры"]
        SerJson["Alive.Serialization.Json (Newtonsoft)"]
        SerBin["Alive.Serialization.MemoryPack"]
        UnityHost["Alive.Unity (Host / Inspector / Gizmos)"]
        UnityDI["Alive.DI.VContainer"]
        UnityAsync["Alive.Async.UniTask"]
        UnityNav["Alive.Unity.Navigation / Physics"]
    end

    Paradigms --> Core
    Layers --> Core
    Adapters --> Core
    UnityHost --> UnityNav
```

---

## Навигация по документации

- [CONTEXT.md](../../CONTEXT.md) — канонический глоссарий терминов домена Alive.
- [01-open-world-audit.md](./01-open-world-audit.md) — предархитектурный аудит открытости границ (что общее, что нельзя тащить в ядро, открытые домены, стресс-тест новых вариантов, риски).
- [02-packages-and-seams.md](./02-packages-and-seams.md) — карта UPM-пакетов, `.asmdef`-зависимости, каталог швов (Seams), глубокие модули и границы сторонних библиотек (`R3`, `Newtonsoft.Json`, `MemoryPack`, `UniTask`, `VContainer`).
- [03-core-contracts.md](./03-core-contracts.md) — детальные C#-контракты `Alive.Core` (жизненный цикл, `Bind`, `Capabilities`, `Knowledge`, `Signals`, `AsyncInbox`, `WakeHint`, `Trace`, `Snapshot`, `TypeCatalog`).
- [04-ecosystem-modules.md](./04-ecosystem-modules.md) — архитектура всех равноправных модулей экосистемы (парадигмы, каналы намерений, восприятие, планировщик, отряды, Smart Objects, EQS, сериализация, Unity-слой и швы редактора).
- [05-composition-scenarios.md](./05-composition-scenarios.md) — сквозные примеры на C#: от «ходи по кругу и бей» до AAA-агента с отрядом, расписанием, EQS и LLM, плюс тест добавления сторонней парадигмы.
- [06-roadmap.md](./06-roadmap.md) — полная история реализации и критерии приёмки.
- [docs/adr/](../adr/) — Architecture Decision Records (ключевые труднообратимые решения и их компромиссы).
