<p align="right"><a href="../en/getting-started.md">English</a> · <b>Русский</b> · <a href="../../README.ru.md">Главная</a></p>

# Быстрый старт

Здесь — как установить Alive, запустить готовые демо-сцены и собрать первого агента в Unity или на чистом C#.

## Требования

- **Чистый C# / Выделенный сервер:** .NET SDK 8.0 или 9.0 (все рантайм-пакеты собраны под `netstandard2.1` / C# 9.0).
- **Unity:** Unity `6000.x` (проверено на `6000.6.11f1`) или `2022.3 LTS+`.
  - Ядро использует **R3** (устанавливается через NuGetForUnity или UPM).
  - Примеры с Unity NavMesh используют пакет `com.unity.ai.navigation` (он не обязателен, если вы используете только 6-DOF/3D/2D домены Alive).

---

## Вариант А — Посмотреть готовые сцены в Unity (лучший первый шаг)

Быстрее всего познакомиться с Alive через встроенную песочницу:

1. Откройте папку `SandboxUnity/` в Unity Hub.
2. В верхнем меню Unity откройте один из генераторов примеров:
   - **`Tools → Alive → Samples → 6-DOF Spider & Drone Showcase`** — паук, ползающий по стенам и потолкам и перепрыгивающий на парящие блоки, плюс летающий 3D-дрон на общем переиспользуемом `Sub-Blueprint`.
   - **`Tools → Alive → Samples → No-Code Designer Showcase`** — полноценный ИИ стражника (зрение, усталость, кривые Utility AI, Smart Objects и HFSM), собранный полностью без кода.
   - **`Tools → Alive → Samples → Vertical Navigation Lab (3D)`** — лифты с кнопками вызова, разрушаемые стены, паркур, 6-DOF паук и 3D-дрон в одной сцене.
3. Нажмите **Play** и откройте **`Tools → Alive → Graph Studio`** или **`Tools → Alive → Visual Logger`**, чтобы наблюдать за принятием решений в реальном времени.

---

## Вариант Б — Подключить Alive к своему проекту Unity

Добавьте нужные пакеты через **Window → Package Manager → + → Add package from disk...**, указав `packages/<имя-пакета>/package.json`:

- **Минимальный набор (code-first):**
  `com.alive.core`, `com.alive.composition`, `com.alive.unity`
- **Полный студийный набор (визуальный редактор + все парадигмы):**
  Добавьте `com.alive.fsm`, `com.alive.behaviortree`, `com.alive.utility`, `com.alive.goap`, `com.alive.intents`, `com.alive.perception`, `com.alive.spatialquery`, `com.alive.smartobjects`, `com.alive.coordination`, `com.alive.scheduling`, `com.alive.navigation`, `com.alive.editor.graph`, `com.alive.unity.navigation`, `com.alive.unity.authoring`.
- **Опциональные мосты:**
  `com.alive.async.awaitable`, `com.alive.async.unitask`, `com.alive.di.vcontainer`, `com.alive.llm`, `com.alive.llm.openai`, `com.alive.serialization.json`, `com.alive.serialization.memorypack`.

### Первый агент за 5 минут

1. **Создайте библиотеку ключей (Key Library):**
   ПКМ в окне Project → **`Create → Alive → Key Library`**.
   Добавьте два ключа:
   - `Target Position` (`Vector3 Fact`)
   - `Is Alert` (`Bool Fact`)
2. **Создайте AI Blueprint:**
   ПКМ → **`Create → Alive → AI Blueprint`**, затем нажмите **Open in Graph Studio**.
3. **Соберите граф:**
   - Выберите корневой узел (например, `Repeat Forever` или `Parallel`).
   - Добавьте `Sequence` с шагами `Sample Nav Point` → `Navigate (Multi-Domain)` → `Delay`.
   - Выберите ключ `Target Position` из выпадающего списка Key Picker (никаких ручных строк и опечаток).
4. **Добавьте агента на сцену:**
   - ПКМ в Hierarchy → **`Alive → AI Agent (NavMesh)`** (или **`6-DOF Spider Agent`** / **`3D Flying Drone Agent`**).
   - Назначьте ваш Blueprint на компоненте `AliveAgentHost`.
   - Для 6-DOF или 3D-воздушной навигации добавьте **`GameObject → Alive → Navigation World (3D)`** и нажмите **Bake Into Asset** (или **Rebuild Live Preview**).
5. **Проверьте и запустите:**
   Нажмите **✓ Validate** в Graph Studio (или откройте **`Tools → Alive → Project Validator`**), чтобы ещё до запуска Play Mode убедиться, что у агента на месте все нужные компоненты.

---

## Вариант В — Чистый C# / Выделенный сервер

Склонируйте репозиторий и подключите проекты из `dotnet/` (либо сразу прогоните тесты):

```bash
dotnet test Alive.sln -c Release
```

Минимальный цикл агента без Unity:

```csharp
using Alive.BehaviorTree;
using Alive.Composition;
using Alive.Core;

var hasTarget = new FactKey<bool>("vision.has_target");

var patrol = new DelayDefinition("patrol_step", 2.0);
var chase  = new DelayDefinition("chase_step", 1.0);

IActivityDefinition brain = AliveCompose.RepeatForever(
    "root_loop",
    Bt.Selector("combat_or_patrol",
        Bt.Guard("if_target", hasTarget, static v => v, chase),
        patrol));

var clock = new SimulationClock();
using var runtime = AgentRuntime.Create(new AgentBuildOptions(brain).WithAgentId("npc_01"));

for (int frame = 0; frame < 60; frame++)
{
    runtime.Step(clock.Advance(0.016));
}
```

## Что почитать дальше

- [Визуальный редактор и инструменты студии](authoring-studio.md) — Graph Studio, Sub-Blueprints, Visual Logger и Project Validator.
- [Мультидоменная и 6-DOF навигация](navigation.md) — ползание по стенам и потолкам, 3D-полёт и умные переходы.
- [Расширение Alive](extending.md) — как написать свои узлы, условия, ключи и домены навигации.
