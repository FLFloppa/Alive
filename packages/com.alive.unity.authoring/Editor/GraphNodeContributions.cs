#nullable enable
using System;
using System.Collections.Generic;
using Alive.Editor.Graph;
using Alive.Unity;
using UnityEditor;
using UnityEngine;

namespace Alive.Unity.Authoring.Editor
{
    // --- Extensible Node-Graph Descriptors (auto-discovered via TypeCache) ---

    public sealed class FsmGraphNodeDescriptor : IAliveGraphNodeDescriptor
    {
        public Type NodeModelType => typeof(FsmNodeModel);
        public string DisplayName => "State Machine (HFSM)";
        public string Category => "Paradigms";
        public string Badge => "FSM";
        public Color AccentColor => new Color(0.95f, 0.72f, 0.25f);
    }

    public sealed class BtSelectorGraphNodeDescriptor : IAliveGraphNodeDescriptor
    {
        public Type NodeModelType => typeof(BtSelectorNodeModel);
        public string DisplayName => "BT Selector";
        public string Category => "Paradigms/Behavior Tree";
        public string Badge => "BT";
        public Color AccentColor => new Color(0.40f, 0.85f, 0.45f);
    }

    public sealed class BtSequenceGraphNodeDescriptor : IAliveGraphNodeDescriptor
    {
        public Type NodeModelType => typeof(BtSequenceNodeModel);
        public string DisplayName => "BT Sequence";
        public string Category => "Paradigms/Behavior Tree";
        public string Badge => "BT";
        public Color AccentColor => new Color(0.32f, 0.78f, 0.52f);
    }

    public sealed class UtilitySelectorGraphNodeDescriptor : IAliveGraphNodeDescriptor
    {
        public Type NodeModelType => typeof(UtilitySelectorNodeModel);
        public string DisplayName => "Utility Selector";
        public string Category => "Paradigms";
        public string Badge => "UTIL";
        public Color AccentColor => new Color(0.35f, 0.78f, 1.0f);
    }

    public sealed class AcquireTokenGraphNodeDescriptor : IAliveGraphNodeDescriptor
    {
        public Type NodeModelType => typeof(AcquireTokenNodeModel);
        public string DisplayName => "Acquire Squad Token";
        public string Category => "World & Coordination";
        public string Badge => "TOKEN";
        public Color AccentColor => new Color(0.35f, 0.92f, 0.78f);
    }

    public sealed class UseSmartObjectGraphNodeDescriptor : IAliveGraphNodeDescriptor
    {
        public Type NodeModelType => typeof(UseSmartObjectNodeModel);
        public string DisplayName => "Use Smart Object";
        public string Category => "World & Coordination";
        public string Badge => "SMART";
        public Color AccentColor => new Color(0.95f, 0.58f, 0.35f);
    }

    // --- Named Port Adapters for multi-slot paradigm containers ---

    public sealed class FsmGraphPortAdapter : IAliveGraphPortAdapter
    {
        public bool CanHandle(ActivityNodeModel node) => node is FsmNodeModel;
        public bool CanAcceptChildren(ActivityNodeModel node) => node is FsmNodeModel;

        public void CollectChildPorts(ActivityNodeModel node, List<GraphChildPort> output)
        {
            var fsm = (FsmNodeModel)node;
            for (int i = 0; i < fsm.States.Count; i++)
            {
                var st = fsm.States[i];
                if (st.activity == null) continue;
                var captured = st;
                output.Add(new GraphChildPort(
                    $"state:{st.displayName}",
                    st.activity,
                    () => fsm.States.Remove(captured),
                    dir => ReorderItem(fsm.States, captured, dir),
                    replacement => captured.activity = replacement));
            }
        }

        internal static void ReorderItem<T>(IList<T> list, T item, int delta)
        {
            int idx = list.IndexOf(item);
            if (idx < 0) return;
            int target = idx + delta;
            if (target < 0 || target >= list.Count) return;
            list.RemoveAt(idx);
            list.Insert(target, item);
        }

        public bool TryAttachChild(ActivityNodeModel parent, ActivityNodeModel child)
        {
            var fsm = (FsmNodeModel)parent;
            var created = new FsmStateEntryModel
            {
                displayName = $"State {fsm.States.Count + 1}",
                activity = child
            };
            fsm.States.Add(created);
            if (fsm.States.Count == 1) fsm.InitialStateGuid = created.stateGuid;
            return true;
        }
    }

    public sealed class UtilityGraphPortAdapter : IAliveGraphPortAdapter
    {
        public bool CanHandle(ActivityNodeModel node) => node is UtilitySelectorNodeModel;
        public bool CanAcceptChildren(ActivityNodeModel node) => node is UtilitySelectorNodeModel;

        public void CollectChildPorts(ActivityNodeModel node, List<GraphChildPort> output)
        {
            var util = (UtilitySelectorNodeModel)node;
            for (int i = 0; i < util.Options.Count; i++)
            {
                var opt = util.Options[i];
                if (opt.activity == null) continue;
                var captured = opt;
                output.Add(new GraphChildPort(
                    $"opt:{opt.optionId}",
                    opt.activity,
                    () => util.Options.Remove(captured),
                    dir => FsmGraphPortAdapter.ReorderItem(util.Options, captured, dir),
                    replacement => captured.activity = replacement));
            }
        }

        public bool TryAttachChild(ActivityNodeModel parent, ActivityNodeModel child)
        {
            var util = (UtilitySelectorNodeModel)parent;
            util.Options.Add(new UtilityOptionEntryModel
            {
                optionId = $"option_{util.Options.Count + 1}",
                activity = child
            });
            return true;
        }
    }

    public sealed class LayeredStackGraphPortAdapter : IAliveGraphPortAdapter
    {
        public bool CanHandle(ActivityNodeModel node) => node is LayeredStackNodeModel;
        public bool CanAcceptChildren(ActivityNodeModel node) => node is LayeredStackNodeModel;

        public void CollectChildPorts(ActivityNodeModel node, List<GraphChildPort> output)
        {
            var stack = (LayeredStackNodeModel)node;
            for (int i = 0; i < stack.Layers.Count; i++)
            {
                var l = stack.Layers[i];
                if (l.activity == null) continue;
                var captured = l;
                output.Add(new GraphChildPort(
                    $"L{i}:{l.layerName}",
                    l.activity,
                    () => stack.Layers.Remove(captured),
                    dir => FsmGraphPortAdapter.ReorderItem(stack.Layers, captured, dir),
                    replacement => captured.activity = replacement));
            }
        }

        public bool TryAttachChild(ActivityNodeModel parent, ActivityNodeModel child)
        {
            var stack = (LayeredStackNodeModel)parent;
            stack.Layers.Add(new LayeredStackEntryModel
            {
                layerName = $"Layer {stack.Layers.Count + 1}",
                isDefaultFallback = stack.Layers.Count > 0,
                activity = child
            });
            return true;
        }
    }

    public sealed class GoapGraphPortAdapter : IAliveGraphPortAdapter
    {
        public bool CanHandle(ActivityNodeModel node) => node is GoapNodeModel;
        public bool CanAcceptChildren(ActivityNodeModel node) => node is GoapNodeModel;

        public void CollectChildPorts(ActivityNodeModel node, List<GraphChildPort> output)
        {
            var goap = (GoapNodeModel)node;
            for (int i = 0; i < goap.actions.Count; i++)
            {
                var act = goap.actions[i];
                if (act.activity == null) continue;
                var captured = act;
                output.Add(new GraphChildPort(
                    $"act:{act.actionName}",
                    act.activity,
                    () => goap.actions.Remove(captured),
                    dir => FsmGraphPortAdapter.ReorderItem(goap.actions, captured, dir),
                    replacement => captured.activity = replacement));
            }
        }

        public bool TryAttachChild(ActivityNodeModel parent, ActivityNodeModel child)
        {
            var goap = (GoapNodeModel)parent;
            goap.actions.Add(new GoapActionEntryModel
            {
                actionName = $"Action {goap.actions.Count + 1}",
                cost = 1f,
                activity = child
            });
            return true;
        }
    }

    public static class SampleBlueprintCreator
    {
        [MenuItem("Tools/Alive/Samples/Blueprints/Multi-Paradigm Blueprint", false, 120)]
        public static void CreateSampleBlueprint()
        {
            const string libPath = "Assets/SampleKeyLibrary.asset";
            const string assetPath = "Assets/SampleMultiParadigmBlueprint.asset";

            var keyLib = AssetDatabase.LoadAssetAtPath<AliveKeyLibraryAsset>(libPath);
            if (keyLib == null)
            {
                keyLib = ScriptableObject.CreateInstance<AliveKeyLibraryAsset>();
                keyLib.DomainName = "HunterSample";
                keyLib.AddEntry("Has Target", BoolFactRef.TypeId, "Perception", "True while enemy is visible or remembered");
                keyLib.AddEntry("Threat Level", FloatFactRef.TypeId, "Combat", "0..1 perceived threat score");
                keyLib.AddEntry("Fatigue", FloatFactRef.TypeId, "Needs", "0..1 tiredness driving campfire rest");
                keyLib.AddEntry("Campfire Rest", SmartTagRef.TypeId, "World", "Rest smart object tag");
                keyLib.AddEntry("Flank Slot", TokenRef.TypeId, "Squad", "Tactical flanking token");
                AssetDatabase.CreateAsset(keyLib, libPath);
            }

            AliveKeyEntry FindOrAdd(string name, string keyTypeId, string group)
            {
                for (int i = 0; i < keyLib.Entries.Count; i++)
                {
                    if (keyLib.Entries[i].DisplayName == name && keyLib.Entries[i].KeyTypeId == keyTypeId)
                    {
                        return keyLib.Entries[i];
                    }
                }

                return keyLib.AddEntry(name, keyTypeId, group);
            }

            var hasTargetEntry = FindOrAdd("Has Target", BoolFactRef.TypeId, "Perception");
            var threatEntry = FindOrAdd("Threat Level", FloatFactRef.TypeId, "Combat");
            var fatigueEntry = FindOrAdd("Fatigue", FloatFactRef.TypeId, "Needs");
            var campfireEntry = FindOrAdd("Campfire Rest", SmartTagRef.TypeId, "World");
            var flankEntry = FindOrAdd("Flank Slot", TokenRef.TypeId, "Squad");

            var bp = AssetDatabase.LoadAssetAtPath<AliveBlueprintAsset>(assetPath);
            bool isNew = bp == null;
            if (bp == null)
            {
                bp = ScriptableObject.CreateInstance<AliveBlueprintAsset>();
            }

            // Build Utility -> [Rest(SmartObject), Hunt(HFSM: Investigate -> Combat(BT: Token + Delay))]
            var tokenNode = new AcquireTokenNodeModel
            {
                RawNodeId = "claim_flank_token",
                Child = new DelayNodeModel { RawNodeId = "execute_flank" }
            };
            tokenNode.Token.SetLibraryEntry(keyLib, flankEntry);

            var combatBt = new BtSelectorNodeModel { RawNodeId = "combat_bt" };
            combatBt.Children.Add(tokenNode);
            combatBt.Children.Add(new SequenceNodeModel
            {
                RawNodeId = "fallback_chase",
                Children = { new DelayNodeModel { RawNodeId = "chase_step" } }
            });

            var invState = new FsmStateEntryModel
            {
                displayName = "Investigate",
                activity = new DelayNodeModel { RawNodeId = "search_last_pos" }
            };
            var combatState = new FsmStateEntryModel
            {
                displayName = "Combat",
                activity = combatBt
            };

            var trTrig = new BoolFactTriggerModel { expectedValue = true };
            trTrig.fact.SetLibraryEntry(keyLib, hasTargetEntry);
            var tr = new FsmTransitionEntryModel
            {
                fromStateGuid = invState.stateGuid,
                toStateGuid = combatState.stateGuid,
                trigger = trTrig
            };

            var huntFsm = new FsmNodeModel
            {
                RawNodeId = "hunt_hfsm",
                InitialStateGuid = invState.stateGuid
            };
            huntFsm.States.Add(invState);
            huntFsm.States.Add(combatState);
            huntFsm.Transitions.Add(tr);

            var campfireNode = new UseSmartObjectNodeModel { RawNodeId = "use_campfire" };
            campfireNode.SmartTag.SetLibraryEntry(keyLib, campfireEntry);

            var fatigueScore = new FloatFactCurveConsiderationModel();
            fatigueScore.fact.SetLibraryEntry(keyLib, fatigueEntry);
            var restOpt = new UtilityOptionEntryModel
            {
                optionId = "Rest at Campfire",
                considerations = new List<UtilityConsiderationModel> { fatigueScore },
                inertiaBonus = 0.15f,
                activity = campfireNode
            };

            var threatScore = new FloatFactCurveConsiderationModel();
            threatScore.fact.SetLibraryEntry(keyLib, threatEntry);
            var huntOpt = new UtilityOptionEntryModel
            {
                optionId = "Hunt Target",
                considerations = new List<UtilityConsiderationModel> { threatScore },
                inertiaBonus = 0.12f,
                activity = huntFsm
            };

            var rootUtil = new UtilitySelectorNodeModel { RawNodeId = "hunter_utility_root" };
            rootUtil.Options.Add(restOpt);
            rootUtil.Options.Add(huntOpt);

            bp.RootNode = rootUtil;

            if (isNew)
            {
                AssetDatabase.CreateAsset(bp, assetPath);
            }
            else
            {
                EditorUtility.SetDirty(bp);
            }

            EditorUtility.SetDirty(keyLib);
            AssetDatabase.SaveAssets();
            Selection.activeObject = bp;
            AliveBlueprintGraphWindow.OpenAsset(bp);
            Debug.Log($"[Alive] Created zero-string KeyLibrary ({libPath}) & Sample Blueprint ({assetPath})!");
        }

        [MenuItem("Tools/Alive/Samples/Blueprints/GOAP Blueprint", false, 121)]
        public static void CreateSampleGoapBlueprint()
        {
            const string libPath = "Assets/SampleKeyLibrary.asset";
            const string assetPath = "Assets/SampleGoapBlueprint.asset";

            var keyLib = AssetDatabase.LoadAssetAtPath<AliveKeyLibraryAsset>(libPath);
            if (keyLib == null)
            {
                keyLib = ScriptableObject.CreateInstance<AliveKeyLibraryAsset>();
                keyLib.DomainName = "HunterSample";
                AssetDatabase.CreateAsset(keyLib, libPath);
            }

            AliveKeyEntry FindOrAdd(string name, string keyTypeId, string group)
            {
                for (int i = 0; i < keyLib.Entries.Count; i++)
                {
                    if (keyLib.Entries[i].DisplayName == name && keyLib.Entries[i].KeyTypeId == keyTypeId)
                    {
                        return keyLib.Entries[i];
                    }
                }

                return keyLib.AddEntry(name, keyTypeId, group);
            }

            // World Atoms + Bool Facts (zero strings!)
            var factHasToolkit = FindOrAdd("Has Toolkit", BoolFactRef.TypeId, "Engineer");
            var factHasBattery = FindOrAdd("Has Battery", BoolFactRef.TypeId, "Engineer");
            var factBeaconRepaired = FindOrAdd("Beacon Repaired", BoolFactRef.TypeId, "Engineer");
            var factBeaconOnline = FindOrAdd("Beacon Online", BoolFactRef.TypeId, "Engineer");

            var atomHasToolkit = FindOrAdd("Has Toolkit", WorldAtomRef.TypeId, "GOAP");
            var atomHasBattery = FindOrAdd("Has Battery", WorldAtomRef.TypeId, "GOAP");
            var atomBeaconRepaired = FindOrAdd("Beacon Repaired", WorldAtomRef.TypeId, "GOAP");
            var atomBeaconOnline = FindOrAdd("Beacon Online", WorldAtomRef.TypeId, "GOAP");

            GoapAtomValueEntryModel Atom(AliveKeyEntry entry, bool val = true)
            {
                var m = new GoapAtomValueEntryModel { value = val };
                m.atom.SetLibraryEntry(keyLib, entry);
                return m;
            }

            GoapSensorEntryModel Sensor(AliveKeyEntry fact, AliveKeyEntry atom)
            {
                var cond = new BoolFactConditionModel { expectedValue = true };
                cond.fact.SetLibraryEntry(keyLib, fact);
                var s = new GoapSensorEntryModel { condition = cond };
                s.atom.SetLibraryEntry(keyLib, atom);
                return s;
            }

            var goap = new GoapNodeModel
            {
                RawNodeId = "engineer_beacon_goap",
                planningMode = Alive.GOAP.GoapPlanningMode.TimeSliced,
                maxNodesPerTick = 16,
                continuousExecution = true
            };

            goap.sensors.Add(Sensor(factHasToolkit, atomHasToolkit));
            goap.sensors.Add(Sensor(factHasBattery, atomHasBattery));
            goap.sensors.Add(Sensor(factBeaconRepaired, atomBeaconRepaired));
            goap.sensors.Add(Sensor(factBeaconOnline, atomBeaconOnline));

            // Primary Goal: Bring Beacon Online
            var restoreGoal = new GoapGoalEntryModel { goalName = "Restore Signal Beacon", priority = 20f };
            restoreGoal.desiredAtoms.Add(Atom(atomBeaconOnline, true));
            goap.goals.Add(restoreGoal);

            // Secondary Goal: Keep Toolkit Stocked
            var prepGoal = new GoapGoalEntryModel { goalName = "Stock Toolkit", priority = 5f };
            prepGoal.desiredAtoms.Add(Atom(atomHasToolkit, true));
            goap.goals.Add(prepGoal);

            // Action 1: Grab Toolkit (cost 1)
            var grabToolkitAct = new GoapActionEntryModel
            {
                actionName = "Grab Toolkit",
                cost = 1f,
                activity = new SequenceNodeModel
                {
                    RawNodeId = "grab_toolkit_seq",
                    Children =
                    {
                        new DelayNodeModel { RawNodeId = "walk_to_bench" },
                        new SetBoolFactNodeModel { RawNodeId = "take_toolkit", value = true }
                    }
                }
            };
            ((SetBoolFactNodeModel)((SequenceNodeModel)grabToolkitAct.activity).Children[1]).targetFact.SetLibraryEntry(keyLib, factHasToolkit);
            grabToolkitAct.effects.Add(Atom(atomHasToolkit, true));
            goap.actions.Add(grabToolkitAct);

            // Action 2: Pick Up Battery (cost 1.5)
            var pickBatteryAct = new GoapActionEntryModel
            {
                actionName = "Pick Up Battery",
                cost = 1.5f,
                activity = new SequenceNodeModel
                {
                    RawNodeId = "pick_battery_seq",
                    Children =
                    {
                        new DelayNodeModel { RawNodeId = "walk_to_crate" },
                        new SetBoolFactNodeModel { RawNodeId = "take_battery", value = true }
                    }
                }
            };
            ((SetBoolFactNodeModel)((SequenceNodeModel)pickBatteryAct.activity).Children[1]).targetFact.SetLibraryEntry(keyLib, factHasBattery);
            pickBatteryAct.effects.Add(Atom(atomHasBattery, true));
            goap.actions.Add(pickBatteryAct);

            // Action 3: Repair Beacon (requires Toolkit -> sets Repaired, cost 2)
            var repairAct = new GoapActionEntryModel
            {
                actionName = "Repair Beacon",
                cost = 2f,
                activity = new SequenceNodeModel
                {
                    RawNodeId = "repair_beacon_seq",
                    Children =
                    {
                        new DelayNodeModel { RawNodeId = "weld_housing" },
                        new SetBoolFactNodeModel { RawNodeId = "mark_repaired", value = true }
                    }
                }
            };
            ((SetBoolFactNodeModel)((SequenceNodeModel)repairAct.activity).Children[1]).targetFact.SetLibraryEntry(keyLib, factBeaconRepaired);
            repairAct.preconditions.Add(Atom(atomHasToolkit, true));
            repairAct.effects.Add(Atom(atomBeaconRepaired, true));
            goap.actions.Add(repairAct);

            // Action 4: Charge & Boot Beacon (requires Repaired + Battery -> sets Online, cost 1)
            var bootAct = new GoapActionEntryModel
            {
                actionName = "Charge & Boot Beacon",
                cost = 1f,
                activity = new SequenceNodeModel
                {
                    RawNodeId = "boot_beacon_seq",
                    Children =
                    {
                        new DelayNodeModel { RawNodeId = "insert_cell" },
                        new SetBoolFactNodeModel { RawNodeId = "mark_online", value = true }
                    }
                }
            };
            ((SetBoolFactNodeModel)((SequenceNodeModel)bootAct.activity).Children[1]).targetFact.SetLibraryEntry(keyLib, factBeaconOnline);
            bootAct.preconditions.Add(Atom(atomBeaconRepaired, true));
            bootAct.preconditions.Add(Atom(atomHasBattery, true));
            bootAct.effects.Add(Atom(atomBeaconOnline, true));
            goap.actions.Add(bootAct);

            // Action 5: Expensive Jury-Rig (requires Battery only -> sets Online, cost 8 — chosen only if Toolkit unavailable or cheaper route blocked)
            var juryRigAct = new GoapActionEntryModel
            {
                actionName = "Jury-Rig Override (Expensive)",
                cost = 8f,
                activity = new DelayNodeModel { RawNodeId = "jury_rig_beacon" }
            };
            juryRigAct.preconditions.Add(Atom(atomHasBattery, true));
            juryRigAct.effects.Add(Atom(atomBeaconOnline, true));
            goap.actions.Add(juryRigAct);

            var bp = AssetDatabase.LoadAssetAtPath<AliveBlueprintAsset>(assetPath);
            bool isNew = bp == null;
            if (bp == null) bp = ScriptableObject.CreateInstance<AliveBlueprintAsset>();
            bp.RootNode = goap;

            if (isNew) AssetDatabase.CreateAsset(bp, assetPath);
            else EditorUtility.SetDirty(bp);

            EditorUtility.SetDirty(keyLib);
            AssetDatabase.SaveAssets();
            Selection.activeObject = bp;
            AliveBlueprintGraphWindow.OpenAsset(bp);
            Debug.Log($"[Alive] Created Sample GOAP Blueprint ({assetPath}) — try toggling world atoms in the Live A* Plan Simulator!");
        }
    }

    /// <summary>
    /// Applies What-If Live Scrubber weight and inertia overrides directly back to UtilitySelectorNodeModel.
    /// Auto-discovered via TypeCache by AliveGraphContributionRegistry.
    /// </summary>
    public sealed class UtilityWhatIfParameterApplier : IAliveWhatIfParameterApplier
    {
        public bool CanApply(ActivityNodeModel model) => model is UtilitySelectorNodeModel;

        public bool TryApplyParameters(
            ActivityNodeModel model,
            IReadOnlyDictionary<string, float> parameterOverrides,
            out string summary)
        {
            summary = string.Empty;
            if (!(model is UtilitySelectorNodeModel util)) return false;

            int updated = 0;
            for (int i = 0; i < util.Options.Count; i++)
            {
                var opt = util.Options[i];
                if (parameterOverrides.TryGetValue("weight:" + opt.optionId, out float newWeight))
                {
                    opt.weight = newWeight;
                    updated++;
                }

                if (parameterOverrides.TryGetValue("inertia:" + opt.optionId, out float newInertia))
                {
                    opt.inertiaBonus = newInertia;
                    updated++;
                }
            }

            if (updated == 0) return false;
            summary = $"Updated {updated} Utility parameter(s) on '{util.NodeId}'.";
            return true;
        }
    }
}
