<p align="right"><b>English</b> · <a href="../ru/authoring-studio.md">Русский</a> · <a href="../../README.md">Home</a></p>

# Authoring & Studio Tools

Alive includes a UI Toolkit studio integrated into Unity so designers and engineers can build, inspect, and debug AI behaviors together without stepping on each other's toes.

<p align="center">
  <img src="../assets/screenshot-graph-studio.png" alt="Alive Graph Studio" width="100%">
</p>

## Key Libraries (No Magic Strings)

Instead of typing fact or signal names as fragile strings across dozens of graphs, Alive stores keys in **`AliveKeyLibraryAsset`** files (`Create → Alive → Key Library`).

- Every entry gets an immutable **Stable ID** under the hood.
- You can rename a key's display name or move it to another group at any time — every Blueprint and scene component updates automatically.
- Static C# keys declared in code (for example `public static readonly FactKey<float> Health = ...`) also show up automatically in the **Searchable Key Picker**.
- Click the **Find Usages** icon on any key entry to list every Blueprint and scene agent referencing it.

## Alive Graph Studio

Open via **`Tools → Alive → Graph Studio`** (or **`Window → Alive → Graph Studio`**), or double-click any `AliveBlueprintAsset`.

### Mixing Paradigms in One Blueprint

A Blueprint starts with any root node and switches canvas seamlessly as you drill down:

- **Tree Canvas** — used for `Parallel`, `Sequence`, `Selector`, `Utility Selector`, `Layered Stack`, decorators, and leaf actions.
  - Selecting a **`Utility Selector`** opens inline **Response Curve sparklines** right in the Inspector so you can tune `AnimationCurve` scoring without leaving the graph.
- **FSM Canvas** — double-click any `State Machine (HFSM)` card (or click `Open ↗`) to edit states, `AnyState` interrupt transitions, and typed transition triggers on a dedicated 2D state canvas. Any state can itself hold a Behavior Tree, Utility Selector, or nested FSM.
- **GOAP Board** — double-click a `GOAP Planner` node to edit world atoms, goals, procedural preconditions, and actions whose execution steps are regular Alive sub-trees.

### Reusable Sub-Blueprints

Use the **`Composition / Sub-Blueprint`** node to share common behaviors (like *Investigate Sound*, *Take Cover*, or *Pick & Navigate 3D*) across multiple character archetypes:

- Assign another `AliveBlueprintAsset` and optionally add **Input Overrides** (scoped fact bindings passed into that sub-behavior).
- Click **`Open Asset ↗`** (or double-click the card) to jump straight into the referenced Blueprint.
- Cyclic references (`A → B → A`) are caught automatically at compile time and flagged by the Project Validator.

### Productivity Shortcuts

| Action | Shortcut / Gesture |
| --- | --- |
| Search nodes by ID, title, or key | `Ctrl+F` (press `Enter` to jump) |
| Fit entire graph to view | `F` or **Fit** button in the canvas HUD |
| Duplicate selected node | `Ctrl+D` |
| Mute / bypass node during Play Mode debugging | `Ctrl+M` or right-click → **Mute** |
| Move an entire subtree together | `Shift + Drag` |
| Re-parent a node under another container | Drag its input/parent wire onto another valid node |
| Wrap a node in a decorator or container | Right-click node → **Wrap With...** |
| Organize areas of a large graph | Click **+ Group** in the bottom HUD to add a comment frame |

### Live Debugging & Hot-Reload

While the game is running in Play Mode:
- Enable **Follow** in the Graph Studio toolbar to automatically track whichever agent you select in the Hierarchy.
- Active nodes glow green (`Running`), stopping nodes amber (`Stopping`), and inactive branches dim softly so the live execution path stands out at a glance.
- Switch the right sidebar to **Live Facts** to inspect or tweak the agent's live Knowledge facts and fire test Signals while the game runs.
- Edit the Blueprint and click **Hot-Reload** — every running agent using that Blueprint switches to the updated graph **while keeping its current Knowledge facts intact**.

## Visual Logger & Time Scrubbing

Open via **`Tools → Alive → Visual Logger`**.

- Records structured decision events across all active agents onto **5 color-coded swimlanes**: `Brain`, `Lifecycle`, `Nav / World`, `Sensing`, and `Intents` (`Intents` is muted by default to keep traces readable).
- Drag the timeline scrubber (or step with `◀` / `▶`) to **replay past frames**. While scrubbing, **Graph Studio** highlights the exact nodes that were active at that timestamp.
- Export traces as JSON for bug reports or offline inspection.

## Live Debugger

Open via **`Tools → Alive → Live Debugger`**.

- Lists every active `AliveAgentHost` in the scene.
- Shows the agent's full Knowledge table (including inherited Squad / shared facts), filtered decision trace, and one-click **Soft Stop**, **Force Abort**, **Save Snapshot**, and **Load Snapshot** controls.

## Project Validator (Editor & CI)

Open via **`Tools → Alive → Project Validator`**.

<p align="center">
  <img src="../assets/screenshot-validator.png" alt="Alive Project Validator" width="88%">
</p>

Runs a single-click audit across your entire Unity project:
- Duplicate or empty Stable IDs in `AliveKeyLibraryAsset` files.
- Missing `[SerializeReference]` types after class renames (with a one-click **Clean Missing Refs** repair button).
- Cyclic `Sub-Blueprint` graphs and Blueprint compilation errors.
- Orphan key references pointing to deleted keys.
- Bind-phase Capability validation on every `AliveAgentHost` in loaded scenes.

You can call the exact same audit from a Unity CI build script:

```csharp
var report = Alive.Unity.Editor.AliveProjectValidator.ValidateProjectForCI();
if (report.HasErrors)
{
    throw new System.Exception($"Alive validation failed with {report.ErrorCount} error(s).");
}
```

---

**Next:** [Living AI Toolkit (`v0.2.0`)](living-ai-toolkit.md) · [Multi-Domain & 6-DOF Navigation](navigation.md) · [Extending Alive](extending.md)
