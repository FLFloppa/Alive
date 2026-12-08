# Changelog

All notable changes to Alive are documented in this file.

## [0.2.0] - 2026-12-08

**Living AI Toolkit** — subjective epistemic beliefs, counterfactual debugging, headless fast-forward simulation, demonstration-to-blueprint synthesis, and design-time natural-language blueprint compilation.

### Subjective Beliefs & Epistemic Propagation (`Alive.Perception` + `Alive.Unity.Authoring`)
- Added `Belief<T>`, open `BeliefSource` struct, `IBeliefDecayPolicy` (`LinearBeliefDecayPolicy`), `IBeliefMergePolicy` (`DefaultBeliefMergePolicy` with timestamped refutation tombstones), per-agent `BeliefStore`, and faction/radius `BeliefPropagationHub`.
- Added Unity scene components (`AliveBeliefHubComponent` with 3D gossip/refutation arc gizmos, `AliveBeliefAgentComponent`), auto-fixer (`BeliefStoreAutoFixer`), trace formatter (`BeliefTraceFormatter`), and Blueprint authoring nodes (*Observe Vector3 Belief*, *Sync Vector3 Belief to Fact*, *Share Beliefs*, *Refute Vector3 Belief*, *Belief Confidence* condition).

### «Why Not?» Counterfactual Explainer & Live What-If Scrubber (`Alive.Core` + Paradigms + `Alive.Editor.Graph`)
- Added open `WhyNotCategory`, `WhyNotReason`, `IDecisionExplainer`, `IWhatIfEvaluator`, `AgentRuntime.ExplainWhyNot(...)`, `AgentRuntime.FindNearestWhatIfEvaluator(...)`, and zero-boxing `KnowledgeScope.CreateDetachedSnapshotCopy()`.
- Implemented explainability across `UtilitySelectorDefinition` (with `MinCommit`, cooldown, inertia-aware score shortfall, and isolated What-If scoring), `StateMachineDefinition`, `BtSelector`, `BtSequence`, `BtConditionGuard`, `GuardDefinition`, and `LayeredStackDefinition`.
- Added live `WHY NOT?` and isolated `WHAT-IF SCRUBBER` inspector panels to **Alive Graph Studio** with `IAliveWhatIfParameterApplier` and one-click `Apply Weights to Blueprint` (`Undo`-backed).

### Fast-Forward AI Simulation Lab & Graph Coverage Heatmap (`com.alive.simulation` + Studio)
- Added new pure `.NET` (`netstandard2.1`) package **`com.alive.simulation`** with `HeadlessSimulationRunner`, open `SimulationAlertKind`, `SimulationReport`, `NodeCoverageStats`, and composable fact/signal fuzzers (`RandomWalkFloatFactFuzzer`, `SweepFloatFactFuzzer`, `RandomToggleBoolFactFuzzer`, `PeriodicSignalFuzzer<T>`, `CompositeSimulationFuzzer`).
- Added **`Tools → Alive → Simulation Lab`** (with open `IAliveSimulationEnvironmentProvider` seam), toolbar **`⚡ Simulate`** + **`Heatmap`** toggle in Graph Studio, and per-card coverage / `☠ 0% DEAD` / `⚡ THRASH` badges.

### Puppeteer Studio — Behavior by Demonstration (`com.alive.simulation` + `Alive.Unity.Authoring`)
- Added `DemonstrationTrack`, open `ThresholdRuleKind`, `IBehaviorSynthesizer<TResult>`, `UtilityCurveSynthesizer` (5-point curve fitting, normalized TVD noise filtering, hold-duration inertia & `MinCommit` inference, Replay Accuracy), and `FsmThresholdSynthesizer`.
- Added `AlivePuppeteerRecorderComponent` and **`Tools → Alive → Puppeteer Studio`** (`1..6` live action deck, `Load Demo Track`, and one-click editable `AliveBlueprintAsset` export).

### `Ctrl+K` Natural Language → Native Blueprint Compiler (`Alive.Unity.Authoring` + `Alive.Editor.Graph`)
- Added `BlueprintSchemaCatalog` (TypeCache discovery of all built-in and custom `[AliveNode]` types + `AliveKeyLibraryAsset`), `BlueprintJsonAssembler` (strict key validation + `Compile()` verification), and `BlueprintPromptCompiler` (up to 2 automatic validation-feedback repair retries on top of `Alive.LLM.ILlmClient`).
- Added **`Tools → Alive → Prompt Compiler (Ctrl+K)`** and `✦ Prompt` / `Ctrl+K` shortcut in Graph Studio with Ollama, LM Studio, OpenAI, and OpenRouter presets (API keys kept strictly in `EditorPrefs`).

### Samples, Verification & Docs
- Added **`Tools → Alive → Samples → Living World & Beliefs Showcase`** (`SandboxUnity/Assets/Samples/LivingWorldShowcase/`).
- Expanded automated verification to **83 passing tests** (67 pure `.NET` + 11 Unity EditMode + 5 Unity PlayMode) and clean `AliveProjectValidator` CI audit (0 errors, 0 warnings).
- Added bilingual **Living AI Toolkit** documentation (`docs/en/living-ai-toolkit.md` & `docs/ru/living-ai-toolkit.md`).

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
