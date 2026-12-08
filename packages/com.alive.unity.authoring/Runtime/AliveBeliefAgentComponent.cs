#nullable enable
using Alive.Core;
using Alive.Perception;
using UnityEngine;

namespace Alive.Unity.Authoring
{
    /// <summary>
    /// Per-agent subjective belief store component. Registers with the scene's <see cref="AliveBeliefHubComponent"/>,
    /// decays confidence over time, and contributes <see cref="BeliefStore"/> and <see cref="BeliefPropagationHub"/>.
    /// </summary>
    public sealed class AliveBeliefAgentComponent : MonoBehaviour, IAliveCapabilityContributor
    {
        public AliveBeliefHubComponent? beliefHub = null;
        public string faction = "guards";
        [Min(0f)] public float decayPerSecond = 0.035f;
        [Min(1f)] public float maxBeliefAgeSeconds = 25f;
        [Range(0f, 1f)] public float hopDecayPenalty = 0.25f;

        private BeliefStore? _store;
        private AliveBeliefHubComponent? _registeredHub;
        private AgentId _registeredAgentId;

        public BeliefStore Store => _store ??= CreateStore();

        private BeliefStore CreateStore()
        {
            var host = GetComponent<AliveAgentHost>();
            var id = host != null ? host.DisplayAgentId : new AgentId(name);
            return new BeliefStore(
                id,
                new LinearBeliefDecayPolicy(decayPerSecond, 0.05f, maxBeliefAgeSeconds, hopDecayPenalty));
        }

        private void OnEnable() => EnsureRegistered();

        private void OnDisable()
        {
            if (_registeredHub != null && _registeredAgentId.IsValid)
            {
                _registeredHub.Hub.Unregister(_registeredAgentId);
                _registeredHub = null;
            }
        }

        private void Update()
        {
            if (_store != null)
            {
                _store.AdvanceDecay(Time.timeAsDouble);
            }
        }

        public void EnsureRegistered()
        {
            var hubComp = beliefHub != null ? beliefHub : FindAnyObjectByType<AliveBeliefHubComponent>();
            if (hubComp == null) return;

            var store = Store;
            _registeredAgentId = store.OwnerId;
            _registeredHub = hubComp;
            hubComp.Hub.Register(
                store.OwnerId,
                store,
                () =>
                {
                    var p = transform.position;
                    return (p.x, p.y, p.z);
                },
                faction);
        }

        public void ContributeCapabilities(AgentBuildOptions options)
        {
            EnsureRegistered();
            options.WithCapability<BeliefStore>(Store);
            var hubComp = beliefHub != null ? beliefHub : FindAnyObjectByType<AliveBeliefHubComponent>();
            if (hubComp != null)
            {
                options.WithCapability<BeliefPropagationHub>(hubComp.Hub);
            }
        }
    }
}
