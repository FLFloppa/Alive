<p align="right"><b>English</b> · <a href="../ru/extending.md">Русский</a> · <a href="../../README.md">Home</a></p>

# Extending Alive

Every built-in node, condition, key type, Utility consideration, EQS filter, and navigation domain in Alive uses the same public extension contracts. You never need to edit package internals or touch a central enum to add game-specific AI features.

Unity includes script templates for all common extensions under **`Assets → Create → Alive → Scripts`**.

---

## 1. Custom Action Node (3 Levels of Complexity)

Pick the base class that matches what your action needs:

### Level 1 — Instant Action (1-tick)

Great for firing a weapon, triggering VFX, playing an animation, or updating a stat.

```csharp
#nullable enable
using System;
using Alive.Core;
using Alive.Unity;

[Serializable]
[AliveNode("Combat/Fire Weapon", Badge = "FIRE", AccentHex = "#E56B6F", Tooltip = "Fires the equipped weapon once.")]
public sealed class FireWeaponNodeModel : AliveInstantActionNodeModel
{
    public FloatFactRef ammoFact = new FloatFactRef();

    protected override bool Execute(in AliveAgentContext agent, in TickContext tick)
    {
        var weapon = agent.Require<WeaponBridge>();
        if (!weapon.TryFire())
        {
            return false;
        }

        if (ammoFact.IsAssigned)
        {
            agent.Knowledge.BindWrite(ammoFact.ToFactKey()).Set(weapon.RemainingAmmo);
        }

        return true;
    }
}
```

### Level 2 — Multi-Tick Action (Simple)

Subclass `AliveSimpleActionNodeModel` when an action runs across several frames (channeling a spell, reloading, playing a cutscene) and can hold simple fields.

### Level 3 — Stateful Zero-GC Action

Subclass `AliveActionNodeModel<TState>` with a value-type `struct State` when an action runs on hundreds of agents per frame. Alive binds all capabilities and typed fact handles once in `OnBind`, and reuses `TState` with zero heap allocations on `OnEnter / OnTick / OnStop`.

---

## 2. Custom Condition

Subclass `ConditionNodeModel` to create conditions usable in `Guard`, `While`, `BT Conditional`, and `FSM Transitions`:

```csharp
#nullable enable
using System;
using Alive.Composition;
using Alive.Core;
using Alive.Unity;
using Alive.Unity.Authoring;

[Serializable]
public sealed class LowAmmoConditionModel : ConditionNodeModel
{
    public FloatFactRef ammoFact = new FloatFactRef();
    public float threshold = 3f;

    public override IConditionDefinition Compile()
    {
        float limit = threshold;
        return Conditions.Fact(ammoFact.ToFactKey(), value => value <= limit);
    }

    public override string GetSummary() => $"{ammoFact.ShortLabel} <= {threshold:0.#}";
}
```

---

## 3. Custom Typed Fact & Key Library Support

Want designers to store custom structs or enums (for example `DamageInfo` or `PatrolRouteRef`) inside `AliveKeyLibraryAsset` and select them from the Searchable Key Picker?

1. Create a subclass of `AliveKeyRefBase` decorated with `[AliveKeyType(...)]`.
2. Create a matching `AliveFactBinding` subclass.

Both are discovered automatically via `TypeCache` — they immediately appear in `AliveKeyLibraryAsset`, `AliveAgentHost.InitialFacts`, `Set Any Fact`, `Clear Any Fact`, and `SubBlueprintNodeModel.InputOverrides`. Use **`Assets → Create → Alive → Scripts → Fact Type & Binding`** to generate a complete template in one click.

---

## 4. Custom Capability & Auto-Fix in the Inspector

The simplest way to expose any gameplay `MonoBehaviour` to Alive is the **`[AliveCapability]`** attribute — `AliveAgentHost` discovers it automatically on the same GameObject:

```csharp
#nullable enable
using Alive.Unity;
using UnityEngine;

[AliveCapability] // Or [AliveCapability(typeof(IWeaponCapability))] to register by interface
public sealed class WeaponBridge : MonoBehaviour
{
    public int RemainingAmmo { get; private set; } = 30;
    public bool TryFire() { if (RemainingAmmo <= 0) return false; RemainingAmmo--; return true; }
}
```

For more advanced setup (such as registering multiple interfaces or configuring custom `IntentArbitrator` channels), implement `IAliveCapabilityContributor` instead.

If a designer uses `FireWeaponNodeModel` on an agent that is missing `WeaponBridge`, **Graph Studio** and **Project Validator** flag it immediately during Bind validation. You can also implement `IAliveCapabilityAutoFix` in an Editor assembly so the Inspector shows a one-click **Fix Automatically** button that adds `WeaponBridge`.

---

## 5. Custom Navigation Domain or Smart Link

- **Custom Navigation Domain:** Implement `INavigationDomain` in pure C# (or wrap it in an `AliveNavDomainProvider` subclass in Unity). Override `DrawGizmos(...)` and `DescribeStats(...)` so Scene View visualization and the Inspector display your custom domain automatically.
- **Custom Smart Traversal Link:** Implement `INavigationLink` (or use **`Assets → Create → Alive → Scripts → Smart Traversal Link`**) to add zip-lines, teleporters, ladders, or locked doors whose traversal step runs any Alive `IActivityDefinition` and whose cost adapts dynamically per agent.

---

## 6. Custom Editor Views, Inspectors & Gizmos

All editor extensions are discovered via `TypeCache`:
- `IAliveNodeDescriptor` — customize a node's card appearance and ports in Graph Studio.
- `IAliveNodeInspectorRenderer` — build custom UI Toolkit Inspectors (like `UtilityInspectorRenderer` with live sparklines).
- `IAliveExternalAssetPortal` — add an **`Open Asset ↗`** jump button and double-click navigation to any node referencing an external asset.
- `IAliveInstanceGizmoRenderer` — draw custom 3D Scene View gizmos (vision cones, EQS heatmaps, attack arcs) for live running activities.
- `IAliveTraceFormatter` — format custom trace payloads cleanly in Live Debugger and Visual Logger.
