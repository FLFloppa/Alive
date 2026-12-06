# Alive

Модульная композиционная система игрового ИИ для Unity и .NET, в которой поведение любой сложности — от элементарного цикла до многослойных AAA- и LLM-агентов — собирается из равноправных взаимозаменяемых частиц.

## Language

### Базовые примитивы композиции

**Activity Definition**:
Неизменяемое описание единицы поведения (простого действия, композитора или целой парадигмы ИИ), разделяемое между множеством агентов.
_Avoid_: Behavior Asset, Node Template, Blueprint Script

**Activity Instance**:
Мутабельный живой экземпляр `Activity Definition`, привязанный к конкретному агенту и хранящий его текущее состояние выполнения.
_Avoid_: Node Runner, Behavior State, Task Instance

**Bind Phase**:
Однократный этап привязки `Activity Definition` к конкретному агенту, во время которого проверяются и фиксируются ссылки на его `Capabilities`, `Knowledge` и `Signals`.
_Avoid_: Init, Setup, Inject, Resolve

**Node Id**:
Стабильный идентификатор конкретной частицы внутри `Activity Definition`, используемый для трассировки, сохранения состояния и привязки метаданных редактора.
_Avoid_: Guid Key, Runtime Hash

**Activity Phase**:
Текущая фаза жизненного цикла `Activity Instance`: ожидание (`Idle`), выполнение (`Running`), мягкое сворачивание (`Stopping`) или завершение (`Completed`).
_Avoid_: Node State, Execution Status

**Activity Outcome**:
Итог завершившейся `Activity Instance`, объединяющий вид завершения (`Succeeded`, `Failed`, `Stopped`, `Aborted`) и опциональный открытый `Outcome Tag`.
_Avoid_: Result Enum, Return Code

**Outcome Tag**:
Открытый типизированный дескриптор прикладной причины завершения или отказа (например, отсутствие пути или исчерпание боеприпасов).
_Avoid_: Failure Reason Enum, Error String

**Soft Stop**:
Запрос на корректное завершение `Activity Instance`, позволяющий ей доиграть непрерываемую фазу (`Stopping`) перед выходом.
_Avoid_: Pause, Yield, Graceful Cancel

**Force Abort**:
Принудительная немедленная остановка `Activity Instance` в текущем шаге симуляции с гарантированным освобождением броней, токенов и фоновых операций.
_Avoid_: Kill, Hard Stop, Destroy

### Агент и каналы взаимодействия

**Agent**:
Исполняемая единица ИИ с собственным жизненным циклом, набором `Capabilities`, локальной областью `Knowledge` и шиной `Signals`; может быть как телесным персонажем, так и виртуальным координатором (отрядом, директором).
_Avoid_: NPC, Brain Host, AI Controller

**Capability**:
Узкий доменный порт взаимодействия с телом агента или внешним миром, запрашиваемый строго на этапе `Bind Phase`.
_Avoid_: Service, Component Ref, Context Dependency

**Knowledge Scope**:
Иерархическое хранилище типизированных фактов с наследованием видимости (`Local → Agent → Group → World`).
_Avoid_: Blackboard, Context Bag, State Dictionary

**Fact Key**:
Неизменяемый типизированный идентификатор факта в `Knowledge Scope`, принадлежащий конкретному модулю или игре.
_Avoid_: Blackboard Key, String Key, Variable Name

**Signal**:
Мгновенное типизированное событие-импульс, доставляемое подписчикам без хранения постоянного состояния в `Knowledge Scope`.
_Avoid_: Flag, Trigger Bool, Message Object

### Время, планирование и асинхронность

**Simulation Clock**:
Явный источник времени шага симуляции (`DeltaTime`, `ElapsedTime`, `TickIndex`), независимый от системных или движковых часов.
_Avoid_: Unity Time, Global Clock

**Wake Hint**:
Подсказка от `Agent` внешнему планировщику о том, когда требуется следующий шаг: немедленно, в указанный момент времени или только после прихода `Signal` / асинхронного результата.
_Avoid_: Sleep Flag, Tick Interval

**Async Inbox**:
Потокобезопасная очередь доставки результатов фоновых и сетевых операций (включая LLM) в синхронный шаг `Agent`.
_Avoid_: Async Callback, Background Queue

**Scheduler**:
Внешний заменяемый модуль, определяющий частоту, порядок, AI LOD и бюджет времени шагов множества `Agent`.
_Avoid_: AI Manager, Update Loop

### Арбитрация, координация и мир

**Intent**:
Типизированное предложение действия на текущем шаге симуляции, отправляемое активностью в конкретный `Channel`.
_Avoid_: Command, Action Request

**Channel**:
Открытый типизированный ресурс тела или системы управления агента (например, передвижение, взгляд, речь, турель), в который параллельные активности могут подавать `Intent`.
_Avoid_: Body Part, Track, Actuator Slot

**Arbitration Policy**:
Заменяемая стратегия разрешения нескольких `Intent` в одном `Channel` (приоритет, взвешенное смешивание, очередь, эксклюзивная аренда).
_Avoid_: Conflict Resolver, Blend Mode

**Lease**:
Временная эксклюзивная бронь ресурса, тактического токена или `Smart Object`, гарантированно освобождаемая при завершении или `Force Abort`.
_Avoid_: Lock, Ticket, Claim Handle

**Smart Object**:
Объект игрового мира, самостоятельно объявляющий доступные слоты взаимодействия и предоставляющий готовый `Activity Definition` для его выполнения.
_Avoid_: Interactive Prop, Waypoint, POI

**Spatial Query**:
Композитный запрос к игровому пространству, состоящий из генератора кандидатов, фильтров и оценщиков.
_Avoid_: EQS, Cover Finder, Raycast Query

### Наблюдаемость, сохранение и расширяемость

**Trace Sink**:
Подключаемый приёмник структурированных записей решений и переходов агента с нулевой стоимостью при отключении.
_Avoid_: Logger, Debug Print

**Snapshot**:
Сериализуемый снимок персистентных фактов `Knowledge Scope` и состояния `Activity Instance`, пригодный для сохранения и восстановления игры.
_Avoid_: Save Blob, Memento

**Type Catalog**:
Явный неизменяемый реестр типов, кодеков и модульных вкладов для конкретной конфигурации симуляции без глобального статического состояния.
_Avoid_: Global Registry, Service Locator
