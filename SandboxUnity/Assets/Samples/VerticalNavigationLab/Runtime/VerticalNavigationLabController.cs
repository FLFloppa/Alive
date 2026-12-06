#nullable enable
using Alive.Unity;
using Alive.Unity.Authoring;
using Alive.Unity.Navigation;
using UnityEngine;

namespace Alive.Samples.VerticalNavigationLab
{
    /// <summary>
    /// Interactive Play-Mode control HUD for VerticalNavigationLab:
    /// lets you blow up / restore the destructible barrier, delay or cut power to the elevator,
    /// toggle human stealth mode (live KnowledgeScope cost modifier!), cycle agent targets, and toggle Gizmos.
    /// </summary>
    public sealed class VerticalNavigationLabController : MonoBehaviour
    {
        public AliveNavigationWorldComponent? navWorld;
        public AliveElevatorComponent? elevator;
        public AliveDestructibleBarrierComponent? destructibleBarrier;

        public AliveAgentHost? humanAgent;
        public AliveAgentHost? spiderAgent;
        public AliveAgentHost? parkourAgent;
        public AliveAgentHost? droneAgent;

        public Vector3FactRef goalFact = new Vector3FactRef();
        public BoolFactRef stealthFact = new BoolFactRef();
        public FloatFactRef spiderJumpRangeFact = new FloatFactRef();

        public Transform? floor1GoalPoint;
        public Transform? floor2GoalPoint;

        private bool _targetFloor2 = true;
        private bool _stealthEnabled;
        private bool _spiderInjured;

        private void Start()
        {
            ApplyHumanTarget();
        }

        private void OnGUI()
        {
            const float w = 310f;
            GUILayout.BeginArea(new Rect(14f, 14f, w, 430f), "Alive Vertical Navigation Lab", GUI.skin.window);

            GUILayout.Label("Live Multi-Domain 6-DOF & Smart Traversal Demo");
            GUILayout.Space(4f);

            if (navWorld != null && navWorld.IsInitialized)
            {
                GUILayout.Label($"World v{navWorld.World.WorldVersion} | Domains: {navWorld.World.Domains.Count} | Links: {navWorld.World.Links.Count}");
            }

            if (elevator != null)
            {
                string powerStr = elevator.isPowered ? "ON" : "OFF (Breaker needed!)";
                GUILayout.Label($"Elevator: Floor {elevator.CurrentFloorIndex + 1} | Power: {powerStr} | Delay: {elevator.ExtraDelaySeconds:0.#}s");
            }

            if (destructibleBarrier != null)
            {
                GUILayout.Label($"Fragile Wall: {(destructibleBarrier.isIntact ? "INTACT" : "BREACHED (Open passage)")}");
            }

            GUILayout.Space(6f);

            if (GUILayout.Button(_targetFloor2 ? "🎯 Send Human → Floor 1" : "🎯 Send Human → Floor 2"))
            {
                _targetFloor2 = !_targetFloor2;
                ApplyHumanTarget();
            }

            if (destructibleBarrier != null && GUILayout.Button(destructibleBarrier.isIntact ? "💥 Blow Up Fragile Wall (InvalidateBounds)" : "🧱 Restore Fragile Wall"))
            {
                if (destructibleBarrier.isIntact) destructibleBarrier.DestroyBarrier();
                else destructibleBarrier.RestoreBarrier();
            }

            if (elevator != null && GUILayout.Button("⏱ Delay Elevator (+12s → AI prefers Stairs)"))
            {
                elevator.ExtraDelaySeconds = 12f;
                navWorld?.World.InvalidateBounds(new Alive.Navigation.NavBounds(
                    new Alive.Navigation.NavVec3(-1f, -1f, -1f),
                    new Alive.Navigation.NavVec3(1f, 1f, 1f)));
            }

            if (elevator != null && GUILayout.Button("🛗 Summon Elevator Immediately (0s Delay)"))
            {
                elevator.ExtraDelaySeconds = 0f;
                elevator.CallToFloor(_targetFloor2 ? 0 : 1);
            }

            if (elevator != null && GUILayout.Button(elevator.isPowered ? "⚡ Cut Elevator Power (Trigger Precondition)" : "⚡ Restore Elevator Power"))
            {
                elevator.isPowered = !elevator.isPowered;
                navWorld?.InvalidateBounds(new Bounds(elevator.transform.position, Vector3.one * 3f));
            }

            if (humanAgent != null && stealthFact.IsAssigned && GUILayout.Button(_stealthEnabled ? "🔊 Disable Human Stealth (Loud Breach OK)" : "🥷 Enable Human Stealth (Avoid Wall Breach)"))
            {
                _stealthEnabled = !_stealthEnabled;
                if (humanAgent.Runtime != null)
                {
                    humanAgent.Runtime.Knowledge.BindWrite(stealthFact.ToFactKey()).Set(_stealthEnabled);
                }
            }

            if (spiderAgent != null && spiderJumpRangeFact.IsAssigned && GUILayout.Button(_spiderInjured ? "🕷️ Restore Spider Leap Range (7.5m)" : "🕷️ Injure Spider Leg (Leap Range → 2.5m)"))
            {
                _spiderInjured = !_spiderInjured;
                if (spiderAgent.Runtime != null)
                {
                    spiderAgent.Runtime.Knowledge.BindWrite(spiderJumpRangeFact.ToFactKey()).Set(_spiderInjured ? 2.5f : 7.5f);
                }
            }

            if (navWorld != null)
            {
                GUILayout.Space(4f);
                navWorld.drawSurfaceNodes = GUILayout.Toggle(navWorld.drawSurfaceNodes, "Show 6-DOF Surface Normals (Scene View)");
                navWorld.drawOctreeAir = GUILayout.Toggle(navWorld.drawOctreeAir, "Show 3D SVO Air Leaves (Scene View)");
                navWorld.drawTraversalLinks = GUILayout.Toggle(navWorld.drawTraversalLinks, "Show Smart Traversal Links (Scene View)");
            }

            GUILayout.EndArea();
        }

        private void ApplyHumanTarget()
        {
            if (humanAgent == null || !goalFact.IsAssigned) return;
            var targetTf = _targetFloor2 ? floor2GoalPoint : floor1GoalPoint;
            if (targetTf == null) return;

            if (humanAgent.Runtime != null)
            {
                humanAgent.Runtime.Knowledge.BindWrite(goalFact.ToFactKey()).Set(targetTf.position);
            }
        }
    }
}
