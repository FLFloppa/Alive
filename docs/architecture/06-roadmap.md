# Поэтапный план реализации Alive (Roadmap)

План построен по принципу **Proof-of-Architecture с ранней проверкой швов**: на каждом этапе каждый новый шов проверяется минимум двумя принципиально разными адаптерами и сквозными тестами, а реальная Unity-проверка подключается сразу после стабилизации ядра.

---

## Phase 0 — Инфраструктура репозитория и Dual-Target каркас

**Цель**: поднять структуру UPM-пакетов (`Packages/com.alive.*`) и `.NET` solution (`Alive.sln`), чтобы все чистые `.NET`-пакеты собирались и тестировались через `dotnet test` за секунды, и одновременно подключались в Unity как нативные UPM-пакеты через `.asmdef`.

**Состав**:
- Структура `Packages/com.alive.core`, `Packages/com.alive.composition`, и т.д. (каждый пакет с `package.json`, `Runtime/*.asmdef`, `Tests/*.asmdef`).
- `Alive.sln` + `.csproj` под `netstandard2.1` (C# 9.0) и `.NET 8/9` тестовые проекты (`NUnit` / `BenchmarkDotNet` для проверки zero-GC).
- Автоматическая проверка правила нулевых привилегий: запрет `InternalsVisibleTo` из `Alive.Core` в любые пакеты экосистемы.

**Definition of Done**: `dotnet test` зелёный на пустом скелете, Unity открывает локальные UPM-пакеты без ошибок компиляции.

---

## Phase 1 — Ядро `Alive.Core` + `Alive.Composition` (Фундамент)

**Цель**: реализовать минимальный, бронебойный, zero-GC рантайм ядра.

**Состав**:
- `NodeId`, `NodePath`, `ActivityPhase`, `CompletionKind`, `OutcomeTag`, `ActivityOutcome`, `ActivityStatus`.
- `IActivityDefinition`, `IActivityInstance`, `ActivityInstanceBase`, `IDynamicActivityHost`.
- `IBindContext` + `BindDiagnostic` (fail-fast валидация зависимостей до старта).
- Три канала: `ICapabilityResolver` (`CapabilityMap`), `IKnowledgeScope` (zero-boxing `FactSlot<T>`, иерархия скоупов, `Version`, ленивый `R3.Observable<FactChange<T>>`), `ISignalBus` (на `R3`).
- `SimulationTime`, `IRandomSource`, `WakeHint`, `TickContext`, `IAsyncInbox`, `AgentRuntime`.
- `ITraceSink` (нулевой оверхед при `null`, `RingBufferTraceSink`, `TestAssertionTraceSink`), `ISnapshotable`, `ITypeCatalog` / `IAliveCatalogBuilder`.
- `Alive.Composition`: `Sequence`, `Parallel`, `LayeredStack`, `Repeat`, `Guard/ReactiveAbort`, `Delay`, `Cooldown`, `Timeout`, `InlineAction`.

**Proof-of-Architecture тесты**:
- Сценарий 1 («ходи по кругу и бей») работает с 0 аллокаций в `Step()` после прогрева.
- Проверка двухфазного прерывания (`RequestStop` → `Stopping` → `Completed`, и мгновенный `ForceAbort`).
- Потокобезопасная доставка через `IAsyncInbox` из фонового `Task` + мгновенная отмена по `CancellationToken` при `ForceAbort`.
- Валидация `Bind` ловит отсутствующую `Capability` с точным `NodePath`.

---

## Phase 2 — Proof-of-Composition: 4 разнородные парадигмы + `Alive.Intents` + Сериализация

**Цель**: доказать на практике, что радикально разные парадигмы мозга свободно вкладываются друг в друга без правок ядра, а сериализация работает через два разных формата.

**Состав**:
- `Alive.FSM` (состояния с любыми `IActivityDefinition`, переходы по условиям/сигналам/`Completed`, уважение `Stopping`, `ISnapshotable`).
- `Alive.BehaviorTree` (`Selector`, `Sequence`, `Parallel`, реактивные `ObserverAbort` на `FactReader.Version`/`R3`, декораторы).
- `Alive.Utility` (`IConsideration`, `IResponseCurve`, `IScoreAggregator`, гистерезис/инерция, детальный `UtilityEvaluationTrace`).
- `Alive.LLM` (базовый протокол: `ILlmClient`, `IContextProjector`, `IAgentTool`, `IStalenessGuard`, `LlmCognitionDefinition` поверх `IAsyncInbox` + `ScriptedMockLlmClient` для детерминированных тестов + `OpenAiCompatibleClient`).
- `Alive.Intents` (открытые `ChannelKey<TIntent>`, `IntentArbitrator`, `HighestPriority`, `WeightedBlend`, `Queue`, `ExclusiveLease`).
- `Alive.Serialization.Json` (`Newtonsoft.Json`: Blueprints + JSON-снапшоты) и `Alive.Serialization.MemoryPack` (`MemoryPack`: бинарные Save/Load-снапшоты с проверкой graceful fallback при изменении графа).

**Proof-of-Architecture тесты**:
- Сценарий 2 (Utility → HFSM → BT → непрерываемый `LeapAttack` с `RequestStop` и `ForceAbort`).
- Сценарий с `Parallel(60 Гц реактивный бой + фоновый Mock LLM)` и проверкой устаревания контекста (`IStalenessGuard`).
- Round-trip сериализация графа через `Newtonsoft.Json` и Save/Load снапшота через `MemoryPack` (включая тест на удаление/переименование узла между версиями).
- **Zero-Privilege Test**: добавление тестовой сторонней парадигмы в отдельной тестовой сборке с 0 правок в `Alive.*`.

---

## Phase 3 — Unity-слой, DI, UniTask и живая песочница в Unity

**Цель**: подключить Alive к реальному Unity-проекту с удобным authoring и визуальной отладкой.

**Состав**:
- `Alive.Unity`: `AliveAgentHost`, `AliveBlueprintAsset` (`ScriptableObject` + `[SerializeReference]`-дерево), Scene View Gizmos по `IDiagnosticInspectable`.
- `Alive.Async.UniTask`: zero-alloc `UniTaskActivityInstance` поверх `IAsyncInbox`.
- `Alive.DI.VContainer`: расширения `IContainerBuilder` для `ITypeCatalog`, `IScheduler`, `IAliveModule` и `Capabilities`.
- `Alive.Unity.Navigation` & `Alive.Unity.Physics`: `NavMeshAgent` актуатор, `OverlapSphereNonAlloc`/`Raycast` сенсоры.
- `Alive.Scheduling`: `AiLodScheduler`, `TimeSlicedScheduler`, сон/пробуждение по `WakeHint`.
- `Alive.Unity.Editor` (v1): базовый Live Debugger (окно Play Mode: активное дерево, факты `KnowledgeScope`, лента `TraceSink` с подключаемыми `ITracePayloadRenderer`).

**Definition of Done**: живая демонстрационная сцена в Unity с 50+ агентами, AI LOD, переключением Utility→FSM→BT, многоканальным движением/взглядом/речью и работающим Live Debugger без GC-спайков.

---

## Phase 4 — AAA-макромодули (`Perception`, `Coordination`, `SmartObjects`, `SpatialQuery`, `GOAP`)

**Цель**: закрыть полный спектр AAA-задач (отрядная тактика, стелс, живой город с расписанием дня, динамическое планирование).

**Состав**:
- `Alive.Perception`: память стимулов, уверенность (`Confidence`), затухание (`IMemoryDecayPolicy`), агрегация в `Knowledge` + `Signals`.
- `Alive.Coordination`: виртуальные агенты-директора/отряды, `TokenPool` с `TokenLease` (гарантированный возврат при `ForceAbort`), роли.
- `Alive.SmartObjects`: `ISmartObject`, `SmartObjectSlot`, `ReservationLease` + динамическое монтирование `ActivityDefinition` через `IDynamicActivityHost`.
- `Alive.SpatialQuery`: дженерик-конвейер `Generator → Filter → Scorer` с time-slicing + адаптеры к `UnityNavMesh`/`Physics`.
- `Alive.GOAP`: компактный A*-планировщик (синхронный time-sliced и фоновый через `IAsyncInbox`), перепланирование по `OutcomeTag`.

**Proof-of-Architecture тесты**:
- Полный Сценарий 3 (отряд с токенами + расписание дня на Smart Objects + EQS укрытия + асинхронный LLM + смерть бойца с проверкой, что все брони SmartObject, токены отряда и HTTP-запросы освободились в тот же кадр).

---

## Phase 5 — Продвинутый Editor, Visual Logger и Node-Graph (`Alive.Editor.Graph`)

**Цель**: довести Developer & Designer Experience до коммерческого уровня.

**Состав**:
- Visual Logger с записью `RingBufferTraceSink` и таймлайном перемотки истории решений агента/отряда.
- Визуальный Node-Graph редактор на UI Toolkit / GraphView (`Alive.Editor.Graph`), полностью построенный на `ITypeCatalog` + sidecar `GraphLayoutMetadata` + `INodeInspectorRenderer` contributions (пользовательские ноды и парадигмы появляются в редакторе наравне со штатными).
- Набор дополнительных интеграций по запросу (`Alive.DI.Zenject`, Unity 6 `Awaitable`, провайдеры `Alive.LLM.Gemini` / `Alive.LLM.Ollama`).

---

## Phase 6 — Zero-String Designer UX Studio & Decoupled Ergonomics (Реализовано)

- **Zero-String Typed Keys & Open Extensibility**: `AliveKeyLibraryAsset` с открытыми `[AliveKeyType]` / `AliveFactRef<T>` / `AliveSignalRef<T>`, Searchable Key Picker + C# static key discovery, полиморфные `[SerializeReference] AliveFactBinding`, `FsmTransitionTriggerModel`, `UtilityConsiderationModel`, `ConditionNodeModel`, единый `AlivePolymorphicRefDrawer<TBase>` и 0 привилегий для встроенных типов во всём репозитории.
- **Multi-Paradigm Graph Studio**: Breadcrumb drill-down (`TreeGraphView`, `FsmGraphView`, `GoapGraphView` с Live A* Simulator), Live Play Mode Overlay с бегущими импульсами, `Live Facts & Signals` панель на открытых `IAliveLiveFactFieldContributor` / `IAliveLiveSignalEditor`, Scene View бейджи (`AliveAgentSceneOverlay`), и 100% No-Code Designer Showcase.
- **Developer Ergonomics & Decoupled Navigation**: `AliveActionNodeModel<TState>`, `IPathfinderCapability` (`UnityNavMeshPathfinder` / `DirectPathfinder`), `UnitySteeringIntent`, `IAliveLocomotionMotor` и `AlivePathSteeringBodyComponent` с открытыми провайдерами патфайндера и мотора без зависимости от `NavMeshAgent`.

---

## Phase 7 — Production Scale, Live Craft & World Intelligence (Реализовано)

- **7.1 Production Performance & Zero-GC Pooling**: кэш компиляции `AliveBlueprintAsset`, zero-GC `AgentRuntime.ResetForReuse()` + `KnowledgeScope.ClearLocalValues()`, пулинг `AliveAgentHost.ResetForPool()` / `pauseWhenDisabled`, открытые `[SerializeReference] AliveLodPolicy` (`Distance`, `CameraFrustum`, `FactBoost`, `CompositeBest`) в `AliveSchedulerBehaviour`, `ProfilerMarker` телеметрия и 500-Agent Benchmark Scene.
- **7.2 Live Craft & Authoring Power**: Play Mode `⚡ Apply Live` Hot-Reload блюпринтов с сохранением `KnowledgeScope` через `CaptureSnapshot(includeTransientFacts: true)`, параметризованный `SubBlueprintNodeModel` со scoped `inputOverrides`, глубокий Copy/Paste поддеревьев (`Ctrl+C/V`), глобальный поиск нод (`Ctrl+F`) и `Find References` по ключам в `AliveKeyLibraryAssetEditor`.
- **7.3 3D Visual Debugging, Time-Travel & Snapshots**: открытый `IAliveInstanceGizmoRenderer` с 3D Vision FOV/LOS и 3D EQS Heatmap (`ISpatialQueryDebugView<Vector3>`), Time-Travel Playback из `AliveVisualLoggerWindow` прямо в `AliveBlueprintGraphWindow` (`AliveTimeTravelBridge`), `AliveWorldSaveBridge` и `Save/Load Snapshot` в `AliveLiveDebuggerWindow` через открытый `IAliveSnapshotFileCodec`.
- **7.4 World Intelligence**: интеграция `Alive.Perception` (`AlivePerceptionMemoryComponent`, память целей в Vision без мгновенной амнезии LOS, `AliveAcousticWorldComponent` + `HearingSensorNodeModel`), открытый 2D/3D физический бэкенд `AliveSpatialPhysicsProvider` (`Physics3D` / `Physics2D`) для Vision и EQS, визуальная LLM-нода `LlmCognitionNodeModel` + `AliveOpenAiClientComponent`.
- **7.5 Onboarding Templates**: открытый `IAliveBlueprintTemplate` (встроенные и студийные стартовые шаблоны), авто-фиксеры для LLM/Hearing и `GameObject → Alive` меню (3D NavMesh, Custom Steering, 2D Top-Down, Acoustic World, Save Bridge).

---

## Фаза 8 — Atomic Composability & Progressive DX (Реализовано)

- **8.1 Composable Intent Channels & `[AliveCapability]`**: `AgentBuildOptions.GetOrCreateSharedBuilder` + `options.ConfigureIntentArbitrator(...)` с `ChannelOrReplace<TIntent>` (несколько независимых компонентов/каналов сливаются в один общий `IntentArbitrator` без перезатирания); атрибут `[AliveCapability]` на любом `MonoBehaviour` автоматически регистрирует его как Capability в `AliveAgentHost` и Pre-Flight Validator без ручного `IAliveCapabilityContributor`.
- **8.2 Атомарный EQS-пайплайн**: `SpatialQueryNodeModel` разобран на открытые `[SerializeReference]`-атомы (`SpatialGeneratorModel`: `NavMeshRing`, `PlanarRing`, `PlanarGrid`; `SpatialFilterModel`: `LineOfSight`, `DistanceRange`, `PathReachable`; `SpatialScorerModel`: `DistanceToFact`, `Elevation`, `FlankAngle`) — пользовательские генераторы/фильтры/скореры подключаются на равных правах через `TypeCache`.
- **8.3 Универсальные атомы Knowledge/Signals и композируемый геймплей**: `AliveFactRefBase` / `AliveSignalRefBase` (полиморфный `AliveKeyRefDrawer`), `ApplyFactBindingNodeModel` (`Set Any Fact`), `ClearFactNodeModel` (`Clear Any Fact`), `EvaluateCurveFactNodeModel` (`Remap Float Fact (Curve)`), `SendSignalNodeModel` + `AliveSignalEmitterModel<TPayload, TRef>`, `WaitForSignalNodeModel`, `AnySignalTriggerModel` (FSM), `ReserveSmartObjectNodeModel` и 2D/3D `SampleNavPointNodeModel`.
- **8.4 Progressive Disclosure DX**: `AliveInstantActionNodeModel` и `AliveSimpleActionNodeModel` (с безопасным `AliveAgentContext` для шаринга Blueprint между сотнями агентов без объявления `struct State`), полный набор генераторов `Assets → Create → Alive → ...` (8 шаблонов под все уровни расширения) и ступенчатый гайд [`docs/guides/developer-quickstart.md`](../guides/developer-quickstart.md) (Levels 0–4).

---

## Фаза 9 — Open Multi-Domain 3D/2D & Smart Traversal Navigation (Реализовано)

- **9.1 Pure `.NET` `com.alive.navigation` Core**: engine-agnostic `NavVec3`/`NavPose`/`NavBounds`, открытые `INavigationDomain`, `INavigationLink` (`EvaluateTraversal` с живой стоимостью, `PrerequisiteAnchor`, `IActivityDefinition`, `ITraversalPreconditionResolver`), `NavigationAgentProfile` (`ISurfaceAcceptancePolicy`, `NavAbilityTag`, `INavigationCostModifier` с доступом к `IKnowledgeScope`), пулированный бюджетируемый zero-GC A* (`BudgetedNavigationPlanner`), первоклассная `NavigateAlongRouteDefinition` Activity (динамическое монтирование переходов через `IDynamicActivityHost`, `SoftStop`/`ForceAbort`, авто-перепланирование по `WorldVersion`) и `TangentAndVolumeAvoidanceSolver` (`ILocalAvoidanceSolver`).
- **9.2 Чанковый 3D Surface Voxel / Point-Normal Domain**: `SurfaceVoxelNavDomain` сэмплирует полы, стены и потолки в `(Position, Normal, Clearance, SurfaceTag)`, сшивает внутренние и внешние 90° углы, сглаживает путь (`IRouteSmootherDomain`) и тайм-слайсно перестраивает только затронутые чанки при `InvalidateBounds`.
- **9.3 Воздушные домены & Порталы `Surface ↔ Air`**: адаптивный 3D Sparse Voxel Octree (`VolumetricOctreeNavDomain`), 2D `Physics2D` домен (`Grid2DNavDomain`), равноправный адаптер `UnityNavMeshNavDomain` и открытые авто-порталы взлёта/посадки (`SurfaceAirPortalGeneratorModel`).
- **9.4 Авто-паркур & Smart Traversal Prefabs**: `AliveNavigationWorldComponent`, открытые генераторы паркура (`JumpGap`, `LedgeClimb`, `DropDown`) и саморегистрирующиеся префаб-компоненты: многоэтажный лифт с выносной кнопкой и живым расчётом ETA (`AliveElevatorComponent`), разрушаемая стена с авто-`InvalidateBounds` (`AliveDestructibleBarrierComponent`), кастомный линк (`AliveCustomTraversalLinkComponent`) и `AliveWorldPreconditionResolverComponent`.
- **9.5 6-DOF Моторика, Blueprint-ноды & Editor Tooling**: `AliveSurfaceNavAgentComponent` (плавная 6-DOF ориентация по нормалям стен/потолков, 3D-полёт, 2D XY и Local Avoidance), zero-string ключи `NavAbilityTagRef`/`NavSurfaceTagRef`, ноды `NavigateToFactNodeModel`, `SampleNavDomainPointNodeModel`, `CheckRouteReachableConditionModel`, `AliveNavWorldDataAsset` (кнопка **Bake** + Runtime build) и Scene View Gizmos.
- **9.6 Интерактивный полигон `VerticalNavigationLab`**: меню `Alive → Setup Vertical Navigation Lab` (паук 6-DOF на стене/потолке, 3D-дрон в SVO, паркурщик, человек у лифта с выносной кнопкой/питанием/лестницей/разрушаемой стеной и живым HUD) + `Alive → Setup 2D Flying Navigation Mini-Lab`.

---

## Фаза 10 — Deep Extension Seams Across All Ecosystem Packages (Реализовано)

По итогам 6-сценарного стресс-аудита всех 9 пакетов экосистемы закрыты 12 глубоких точек расширения без потери Zero-GC и Open-World принципов:

- **10.1 Scheduling, Intents & SpatialQuery**: приоритетная сортировка due-агентов в `AiLodScheduler` (высокоприоритетные боссы не голодают при узком бюджете) + автоматическая публикация `SchedulingFacts.CurrentLodTag`; стек временной подмены актуаторов `IIntentSubmissionBus.PushActuatorOverride<T>` (посадка в технику/шейпшифтинг без пересборки `AgentRuntime`) + инспекция победителя `TryGetLastWinner<T>`; zero-alloc `stackalloc` в `TopKRandomWinnerSelector` и открытый `ISpatialClaimRegistry<T>` + `UnclaimedSpatialFilter<T>` + `ClaimWinner(...)` против коллизий укрытий в отряде.
- **10.2 Moving Frames, Dynamic Gravity & Live Navigation Profile**: открытые `INavigationReferenceFrame` + декоратор `MovingFrameNavDomain` (0 мс перепекания на летящих кораблях/поездах) + Unity-компонент `AliveMovingNavFrameComponent`; `IGravityFieldProvider` (`ConstantGravityField`, `SphericalPlanetGravityField`, `AliveSphericalGravityFieldComponent`, `SphericalPlanetFloorPolicyModel`) для планетоидов и вращающихся станций; живая мутация `NavigationAgentProfile` и динамический `INavigationProfileProvider` без пересборки агента.
- **10.3 Utility AI, Token Preemption & Cooperative Smart Objects**: открытые политики выбора `IUtilitySelectionPolicy` (`ArgMax`, `WeightedRandomTopK`, `Softmax`), сквозные модификаторы черт/баффов `IUtilityScoreModifierDefinition` (`TagMultiplier`, `FactTag`) и параметризованный `ParameterizedUtilitySelectorDefinition<TTarget>` (оценка всех пар `(Option, Target)`); приоритетное вытеснение в `ITokenPoolSet.TryAcquire` с `TokenLease.Revoked` и авто-отменой дочерней активности в `AcquireTokenScopeDefinition`; многослотовые кооперативные Smart Objects (`SmartObjectSyncBarrier`, `SmartObjectGroup`, `CooperativeSyncActivityDefinition` с распространением `ForceAbort`).
- **10.4 Perception, GOAP & Navigation ↔ GOAP Bridge**: открытая политика слияния полезной нагрузки `IStimulusPayloadFusionPolicy<TPayload>` (`Latest`, `HigherConfidence`, `StimulusKindPriority` — шум шагов не затирает точное зрение) и обмен памятью в отряде `PerceptionMemory.ShareMemoryWith(...)`; живые процедурные предусловия `IGoapActionConditionDefinition` (`When` / `WhenFact`, исключение недоступных действий до A* без раздувания 64 бит); переиспользуемый оракул `GoapDomainSpec.TryProbeGoal(...)`, `CompositeTraversalPreconditionResolver` и мост `GoapTraversalPreconditionResolver` (`AliveGoapPreconditionResolverComponent`) для многошаговой разблокировки Smart Traversal Links силами GOAP.

---

## Фаза 11 — Alive Studio Visual & UX Overhaul (Реализовано и подтверждено Live Visual QA)

Полный редизайн визуального языка, эргономики и отладочных инструментов редактора Unity 6, проверенный на живых скриншотах (BEFORE → AFTER → Polished AFTER) через `unity-cli`:

- **11.1 Calm Slate Design System & Resizable Studio Shell**: единая спокойная тема `AliveStudioTheme.uss` (`#11141A` / `#161A22`, нормализованные контролы без серых «кирпичей» и с корректной специфичностью семантических кнопок `.alive-btn-warn` / `.alive-btn-danger` / `.alive-btn-success`), 6-ролевая палитра + `HarmonizeAccent` и `DrawDotMatrixGrid` в `AliveStudioStyle.cs`; чистый тулбар без обрезки имени Blueprint, перетаскиваемый `TwoPaneSplitView` с авто-сворачиванием сайдбара на GOAP Board, всегда-раскрытый Inspector без свёрнутого `▶ Properties`, горячие клавиши `Ctrl+D` (Duplicate) и `Ctrl+M` (Mute/Bypass), а также схема layout sidecar `v2` (`snapToGrid`, `showMinimap`, `collapsed`, `groups`).
- **11.2 Tree Graph Ergonomics, Minimap, Utility Sparklines & Live Facts**: мягкие тени карточек и ровный внутренний 3px акцент без угловых артефактов, 172px просвет между портами и чистые edge-пилюли (без префиксов `opt:`/`state:`/`act:`), исправлена live-подсветка порталов под `UtilitySelector` (включая `State Machine (HFSM)`) + мягкое приглушение неактивных веток; Marquee box multi-select, `Shift+Click`, `Shift+Drag` поддерева, 16px Snap-to-Grid, редактируемые Group Comment Boxes, inline-сворачивание поддеревьев, ПКМ-меню с zero-privilege `Wrap With...` через `TypeCache`, плавающий Canvas HUD, интерактивная Minimap с зажатой рамкой вьюпорта; открытый `UtilityInspectorRenderer` с `Painter2D` превью кривых (`AnimationCurve` sparklines) для `FloatFactCurve` и `DistanceConsideration`; чистый `AliveLiveInspectorPanel` без `alive.*` шума и с компактными полями.
- **11.3 GOAP Board, FSM Canvas, 5-Lane Visual Logger & Live Debugger**: дедупликация `intents.resolved` в `IntentArbitration.cs` (запись только при смене победителя или конкуренции `submissionCount > 1` — 99% спама убрано); компактная GOAP Board без горизонтальных скроллбаров и клиппинга с секцией `When (Procedural Guard)`; чистый FSM Canvas с HUD вместо лишней верхней полосы; `AliveVisualLoggerWindow` с 5 цветными Domain Swimlanes (`Brain`, `Lifecycle`, `Nav / World`, `Sensing / Tok`, `Intents`), чипами фильтрации (Intents выключены по умолчанию), табличным выводом и защитой от hot-reload стейла `_selectedAgent`; `AliveLiveDebuggerWindow` с `TwoPaneSplitView`, табличным Knowledge Scope, `Hide Intents` и едиными доменными цветами трассы.
- **11.4 Unity 6 Scene View Overlay, 3D Path Probe & UITK Inspectors**: нативный `[Overlay(typeof(SceneView))]` **`AliveSceneStudioOverlay`** с чипами слоёв (`Badges`, `Vision/EQS`, `Nav Surface`, `Nav Air`, `Smart Links`), быстрыми запусками окон и интерактивным **Edit-Mode 3D Path Probe** (перетаскиваемые пины `A`/`B`, профили `Human Floor`, `Spider 360°`, `3D Flying Drone`, `Parkour + All Links`, `Selected Agent Profile`, цветовая 3D-визуализация сегментов пола/стен/потолка/воздуха/линков); перевод `AliveNavigationWorldEditor`, `AliveKeyLibraryAssetEditor` и `AliveAgentHostEditor` на единый UI Toolkit `CreateInspectorGUI()`.

---

## Фаза 12 — Production Hardening, O(N·K) Navigation Scalability, Sub-Blueprints & Unity Test Suite (Реализовано и подтверждено 68/68 тестами + Live QA)

Закрытие всех архитектурных, производительных, UX и production-находок комплексного аудита перед внешним релизом:

- **12.1 Open-World Navigation Polish, Sub-Cell SVO Precision & O(N·K) Scalability**: полиморфные виртуальные методы `DrawGizmos(...)` и `DescribeStats(...)` на `AliveNavDomainProvider` (удалены все хардкодные `if (dom is ...)` проверки из `AliveNavigationWorldComponent` и `NavigationWorldEditor`); перевод всех 4 parkour/leap-генераторов (`JumpGap`, `LedgeClimb`, `DropDown`, `SurfaceToSurfaceLeap`) и `SurfaceAirPortal` с `O(N²)` на 3D spatial hash `NavNodeSpatialGrid` + `NavPointSpacingHash` (`O(N · K)`); устранение периодической слепой полосы рейкаста `SurfaceVoxelNavDomain` (`rayLen = CellSize * 1.38f`), запрет «ходьбы по воздуху» между раздельными блоками и точечная посадка внутри крупных октантов `VolumetricOctreeNavDomain` + `BudgetedNavigationPlanner`; замена `AppDomain.GetAssemblies()` в `AliveKeyDiscovery` на `CompilationPipeline.GetAssemblies()` (0 предупреждений `UAC0005`).
- **12.2 Sub-Blueprint Composition, Drag-Wire Re-Parenting & GPU Canvas/Timeline Batching**: цикл-детектор `[ThreadStatic]` в `AliveBlueprintAsset.Compile()`, лёгкая `NodeId`-обёртка `ScopedSubBlueprintDefinition` для корректной PlayMode-подсветки карточек `SubBlueprintNodeModel`, zero-privilege контракт `IAliveExternalAssetPortal` (`TypeCache`) с кнопкой `Open Asset ↗` и двойным кликом для проваливания в переиспользуемые `Sub-Blueprints`; drag-wire **Re-Parenting** узлов с защитой от циклов и `Undo`; перевод `AliveStudioStyle.DrawDotMatrixGrid` и `AliveVisualLoggerWindow.DrawSwimlaneTimeline` на единый GPU-батчированный `MeshWriteData` (`mgc.Allocate`) + разделение слоёв сетки/рёбер и кэш пилюль для 60+ FPS в Graph Studio.
- **12.3 Production Hardening: IL2CPP `link.xml` & `Alive Project Validator`**: добавлены 7 файлов `link.xml` (`preserve="all"`) во все Runtime-пакеты (`com.alive.core`, `navigation`, `unity`, `unity.authoring`, `unity.navigation`, `serialization.json`, `serialization.memorypack`) для безопасного IL2CPP Managed Stripping; создан пакетный аудитор и UITK-окно **`Alive Project Validator`** (`Window/Alive/Project Validator` + CI API `AliveProjectValidator.ValidateProjectForCI()`), проверяющий Key Libraries, missing `[SerializeReference]` типы (с 1-click очисткой), циклы `Sub-Blueprint`, `Compile()`, orphan key IDs и Bind-phase Capabilities всех сцен.
- **12.4 Decomposition of Large Editor & Authoring Files**: 4 крупнейших монолитных файла декомпозированы на поддерживаемые модули (максимальный файл снижен с 2 518 до 1 256 строк, 100% сохранение `[SerializeReference]` имён классов и namespaces): `TreeGraphView` (4 `partial`), `FsmGraphView` (3 `partial`), `AliveBlueprintGraphWindow` (3 `partial`) и `AuthoringStarterNodes` (3 доменных файла).
- **12.5 Unity EditMode & PlayMode Automated Test Suites**: добавлены 9 `EditMode`-тестов (`AliveUnityEditModeTests`: 6-DOF без слепых полос, анти-мостик по воздуху, bake/import, динамический `InvalidateBounds`, `O(N·K)` паучий прыжок на парящий блок, `VolumetricOctree` + `SurfaceAirPortal`, `SubBlueprint` + цикл, `AliveProjectValidator` orphan keys, полиморфный `DescribeStats`) и 4 `PlayMode`-теста (`AliveUnityPlayModeTests`: `AliveAgentHost` + `HotReloadBlueprint` + `ResetForPool`, живой 6-DOF паучок с выравниванием `transform.up` по стене, 3D-дрон в SVO, 100 агентов под `AliveSchedulerBehaviour` — **2.86 ms/frame**). Полный прогон: **68 / 68 PASSED** (55 `.NET` + 9 Unity EditMode + 4 Unity PlayMode).
- **12.6 Built-In 1-Click 6-DOF Showcase & Final QA**: встроенный в `com.alive.unity.authoring` генератор `SixDofShowcaseSetup` (`Alive/Setup/Create 6-DOF Spider & Drone Showcase Scene`) с постоянными URP-материалами, уникальной библиотекой ключей, переиспользуемым `Sub_PickAndNavigate3D`, запечённым 3D Nav World, 6-DOF паучком и 3D-дроном; 1-click CTA создания Nav World прямо в `AliveSceneStudioOverlay`; подтверждено живыми скриншотами Scene View, `Alive Project Validator` и `Alive Graph Studio`, а также инвариантами (`139` `.cs` файлов, `0` без `#nullable enable`, `15` `public enum`).
