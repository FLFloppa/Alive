<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/alive-logo-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="docs/assets/alive-logo-light.svg">
    <img alt="Alive — Modular AI Framework for C# & Unity" src="docs/assets/alive-logo-dark.svg" width="480">
  </picture>
</p>

<p align="center">
  <b>English</b> &nbsp;|&nbsp; <a href="README.ru.md">Русский</a>
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-ff2e55.svg" alt="MIT License"></a>
  <img src="https://img.shields.io/badge/.NET-netstandard2.1-334155.svg" alt=".NET Standard 2.1">
  <img src="https://img.shields.io/badge/Unity-6000.x%20%2F%202022.3%2B-334155.svg" alt="Unity">
  <img src="https://img.shields.io/badge/tests-83%20passing-22c55e.svg" alt="Tests Passing">
</p>

---

**Alive** is a modular game AI framework written in pure C# (`netstandard2.1`) with a first-class Unity integration and visual authoring studio.

Most AI tools force you to pick one paradigm up front — a Behavior Tree, a State Machine, Utility AI, or GOAP — and then fight it when a character needs something else. Alive treats every paradigm as a regular composable **Activity**. You can drop a Behavior Tree inside a State Machine state, wrap both in a Utility selector, drive movement through a 6-DOF navigation graph, or let a GOAP planner trigger reusable Sub-Blueprints — without glue code or special cases.

<p align="center">
  <img src="docs/assets/screenshot-graph-studio.png" alt="Alive Graph Studio showing a Parallel + Utility Selector + HFSM Blueprint with live response curves" width="100%">
</p>

## Why Alive?

- **Mix any AI paradigms freely.** FSM/HFSM, Behavior Trees, Utility AI, GOAP, Perception, Spatial Queries (EQS), Smart Objects, Squad Coordination, and non-blocking LLM nodes all implement the same `IActivityDefinition` contract and nest arbitrarily.
- **Pure C# core, zero Unity dependency.** Run the exact same agent brains on a headless dedicated server, in unit tests, or inside Unity. Hot-path ticking (`Enter / Tick / Stop`) and agent pooling are designed for zero GC allocations.
- **No magic strings in authoring.** Facts, signals, tags, and abilities live in typed `AliveKeyLibraryAsset` catalogs backed by immutable IDs. Renaming a key in the Inspector never breaks your Blueprints.
- **Built for real 3D worlds, not just flat floors.** The navigation stack combines 6-DOF surface voxels (walls and ceilings), 3D air octrees (flying drones), 2D grids, Unity NavMesh, and smart traversal links (parkour jumps, wall-to-wall spider leaps, elevators, destructible walls) with an Edit-Mode **3D Path Probe**.
- **No hidden built-in privileges.** Every official paradigm, node, key type, gizmo, navigation domain, and Inspector widget plugs into the exact same public extension points available to your own game code.
- **Built-in studio & debugging tools.** UI Toolkit Graph Studio, live Play Mode highlighting, **`Why Not?` counterfactual explainer & live `What-If Scrubber`**, Blueprint hot-reload without wiping agent memory, 5-lane Visual Logger with time scrubbing, Live Debugger, and a batch Project Validator for CI.
- **Living AI Toolkit (`v0.2.0`).** Subjective **`Belief<T>`** gossip & refutation propagation, headless **Fast-Forward Simulation Lab** with Graph Coverage Heatmaps, **Puppeteer Studio** (demonstration → editable Blueprint), and a **`Ctrl+K` Prompt Compiler** grounded in your real `AliveKeyLibraryAsset` and custom nodes.

<p align="center">
  <img src="docs/assets/screenshot-6dof-navigation.png" alt="6-DOF spider navigation path climbing a vertical pillar and leaping onto a floating platform" width="100%">
</p>

## Living AI Toolkit (`v0.2.0`)

Beyond runtime composition, Alive ships integrated design-time and epistemic tools — see the [Living AI Toolkit Guide](docs/en/living-ai-toolkit.md) for walkthroughs and code snippets:

- **Subjective Beliefs (`Belief<T>`) & Gossip:** Agents track confidence, origin, hop count, and timestamped refutation tombstones (`BeliefStore` + `BeliefPropagationHub`) so guards share rumors within radius & faction and stop believing stale sightings once a spot is checked empty.
- **«Why Not?» Explainer & Live `What-If Scrubber`:** Click any inactive node in Play Mode to see the exact score gap, `MinCommit` lock, cooldown, or failing fact — then scrub weights and facts in an isolated memory clone and apply the winning values back to the Blueprint.
- **Fast-Forward Simulation Lab & Graph Heatmap (`com.alive.simulation`):** Stress-test 12 simulated minutes in ~28 ms, auto-detect dead branches and Utility thrashing, and overlay coverage badges directly onto Graph Studio cards.
- **Puppeteer Studio & `Ctrl+K` Prompt Compiler:** Either act out a character yourself for 30 seconds to synthesize editable Utility curves / FSM transitions, or describe a brain in plain language and compile a validated, zero-GC Blueprint against your project's Key Library.

<p align="center">
  <img src="docs/assets/screenshot-whynot-whatif.png" alt="Alive Graph Studio in Play Mode showing Why Not counterfactual reasons and live What-If Scrubber" width="100%">
</p>

<p align="center">
  <img src="docs/assets/screenshot-graph-heatmap.png" alt="Alive Graph Studio showing fast-forward Simulation Lab Coverage and Thrashing Heatmap" width="100%">
</p>

## Quick Start

### Try the Unity Samples (2 minutes)

1. Open `SandboxUnity/` in Unity `6000.6+` (or add the packages you need from `packages/com.alive.*` via Unity Package Manager).
2. In the Unity menu bar, open **`Tools → Alive → Samples → Living World & Beliefs Showcase`**, **`6-DOF Spider & Drone Showcase`**, or **`No-Code Designer Showcase`**.
3. Press **Play**, or open **`Tools → Alive → Graph Studio`** to inspect and live-edit the Blueprints.
4. Toggle **`Alive Scene Studio`** in the Scene View overlay to drag the **3D Path Probe** pins (`A` / `B`) and test spider, human, or flying drone routes right in Edit Mode.

### Pure C# / Headless Server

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

// Deterministic simulation step (headless server, unit test, or custom engine)
runtime.Step(clock.Advance(0.016));
```

Run the pure .NET test suite from the repository root:

```bash
dotnet test Alive.sln -c Release
```

## Tools Included in Unity

| Tool | Menu Path | What it does |
| --- | --- | --- |
| **Graph Studio** | `Tools → Alive → Graph Studio` | Visual tree, FSM, and GOAP editor with Utility curve previews, Sub-Blueprints, live **`Why Not?` / `What-If Scrubber`**, Coverage **Heatmap**, drag re-parenting, group boxes, minimap, and Play Mode hot-reload. |
| **Simulation Lab** | `Tools → Alive → Simulation Lab` | Runs headless fast-forward stress trials (thousands of ticks in milliseconds), reports node coverage, dead branches, and thrashing alerts, and syncs Heatmaps to Graph Studio. |
| **Puppeteer Studio** | `Tools → Alive → Puppeteer Studio` | Records live designer demonstrations (`1..6` action deck) and synthesizes editable Utility AI (`AnimationCurve` + inertia) or FSM Blueprints with Replay Accuracy metrics. |
| **Prompt Compiler (`Ctrl+K`)** | `Tools → Alive → Prompt Compiler (Ctrl+K)` | Compiles plain-language prompts into native zero-GC Blueprints validated against your `AliveKeyLibraryAsset` and custom `[AliveNode]` types, with automatic repair retries. |
| **Live Debugger** | `Tools → Alive → Live Debugger` | Inspects active agents, knowledge facts, decision traces, soft stops, force aborts, and JSON/binary snapshots. |
| **Visual Logger** | `Tools → Alive → Visual Logger` | 5-lane timeline (`Brain`, `Lifecycle`, `Nav / World`, `Sensing`, `Intents`) with time-scrubbing synced back to the Graph Studio. |
| **Project Validator** | `Tools → Alive → Project Validator` | Audits every Blueprint, Key Library, and scene agent for broken references, cyclic Sub-Blueprints, orphan keys, and missing capabilities (also callable from CI). |
| **Scene Studio Overlay** | Scene View Overlay (`Alive Scene Studio`) | Toggles gizmo layers and runs interactive Edit-Mode **3D Path Probes** across walls, ceilings, air volumes, and traversal links. |

<p align="center">
  <img src="docs/assets/screenshot-validator.png" alt="Alive Project Validator showing a clean audit across all Blueprints, Key Libraries, and scene agents" width="88%">
</p>

## Modular Package Map

Pick only what your project actually uses — `com.alive.core` has zero Unity dependencies, and every other package is optional.

| Layer | Packages |
| --- | --- |
| **Core Runtime (Pure C#)** | `com.alive.core`, `com.alive.composition`, `com.alive.intents`, `com.alive.scheduling` |
| **AI Paradigms (Pure C#)** | `com.alive.fsm`, `com.alive.behaviortree`, `com.alive.utility`, `com.alive.goap` |
| **World, Cognition & Simulation (Pure C#)** | `com.alive.perception`, `com.alive.spatialquery`, `com.alive.smartobjects`, `com.alive.coordination`, `com.alive.navigation`, `com.alive.simulation`, `com.alive.llm`, `com.alive.llm.openai` |
| **Serialization (Pure C#)** | `com.alive.serialization.json` (Newtonsoft.Json), `com.alive.serialization.memorypack` (MemoryPack) |
| **Unity & Editor** | `com.alive.unity`, `com.alive.editor.graph`, `com.alive.unity.authoring`, `com.alive.unity.navigation` |
| **Optional Unity Bridges** | `com.alive.async.awaitable`, `com.alive.async.unitask`, `com.alive.di.vcontainer` |

## Documentation

Full guides are available in both **English** and **Russian**:

- **Getting Started** — [English](docs/en/getting-started.md) · [Русский](docs/ru/getting-started.md)
- **Authoring & Studio Tools** — [English](docs/en/authoring-studio.md) · [Русский](docs/ru/authoring-studio.md)
- **Living AI Toolkit (`v0.2.0`)** — [English](docs/en/living-ai-toolkit.md) · [Русский](docs/ru/living-ai-toolkit.md)
- **Multi-Domain & 6-DOF Navigation** — [English](docs/en/navigation.md) · [Русский](docs/ru/navigation.md)
- **Extending Alive (Custom Nodes, Keys & Domains)** — [English](docs/en/extending.md) · [Русский](docs/ru/extending.md)
- **Architecture Overview** — [English](docs/en/architecture.md) · [Русский](docs/ru/architecture.md)
- **Design Notes & ADRs** — [docs/architecture/](docs/architecture/README.md) · [docs/adr/](docs/adr/)

## Contributing & License

Contributions, bug reports, and ideas are welcome — see [CONTRIBUTING.md](CONTRIBUTING.md) and [CHANGELOG.md](CHANGELOG.md).

Alive is released under the [MIT License](LICENSE).
