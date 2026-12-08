<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/alive-logo-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="docs/assets/alive-logo-light.svg">
    <img alt="Alive — Модульный AI-фреймворк для C# и Unity" src="docs/assets/alive-logo-dark.svg" width="480">
  </picture>
</p>

<p align="center">
  <a href="README.md">English</a> &nbsp;|&nbsp; <b>Русский</b>
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-ff2e55.svg" alt="MIT License"></a>
  <img src="https://img.shields.io/badge/.NET-netstandard2.1-334155.svg" alt=".NET Standard 2.1">
  <img src="https://img.shields.io/badge/Unity-6000.x%20%2F%202022.3%2B-334155.svg" alt="Unity">
  <img src="https://img.shields.io/badge/tests-83%20passing-22c55e.svg" alt="Tests Passing">
</p>

---

**Alive** — модульный фреймворк игрового ИИ на чистом C# (`netstandard2.1`) с полноценной интеграцией в Unity и встроенной визуальной студией.

Обычно ИИ-инструменты заставляют заранее выбрать один подход — Behavior Tree, FSM, Utility AI или GOAP — а потом бороться с ограничениями, когда персонажу понадобится что-то другое. В Alive каждая парадигма — это обычная вкладываемая **активность (`Activity`)**. Вы можете положить Behavior Tree внутрь состояния FSM, обернуть всё в Utility-селектор, вести агента по 6-DOF стенам и потолкам или вызывать переиспользуемые Sub-Blueprint-ы из шагов GOAP — без костылей и переходников.

<p align="center">
  <img src="docs/assets/screenshot-graph-studio.png" alt="Alive Graph Studio: композиция Parallel, Utility Selector с кривыми отклика и HFSM" width="100%">
</p>

## Что выделяет Alive

- **Свободная композиция парадигм.** FSM/HFSM, Behavior Trees, Utility AI, GOAP, восприятие, пространственные запросы (EQS), Smart Objects, координация отрядов и неблокирующие LLM-узлы работают через единый контракт `IActivityDefinition` и вкладываются друг в друга на любую глубину.
- **Чистое C#-ядро без зависимости от Unity.** Один и тот же мозг агента запускается на выделенном сервере, в юнит-тестах и в Unity. Горячий цикл (`Enter / Tick / Stop`) и переиспользование агентов из пула рассчитаны на отсутствие аллокаций GC.
- **Никаких «магических строк» в редакторе.** Факты, сигналы, теги и способности хранятся в типизированных библиотеках `AliveKeyLibraryAsset` со стабильными ID. Переименование ключа в инспекторе никогда не сломает ваши Blueprint-ы.
- **Навигация для настоящих 3D-миров.** Объединяет 6-DOF поверхности (стены и потолки), 3D-воздух (октодерево для дронов), 2D-сетку, Unity NavMesh и умные переходы (паркур, паучьи прыжки на парящие блоки, лифты, разрушаемые стены) с интерактивным **3D Path Probe** прямо в Edit Mode.
- **Честная расширяемость.** Все встроенные узлы, парадигмы, типы ключей, гизмо, домены навигации и инспекторы подключаются через те же публичные точки расширения, что и ваш собственный игровой код.
- **Готовые инструменты студии.** Графовый редактор на UI Toolkit, живая подсветка в Play Mode, **объяснитель «Почему нет?» и живой `What-If Scrubber`**, hot-reload Blueprint-ов без потери памяти агента, 5-дорожечный Visual Logger с перемоткой времени, Live Debugger и пакетный Project Validator для CI.
- **Инструменты живого ИИ (`v0.2.0`).** Субъективные убеждения **`Belief<T>`** со слухами и опровержениями, ускоренная headless-лаборатория **Simulation Lab** с тепловой картой графа, **Puppeteer Studio** (демонстрация → редактируемый Blueprint) и **`Ctrl+K` Prompt Compiler**, строго опирающийся на вашу `AliveKeyLibraryAsset` и кастомные узлы.

<p align="center">
  <img src="docs/assets/screenshot-6dof-navigation.png" alt="6-DOF навигация: паук поднимается по вертикальной колонне и перепрыгивает на парящий блок" width="100%">
</p>

## Инструменты живого ИИ (`v0.2.0`)

Помимо ядра и композиции парадигм, в Alive встроены инструменты для живого поведения и быстрой балансировки — подробности и примеры кода смотрите в [руководстве по Living AI Toolkit](docs/ru/living-ai-toolkit.md):

- **Субъективные убеждения (`Belief<T>`) и слухи:** Каждый агент хранит уверенность, источник, число пересказов и опровержения (`BeliefStore` + `BeliefPropagationHub`) — стражники делятся слухами по радиусу и фракции и перестают верить устаревшим наводкам, проверив пустую точку.
- **«Почему нет?» (`Why Not?`) и живой `What-If Scrubber`:** Клик по неактивному узлу в Play Mode показывает точный дефицит оценки, `MinCommit`, кулдаун или проваленный факт — а слайдеры What-If позволяют покрутить веса и факты в изолированной копии памяти и применить результат в Blueprint.
- **Simulation Lab и тепловая карта графа (`com.alive.simulation`):** Прогоняет 12 симулированных минут за ~28 мс, сам находит мёртвые ветки и дребезг Utility-селекторов и рисует покрытие прямо на карточках Graph Studio.
- **Puppeteer Studio и `Ctrl+K` Prompt Compiler:** Либо «отыграйте» поведение персонажа за 30 секунд для синтеза редактируемых кривых Utility / переходов FSM, либо опишите агента текстом и скомпилируйте провалидированный zero-GC Blueprint по вашей библиотеке ключей.

<p align="center">
  <img src="docs/assets/screenshot-whynot-whatif.png" alt="Alive Graph Studio в Play Mode: панель Why Not и живой What-If Scrubber" width="100%">
</p>

<p align="center">
  <img src="docs/assets/screenshot-graph-heatmap.png" alt="Тепловая карта покрытия и дребезга из Simulation Lab прямо на холсте Graph Studio" width="100%">
</p>

## Быстрый старт

### Попробовать готовые сцены в Unity (2 минуты)

1. Откройте проект `SandboxUnity/` в Unity `6000.6+` (или подключите нужные пакеты из `packages/com.alive.*` через Unity Package Manager).
2. В верхнем меню Unity выберите **`Tools → Alive → Samples → Living World & Beliefs Showcase`**, **`6-DOF Spider & Drone Showcase`** или **`No-Code Designer Showcase`**.
3. Нажмите **Play** или откройте **`Tools → Alive → Graph Studio`**, чтобы посмотреть и поправить Blueprint вживую.
4. Включите оверлей **`Alive Scene Studio`** в окне Scene View и потягайте пины `A` / `B` в режиме **3D Path Probe**, чтобы проверить маршруты паука, человека или летающего дрона прямо в Edit Mode.

### Чистый C# / Выделенный сервер

```csharp
using Alive.Composition;
using Alive.Core;
using Alive.Utility;

var fatigue = new FactKey<float>("agent.fatigue");
var patrol  = new DelayDefinition("patrol", 2.0);
var rest    = new DelayDefinition("rest", 3.0);

IActivityDefinition brain = UtilityAI.Selector("guard_brain")
    .Option("Patrol", patrol, UtilityAI.Constant(0.4f))
    .Option("Rest",   rest,   UtilityAI.FactFloat(fatigue))
    .Build();

var clock = new SimulationClock();
using var runtime = AgentRuntime.Create(new AgentBuildOptions(brain).WithAgentId("guard_01"));

// Детерминированный шаг симуляции (сервер, тесты или собственный движок)
runtime.Step(clock.Advance(0.016));
```

Запуск чистых .NET-тестов из корня репозитория:

```bash
dotnet test Alive.sln -c Release
```

## Инструменты редактора Unity

| Инструмент | Путь в меню | Зачем нужен |
| --- | --- | --- |
| **Graph Studio** | `Tools → Alive → Graph Studio` | Визуальный редактор деревьев, FSM и GOAP с графиками Utility-кривых, Sub-Blueprints, живыми **`Why Not?` / `What-If Scrubber`**, тепловой картой **Heatmap**, перепривязкой веток, группами, миникартой и hot-reload в Play Mode. |
| **Simulation Lab** | `Tools → Alive → Simulation Lab` | Прогоняет тысячи headless-тиков за миллисекунды, считает покрытие графа, ловит мёртвые ветки и дребезг селекторов и передаёт Heatmap в Graph Studio. |
| **Puppeteer Studio** | `Tools → Alive → Puppeteer Studio` | Записывает живую демонстрацию управления агентом (`1..6`) и синтезирует редактируемый Utility AI (`AnimationCurve` + инерция) или FSM Blueprint с оценкой точности воспроизведения. |
| **Prompt Compiler (`Ctrl+K`)** | `Tools → Alive → Prompt Compiler (Ctrl+K)` | Компилирует текстовое описание в нативный zero-GC Blueprint, проверяя все ключи по `AliveKeyLibraryAsset` и кастомные `[AliveNode]` с автоисправлением ошибок. |
| **Live Debugger** | `Tools → Alive → Live Debugger` | Показывает активных агентов, факты памяти, журнал решений, мягкую/жёсткую остановку и сохранение/загрузку снимков состояния. |
| **Visual Logger** | `Tools → Alive → Visual Logger` | 5-дорожечная шкала событий (`Brain`, `Lifecycle`, `Nav / World`, `Sensing`, `Intents`) с перемоткой времени и синхронизацией подсветки графа. |
| **Project Validator** | `Tools → Alive → Project Validator` | Проверяет все Blueprint-ы, библиотеки ключей и агентов на сцене: сломанные ссылки, циклы Sub-Blueprint, удалённые ключи и нехватку компонентов (работает и из CI). |
| **Scene Studio Overlay** | Оверлей Scene View (`Alive Scene Studio`) | Переключает слои отладки и запускает интерактивный **3D Path Probe** по стенам, потолкам, воздуху и умным переходам прямо в Edit Mode. |

<p align="center">
  <img src="docs/assets/screenshot-validator.png" alt="Alive Project Validator: чистая проверка всех Blueprint-ов, библиотек ключей и агентов сцены" width="88%">
</p>

## Модульные пакеты

Подключайте только то, что реально нужно вашей игре — `com.alive.core` не зависит от Unity, а остальные модули полностью опциональны.

| Слой | Пакеты |
| --- | --- |
| **Ядро (чистый C#)** | `com.alive.core`, `com.alive.composition`, `com.alive.intents`, `com.alive.scheduling` |
| **Парадигмы ИИ (чистый C#)** | `com.alive.fsm`, `com.alive.behaviortree`, `com.alive.utility`, `com.alive.goap` |
| **Мир, мышление и симуляция (чистый C#)** | `com.alive.perception`, `com.alive.spatialquery`, `com.alive.smartobjects`, `com.alive.coordination`, `com.alive.navigation`, `com.alive.simulation`, `com.alive.llm`, `com.alive.llm.openai` |
| **Сериализация (чистый C#)** | `com.alive.serialization.json` (Newtonsoft.Json), `com.alive.serialization.memorypack` (MemoryPack) |
| **Unity и редактор** | `com.alive.unity`, `com.alive.editor.graph`, `com.alive.unity.authoring`, `com.alive.unity.navigation` |
| **Опциональные мосты Unity** | `com.alive.async.awaitable`, `com.alive.async.unitask`, `com.alive.di.vcontainer` |

## Документация

Все руководства доступны полностью на **английском** и **русском** языках:

- **Быстрый старт** — [Русский](docs/ru/getting-started.md) · [English](docs/en/getting-started.md)
- **Визуальный редактор и студия** — [Русский](docs/ru/authoring-studio.md) · [English](docs/en/authoring-studio.md)
- **Инструменты живого ИИ (`v0.2.0`)** — [Русский](docs/ru/living-ai-toolkit.md) · [English](docs/en/living-ai-toolkit.md)
- **Мультидоменная и 6-DOF навигация** — [Русский](docs/ru/navigation.md) · [English](docs/en/navigation.md)
- **Расширение Alive (свои узлы, ключи и домены)** — [Русский](docs/ru/extending.md) · [English](docs/en/extending.md)
- **Устройство архитектуры** — [Русский](docs/ru/architecture.md) · [English](docs/en/architecture.md)
- **Инженерные заметки и ADR** — [docs/architecture/](docs/architecture/README.md) · [docs/adr/](docs/adr/)

## Участие в разработке и лицензия

Будем рады идеям, баг-репортам и Pull Request-ам — подробности в [CONTRIBUTING.md](CONTRIBUTING.md) и [CHANGELOG.md](CHANGELOG.md).

Проект распространяется под лицензией [MIT](LICENSE).
