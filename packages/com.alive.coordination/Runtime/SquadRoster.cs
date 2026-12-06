#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;

namespace Alive.Coordination
{
    /// <summary>
    /// Standard optional Facts & Signals for open squad role assignment.
    /// Games can also define any additional squad facts in the shared GroupKnowledgeScope.
    /// </summary>
    public static class CoordinationFacts
    {
        public static readonly FactKey<RoleKey> AssignedRole = new FactKey<RoleKey>("coordination.assigned_role");
        public static readonly SignalKey<RoleKey> RoleAssignedSignal = new SignalKey<RoleKey>("coordination.signal.role_assigned");
    }

    public sealed class SquadMemberHandle
    {
        public AgentId AgentId { get; }
        public IKnowledgeScope AgentKnowledge { get; }
        public ISignalBus AgentSignals { get; }
        public RoleKey CurrentRole { get; internal set; }

        public SquadMemberHandle(AgentId agentId, IKnowledgeScope agentKnowledge, ISignalBus agentSignals)
        {
            AgentId = agentId;
            AgentKnowledge = agentKnowledge ?? throw new ArgumentNullException(nameof(agentKnowledge));
            AgentSignals = agentSignals ?? throw new ArgumentNullException(nameof(agentSignals));
        }
    }

    /// <summary>
    /// Capability given to a virtual Squad / AI Director AgentRuntime to inspect members,
    /// assign open RoleKeys, and broadcast typed orders via Signals.
    /// </summary>
    public interface ISquadRoster
    {
        string SquadId { get; }
        IReadOnlyList<SquadMemberHandle> Members { get; }
        void AddMember(AgentRuntime member);
        void AddMember(SquadMemberHandle handle);
        bool RemoveMember(AgentId agentId);
        bool TryGetMember(AgentId agentId, out SquadMemberHandle member);
        bool AssignRole(AgentId agentId, RoleKey role);
        int CountWithRole(RoleKey role);
        void BroadcastSignal<T>(SignalKey<T> key, in T payload, RoleKey? onlyRole = null);
    }

    public sealed class SquadRoster : ISquadRoster
    {
        private readonly List<SquadMemberHandle> _members = new List<SquadMemberHandle>(8);
        private readonly Dictionary<AgentId, SquadMemberHandle> _byId = new Dictionary<AgentId, SquadMemberHandle>(8);

        public string SquadId { get; }
        public IReadOnlyList<SquadMemberHandle> Members => _members;

        public SquadRoster(string squadId)
        {
            SquadId = string.IsNullOrWhiteSpace(squadId) ? "squad" : squadId;
        }

        public void AddMember(AgentRuntime member)
        {
            if (member == null) throw new ArgumentNullException(nameof(member));
            AddMember(new SquadMemberHandle(member.Id, member.Knowledge, member.Signals));
        }

        public void AddMember(SquadMemberHandle handle)
        {
            if (handle == null) throw new ArgumentNullException(nameof(handle));
            if (_byId.ContainsKey(handle.AgentId)) return;

            _members.Add(handle);
            _byId.Add(handle.AgentId, handle);
        }

        public bool RemoveMember(AgentId agentId)
        {
            if (!_byId.TryGetValue(agentId, out var handle))
            {
                return false;
            }

            _byId.Remove(agentId);
            _members.Remove(handle);
            return true;
        }

        public bool TryGetMember(AgentId agentId, out SquadMemberHandle member)
            => _byId.TryGetValue(agentId, out member!);

        public bool AssignRole(AgentId agentId, RoleKey role)
        {
            if (!_byId.TryGetValue(agentId, out var member))
            {
                return false;
            }

            member.CurrentRole = role;
            member.AgentKnowledge.BindWrite(CoordinationFacts.AssignedRole).Set(in role);
            member.AgentSignals.Publish(CoordinationFacts.RoleAssignedSignal, in role);
            return true;
        }

        public int CountWithRole(RoleKey role)
        {
            int count = 0;
            for (int i = 0; i < _members.Count; i++)
            {
                if (_members[i].CurrentRole == role)
                {
                    count++;
                }
            }

            return count;
        }

        public void BroadcastSignal<T>(SignalKey<T> key, in T payload, RoleKey? onlyRole = null)
        {
            for (int i = 0; i < _members.Count; i++)
            {
                var m = _members[i];
                if (onlyRole.HasValue && m.CurrentRole != onlyRole.Value)
                {
                    continue;
                }

                m.AgentSignals.Publish(key, in payload);
            }
        }
    }

    public sealed class CoordinationModule : IAliveModule
    {
        public string ModuleId => "com.alive.coordination";

        public void Register(IAliveCatalogBuilder builder)
        {
            builder.RegisterType<AcquireTokenScopeDefinition>("alive.coordination.acquire_token", "Acquire Token Scope");
        }
    }
}
