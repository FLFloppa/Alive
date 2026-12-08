#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;

namespace Alive.Composition
{
    public enum LayerInterruptMode : byte
    {
        /// <summary>Requests Soft Stop on lower-priority layer and waits for its Stopping commit window.</summary>
        SoftStop = 0,

        /// <summary>Immediately ForceAborts lower-priority layer on the same tick (e.g. grenade dive, stun, death).</summary>
        ForceAbort = 1
    }

    public sealed class LayerDefinition
    {
        public IConditionDefinition Condition { get; }
        public IActivityDefinition Activity { get; }
        public LayerInterruptMode InterruptMode { get; }
        public OutcomeTag InterruptTag { get; }

        public LayerDefinition(
            IConditionDefinition condition,
            IActivityDefinition activity,
            LayerInterruptMode interruptMode = LayerInterruptMode.SoftStop,
            OutcomeTag interruptTag = default)
        {
            Condition = condition ?? throw new ArgumentNullException(nameof(condition));
            Activity = activity ?? throw new ArgumentNullException(nameof(activity));
            InterruptMode = interruptMode;
            InterruptTag = interruptTag;
        }
    }

    /// <summary>
    /// Subsumption / priority-ordered layer stack.
    /// On every tick, evaluates layers from highest priority (index 0) to lowest.
    /// Higher layers preempt lower layers via either SoftStop (respecting Stopping) or instant ForceAbort.
    /// </summary>
    public sealed class LayeredStackDefinition : IActivityDefinition
    {
        public NodeId Id { get; }
        private readonly LayerDefinition[] _layers;

        public LayeredStackDefinition(NodeId id, params LayerDefinition[] layers)
        {
            Id = id;
            _layers = layers ?? throw new ArgumentNullException(nameof(layers));
        }

        public IActivityInstance Bind(IBindContext context)
        {
            var bound = new BoundLayer[_layers.Length];
            for (int i = 0; i < _layers.Length; i++)
            {
                var layer = _layers[i];
                bound[i] = new BoundLayer(
                    layer.Condition.Bind(context),
                    context.BindChild(layer.Activity),
                    layer.InterruptMode,
                    layer.InterruptTag);
            }

            return new Instance(context.CurrentPath, bound);
        }

        private readonly struct BoundLayer
        {
            public readonly IConditionInstance Condition;
            public readonly IActivityInstance Activity;
            public readonly LayerInterruptMode InterruptMode;
            public readonly OutcomeTag InterruptTag;

            public BoundLayer(
                IConditionInstance condition,
                IActivityInstance activity,
                LayerInterruptMode interruptMode,
                OutcomeTag interruptTag)
            {
                Condition = condition;
                Activity = activity;
                InterruptMode = interruptMode;
                InterruptTag = interruptTag;
            }
        }

        private sealed class Instance : ActivityInstanceBase, IActivityHierarchy, IDecisionExplainer
        {
            private readonly BoundLayer[] _layers;
            private int _activeIndex = -1;
            private int _pendingIndex = -1;
            private OutcomeTag _pendingStopReason;

            public int ChildCount => _layers.Length;
            public IActivityInstance GetChild(int index) => _layers[index].Activity;

            public Instance(NodePath path, BoundLayer[] layers) : base(path)
            {
                _layers = layers;
            }

            public void ExplainWhyNot(NodePath targetPath, in ExplainContext context, List<WhyNotReason> reasons)
            {
                int targetIdx = -1;
                for (int i = 0; i < _layers.Length; i++)
                {
                    if (_layers[i].Activity.Path.IsAncestorOrEqualOf(targetPath))
                    {
                        targetIdx = i;
                        break;
                    }
                }

                if (targetIdx < 0 || targetIdx == _activeIndex)
                {
                    return;
                }

                var probeTick = new TickContext(context.AgentId, new SimulationTime(context.ElapsedSeconds, 0f, 0), new DeterministicRandom(1), null, null);
                if (!_layers[targetIdx].Condition.Evaluate(in probeTick))
                {
                    string detail = _layers[targetIdx].Condition is IDescribableCondition desc
                        ? desc.DescribeFailure(in context)
                        : $"Layer #{targetIdx + 1} condition evaluated false.";
                    string? factId = _layers[targetIdx].Condition is IDescribableCondition fDesc ? fDesc.RelatedFactId : null;
                    reasons.Add(new WhyNotReason(
                        Path,
                        WhyNotCategory.ConditionFalse,
                        $"Layer '{_layers[targetIdx].Activity.Path.LocalId}' condition is FALSE",
                        detail,
                        relatedFactId: factId));
                }
                else if (_activeIndex >= 0 && _activeIndex < targetIdx)
                {
                    reasons.Add(new WhyNotReason(
                        Path,
                        WhyNotCategory.HigherPrioritySibling,
                        $"Preempted by higher-priority layer '{_layers[_activeIndex].Activity.Path.LocalId}' (#{_activeIndex + 1} vs #{targetIdx + 1})",
                        $"Layer '{_layers[targetIdx].Activity.Path.LocalId}' is eligible, but layer #{_activeIndex + 1} has higher priority in stack '{Path.LocalId}'."));
                }
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                _activeIndex = -1;
                _pendingIndex = -1;
                _pendingStopReason = default;
                return OnTick(in tick);
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                if (Phase == ActivityPhase.Stopping)
                {
                    if (_activeIndex >= 0 && _layers[_activeIndex].Activity.IsActive())
                    {
                        var st = _layers[_activeIndex].Activity.Tick(in tick);
                        if (st.IsActive)
                        {
                            return ActivityStatus.Stopping;
                        }

                        _activeIndex = -1;
                    }

                    return ActivityStatus.Stopped(_pendingStopReason);
                }

                int desiredIndex = FindFirstActiveLayer(in tick);

                // If currently waiting for a SoftStop to finish switching layers:
                if (_activeIndex >= 0 && _activeIndex != desiredIndex)
                {
                    var current = _layers[_activeIndex].Activity;
                    var interruptMode = desiredIndex >= 0
                        ? _layers[desiredIndex].InterruptMode
                        : LayerInterruptMode.SoftStop;
                    var interruptTag = desiredIndex >= 0
                        ? _layers[desiredIndex].InterruptTag
                        : new OutcomeTag("composition.layer_deactivated");

                    if (interruptMode == LayerInterruptMode.ForceAbort)
                    {
                        current.ForceAbort(in tick, interruptTag);
                        _activeIndex = -1;
                        _pendingIndex = -1;
                    }
                    else
                    {
                        _pendingIndex = desiredIndex;
                        ActivityStatus stopStatus = current.Phase == ActivityPhase.Stopping
                            ? current.Tick(in tick)
                            : current.RequestStop(in tick, interruptTag);

                        if (stopStatus.IsActive)
                        {
                            return ActivityStatus.Running;
                        }

                        _activeIndex = -1;
                        _pendingIndex = -1;
                    }
                }

                if (desiredIndex < 0)
                {
                    return ActivityStatus.Running;
                }

                if (_activeIndex != desiredIndex)
                {
                    _activeIndex = desiredIndex;
                    var enterStatus = _layers[_activeIndex].Activity.Enter(in tick);
                    if (enterStatus.IsCompleted)
                    {
                        _activeIndex = -1;
                    }

                    return ActivityStatus.Running;
                }

                var active = _layers[_activeIndex].Activity;
                var tickStatus = active.IsActive()
                    ? active.Tick(in tick)
                    : active.Enter(in tick);

                if (tickStatus.IsCompleted)
                {
                    _activeIndex = -1;
                }

                return ActivityStatus.Running;
            }

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                _pendingStopReason = reason;
                _pendingIndex = -1;

                if (_activeIndex >= 0)
                {
                    var active = _layers[_activeIndex].Activity;
                    if (active.IsActive())
                    {
                        var st = active.RequestStop(in tick, reason);
                        if (st.IsActive)
                        {
                            return ActivityStatus.Stopping;
                        }
                    }

                    _activeIndex = -1;
                }

                return ActivityStatus.Stopped(reason);
            }

            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
            {
                if (_activeIndex >= 0)
                {
                    _layers[_activeIndex].Activity.ForceAbort(in tick, reason);
                    _activeIndex = -1;
                }

                _pendingIndex = -1;
            }

            protected override void OnDispose()
            {
                for (int i = 0; i < _layers.Length; i++)
                {
                    _layers[i].Condition.Dispose();
                    _layers[i].Activity.Dispose();
                }
            }

            private int FindFirstActiveLayer(in TickContext tick)
            {
                for (int i = 0; i < _layers.Length; i++)
                {
                    if (_layers[i].Condition.Evaluate(in tick))
                    {
                        return i;
                    }
                }

                return -1;
            }
        }
    }
}
