<p align="right"><b>English</b> · <a href="../ru/living-ai-toolkit.md">Русский</a> · <a href="../../README.md">Home</a></p>

# Living AI Toolkit (v0.2.0)

`v0.2.0` adds five tools focused on how AI feels to players and how fast you can author, debug, and stress-test behaviors:

1. **Subjective Beliefs (`Belief<T>`) & Epistemic Propagation** — agents act on what *they* personally know, gossip within faction & radius, and refute stale rumors instead of sharing omniscient scene state.
2. **«Why Not?» Explainer & Live What-If Scrubber** — click any inactive node in Play Mode to see the exact reason it didn't win, test hypothetical weight/fact tweaks in an isolated sandbox, and apply the winning values back to the Blueprint.
3. **Fast-Forward AI Simulation Lab & Graph Coverage Heatmap** — run thousands of headless simulation ticks in milliseconds, spot dead branches and Utility thrashing, and overlay coverage directly on your Graph Studio canvas.
4. **Puppeteer Studio (Behavior by Demonstration)** — play or trigger actions for a character yourself for 30 seconds, then synthesize an editable Utility AI or FSM Blueprint (with curves, inertia, and replay accuracy).
5. **`Ctrl+K` Prompt Blueprint Compiler** — describe an agent in plain language and compile a native, zero-GC Alive Blueprint validated against your real `AliveKeyLibraryAsset` and installed custom nodes.

---

## 1. Subjective Beliefs (`Belief<T>`) & Gossip Propagation

In most games, if one guard spots the player, every guard on the map immediately knows the exact world coordinate. With `Alive.Perception`'s epistemic belief system, each agent keeps its own `BeliefStore`:

- Every **`Belief<T>`** stores a typed value alongside `Confidence` (`0..1`), `ObservedAtSeconds`, `BeliefSource` (an open struct: `DirectObservation`, `Heard`, `Shared`, `Inferred`, `Refuted`, or your own custom source), `OriginAgent`, `RelayedByAgent`, `Hops`, and `IsRefuted`.
- **Decay & hop loss:** Confidence decays over time via replaceable `IBeliefDecayPolicy`, and each relay hop reduces confidence (`confidenceRetention`).
- **Anti-rumor tombstones:** When an agent checks a rumored spot and finds nobody there, `Refute(...)` records a timestamped tombstone. Stale older rumors from other guards are rejected automatically, and broadcasting the refutation clears outdated gossip across the squad while still allowing *newer* direct sightings to override it.

### Pure C# Usage

```csharp
using Alive.Core;
using Alive.Perception;

var playerPos = new FactKey<(float X, float Z)>("world.player_pos");

var hub    = new BeliefPropagationHub();
var scout  = new BeliefStore(new AgentId("scout"));
var guard  = new BeliefStore(new AgentId("guard"));

hub.Register(scout.OwnerId, scout, () => (0f, 0f, 0f), faction: "guards");
hub.Register(guard.OwnerId, guard, () => (6f, 0f, 0f), faction: "guards");

// Scout spots the player and shares with nearby allies
scout.Observe(playerPos, (18f, -4f), confidence: 1.0f, nowSeconds: 10.0);
hub.PropagateFrom(scout.OwnerId, nowSeconds: 10.2, radius: 12f, confidenceRetention: 0.75f, maxHops: 2);

// Guard searches the location, finds nobody, and broadcasts a refutation
guard.Refute(playerPos, nowSeconds: 15.0);
hub.PropagateFrom(guard.OwnerId, nowSeconds: 15.1, radius: 12f);
```

### In Unity

- Create a hub via **`GameObject → Alive → Belief Propagation Hub`** (`AliveBeliefHubComponent` draws live 3D gossip arcs and refutation pulses in Scene View).
- Add **`AliveBeliefAgentComponent`** to each agent (or click **Fix** in the Project Validator / Inspector auto-fixer).
- Use the built-in Blueprint nodes under **`Perception / Beliefs`**: *Observe Vector3 Belief*, *Sync Vector3 Belief to Fact*, *Share Beliefs*, *Refute Vector3 Belief*, and the *Belief Confidence* condition.
- Try the full playable demo via **`Tools → Alive → Samples → Living World & Beliefs Showcase`**.

---

## 2. «Why Not?» Counterfactual Explainer & Live What-If Scrubber

When an agent in Play Mode does *not* pick the branch you expected, logs alone rarely tell you the exact missing delta.

In **Alive Graph Studio** during Play Mode, select any inactive node:

- The **`WHY NOT?`** panel queries `AgentRuntime.ExplainWhyNot(nodePath)` across `UtilitySelector`, `StateMachine`, `BehaviorTree` (`Selector`, `Sequence`, `ConditionGuard`), `Guard`, and `LayeredStack`.
- It prints concrete counterfactual reasons — for example: exact score shortfall (`+0.40 needed to beat Attack including inertia`), active `MinCommit` lock remaining time, cooldown timer, failing condition fact value, or earlier sibling taking priority.
- The **`WHAT-IF SCRUBBER`** clones the agent's live `KnowledgeScope` into an isolated detached snapshot (`CreateDetachedSnapshotCopy`) and lets you drag sliders for fact values, option weights, and inertia bonuses **without mutating the running game agent**.
- Live preview bars update immediately to show which option *would* win. When you find the right balance, click **`Apply Weights to Blueprint`** (with full Unity `Undo` support).

<p align="center">
  <img src="../assets/screenshot-whynot-whatif.png" alt="Alive Graph Studio in Play Mode showing the Why Not explainer and live What-If Scrubber" width="100%">
</p>

### Pure C# Usage

```csharp
var reasons = runtime.ExplainWhyNot(NodePath.Root("combat_util").Append("Heal"));
foreach (var reason in reasons)
{
    Console.WriteLine($"[{reason.Category}] {reason.Summary}");
}
```

Custom composite nodes participate on equal footing by implementing `IDecisionExplainer` and/or `IWhatIfEvaluator` from `Alive.Core`.

---

## 3. Fast-Forward AI Simulation Lab & Graph Coverage Heatmap

Instead of sitting through 15 minutes of Play Mode hoping to catch a rare AI deadlock or Utility flip-flop, **`com.alive.simulation`** runs your real compiled `IActivityDefinition` headlessly at thousands of ticks per second.

- **One-click from Graph Studio:** Click **`⚡ Simulate`** in the Graph Studio toolbar to run a headless multi-trial stress pass right away, then toggle **`Heatmap`** to paint every card on the canvas with its active time percentage, enter count, **`☠ 0% DEAD`** markers for unreachable branches, and **`⚡ THRASH`** warnings for oscillating selectors.
- **Full Lab Window (`Tools → Alive → Simulation Lab`):** Configure trial count, simulated duration, step delta, thrashing threshold, and per-fact fuzzers (`RandomWalk`, `Sweep`, `BoolToggle`), inspect sorted node coverage and diagnostic alerts, and jump straight to any flagged node in Graph Studio.

<p align="center">
  <img src="../assets/screenshot-graph-heatmap.png" alt="Graph Studio Coverage and Thrashing Heatmap overlay" width="100%">
</p>

<p align="center">
  <img src="../assets/screenshot-simulation-lab.png" alt="Alive Simulation Lab showing 12 simulated minutes completed in 28.4 ms with 100% coverage" width="100%">
</p>

### Pure C# / CI Usage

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

You can register custom game-specific simulation environments via the open `IAliveSimulationEnvironmentProvider` interface.

---

## 4. Puppeteer Studio (Behavior by Demonstration)

Open via **`Tools → Alive → Puppeteer Studio`**.

Sometimes it is far easier to *act out* how a boss or guard should behave than to guess curve shapes by hand:

1. Attach **`AlivePuppeteerRecorderComponent`** to an agent (or click **`Load Demo Track`** inside Puppeteer Studio to try it immediately).
2. In Play Mode, trigger the character's actions with keys `1..6` (or the Puppeteer action deck) while the world facts change naturally around them.
3. Choose a synthesis target — **Utility AI** (fits 5-point `AnimationCurve` response curves, automatically filters uncorrelated noise facts via Total Variation Distance, and infers `Inertia` + `MinCommit` from your hold durations) or **State Machine (FSM)** (discovers crisp threshold transitions).
4. Inspect the **Replay Accuracy** score and click **`Export Editable Blueprint`** to generate a clean `AliveBlueprintAsset` that opens directly in Graph Studio for normal hand-tuning.

<p align="center">
  <img src="../assets/screenshot-puppeteer-studio.png" alt="Alive Puppeteer Studio synthesizing editable Utility AI and FSM Blueprints from demonstrations" width="100%">
</p>

---

## 5. `Ctrl+K` Natural Language → Native Blueprint Compiler

Open via **`Tools → Alive → Prompt Compiler (Ctrl+K)`**, or press **`Ctrl+K`** / click **`✦ Prompt`** inside Graph Studio.

Instead of calling an LLM at runtime on every frame, the Prompt Compiler uses an LLM **at design time** to author a normal, zero-GC Alive Blueprint:

- **Schema-grounded:** Scans your selected `AliveKeyLibraryAsset` and every `[AliveNode]` type installed in your project (both built-in and your custom game nodes) via `TypeCache`.
- **Zero hallucinated keys:** Every referenced fact or signal is validated against your Key Library before assembly, and the resulting `AliveBlueprintAsset` is compiled with `Blueprint.Compile()` to verify structure and cycle safety.
- **Automatic repair loop:** If the model emits an unknown key or invalid node wiring, the compiler feeds the exact validation errors back to the model for up to 2 automatic repair passes.
- **Provider-agnostic & private:** Built on `Alive.LLM.ILlmClient` with quick presets for **Ollama** (local), **LM Studio** (local), **OpenAI**, and **OpenRouter**. API keys are stored strictly in Unity `EditorPrefs` and never written into project assets or Git.

<p align="center">
  <img src="../assets/screenshot-prompt-compiler.png" alt="Alive Prompt Compiler Ctrl+K window generating a native Blueprint" width="90%">
</p>

---

**Next:** [Authoring & Studio Tools](authoring-studio.md) · [Multi-Domain & 6-DOF Navigation](navigation.md) · [Extending Alive](extending.md)
