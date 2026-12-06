<p align="right"><b>English</b> · <a href="../ru/navigation.md">Русский</a> · <a href="../../README.md">Home</a></p>

# Multi-Domain & 6-DOF Navigation

Unity's built-in `NavMeshAgent` works well for humanoid characters on flat floors, but breaks down as soon as you need wall-crawling spiders, flying drones, 2D top-down flyers, moving ships, or tactical decisions like *"take the elevator vs. breach the cracked wall vs. take the stairs"*.

`Alive.Navigation` + `Alive.Unity.Navigation` solve this with a unified multi-domain navigation graph and a budgeted time-sliced A* planner.

<p align="center">
  <img src="../assets/screenshot-6dof-navigation.png" alt="6-DOF spider leaping onto an elevated floating block in Alive Scene Studio" width="100%">
</p>

## Supported Navigation Domains

Add **`GameObject → Alive → Navigation World (3D)`** (or **`Navigation World (2D)`**) to your scene and combine any domain providers inside `AliveNavigationWorldComponent`:

| Domain Provider | Best For | How it works |
| --- | --- | --- |
| **`SurfaceVoxelDomainProvider`** | 6-DOF spiders, xenomorphs, parkour runners, ground NPCs | Samples scene colliders into chunked 3D surface nodes with surface normals (floors, walls, and ceilings). Never bridges empty air gaps between detached blocks. |
| **`VolumetricOctreeDomainProvider`** | 3D flying drones, birds, underwater swimmers | Builds a sparse voxel octree (SVO) of free 3D air space with sub-cell goal snapping and sphere-cast route smoothing. |
| **`Grid2DDomainProvider`** | 2D top-down or side-scrolling flyers | Samples `Physics2D` colliders into a fast XY navigation grid. |
| **`UnityNavMeshDomainProvider`** | Existing baked Unity NavMesh levels | Bridges Unity's `NavMesh` directly into the same multi-domain planner so humanoids and 6-DOF/flying agents can share one navigation world. |

### Moving Ships & Platforms

Assign an **`AliveMovingNavFrameComponent`** to `movingReferenceFrame` on your Navigation World. All domains inside that world automatically wrap into `MovingFrameNavDomain` — agents walk, climb, and fly inside moving or rotating vehicles with **zero runtime rebaking**.

## Automatic Traversal & Smart Links

Domains connect to each other (and across gaps) through **Traversal Links** evaluated live during A* search:

- **Built-in automatic generators** (using a 3D spatial hash for `O(N · K)` generation speed):
  - `SurfaceToSurfaceLeapGeneratorModel` — 360° leaps between walls, columns, ceilings, and floating platforms.
  - `JumpGapLinkGeneratorModel` — horizontal parkour gap jumps with gap and headroom checks.
  - `LedgeClimbLinkGeneratorModel` — vertical ledge climbs and mantles.
  - `DropDownLinkGeneratorModel` — fast one-way drop-downs from high ledges.
  - `SurfaceAirPortalGeneratorModel` — takeoff and landing portals between 3D surfaces and 3D air octrees.
- **Smart interactive scene links:**
  - `AliveElevatorComponent` — multi-floor elevators with remote call buttons, live ETA cost estimation, and optional power-breaker preconditions.
  - `AliveDestructibleBarrierComponent` — destructible walls or locked shortcuts that automatically invalidate and rebuild affected navigation chunks when breached.

### Per-Agent Abilities & Live Cost Modifiers

Each agent configures its own **`AliveSurfaceNavAgentComponent`**:
- **Surface Policy** (`FloorOnlyPolicyModel`, `AllSurfacesSpiderPolicyModel`, `AirVolumeOnlyPolicyModel`, or your own custom policy).
- **Abilities** (typed `NavAbilityTagRef` entries like `Spider 3D Leap`, `Parkour Climb`, `Use Elevator`, `Breach Wall`).
- **Dynamic Cost Modifiers**, such as:
  - `AbilityLinkRangeModifierModel` — filters leap links in real time based on an agent's live float fact (for example `Spider Leap Range`) and disables leaping when a bool fact (`Is Stunned`) is true.
  - `BoolFactAbilityPenaltyModifierModel` — increases the cost of noisy actions (like breaching a wall) when `Is Stealth Mode` is active.

## Baking & Dynamic Runtime Updates

- **Baking:** Click **Bake Into Asset** on `AliveNavigationWorldComponent` to save compact serialized topology into an `AliveNavWorldDataAsset` for instant scene load.
- **Dynamic changes:** Whenever a door opens, a wall collapses, or a barricade spawns at runtime, call:
  ```csharp
  navWorld.InvalidateBounds(changedBounds);
  ```
  Affected chunks rebuild smoothly over the next frames within `maxDirtyChunksPerFrame`, and any active agents whose routes intersect the changed version automatically replan.

## Edit-Mode 3D Path Probe

Enable the **`Alive Scene Studio`** overlay in the Scene View toolbar:
- Click **Enable 3D Path Probe** to drop interactive `A · Start` and `B · Goal` handles anywhere in your level.
- Switch between profiles (`Human Floor`, `Spider 360°`, `3D Flying Drone`, `Parkour + All Links`, or `Selected Agent Profile`).
- Drag `A` or `B` onto floors, vertical walls, ceilings, or floating blocks to verify reachability, travel time, and link usage before even pressing Play.
- If a scene doesn't have a Navigation World yet, the overlay offers one-click buttons to create and auto-fit a 3D or 2D Navigation World directly around your scene geometry.
