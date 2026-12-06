# Предархитектурный аудит открытости границ (Open-World Architecture Audit)

Этот документ служит предархитектурным фильтром для всей системы **Alive**. Его задача — до написания первой строчки кода доказать, что ядро `Alive.Core` абстрагирует **только подтверждённое общее**, не содержит скрытых привилегий для штатных модулей и не превращает открытые домены игрового ИИ в закрытые `enum`, глобальные каталоги фич или нетипизированные `Dictionary<string, object>`.

---

## 1. Архитектурная граница ядра `Alive.Core` и её гарантии

**Граница**: `Alive.Core` — это движково-независимый (Pure C#, `.NET Standard 2.1`) рантайм композиции, жизненного цикла и обмена данными/сигналами для произвольных исполняемых поведенческих единиц агента.

**Гарантии границы**:
1. Любой исполняемый модуль поведения (FSM, Behaviour Tree, Utility AI, GOAP, HTN, асинхронный LLM-цикл, нейросетевой/RL-контроллер, простейший скрипт «иди и бей», виртуальный директор отряда) подключается через один и тот же минимальный протокол жизненного цикла (`IActivityDefinition` → `IActivityInstance`).
2. Штатные модули (`Alive.FSM`, `Alive.BehaviorTree`, `Alive.Utility`, `Alive.Intents`, `Alive.Unity` и др.) используют **только публичные контракты `Alive.Core`** и не имеют никаких внутренних хуков, friend-сборок (`InternalsVisibleTo`) или особых веток в ядре.
3. Разделение неизменяемого описания (`Definition`) и мутабельного состояния (`Instance`) позволяет делить один шаблон поведения между тысячами агентов без дублирования памяти и сохранять zero-GC горячий путь.
4. Время, случайность, планирование обновлений, ввод-вывод, сериализация, движок (`UnityEngine`) и внешние асинхронные источники (LLM, сеть, фоновые потоки) находятся **по ту сторону швов** и подставляются явно.

---

## 2. Классификация понятий (общее / опциональное / специфичное / неизвестное)

### Что действительно общее (входит в `Alive.Core`)

Только те понятия, без которых невозможна сама композиция разнородных поведенческих частиц:

1. **Исполняемая поведенческая единица (`IActivityDefinition` / `IActivityInstance`)**
   - *Почему семантика общая*: любая парадигма в реальном времени должна быть привязана к агенту (`Bind`), запущена (`Enter`), продвинута во времени (`Tick`), корректно остановлена мягко (`RequestStop`) или аварийно (`ForceAbort`) и освобождена (`Dispose`).
   - *Почему не лжёт реализациям*: бесконечное состояние FSM не обязано притворяться «успешным/провальным» (оно остаётся `Running` до остановки); асинхронный LLM-процесс не блокирует тик (остаётся `Running`, пока ждёт ответ через `IAsyncInbox`); простая активность не обязана реализовывать фазу `Stopping` (по умолчанию завершается в тот же тик).
2. **Закрытый транспортный жизненный цикл (`ActivityPhase`, `CompletionKind`) и открытый `OutcomeTag`**
   - *Почему `ActivityPhase { Idle, Running, Stopping, Completed }` и `CompletionKind { Succeeded, Failed, Stopped, Aborted }` — закрытый домен*:
     1. Владелец множества — сам протокол жизненного цикла `Alive.Core`.
     2. Новое значение изменило бы сам протокол взаимодействия между родителем и дочерней активностью, а не добавило бы новую игровую фичу.
     3. Все композиторы обязаны различать естественное завершение (`Succeeded`/`Failed`), мягкую остановку (`Stopped`) и аварийный обрыв (`Aborted`).
     4. Exhaustive handling корректен и необходим для гарантии освобождения ресурсов/броней.
     5. Вся прикладная семантика причин («нет пути», «кончились патроны», «таймаут LLM», «цель умерла») вынесена в **открытый** типизированный `OutcomeTag` / `OutcomeDetail`, а не в `CompletionKind`.
3. **Фаза привязки и валидации (`IBindContext`) + три ортогональных канала агента**:
   - **Capabilities (`ICapabilityResolver`)** — узкие интерфейсы возможностей тела/мира, запрашиваемые строго на фазе `Bind` (не Service Locator в `Tick`!).
   - **Typed Knowledge (`IKnowledgeScope`, `FactKey<T>`, `FactReader<T>`, `FactWriter<T>`)** — типизированные zero-boxing слоты фактов с иерархией скоупов (`Local → Agent → Group → World`) и ленивой `R3`-реактивностью.
   - **Typed Signals (`ISignalBus`, `SignalKey<T>`)** — мгновенные типизированные импульсы событий.
   - *Почему это не `extension-bag`*: каждый ключ `FactKey<T>` / `SignalKey<T>` имеет явного владельца-определителя, строгое пространство имён, тип `T` без boxing'а, политику персистентности и явную декларацию чтения/записи при `Bind`. Конфигурация самих активностей хранится в их собственных типизированных `Definition`, а не в `Knowledge`.
4. **Явное время и детерминизм (`SimulationTime`, `TickContext`, `IRandomSource`, `WakeHint`)**
   - Единый смысл для любого агента: каждый тик получает `DeltaTime`, `ElapsedTime`, `TickIndex`, источник случайности и может сообщить планировщику, когда агента нужно разбудить (`Immediate`, `AtTime`, `UntilSignal`).
5. **Потокобезопасный мост асинхронности (`IAsyncInbox`, `CancellationToken` на жизненный цикл)**
   - Не знает про HTTP, LLM, `UniTask` или `UnityEngine.Awaitable`. Гарантирует одно: результат из любого фонового потока безопасно приземлится на поток симуляции перед следующим тиком, а при `ForceAbort`/`Dispose` токен отмены будет немедленно активирован.
6. **Опциональные протоколы наблюдаемости и снапшотов (`ITraceSink`, `ISnapshotable`, `NodePath`)**
   - `ITraceSink` принимает открытые типизированные записи `ITracePayload` (ноль аллокаций при `sink == null`).
   - `ISnapshotable` — отдельный опциональный capability-контракт на узле (а не обязанность всех реализаций!).
7. **Явный каталог типов (`ITypeCatalog` / `IAliveCatalogBuilder`)**
   - Без глобальных `static`-реестров. Единый механизм сопоставления стабильных `TypeId` для сериализации, снапшотов, инспекции и редактора.

### Опциональные самостоятельные возможности (не поля ядра, а отдельные контракты/модули)

- **Скоринг и кривые полезности** (`IScorer`, `IConsideration`) → только в `Alive.Utility`.
- **Состояния и переходы** (`IStateTransition`, `ITransitionTrigger`) → только в `Alive.FSM`.
- **BT-декораторы и abort-политики** (`IBtDecorator`, `ObserverAbortMode`) → только в `Alive.BehaviorTree`.
- **Предусловия, эффекты, эвристики планирования** (`IWorldStateModel`, `IGoapAction`, `IPlanner`) → только в `Alive.GOAP`.
- **Промпты, тулы, контекст-проекторы, LLM-транспорт** (`ILlmClient`, `IAgentTool`, `IContextProjector`) → только в `Alive.LLM`.
- **Каналы тела и арбитрация намерений** (`ChannelKey<TIntent>`, `IArbitrationPolicy<TIntent>`, `IChannelActuator<TIntent>`) → только в `Alive.Intents`.
- **Сенсоры, стимулы, затухание памяти** (`ISensor`, `IStimulus`, `IMemoryDecayPolicy`) → только в `Alive.Perception`.
- **Планировщики, AI LOD, Time-Slicing** (`IScheduler`, `ILodPolicy`) → только в `Alive.Scheduling`.
- **Тактические токены, бронирования, Smart Objects, EQS** → `Alive.Coordination`, `Alive.SmartObjects`, `Alive.SpatialQuery`.
- **Персистентность узла** (`ISnapshotable`) и **интроспекция состояния** (`IDiagnosticInspectable`) → узкие опциональные интерфейсы, которые реализуют только те активности, которым это реально нужно.

### Что нельзя тащить в ядро (Strict Non-Core List)

- Никаких `UnityEngine.*`, `Transform`, `GameObject`, `MonoBehaviour`, `ScriptableObject`, `NavMeshAgent`, `Animator`, `Vector3` (даже математика координат не нужна ядру `Alive.Core` — координаты принадлежат домену игры или адаптеру!).
- Никаких `UniTask`, `VContainer`, `Zenject`, `UnityEngine.Awaitable` в `Alive.Core`.
- Никаких `enum` для типов мозга (`BrainType`), каналов тела (`BodyChannel`), типов сенсоров (`SensorType`), причин провала (`FailureReason`), типов событий трассировки (`TraceEventType`) или ролей отряда (`SquadRole`).
- Никаких `Dictionary<string, object>`, `Record<string, unknown>`, `Metadata`, `Extras`, `CustomSettings` в контрактах ядра.
- Никаких флагов вроде `SupportsAsync`, `SupportsInterrupt`, `SupportsScoring`, `SupportsSaveLoad`, `IsComposite` в базовых интерфейсах.
- Никаких жёстких слотов на агенте вроде `ISensor[] Sensors`, `IBrain Brain`, `IActuator[] Actuators` — агент исполняет композитный корень (или набор параллельных слоёв) и предоставляет `Capabilities` / `Knowledge` / `Signals`.

### Пока неизвестные области (не абстрагируем преждевременно)

- **Визуальная раскладка Node-Graph редактора** (позиции нод, группы, комментарии, цвета) — выносится в отдельный sidecar-слой `Alive.Editor.Graph` (привязка по стабильному `NodeId`), в `Alive.Core` не попадает ни единого пикселя координат редактора.
- **Конкретная схема сетевой репликации / мультиплеера** — `Alive.Core` даёт детерминированный тик и `ISnapshotable`, но не навязывает Netcode for GameObjects / FishNet / Mirror.
- **DOTS/ECS/Burst мост** — при необходимости строится как внешний адаптер, синхронизирующий `Knowledge` и `Capabilities` с ECS-миром, не искажая управляемые контракты `Alive.Core`.
- **Формат промптов и протоколы конкретных LLM-провайдеров** (OpenAI, Anthropic, Gemini, локальный llama.cpp/Ollama) — полностью локализованы в адаптерах `Alive.LLM.*`.

---

## 3. Где домен открыт (запрет на закрытые `enum` и центральные `switch`)

| Область | Почему домен открыт | Как реализовано в Alive |
|---|---|---|
| **Парадигмы ИИ** | Завтра появится HTN, Fuzzy Logic, MCTS, ONNX/RL, кастомная карточная логика | Рекурсивная композиция `IActivityDefinition` / `IActivityInstance` |
| **Возможности тела и мира** | Разные жанры: шутер, 2D-платформер, RTS, космосим | Узкие пользовательские интерфейсы через `ICapabilityResolver` на фазе `Bind` |
| **Факты знаний и события** | Каждая игра и модуль вводят свои факты и сигналы | Иммутабельные типизированные ключи `FactKey<T>` и `SignalKey<T>` с namespace |
| **Каналы тела и политики арбитрации** | У гуманоида ноги/руки/голос, у корабля — маршевый двигатель/3 турели/щиты | Открытые `ChannelKey<TIntent>` + заменяемые `IArbitrationPolicy<TIntent>` |
| **Причины завершения/отказа** | Бесконечное множество прикладных причин | Открытые типизированные `OutcomeTag` (struct-ключ с id/именем) |
| **Диагностика и трассировка** | Каждая парадигма объясняет решения по-своему (скоры, переходы, промпты, планы) | Открытый `ITracePayload` + feature-owned рендереры в дебаггере |
| **Сериализация и форматы** | JSON для людей/Git/LLM, MemoryPack для сейвов, `[SerializeReference]` для Inspector | `ITypeCatalog` + адаптеры `IBlueprintSerializer` / `ISnapshotCodec` |
| **Стимулы восприятия и EQS-тесты** | В стелс-игре есть свет/запах/магическая аура, в космосиме — радар/тепловой след | Типизированные `ISensor` / `IStimulus` / `ISpatialGenerator` / `ISpatialTest` |
| **Роли отряда и теги Smart Objects** | Полностью зависят от конкретной игры | Типизированные `TagId` / `TokenKey` / `RoleKey` без глобальных enum'ов |

---

## 4. Механизмы расширения

В системе используются ровно минимально достаточные механизмы для каждого типа вариативности:

- **Узкий порт**: `IActivityInstance`, `IScheduler`, `IBlueprintSerializer`, `ISnapshotCodec`, `ITraceSink`, `IRandomSource`, `IAsyncInbox`.
- **Отдельный capability-контракт (opt-in интерфейс)**: `ISnapshotable`, `IDiagnosticInspectable`, `IStopAwareActivity` (или дефолтная реализация мягкой остановки), пользовательские телесные интерфейсы (`IMovementActuator`, `IWeaponController`).
- **Contribution / Registry без синглтонов**: `IAliveModule` + `IAliveCatalogBuilder` для регистрации `TypeId`, сериализаторов, снапшот-кодеков, дебаг-рендереров и Editor-вкладов.
- **Provider-owned schema**: каждый `IActivityDefinition` и каждый LLM-инструмент (`IAgentTool`) владеет собственной типизированной конфигурацией/схемой, а не просит ядро знать о своих полях.
- **Adapter-local implementation**: привязка к `UnityEngine.AI.NavMeshAgent`, `Animator`, `UniTask`, `VContainer`, OpenAI/Gemini API полностью изолирована в адаптерах.
- **Generic type parameter**: `FactKey<T>`, `FactReader<T>`, `FactWriter<T>`, `SignalKey<T>`, `ChannelKey<TIntent>`, `IArbitrationPolicy<TIntent>` — типобезопасность на этапе композиции без знания ядра о конкретных типах `T`.

---

## 5. Стресс-тест: цена добавления принципиально нового варианта

Проверим архитектуру на четырёх «жёстких» сценариях завтрашнего дня:

1. **Появилась новая парадигма — локальный ONNX / RL-инференс (нейросеть предсказывает вектор действий каждые 50 мс в фоновом потоке)**:
   - *Добавляется*: один новый пакет `MyGame.Alive.OnnxPolicy` (реализует `OnnxPolicyDefinition : IActivityDefinition`, использует `IAsyncInbox` для фонового инференса, читает фичи через `FactReader<T>`, публикует намерения в `ChannelKey<TIntent>`, опционально отдаёт `OnnxTracePayload` в `ITraceSink`).
   - *Меняется в `Alive.Core` и штатных модулях*: **0 файлов**.
2. **Появился новый движок сериализации (например, YAML DSL с hot-reload)**:
   - *Добавляется*: один пакет `Alive.Serialization.Yaml`, реализующий `IBlueprintSerializer` поверх того же `ITypeCatalog`.
   - *Меняется в `Alive.Core` и существующих модулях*: **0 файлов**.
3. **Появился новый тип сенсора (магическое чутьё сквозь стены) и новый канал тела (телекинез)**:
   - *Добавляется*: `FactKey<MagicSignature>`, `ChannelKey<TelekinesisIntent>`, `MagicSensorActivity`, `TelekinesisActuator`.
   - *Меняется в `Alive.Core` и штатных модулях*: **0 файлов**.
4. **Появился визуальный Node-Graph редактор (`Alive.Editor.Graph`)**:
   - *Добавляется*: Editor-пакет с реестром node-view contributions, ссылающийся на `ITypeCatalog` и стабильные `NodeId` в `Definition`.
   - *Меняется в `Alive.Core`*: **0 файлов**.

---

## 6. Риски переабстрагирования и защитные меры

| Риск | Как может проявиться | Как мы от него защищаемся |
|---|---|---|
| **«Налог на простоту»** (сложно сделать врага «ходи по кругу и бей») | Чтобы запустить простой цикл, приходится поднимать Catalog, Scheduler, IntentArbitrator, KnowledgeScope и VContainer | Все слои опциональны. Простой агент собирается за ~15 строк C# напрямую через `new AgentRuntime(rootDef, capabilities)` и тикается вызовом `agent.Tick(dt)`. |
| **Слишком тонкие/мелкие интерфейсы (shallow modules)** | Десятки 1-методных обёрток ради «чистоты», сквозь которые сложно проследить выполнение | Держим глубокие модули по принципу `codebase-design`: например, `KnowledgeScope` скрывает внутри индексацию слотов, наследование скоупов, версионирование, `R3`-ленивость и снапшотинг за 4 простыми методами `BindRead` / `BindWrite` / `TryGet` / `Set`. |
| **Утечка `R3` в обязательный горячий путь** | Если заставить каждый узел подписываться на `Observable`, появятся лишние подписки там, где достаточно `TryGet` | `FactReader<T>` предоставляет и синхронный `TryGet(out T)` + `int Version` (0 подписок), и ленивый `Observable<T> Changed` (создаётся только при первом обращении). |
| **Преждевременная «универсальная математика» в ядре** | Попытка затащить свои `Vec3` / `Pose` / `Transform` в `Alive.Core` ради `SpatialQuery` и `Navigation` | `Alive.Core` вообще не содержит математики пространства. Координаты остаются дженериком (`TPoint`) в `Alive.SpatialQuery` или принадлежат адаптеру (`System.Numerics.Vector3` / `UnityEngine.Vector3`). |
| **Сложная семантика `Stopping` для простых действий** | Автору простого действия приходится писать boilerplate-код для мягкой остановки | Базовый абстрактный хелпер `ActivityInstanceBase` реализует дефолтный `RequestStop` как мгновенное `Stopped`; переопределять `OnRequestStop` нужно только тем редким активностям, у которых реально есть непрерываемая фаза (прыжок, выход со стула). |
