<p align="right"><b>English</b> · <a href="../ru/getting-started.md">Русский</a> · <a href="../../README.md">Home</a></p>

# Getting Started

This guide walks you through installing Alive, running the built-in samples, and building your first agent in Unity or pure C#.

## Requirements

- **Pure C# / Headless Server:** .NET SDK 8.0 or 9.0 (all runtime packages target `netstandard2.1` / C# 9.0).
- **Unity:** Unity `6000.x` (tested on `6000.6.11f1`) or `2022.3 LTS+`.
  - Pure .NET core uses **R3** (install via NuGetForUnity or UPM).
  - Unity navigation samples use `com.unity.ai.navigation` (optional if you only use Alive's 6-DOF/3D/2D domains).

---

## Option A — Explore in Unity (Recommended First Step)

The fastest way to see Alive in action is the included sandbox project:

1. Open `SandboxUnity/` in Unity Hub.
2. From the top menu bar, open one of the sample builders:
   - **`Tools → Alive → Samples → 6-DOF Spider & Drone Showcase`** — a wall/ceiling crawling spider leaping onto floating platforms alongside a 3D flying drone, using a shared `Sub-Blueprint`.
   - **`Tools → Alive → Samples → No-Code Designer Showcase`** — a full guard AI combining Vision, Fatigue, Utility AI curves, Smart Objects, and an HFSM without writing a single line of C#.
   - **`Tools → Alive → Samples → Vertical Navigation Lab (3D)`** — elevators with call buttons, destructible walls, parkour jumps, spider climbing, and flying drones in one scene.
3. Press **Play** and open **`Tools → Alive → Graph Studio`** or **`Tools → Alive → Visual Logger`** to watch decisions happen live.

---

## Option B — Add Alive to Your Own Unity Project

Add the packages you need via **Window → Package Manager → + → Add package from disk...** pointing to `packages/<package-name>/package.json`:

- **Minimal setup (code-first):**
  `com.alive.core`, `com.alive.composition`, `com.alive.unity`
- **Full designer workflow (visual graph + all paradigms):**
  Add `com.alive.fsm`, `com.alive.behaviortree`, `com.alive.utility`, `com.alive.goap`, `com.alive.intents`, `com.alive.perception`, `com.alive.spatialquery`, `com.alive.smartobjects`, `com.alive.coordination`, `com.alive.scheduling`, `com.alive.navigation`, `com.alive.editor.graph`, `com.alive.unity.navigation`, `com.alive.unity.authoring`.
- **Optional bridges:**
  `com.alive.async.awaitable`, `com.alive.async.unitask`, `com.alive.di.vcontainer`, `com.alive.llm`, `com.alive.llm.openai`, `com.alive.serialization.json`, `com.alive.serialization.memorypack`.

### Build Your First Agent in 5 Minutes

1. **Create a Key Library:**
   Right-click in the Project window → **`Create → Alive → Key Library`**.
   Add two keys:
   - `Target Position` (`Vector3 Fact`)
   - `Is Alert` (`Bool Fact`)
2. **Create an AI Blueprint:**
   Right-click → **`Create → Alive → AI Blueprint`**, then click **Open in Graph Studio**.
3. **Author the graph:**
   - Choose a root node (for example, `Repeat Forever` or `Parallel`).
   - Add a `Sequence` with `Sample Nav Point` → `Navigate (Multi-Domain)` → `Delay`.
   - Pick your `Target Position` key from the searchable Key Picker dropdown (no manual strings to mistype).
4. **Add an agent to the scene:**
   - Right-click in the Hierarchy → **`Alive → AI Agent (NavMesh)`** (or **`6-DOF Spider Agent`** / **`3D Flying Drone Agent`**).
   - Assign your Blueprint asset on `AliveAgentHost`.
   - If using 6-DOF or 3D air navigation, add **`GameObject → Alive → Navigation World (3D)`** and click **Bake Into Asset** (or **Rebuild Live Preview**).
5. **Validate and Play:**
   Click **✓ Validate** in Graph Studio (or open **`Tools → Alive → Project Validator`**) to catch any missing components before entering Play Mode.

---

## Option C — Pure C# / Headless Server

Clone the repository and reference the projects under `dotnet/` (or run the tests right away):

```bash
dotnet test Alive.sln -c Release
```

Minimal standalone agent loop:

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

## Next Steps

- [Authoring & Studio Tools](authoring-studio.md) — learn Graph Studio, Sub-Blueprints, Visual Logger, and Project Validator.
- [Multi-Domain & 6-DOF Navigation](navigation.md) — set up wall/ceiling crawling, 3D flight, and smart traversal links.
- [Extending Alive](extending.md) — write your own nodes, conditions, keys, and navigation domains.
