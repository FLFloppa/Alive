#nullable enable
using System;
using Alive.Core;

namespace Alive.Composition
{
    /// <summary>
    /// Lightweight code-first inline action for rapid prototyping, glue steps, and tests.
    /// </summary>
    public sealed class InlineActionDefinition : IActivityDefinition
    {
        public NodeId Id { get; }
        private readonly Func<TickContext, ActivityStatus> _onEnter;
        private readonly Func<TickContext, ActivityStatus>? _onTick;

        public InlineActionDefinition(
            NodeId id,
            Func<TickContext, ActivityStatus> onEnter,
            Func<TickContext, ActivityStatus>? onTick = null)
        {
            Id = id;
            _onEnter = onEnter ?? throw new ArgumentNullException(nameof(onEnter));
            _onTick = onTick;
        }

        public IActivityInstance Bind(IBindContext context)
            => new Instance(context.CurrentPath, _onEnter, _onTick);

        private sealed class Instance : ActivityInstanceBase
        {
            private readonly Func<TickContext, ActivityStatus> _onEnter;
            private readonly Func<TickContext, ActivityStatus>? _onTick;

            public Instance(
                NodePath path,
                Func<TickContext, ActivityStatus> onEnter,
                Func<TickContext, ActivityStatus>? onTick)
                : base(path)
            {
                _onEnter = onEnter;
                _onTick = onTick;
            }

            protected override ActivityStatus OnEnter(in TickContext tick) => _onEnter(tick);
            protected override ActivityStatus OnTick(in TickContext tick)
                => _onTick != null ? _onTick(tick) : ActivityStatus.Succeeded();
        }
    }

    /// <summary>
    /// Fluent Code-First composition entrypoint.
    /// </summary>
    public static class AliveCompose
    {
        public static SequenceDefinition Sequence(NodeId id, params IActivityDefinition[] children)
            => new SequenceDefinition(id, SequenceFailurePolicy.StopOnFailure, children);

        public static SequenceDefinition Sequence(
            NodeId id,
            SequenceFailurePolicy failurePolicy,
            params IActivityDefinition[] children)
            => new SequenceDefinition(id, failurePolicy, children);

        public static ParallelDefinition Parallel(
            NodeId id,
            ParallelCompletionPolicy policy,
            params IActivityDefinition[] children)
            => new ParallelDefinition(id, policy, children);

        public static LayeredStackDefinition LayeredStack(NodeId id, params LayerDefinition[] layers)
            => new LayeredStackDefinition(id, layers);

        public static LayerDefinition Layer(
            IConditionDefinition condition,
            IActivityDefinition activity,
            LayerInterruptMode interruptMode = LayerInterruptMode.SoftStop,
            OutcomeTag interruptTag = default)
            => new LayerDefinition(condition, activity, interruptMode, interruptTag);

        public static LayerDefinition DefaultLayer(IActivityDefinition activity)
            => new LayerDefinition(Conditions.Always(), activity, LayerInterruptMode.SoftStop);

        public static RepeatDefinition RepeatForever(
            NodeId id,
            IActivityDefinition child,
            bool stopOnChildFailure = false)
            => new RepeatDefinition(id, child, maxRepeats: -1, whileCondition: null, stopOnChildFailure);

        public static RepeatDefinition Repeat(
            NodeId id,
            int count,
            IActivityDefinition child,
            bool stopOnChildFailure = true)
            => new RepeatDefinition(id, child, maxRepeats: count, whileCondition: null, stopOnChildFailure);

        public static RepeatDefinition LoopWhile(
            NodeId id,
            IConditionDefinition condition,
            IActivityDefinition child,
            bool stopOnChildFailure = false)
            => new RepeatDefinition(id, child, maxRepeats: -1, whileCondition: condition, stopOnChildFailure);

        public static GuardDefinition Guard(
            NodeId id,
            IConditionDefinition condition,
            IActivityDefinition child,
            LayerInterruptMode interruptMode = LayerInterruptMode.SoftStop)
            => new GuardDefinition(id, condition, child, interruptMode);

        public static DelayDefinition Delay(NodeId id, double seconds)
            => new DelayDefinition(id, seconds);

        public static CooldownDefinition Cooldown(NodeId id, double seconds, IActivityDefinition child)
            => new CooldownDefinition(id, seconds, child);

        public static TimeoutDefinition Timeout(
            NodeId id,
            double seconds,
            IActivityDefinition child,
            LayerInterruptMode interruptMode = LayerInterruptMode.SoftStop)
            => new TimeoutDefinition(id, seconds, child, interruptMode);

        public static InlineActionDefinition Action(NodeId id, Action action)
            => new InlineActionDefinition(id, _ =>
            {
                action();
                return ActivityStatus.Succeeded();
            });

        public static InlineActionDefinition Action(
            NodeId id,
            Func<TickContext, ActivityStatus> onEnter,
            Func<TickContext, ActivityStatus>? onTick = null)
            => new InlineActionDefinition(id, onEnter, onTick);
    }

    /// <summary>
    /// Equal module registration for Alive.Composition types in an explicit ITypeCatalog.
    /// </summary>
    public sealed class CompositionModule : IAliveModule
    {
        public string ModuleId => "com.alive.composition";

        public void Register(IAliveCatalogBuilder builder)
        {
            builder
                .RegisterType<SequenceDefinition>("alive.composition.sequence", "Sequence")
                .RegisterType<ParallelDefinition>("alive.composition.parallel", "Parallel")
                .RegisterType<LayeredStackDefinition>("alive.composition.layered_stack", "Layered Stack")
                .RegisterType<RepeatDefinition>("alive.composition.repeat", "Repeat")
                .RegisterType<GuardDefinition>("alive.composition.guard", "Guard")
                .RegisterType<DelayDefinition>("alive.composition.delay", "Delay")
                .RegisterType<CooldownDefinition>("alive.composition.cooldown", "Cooldown")
                .RegisterType<TimeoutDefinition>("alive.composition.timeout", "Timeout")
                .RegisterType<InlineActionDefinition>("alive.composition.inline_action", "Inline Action");
        }
    }
}
