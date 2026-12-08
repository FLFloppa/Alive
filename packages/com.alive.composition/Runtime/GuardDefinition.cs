#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;

namespace Alive.Composition
{
    /// <summary>
    /// Guards a child Activity with a condition evaluated on entry and every tick.
    /// If the condition becomes false while active, stops the child via SoftStop or ForceAbort.
    /// </summary>
    public sealed class GuardDefinition : IActivityDefinition
    {
        public static readonly OutcomeTag GuardFailedTag = new OutcomeTag("composition.guard_failed");

        public NodeId Id { get; }
        public LayerInterruptMode InterruptMode { get; }
        private readonly IConditionDefinition _condition;
        private readonly IActivityDefinition _child;

        public GuardDefinition(
            NodeId id,
            IConditionDefinition condition,
            IActivityDefinition child,
            LayerInterruptMode interruptMode = LayerInterruptMode.SoftStop)
        {
            Id = id;
            _condition = condition ?? throw new ArgumentNullException(nameof(condition));
            _child = child ?? throw new ArgumentNullException(nameof(child));
            InterruptMode = interruptMode;
        }

        public IActivityInstance Bind(IBindContext context)
        {
            return new Instance(
                context.CurrentPath,
                _condition.Bind(context),
                context.BindChild(_child),
                InterruptMode);
        }

        private sealed class Instance : ActivityInstanceBase, IActivityHierarchy, IDecisionExplainer
        {
            private readonly IConditionInstance _condition;
            private readonly IActivityInstance _child;
            private readonly LayerInterruptMode _interruptMode;
            private bool _stoppingDueToGuard;
            private OutcomeTag _pendingStopReason;

            public int ChildCount => 1;
            public IActivityInstance GetChild(int index) => _child;

            public Instance(
                NodePath path,
                IConditionInstance condition,
                IActivityInstance child,
                LayerInterruptMode interruptMode)
                : base(path)
            {
                _condition = condition;
                _child = child;
                _interruptMode = interruptMode;
            }

            public void ExplainWhyNot(NodePath targetPath, in ExplainContext context, List<WhyNotReason> reasons)
            {
                var probeTick = new TickContext(context.AgentId, new SimulationTime(context.ElapsedSeconds, 0f, 0), new DeterministicRandom(1), null, null);
                if (!_condition.Evaluate(in probeTick))
                {
                    string detail = _condition is IDescribableCondition desc
                        ? desc.DescribeFailure(in context)
                        : $"Guard condition on '{Path.LocalId}' evaluated false.";
                    string? factId = _condition is IDescribableCondition fDesc ? fDesc.RelatedFactId : null;
                    reasons.Add(new WhyNotReason(
                        Path,
                        WhyNotCategory.ConditionFalse,
                        $"Guard '{Path.LocalId}' condition is FALSE",
                        detail,
                        relatedFactId: factId));
                }
            }

            protected override ActivityStatus OnEnter(in TickContext tick)
            {
                _stoppingDueToGuard = false;
                _pendingStopReason = default;

                if (!_condition.Evaluate(in tick))
                {
                    return ActivityStatus.Failed(GuardFailedTag);
                }

                return _child.Enter(in tick);
            }

            protected override ActivityStatus OnTick(in TickContext tick)
            {
                if (Phase == ActivityPhase.Stopping)
                {
                    if (_child.IsActive())
                    {
                        var st = _child.Tick(in tick);
                        if (st.IsActive)
                        {
                            return ActivityStatus.Stopping;
                        }
                    }

                    return ActivityStatus.Stopped(_pendingStopReason);
                }

                if (_stoppingDueToGuard)
                {
                    var st = _child.Tick(in tick);
                    return st.IsActive ? ActivityStatus.Running : ActivityStatus.Failed(GuardFailedTag);
                }

                if (!_condition.Evaluate(in tick))
                {
                    if (_interruptMode == LayerInterruptMode.ForceAbort)
                    {
                        _child.ForceAbort(in tick, GuardFailedTag);
                        return ActivityStatus.Failed(GuardFailedTag);
                    }

                    var stopStatus = _child.RequestStop(in tick, GuardFailedTag);
                    if (stopStatus.IsActive)
                    {
                        _stoppingDueToGuard = true;
                        return ActivityStatus.Running;
                    }

                    return ActivityStatus.Failed(GuardFailedTag);
                }

                return _child.Tick(in tick);
            }

            protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            {
                _pendingStopReason = reason;
                if (_child.IsActive())
                {
                    var st = _child.RequestStop(in tick, reason);
                    if (st.IsActive)
                    {
                        return ActivityStatus.Stopping;
                    }
                }

                return ActivityStatus.Stopped(reason);
            }

            protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
            {
                _child.ForceAbort(in tick, reason);
            }

            protected override void OnDispose()
            {
                _condition.Dispose();
                _child.Dispose();
            }
        }
    }
}
