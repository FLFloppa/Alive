#nullable enable
using System;
using Alive.Coordination;
using Alive.Core;
using Alive.Intents;
using Alive.LLM;
using Alive.Perception;
using Alive.SmartObjects;
using Alive.Unity;
using Alive.Unity.Editor;
using Alive.Unity.Navigation;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;

namespace Alive.Unity.Authoring.Editor
{
    // --- One-Click Auto-Fixers (auto-discovered via TypeCache by AliveAgentHostEditor) ---

    public sealed class NavMeshTransformAutoFixer : IAliveCapabilityAutoFixer
    {
        public Type CapabilityType => typeof(IUnityTransformCapability);
        public string FriendlyTitle => "Missing 3D NavMesh Body";
        public string GuidanceMessage => "This Blueprint reads Transform position/vision or submits movement. Add AliveNavMeshBodyComponent (with NavMeshAgent).";
        public string FixButtonLabel => "Fix Automatically: Add AliveNavMeshBodyComponent";

        public void ApplyFix(AliveAgentHost host)
        {
            if (host.GetComponent<NavMeshAgent>() == null) Undo.AddComponent<NavMeshAgent>(host.gameObject);
            if (host.GetComponent<AliveNavMeshBodyComponent>() == null) Undo.AddComponent<AliveNavMeshBodyComponent>(host.gameObject);
        }
    }

    public sealed class PathfinderCapabilityAutoFixer : IAliveCapabilityAutoFixer
    {
        public Type CapabilityType => typeof(IPathfinderCapability);
        public string FriendlyTitle => "Missing Pathfinder Capability";
        public string GuidanceMessage => "Path calculation nodes require IPathfinderCapability. Add AlivePathSteeringBodyComponent (no NavMeshAgent needed) or AliveNavMeshBodyComponent.";
        public string FixButtonLabel => "Fix Automatically: Add AlivePathSteeringBodyComponent";

        public void ApplyFix(AliveAgentHost host)
        {
            if (host.GetComponent<AlivePathSteeringBodyComponent>() == null && host.GetComponent<AliveNavMeshBodyComponent>() == null)
            {
                Undo.AddComponent<AlivePathSteeringBodyComponent>(host.gameObject);
            }
        }
    }

    public sealed class IntentBusAutoFixer : IAliveCapabilityAutoFixer
    {
        public Type CapabilityType => typeof(IIntentSubmissionBus);
        public string FriendlyTitle => "Missing Locomotion / Look Intent Arbitrator";
        public string GuidanceMessage => "Movement or Look nodes require an IntentArbitrator. AliveNavMeshBodyComponent wires Locomotion & Look automatically.";
        public string FixButtonLabel => "Fix Automatically: Add AliveNavMeshBodyComponent";

        public void ApplyFix(AliveAgentHost host)
        {
            if (host.GetComponent<NavMeshAgent>() == null) Undo.AddComponent<NavMeshAgent>(host.gameObject);
            if (host.GetComponent<AliveNavMeshBodyComponent>() == null) Undo.AddComponent<AliveNavMeshBodyComponent>(host.gameObject);
        }
    }

    public sealed class AnimatorCapabilityAutoFixer : IAliveCapabilityAutoFixer
    {
        public Type CapabilityType => typeof(IAliveAnimatorCapability);
        public string FriendlyTitle => "Missing Animator Bridge";
        public string GuidanceMessage => "PlayAnimatorTrigger nodes require an Animator and AliveActorEffectsComponent on this agent.";
        public string FixButtonLabel => "Fix Automatically: Add Animator & AliveActorEffectsComponent";

        public void ApplyFix(AliveAgentHost host)
        {
            if (host.GetComponentInChildren<Animator>() == null) Undo.AddComponent<Animator>(host.gameObject);
            if (host.GetComponent<AliveActorEffectsComponent>() == null) Undo.AddComponent<AliveActorEffectsComponent>(host.gameObject);
        }
    }

    public sealed class AudioCapabilityAutoFixer : IAliveCapabilityAutoFixer
    {
        public Type CapabilityType => typeof(IAliveAudioCapability);
        public string FriendlyTitle => "Missing AudioSource Bridge";
        public string GuidanceMessage => "PlayAudioClip nodes require an AudioSource and AliveActorEffectsComponent on this agent.";
        public string FixButtonLabel => "Fix Automatically: Add AudioSource & AliveActorEffectsComponent";

        public void ApplyFix(AliveAgentHost host)
        {
            if (host.GetComponent<AudioSource>() == null) Undo.AddComponent<AudioSource>(host.gameObject);
            if (host.GetComponent<AliveActorEffectsComponent>() == null) Undo.AddComponent<AliveActorEffectsComponent>(host.gameObject);
        }
    }

    public sealed class SmartObjectRegistryAutoFixer : IAliveCapabilityAutoFixer
    {
        public Type CapabilityType => typeof(ISmartObjectRegistry);
        public string FriendlyTitle => "Missing Smart Object Registry Link";
        public string GuidanceMessage => "UseSmartObject nodes need an AliveSmartObjectWorld in the scene and AliveSmartObjectUserComponent on this agent.";
        public string FixButtonLabel => "Fix Automatically: Setup Smart Object Link & World";

        public void ApplyFix(AliveAgentHost host)
        {
            if (UnityEngine.Object.FindAnyObjectByType<AliveSmartObjectWorldComponent>() == null)
            {
                var worldGo = new GameObject("AliveSmartObjectWorld");
                Undo.RegisterCreatedObjectUndo(worldGo, "Create AliveSmartObjectWorld");
                worldGo.AddComponent<AliveSmartObjectWorldComponent>();
            }

            if (host.GetComponent<AliveSmartObjectUserComponent>() == null)
            {
                Undo.AddComponent<AliveSmartObjectUserComponent>(host.gameObject);
            }
        }
    }

    public sealed class TokenPoolAutoFixer : IAliveCapabilityAutoFixer
    {
        public Type CapabilityType => typeof(ITokenPoolSet);
        public string FriendlyTitle => "Missing Squad Token Pool Link";
        public string GuidanceMessage => "AcquireToken nodes need an AliveSquadHost in the scene and AliveSquadMemberComponent on this agent.";
        public string FixButtonLabel => "Fix Automatically: Setup Squad Link & Squad Host";

        public void ApplyFix(AliveAgentHost host)
        {
            var squad = UnityEngine.Object.FindAnyObjectByType<AliveSquadHostComponent>();
            if (squad == null)
            {
                var squadGo = new GameObject("AliveSquadHost");
                Undo.RegisterCreatedObjectUndo(squadGo, "Create AliveSquadHost");
                squad = squadGo.AddComponent<AliveSquadHostComponent>();
            }

            var member = host.GetComponent<AliveSquadMemberComponent>();
            if (member == null)
            {
                member = Undo.AddComponent<AliveSquadMemberComponent>(host.gameObject);
            }

            member.SquadHost = squad;
            EditorUtility.SetDirty(member);
        }
    }

    public sealed class LlmClientAutoFixer : IAliveCapabilityAutoFixer
    {
        public Type CapabilityType => typeof(ILlmClient);
        public string FriendlyTitle => "Missing LLM Client Capability";
        public string GuidanceMessage => "LlmCognitionNodeModel requires an ILlmClient (OpenAI, Ollama, llama.cpp, OpenRouter, or custom).";
        public string FixButtonLabel => "Fix Automatically: Add AliveOpenAiClientComponent";

        public void ApplyFix(AliveAgentHost host)
        {
            if (host.GetComponent<AliveOpenAiClientComponent>() == null)
            {
                Undo.AddComponent<AliveOpenAiClientComponent>(host.gameObject);
            }
        }
    }

    public sealed class AcousticBusAutoFixer : IAliveCapabilityAutoFixer
    {
        public Type CapabilityType => typeof(IAliveAcousticBus);
        public string FriendlyTitle => "Missing Acoustic World Bus Link";
        public string GuidanceMessage => "HearingSensorNodeModel listens to IAliveAcousticBus from an AliveAcousticWorldComponent in the scene.";
        public string FixButtonLabel => "Fix Automatically: Setup Acoustic World & Listener";

        public void ApplyFix(AliveAgentHost host)
        {
            if (UnityEngine.Object.FindAnyObjectByType<AliveAcousticWorldComponent>() == null)
            {
                var worldGo = new GameObject("AliveAcousticWorld");
                Undo.RegisterCreatedObjectUndo(worldGo, "Create AliveAcousticWorld");
                worldGo.AddComponent<AliveAcousticWorldComponent>();
            }

            if (host.GetComponent<AliveHearingListenerComponent>() == null)
            {
                Undo.AddComponent<AliveHearingListenerComponent>(host.gameObject);
            }
        }
    }

    // --- One-Click GameObject Creation Menus (Zero-Friction Scene Setup) ---

    public static class AliveSceneCreationMenus
    {
        [MenuItem("GameObject/Alive/AI Agent (NavMesh)", false, 10)]
        public static void CreateNavMeshAgent(MenuCommand cmd)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            go.name = "AliveAgent";
            GameObjectUtility.SetParentAndAlign(go, cmd.context as GameObject);
            go.AddComponent<NavMeshAgent>();
            go.AddComponent<AliveAgentHost>();
            go.AddComponent<AliveNavMeshBodyComponent>();
            go.AddComponent<AliveSmartObjectUserComponent>();
            Undo.RegisterCreatedObjectUndo(go, "Create Alive AI Agent");
            Selection.activeGameObject = go;
        }

        [MenuItem("GameObject/Alive/AI Agent (Custom Steering)", false, 11)]
        public static void CreatePathSteeringAgent(MenuCommand cmd)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            go.name = "AliveSteeringAgent";
            GameObjectUtility.SetParentAndAlign(go, cmd.context as GameObject);
            go.AddComponent<AliveAgentHost>();
            go.AddComponent<AlivePathSteeringBodyComponent>();
            Undo.RegisterCreatedObjectUndo(go, "Create Alive Path Steering Agent");
            Selection.activeGameObject = go;
        }

        [MenuItem("GameObject/Alive/Smart Object", false, 51)]
        public static void CreateSmartObject(MenuCommand cmd)
        {
            if (UnityEngine.Object.FindAnyObjectByType<AliveSmartObjectWorldComponent>() == null)
            {
                var worldGo = new GameObject("AliveSmartObjectWorld");
                Undo.RegisterCreatedObjectUndo(worldGo, "Create AliveSmartObjectWorld");
                worldGo.AddComponent<AliveSmartObjectWorldComponent>();
            }

            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "AliveSmartObject";
            GameObjectUtility.SetParentAndAlign(go, cmd.context as GameObject);
            go.AddComponent<AliveSmartObjectComponent>();
            Undo.RegisterCreatedObjectUndo(go, "Create Alive Smart Object");
            Selection.activeGameObject = go;
        }

        [MenuItem("GameObject/Alive/Squad Director", false, 52)]
        public static void CreateSquadDirector(MenuCommand cmd)
        {
            var go = new GameObject("AliveSquadDirector");
            GameObjectUtility.SetParentAndAlign(go, cmd.context as GameObject);
            go.AddComponent<AliveAgentHost>();
            go.AddComponent<AliveSquadHostComponent>();
            Undo.RegisterCreatedObjectUndo(go, "Create Alive Squad Director");
            Selection.activeGameObject = go;
        }

        [MenuItem("GameObject/Alive/AI Agent (2D Top-Down)", false, 12)]
        public static void Create2DAgent(MenuCommand cmd)
        {
            var go = new GameObject("AliveAgent2D");
            GameObjectUtility.SetParentAndAlign(go, cmd.context as GameObject);
            var body = go.AddComponent<AlivePathSteeringBodyComponent>();
            body.PathfinderProvider = new DirectPathfinderProvider();
            body.MotorProvider = new DirectTransform2DMotorProvider();
            go.AddComponent<AliveAgentHost>();
            Undo.RegisterCreatedObjectUndo(go, "Create Alive 2D Agent");
            Selection.activeGameObject = go;
        }

        [MenuItem("GameObject/Alive/AI Scheduler (LOD)", false, 50)]
        public static void CreateAiScheduler(MenuCommand cmd)
        {
            var go = new GameObject("AliveScheduler");
            GameObjectUtility.SetParentAndAlign(go, cmd.context as GameObject);
            go.AddComponent<AliveSchedulerBehaviour>();
            Undo.RegisterCreatedObjectUndo(go, "Create Alive AI Scheduler");
            Selection.activeGameObject = go;
        }

        [MenuItem("GameObject/Alive/Acoustic World Hub", false, 53)]
        public static void CreateAcousticWorld(MenuCommand cmd)
        {
            var go = new GameObject("AliveAcousticWorld");
            GameObjectUtility.SetParentAndAlign(go, cmd.context as GameObject);
            go.AddComponent<AliveAcousticWorldComponent>();
            Undo.RegisterCreatedObjectUndo(go, "Create Alive Acoustic World");
            Selection.activeGameObject = go;
        }

        [MenuItem("GameObject/Alive/World Save Bridge", false, 54)]
        public static void CreateWorldSaveBridge(MenuCommand cmd)
        {
            var go = new GameObject("AliveWorldSaveBridge");
            GameObjectUtility.SetParentAndAlign(go, cmd.context as GameObject);
            go.AddComponent<AliveWorldSaveBridge>();
            Undo.RegisterCreatedObjectUndo(go, "Create Alive World Save Bridge");
            Selection.activeGameObject = go;
        }

        [MenuItem("GameObject/Alive/Belief Propagation Hub", false, 55)]
        public static void CreateBeliefHub(MenuCommand cmd)
        {
            var go = new GameObject("AliveBeliefHub");
            GameObjectUtility.SetParentAndAlign(go, cmd.context as GameObject);
            go.AddComponent<AliveBeliefHubComponent>();
            Undo.RegisterCreatedObjectUndo(go, "Create Alive Belief Propagation Hub");
            Selection.activeGameObject = go;
        }
    }

    public sealed class BeliefStoreAutoFixer : IAliveCapabilityAutoFixer
    {
        public Type CapabilityType => typeof(BeliefStore);
        public string FriendlyTitle => "Missing Belief Store";
        public string GuidanceMessage => "Belief nodes require AliveBeliefAgentComponent on this agent (and an AliveBeliefHubComponent in the scene for gossip propagation).";
        public string FixButtonLabel => "Fix Automatically: Add AliveBeliefAgentComponent";

        public void ApplyFix(AliveAgentHost host)
        {
            if (host.GetComponent<AliveBeliefAgentComponent>() == null)
            {
                Undo.AddComponent<AliveBeliefAgentComponent>(host.gameObject);
            }
        }
    }

    public sealed class BeliefTraceFormatter : IAliveTraceFormatter
    {
        public bool CanFormat(ITracePayload payload) => payload is BeliefTracePayload;

        public string Format(ITracePayload payload)
        {
            var b = (BeliefTracePayload)payload;
            string tag = b.IsRefuted ? "REFUTE" : (b.Hops > 0 ? $"GOSSIP h{b.Hops}" : b.Source.ToUpperInvariant());
            return $"[{tag}] {b.Summary} (conf {b.Confidence:0.00})";
        }
    }
}
