<p align="right"><b>English</b> · <a href="../ru/architecture.md">Русский</a> · <a href="../../README.md">Home</a></p>

# Architecture Overview

Alive is designed around a small set of core ideas that stay consistent from low-level C# runtime code all the way up to the Unity Graph Studio.

## 1. Everything Is a Composable Activity

In Alive, there is no special-case runtime for Behavior Trees vs. State Machines vs. Utility AI vs. GOAP. Every behavior — whether it's a 5-line leaf action or an entire GOAP planner — follows the same two-stage lifecycle:

```text
IActivityDefinition (immutable blueprint)
        │
        ▼  Bind(IBindContext)          ← validates capabilities & binds typed fact/signal handles once
IActivityInstance (per-agent state)
        │
        ├── Enter()
        ├── Tick(deltaTime) → ActivityStatus (Running / Succeeded / Failed / ...) + WakeHint
        └── RequestStop() / ForceAbort()
```

Because every paradigm compiles down to `IActivityDefinition`, any container can host any other paradigm seamlessly.

### Two-Phase Interruption

Real game characters rarely stop cleanly in a single frame (think of an animation recovery, releasing a squad attack token, or exiting an elevator). Alive separates stopping into two explicit mechanisms:

- **`RequestStop()` (Soft Stop):** asks the active branch to wind down gracefully (`ActivityPhase.Stopping`) — e.g. finish an exit transition or step off a ladder — then complete cleanly.
- **`ForceAbort()` (Hard Abort):** immediately tears down the branch (for death, stun, or reflex override) while **still guaranteeing cleanup** of leases, Smart Object reservations, and squad tokens.

## 2. Three Orthogonal Context Channels

Every `IBindContext` gives an activity access to exactly three decoupled channels:

1. **Capabilities (`ICapabilityResolver`):** strongly typed interfaces to the host body or world systems (locomotion, animator, audio, weapon, navigation world). Validated upfront during the Bind phase so missing wiring fails loud and early instead of throwing `NullReferenceException` mid-combat.
2. **Knowledge (`KnowledgeScope`):** zero-boxing typed fact storage (`FactKey<T>`). Scopes form a parent chain (for example `Agent → Squad → World`), so an agent can read shared squad facts without copying them.
3. **Signals (`SignalBus`):** typed pub/sub events (`SignalKey<T>`) for instantaneous reactions like damage, footsteps, or target-spotted alerts.

## 3. Deterministic Time & Non-Blocking Async

- **Explicit `SimulationClock`:** Alive never calls `Time.time` or `DateTime.UtcNow` inside the core runtime. Time advances strictly when you call `clock.Advance(deltaTime)` and `runtime.Step(time)`, making server simulation, unit tests, and replay debugging 100% deterministic.
- **Thread-Safe `AsyncInbox`:** Background tasks (LLM HTTP calls, async GOAP searches, `UniTask`, or Unity 6 `Awaitable`) never mutate agent state from worker threads. They post results into the agent's `AsyncInbox` with a `CancellationToken`, and the runtime drains them deterministically at the start of the next tick.

## 4. Intent Arbitration (Decoupled Actuation)

Multiple behaviors often want to control the character at once — e.g. a movement branch steering toward cover while a combat branch aims at an enemy and a hit-reaction plays an animation.

Instead of fighting directly over `Transform` or `NavMeshAgent`, activities submit lightweight typed intents onto open channels (`ChannelKey<TIntent>`). At the end of each tick, each channel's arbitration policy (`Priority`, `WeightedBlend`, `Queue`, or `ExclusiveLease`) picks or blends the winning intent and passes it to the locomotion/animator adapter.

## 5. AI-LOD & WakeHint Scheduling

Idle or distant agents shouldn't burn CPU every frame:
- Activities return a **`WakeHint`** (`NextTick`, `AtTime`, or `UntilSignal`). Sleeping agents cost zero ticks until their timer expires or a subscribed signal arrives.
- `AliveScheduler` / `AliveSchedulerBehaviour` applies pluggable **AI-LOD policies** and per-frame time budgets so hundreds of agents stay smoothly within a few milliseconds per frame (measured at **~2.9 ms/frame for 100 active agents** in Unity Play Mode).

## 6. Package Dependency Boundaries

- **`com.alive.core`** targets `netstandard2.1` (`noEngineReferences: true`), depends only on pure .NET `R3`, and has **zero** reverse references to paradigms, serializers, or Unity.
- **Serialization (`Newtonsoft.Json`, `MemoryPack`)** lives in separate replaceable packages so you can swap or omit them cleanly.
- **Unity bridges (`Alive.Unity`, `Alive.Async.*`, `Alive.DI.VContainer`)** wrap the pure core using only its public contracts.

For deeper engineering notes and Architecture Decision Records, see [docs/architecture/README.md](../architecture/README.md) and [docs/adr/](../adr/).
