<p align="right"><a href="../en/living-ai-toolkit.md">English</a> · <b>Русский</b> · <a href="../../README.ru.md">Главная</a></p>

# Инструменты живого ИИ (Living AI Toolkit, v0.2.0)

В `v0.2.0` появились пять инструментов, которые делают поведение агентов по-настоящему правдоподобным, а разработку, балансировку и проверку ИИ — в разы быстрее:

1. **Субъективные убеждения (`Belief<T>`) и распространение слухов** — каждый агент опирается только на то, что знает *лично он*, делится информацией по радиусу и фракции и умеет опровергать устаревшие слухи вместо «всевидящего» общего состояния сцены.
2. **Объяснитель «Почему нет?» (`Why Not?`) и живой `What-If Scrubber`** — кликните по любому неактивному узлу в Play Mode, чтобы увидеть точную причину его проигрыша, покрутить гипотетические факты и веса в изолированной песочнице и одной кнопкой сохранить найденный баланс в Blueprint.
3. **Ускоренная лаборатория симуляции (`Simulation Lab`) и тепловая карта графа (`Heatmap`)** — прогоняйте тысячи тиков симуляции в headless-режиме за миллисекунды, находите мёртвые ветки и дребезг Utility-селекторов и смотрите покрытие прямо поверх карточек в Graph Studio.
4. **Puppeteer Studio (поведение по демонстрации)** — «поиграйте» за персонажа 30 секунд сами, а затем сгенерируйте из записи обычный редактируемый Utility AI или FSM Blueprint (с кривыми отклика, инерцией и метрикой точности воспроизведения).
5. **Компилятор Blueprint-ов по описанию (`Ctrl+K`)** — опишите поведение текстом и получите нативный, zero-GC Blueprint, строго провалидированный по вашей `AliveKeyLibraryAsset` и установленным кастомным узлам.

---

## 1. Субъективные убеждения (`Belief<T>`) и слухи

В большинстве игр стоит одному охраннику заметить игрока, как вся карта в ту же секунду знает его точные координаты. Система убеждений в `Alive.Perception` даёт каждому агенту личное хранилище `BeliefStore`:

- Каждое **`Belief<T>`** хранит типизированное значение вместе с уверенностью `Confidence` (`0..1`), временем наблюдения `ObservedAtSeconds`, открытым источником `BeliefSource` (`DirectObservation`, `Heard`, `Shared`, `Inferred`, `Refuted` или любым вашим источником), `OriginAgent`, `RelayedByAgent`, числом пересказов `Hops` и флагом опровержения `IsRefuted`.
- **Угасание и испорченный телефон:** Уверенность постепенно падает через заменяемую политику `IBeliefDecayPolicy`, а каждый пересказ снижает уверенность на коэффициент `confidenceRetention`.
- **Защита от зомби-слухов (tombstones):** Если стражник пришёл проверить точку по слуху и никого там не нашёл, вызов `Refute(...)` записывает опровержение с временной меткой. Старые слухи от товарищей больше не перезапишут это знание, а рассылка опровержения очистит устаревшую инфу у союзников — при этом *более свежее* прямое наблюдение всё равно победит.

### Пример на чистом C#

```csharp
using Alive.Core;
using Alive.Perception;

var playerPos = new FactKey<(float X, float Z)>("world.player_pos");

var hub   = new BeliefPropagationHub();
var scout = new BeliefStore(new AgentId("scout"));
var guard = new BeliefStore(new AgentId("guard"));

hub.Register(scout.OwnerId, scout, () => (0f, 0f, 0f), faction: "guards");
hub.Register(guard.OwnerId, guard, () => (6f, 0f, 0f), faction: "guards");

// Разведчик увидел игрока и передал новость ближайшим союзникам
scout.Observe(playerPos, (18f, -4f), confidence: 1.0f, nowSeconds: 10.0);
hub.PropagateFrom(scout.OwnerId, nowSeconds: 10.2, radius: 12f, confidenceRetention: 0.75f, maxHops: 2);

// Стражник проверил место, никого не нашёл и разослал опровержение
guard.Refute(playerPos, nowSeconds: 15.0);
hub.PropagateFrom(guard.OwnerId, nowSeconds: 15.1, radius: 12f);
```

### В Unity

- Создайте хаб через **`GameObject → Alive → Belief Propagation Hub`** (`AliveBeliefHubComponent` рисует в Scene View 3D-дуги передачи слухов и импульсы опровержений).
- Повесьте **`AliveBeliefAgentComponent`** на агентов (или нажмите **Fix** в Project Validator / автофиксере инспектора).
- Используйте узлы из категории **`Perception / Beliefs`**: *Observe Vector3 Belief*, *Sync Vector3 Belief to Fact*, *Share Beliefs*, *Refute Vector3 Belief* и условие *Belief Confidence*.
- Готовая сцена-пример открывается через **`Tools → Alive → Samples → Living World & Beliefs Showcase`**.

---

## 2. «Почему нет?» (`Why Not?`) и живой `What-If Scrubber`

Когда в Play Mode персонаж выбрал не ту ветку, обычные логи редко сразу показывают, чего именно не хватило проигравшему варианту.

Выберите любой неактивный узел в **Alive Graph Studio** во время Play Mode:

- Блок **`WHY NOT?`** вызывает `AgentRuntime.ExplainWhyNot(nodePath)` для `UtilitySelector`, `StateMachine`, `BehaviorTree` (`Selector`, `Sequence`, `ConditionGuard`), `Guard` и `LayeredStack`.
- Он показывает конкретную контрфактуальную причину: например, точный дефицит оценки (`+0.40 needed to beat Attack` с учётом инерции), оставшееся время блокировки `MinCommit`, таймер кулдауна, текущее значение проваленного факта или более приоритетного соседа.
- Блок **`WHAT-IF SCRUBBER`** делает изолированный снимок живой памяти агента (`CreateDetachedSnapshotCopy`) и даёт подвигать слайдеры фактов, весов и инерции **без изменения реального агента в сцене**.
- Полосы скоринга пересчитываются мгновенно, показывая, какой вариант победил бы при новых числах. Когда баланс найден, нажмите **`Apply Weights to Blueprint`** (поддерживается обычный `Undo` в Unity).

<p align="center">
  <img src="../assets/screenshot-whynot-whatif.png" alt="Alive Graph Studio в Play Mode: панель Why Not и живой What-If Scrubber" width="100%">
</p>

### Пример на чистом C#

```csharp
var reasons = runtime.ExplainWhyNot(NodePath.Root("combat_util").Append("Heal"));
foreach (var reason in reasons)
{
    Console.WriteLine($"[{reason.Category}] {reason.Summary}");
}
```

Ваши собственные контейнерные узлы подключаются на тех же правах — достаточно реализовать `IDecisionExplainer` и/или `IWhatIfEvaluator` из `Alive.Core`.

---

## 3. Ускоренная симуляция (`Simulation Lab`) и тепловая карта графа

Вместо того чтобы 15 минут ждать редкий баг в Play Mode, пакет **`com.alive.simulation`** прогоняет ваш скомпилированный `IActivityDefinition` в headless-режиме на скорости тысяч тиков в секунду.

- **В один клик из Graph Studio:** Нажмите **`⚡ Simulate`** на верхней панели Graph Studio, чтобы мгновенно прогнать серию стресс-прогонов, а затем включите **`Heatmap`** — прямо поверх карточек графа появятся процент активного времени, число входов, метки **`☠ 0% DEAD`** для недостижимых веток и предупреждения **`⚡ THRASH`** для дребезжащих селекторов.
- **Полное окно лаборатории (`Tools → Alive → Simulation Lab`):** Настраивайте число прогонов, симулируемое время, шаг тика, порог дребезга и генераторы шума по фактам (`RandomWalk`, `Sweep`, `BoolToggle`), разбирайте таблицу покрытия и список алертов и перепрыгивайте к проблемному узлу в Graph Studio одним кликом.

<p align="center">
  <img src="../assets/screenshot-graph-heatmap.png" alt="Тепловая карта покрытия и дребезга прямо на холсте Alive Graph Studio" width="100%">
</p>

<p align="center">
  <img src="../assets/screenshot-simulation-lab.png" alt="Окно Alive Simulation Lab: 12 симулированных минут за 28.4 мс, покрытие 100%" width="100%">
</p>

### Пример на чистом C# / для CI

```csharp
using Alive.Simulation;

var fuzzer = new CompositeSimulationFuzzer(
    new RandomWalkFloatFactFuzzer(threatKey, 0f, 1f, maxStepDelta: 0.15f, changeIntervalSeconds: 0.4),
    new RandomWalkFloatFactFuzzer(fatigueKey, 0f, 1f, maxStepDelta: 0.10f, changeIntervalSeconds: 0.6));

var report = HeadlessSimulationRunner.Run(
    brainDefinition,
    new SimulationConfig
    {
        TrialCount = 8,
        TrialDurationSeconds = 90.0,
        StepDeltaSeconds = 0.1f,
        OscillationThresholdSwitchesPerMinute = 20.0
    },
    fuzzer);

Console.WriteLine($"Coverage: {report.CoveragePercent:F1}%, Dead: {report.DeadBranchCount}, Thrash: {report.OscillationCount}");
```

Для подключения игровых сред симуляции предусмотрена открытая точка расширения `IAliveSimulationEnvironmentProvider`.

---

## 4. Puppeteer Studio (поведение по демонстрации)

Открывается через **`Tools → Alive → Puppeteer Studio`**.

Иногда гораздо проще самому «отыграть» поведение босса или стражника, чем подбирать кривые отклика вслепую:

1. Повесьте **`AlivePuppeteerRecorderComponent`** на агента (или нажмите **`Load Demo Track`** в окне Puppeteer Studio, чтобы попробовать прямо сейчас).
2. В Play Mode переключайте действия персонажа клавишами `1..6` (или кнопками пульта), пока факты мира меняются вокруг него.
3. Выберите формат синтеза — **Utility AI** (подбирает 5-точечные `AnimationCurve`, автоматически отсеивает шумовые факты без корреляции через Total Variation Distance и выводит `Inertia` + `MinCommit` из длительности удержания) или **State Machine (FSM)** (находит чёткие пороговые переходы).
4. Проверьте метрику **Replay Accuracy** и нажмите **`Export Editable Blueprint`** — создастся обычный `AliveBlueprintAsset`, который сразу откроется в Graph Studio для дальнейшей ручной доводки.

<p align="center">
  <img src="../assets/screenshot-puppeteer-studio.png" alt="Alive Puppeteer Studio: синтез редактируемых Utility AI и FSM Blueprint-ов из демонстрации" width="100%">
</p>

---

## 5. `Ctrl+K` компилятор Blueprint-ов из текста

Открывается через **`Tools → Alive → Prompt Compiler (Ctrl+K)`**, горячей клавишей **`Ctrl+K`** или кнопкой **`✦ Prompt`** прямо в Graph Studio.

Вместо того чтобы дёргать LLM в рантайме каждый кадр, компилятор использует модель **на этапе разработки**, собирая обычный нативный Blueprint без GC-аллокаций:

- **Привязка к реальной схеме проекта:** Через `TypeCache` сканирует выбранную `AliveKeyLibraryAsset` и все `[AliveNode]`-узлы вашего проекта (встроенные и ваши кастомные).
- **Защита от выдуманных ключей:** Каждый факт и сигнал проверяется по библиотеке ключей до сборки графа, а готовый `AliveBlueprintAsset` прогоняется через `Blueprint.Compile()` для проверки структуры и циклов.
- **Автоматический цикл починки:** Если модель ошиблась в имени ключа или связях узлов, компилятор возвращает ей точный список ошибок валидации и даёт до 2 попыток автоисправления.
- **Любой провайдер и безопасность ключей:** Работает поверх `Alive.LLM.ILlmClient` с пресетами для **Ollama** (локально), **LM Studio** (локально), **OpenAI** и **OpenRouter**. API-ключи хранятся строго в `EditorPrefs` Unity и никогда не попадают в ассеты проекта или Git.

<p align="center">
  <img src="../assets/screenshot-prompt-compiler.png" alt="Окно Alive Prompt Compiler (Ctrl+K) для генерации нативного Blueprint-а" width="90%">
</p>

---

**Далее:** [Визуальный редактор и студия](authoring-studio.md) · [Мультидоменная и 6-DOF навигация](navigation.md) · [Расширение Alive](extending.md)
