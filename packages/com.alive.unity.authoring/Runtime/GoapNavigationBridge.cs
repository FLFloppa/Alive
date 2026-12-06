#nullable enable
using System;
using Alive.Core;
using Alive.GOAP;
using Alive.Navigation;
using UnityEngine;

namespace Alive.Unity.Authoring
{
    /// <summary>
    /// Open bridge connecting Alive.Navigation's ITraversalPreconditionResolver seam to Alive.GOAP's GoapDomainSpec.
    /// Whenever a Smart Traversal Link reports TraversalEstimate.BlockedBy(precondition), this resolver asks GOAP
    /// whether the querying agent can synthesize a multi-step unlock plan (e.g. fetch fuse -> restore power -> call elevator)
    /// and returns the real GOAP total cost plus a mountable unlock IActivityDefinition to A*!
    /// </summary>
    public sealed class GoapTraversalPreconditionResolver : ITraversalPreconditionResolver
    {
        private readonly GoapDomainSpec _domain;
        private readonly Func<ITraversalPrecondition, WorldAtomKey?> _atomMapper;
        private readonly float _costMultiplier;

        public GoapTraversalPreconditionResolver(
            GoapDomainSpec domain,
            Func<ITraversalPrecondition, WorldAtomKey?>? atomMapper = null,
            float costMultiplier = 1f)
        {
            _domain = domain ?? throw new ArgumentNullException(nameof(domain));
            _atomMapper = atomMapper ?? DefaultMapPreconditionToAtom;
            _costMultiplier = costMultiplier <= 0f ? 1f : costMultiplier;
        }

        public PreconditionResolution Resolve(
            ITraversalPrecondition precondition,
            INavigationLink link,
            in NavQueryContext query)
        {
            if (precondition == null)
            {
                return PreconditionResolution.Unresolvable;
            }

            var atom = _atomMapper(precondition);
            if (!atom.HasValue)
            {
                return PreconditionResolution.Unresolvable;
            }

            var time = query.Time;
            if (_domain.TryProbeGoal(
                    query.AgentId,
                    query.Knowledge,
                    query.Capabilities,
                    in time,
                    atom.Value,
                    desiredValue: true,
                    out var probe,
                    goalName: $"unlock.{precondition.PreconditionId}"))
            {
                return new PreconditionResolution(
                    canResolve: true,
                    estimatedCost: probe.TotalCost * _costMultiplier,
                    unlockActivity: probe.SubPlanActivity);
            }

            return PreconditionResolution.Unresolvable;
        }

        private static WorldAtomKey? DefaultMapPreconditionToAtom(ITraversalPrecondition precondition)
            => string.IsNullOrWhiteSpace(precondition.PreconditionId)
                ? (WorldAtomKey?)null
                : new WorldAtomKey(precondition.PreconditionId);
    }

    /// <summary>
    /// Optional Unity component wrapping a GoapTraversalPreconditionResolver so scene agents or
    /// AliveNavigationWorldComponent can delegate blocked link preconditions to a GOAP domain asset.
    /// </summary>
    [AddComponentMenu("Alive/Navigation/GOAP Precondition Resolver")]
    public sealed class AliveGoapPreconditionResolverComponent : MonoBehaviour, ITraversalPreconditionResolver
    {
        [Tooltip("Optional custom cost scale applied to the GOAP unlock plan total cost when weighed against detour routes.")]
        public float costMultiplier = 1f;

        private GoapTraversalPreconditionResolver? _resolver;

        public void Configure(GoapDomainSpec domain, Func<ITraversalPrecondition, WorldAtomKey?>? atomMapper = null)
        {
            _resolver = new GoapTraversalPreconditionResolver(domain, atomMapper, costMultiplier);
        }

        public PreconditionResolution Resolve(
            ITraversalPrecondition precondition,
            INavigationLink link,
            in NavQueryContext query)
            => _resolver != null
                ? _resolver.Resolve(precondition, link, in query)
                : PreconditionResolution.Unresolvable;
    }
}
