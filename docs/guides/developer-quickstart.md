# Alive Developer Quickstart (Progressive Guide: Levels 0 → 4)

Alive is designed around **Progressive Disclosure**: you only learn the layer you actually need right now. Every built-in node, Fact type, Signal, Condition, Utility Consideration, EQS stage, LOD policy, and Intent channel uses the **exact same public extension mechanisms** available to your game code.

---

## Level 0 — No-Code Designer (0 lines of C#)

Build complete multi-paradigm AI (HFSM + Utility AI + Behavior Trees + GOAP + EQS + Vision/Hearing + Squads + Smart Objects) right inside Unity without writing a single script:

1. **Create a Key Library**: `Assets → Create → Alive → Key Library` and add typed keys (Facts, Signals, Smart Tags, Squad Tokens, GOAP Atoms). Renaming keys never breaks references because every entry has an immutable `StableId`.
2. **Create a Blueprint**: `Assets → Create → Alive → AI Blueprint` (or start from a template inside `Tools → Alive → Graph Studio`).
3. **Add an Agent to the Scene**: `GameObject → Alive → AI Agent (NavMesh)` (3D), `GameObject → Alive → 6-DOF Spider Agent`, or `GameObject → Alive → AI Agent (2D Top-Down)`, assign your `AliveBlueprintAsset`, and bind initial facts in the Inspector.
4. **Live Debug & Hot-Reload**: Press Play, open `Tools → Alive → Graph Studio` to see live execution paths, inspect & edit Facts in `Tools → Alive → Live Debugger`, scrub history in `Tools → Alive → Visual Logger`, and click **Hot-Reload** after editing nodes in Play Mode without losing agent memory.

---

## Level 1 — Connect Your Gameplay Scripts (5–15 lines of C#)

Want Alive to call your existing weapon, inventory, animation, or dialogue components? You do **not** need `IAliveCapabilityContributor`, `AgentBuildOptions`, or `IBindContext`.

### 1. Expose any existing MonoBehaviour as a Capability

Drop `[AliveCapability]` on your script — `AliveAgentHost` discovers it automatically (both at runtime and in the Edit-Time Pre-Flight Validator):

```csharp
using Alive.Unity;
using UnityEngine;

[AliveCapability] // Or [AliveCapability(typeof(IWeaponSystem))] to register by interface!
public sealed class RifleController : MonoBehaviour
{
    public bool TryFireBurst() { /* ... */ return true; }
}
```

### 2. Write a 5-line Custom Action Node

Use **`Assets → Create → Alive → Scripts → Instant Action Node`** (or `Multi-Tick Action Node`):

```csharp
#nullable enable
using System;
using Alive.Core;
using Alive.Unity;

[Serializable]
[AliveNode("Combat/Fire Rifle Burst", Badge = "FIRE", AccentHex = "#FF6B6B")]
public sealed class FireRifleBurstNode : AliveInstantActionNodeModel
{
    protected override bool Execute(in AliveAgentContext agent, in TickContext tick)
        => agent.Require<RifleController>().TryFireBurst();
}
```

It appears in **Alive Blueprint Graph Studio** automatically! Both `AliveInstantActionNodeModel` and `AliveSimpleActionNodeModel` are **100% multi-agent safe** when the same `AliveBlueprintAsset` is shared across hundreds of NPCs.

---

## Level 2 — High-Performance Zero-GC Actions & Composable Intent Channels

When scaling to **200–1000+ active agents** or adding custom actuator channels (aiming, shooting, facial expressions, vehicle throttle):

### 1. Zero-GC Stateful Actions (`AliveActionNodeModel<TState>`)

Use **`Assets → Create → Alive → Scripts → Stateful Action Node (Zero-GC)`**. Pre-bind `FactReader<T>`, `FactWriter<T>`, Capabilities, and Intent writers once inside `OnBind(IBindContext)` and store per-agent timers inside a value-type `struct State` for **0 bytes/tick** on the hot path.

### 2. Composable Intent Channels

Use **`Assets → Create → Alive → Scripts → Intent Channel Component`**. Calling `options.ConfigureIntentArbitrator(...)` merges your custom `ChannelKey<TIntent>` into the agent's shared `IntentArbitrator` alongside `AliveNavMeshBodyComponent` or `AlivePathSteeringBodyComponent`:

```csharp
public sealed class WeaponIntentChannel : MonoBehaviour, IAliveCapabilityContributor
{
    public static readonly ChannelKey<FireIntent> Weapon = new ChannelKey<FireIntent>("game.weapon");

    public void ContributeCapabilities(AgentBuildOptions options)
    {
        options.ConfigureIntentArbitrator(b =>
            b.ChannelOrReplace(Weapon, new HighestPriorityPolicy<FireIntent>(), new WeaponActuator(this)));
    }
}
```

### 3. Pooling & Adaptive LOD

- Call `agentHost.ResetForPool()` when recycling pooled enemies — **0 bytes allocated**, zero `Bind()` overhead, all `FactReader`/`FactWriter` handles stay valid.
- Configure open `[SerializeReference] AliveLodPolicy` rules on `AliveSchedulerBehaviour` (Distance, Camera Frustum, Fact Boost, or your own custom `AliveLodPolicy` subclass).

---

## Level 3 — Extend Any System

Every open domain in Alive uses public `[SerializeReference]` + `TypeCache` discovery — built-in types use the exact same interfaces as your game code:

| What you want to add | Base class / Attribute | Script Template |
| --- | --- | --- |
| Custom Fact Type (`Faction`, `ItemSO`, `SquadOrder`) | `AliveFactRef<T>` + `[AliveKeyType]` + `AliveValueFactBinding<T, TRef>` | `Assets → Create → Alive → Scripts → Fact Type & Binding` |
| Custom Signal Emitter | `AliveSignalRef<T>` + `AliveSignalEmitterModel<T, TRef>` | Works automatically in `SendAnySignal`, `WaitForAnySignal`, and FSM `AnySignalTrigger` |
| Custom Condition | `ConditionNodeModel` | `Assets → Create → Alive → Scripts → Condition` |
| Custom Utility Consideration | `UtilityConsiderationModel` | `Assets → Create → Alive → Scripts → Utility Consideration` |
| Custom EQS Generator / Filter / Scorer | `SpatialGeneratorModel` / `SpatialFilterModel` / `SpatialScorerModel` | `Assets → Create → Alive → Scripts → EQS Filter or Scorer` |
| Custom Pathfinder or Locomotion Motor | `AlivePathfinderProvider` / `AliveLocomotionMotorProvider` | Inherit and assign on `AlivePathSteeringBodyComponent` |
| Custom 2D/3D/Voxel Physics | `AliveSpatialPhysicsProvider` | Inherit and assign on `VisionSensorNodeModel` |
| Custom Gizmos / Live Inspector / Trace Formatter | `IAliveInstanceGizmoRenderer` / `IAliveLiveFactFieldContributor` / `IAliveTraceFormatter` | Auto-discovered via `TypeCache` |

---

## Level 4 — Pure `.NET` Headless Simulation & Dedicated Servers

`Alive.Core` and all 17 pure `.NET` packages target `netstandard2.1` with zero `UnityEngine` dependency:

- Compose activities fluently via `AliveCompose`, `Fsm.Machine`, `UtilityAI.Selector`, `Bt.Selector`, `GoapPlanner.Create`, `SpatialQueries.Query`, and `IntentArbitrator.Create`.
- Build an explicit immutable `ITypeCatalog` via `new AliveCatalogBuilder().AddModule(...).Build()` (zero global static singletons).
- Drive deterministic simulation via `SimulationClock` + `DeterministicRandom`, serialize state with replaceable `Alive.Serialization.Json` or `Alive.Serialization.MemoryPack`, and verify behaviors with millisecond `dotnet test` unit suites.

See [`docs/architecture/03-core-contracts.md`](../architecture/03-core-contracts.md) and [`docs/architecture/05-composition-scenarios.md`](../architecture/05-composition-scenarios.md) for deep architectural specifications.
