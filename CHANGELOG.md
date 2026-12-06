# Changelog

All notable changes to Alive are documented in this file.

## [0.1.0] - 2026-12-07

Initial open-source release of **Alive**.

### Core Runtime & Paradigms (Pure C# `netstandard2.1`)
- Recursive activity model (`IActivityDefinition` → Bind phase → `IActivityInstance`) with zero-GC hot-path ticking and pooling (`AgentRuntime.ResetForReuse`).
- Three orthogonal agent context channels: `Capabilities`, zero-boxing `KnowledgeScope` with parent hierarchy, and `Signals`.
- Deterministic `SimulationClock`, thread-safe `AsyncInbox` with `CancellationToken`, two-phase stop (`RequestStop` / `ForceAbort`), and open `OutcomeTag`.
- Composable paradigm packages: `Alive.Composition`, `Alive.FSM`, `Alive.BehaviorTree`, `Alive.Utility`, and `Alive.GOAP` (64-bit bitmask A* with sync, time-sliced, and background planning).
- World and cognition modules: `Alive.Intents`, `Alive.Perception`, `Alive.SpatialQuery` (EQS), `Alive.SmartObjects`, `Alive.Coordination`, `Alive.Scheduling` (AI-LOD + `WakeHint`), `Alive.LLM`, and `Alive.LLM.OpenAI`.
- Replaceable serialization packages: `Alive.Serialization.Json` (Newtonsoft.Json) and `Alive.Serialization.MemoryPack`.

### Multi-Domain Navigation (`Alive.Navigation` + `Alive.Unity.Navigation`)
- Open multi-domain navigation graph with budgeted time-sliced A* planner and local avoidance.
- Unity domains: 6-DOF `SurfaceVoxelNavDomain` (floors, walls, ceilings), 3D `VolumetricOctreeNavDomain` (SVO air with sub-cell goal precision), `Grid2DNavDomain`, `UnityNavMeshDomain`, and `MovingFrameNavDomain`.
- `O(N · K)` spatial-hash automatic link generators: `JumpGap`, `LedgeClimb`, `DropDown`, `SurfaceToSurfaceLeap`, and `SurfaceAirPortal`.
- Smart Traversal Links with dynamic cost modifiers, live precondition unlocking, elevators, and destructible barriers.
- Baked `AliveNavWorldDataAsset` support and runtime `InvalidateBounds()` chunk rebuilding.

### Unity Integration & Studio Tools (`Alive.Unity`, `Alive.Editor.Graph`, `Alive.Unity.Authoring`)
- UI Toolkit **Alive Graph Studio** (`Tools → Alive → Graph Studio`) with Tree, FSM, and GOAP views, GPU-batched grid, Utility curve sparklines, `SubBlueprintNodeModel` with cycle detection and `Open Asset ↗` portal, drag-wire re-parenting, group frames, minimap, live Play Mode highlighting, and Blueprint hot-reload.
- **Alive Key Libraries** (`AliveKeyLibraryAsset`) with immutable stable IDs and searchable key pickers.
- **Alive Visual Logger** (5-lane GPU-batched swimlane timeline with time scrubbing), **Alive Live Debugger**, and **Alive Project Validator** (Editor window + CI API).
- Unity 6 **`Alive Scene Studio`** Scene View overlay with gizmo toggles and interactive Edit-Mode **3D Path Probe**.
- IL2CPP `link.xml` stripping protection across all runtime packages and optional bridges for Unity 6 `Awaitable`, `UniTask`, and `VContainer`.
- Built-in samples (`Tools → Alive → Samples`), including the **6-DOF Spider & Drone Showcase**.
