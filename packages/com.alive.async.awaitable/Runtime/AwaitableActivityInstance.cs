#nullable enable
using System;
using System.Threading;
using Alive.Core;
using UnityEngine;

namespace Alive.Async.Awaitable
{
    /// <summary>
    /// Native Unity 6 Awaitable Activity base class (drop-in alternative to Alive.Async.UniTask).
    /// Binds ExecutionToken to ForceAbort/Dispose and lands outcomes strictly on the Agent's simulation tick via IAsyncInbox.
    /// </summary>
    public abstract class AwaitableActivityInstance : ActivityInstanceBase
    {
        private readonly IAsyncInbox _inbox;
        private long _generation;
        private bool _hasCompletedOutcome;
        private ActivityOutcome _completedOutcome;

        protected AwaitableActivityInstance(NodePath path, IAsyncInbox inbox) : base(path)
        {
            _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
        }

        protected sealed override ActivityStatus OnEnter(in TickContext tick)
        {
            _hasCompletedOutcome = false;
            _completedOutcome = default;
            long gen = ++_generation;
            var ct = ExecutionToken;

            _ = RunAwaitableAsync(gen, ct);

            if (_hasCompletedOutcome)
            {
                return ActivityStatus.Completed(_completedOutcome);
            }

            tick.RequestWake(WakeHint.UntilSignal);
            return ActivityStatus.Running;
        }

        protected sealed override ActivityStatus OnTick(in TickContext tick)
        {
            if (_hasCompletedOutcome)
            {
                return ActivityStatus.Completed(_completedOutcome);
            }

            tick.RequestWake(WakeHint.UntilSignal);
            return Phase == ActivityPhase.Stopping ? ActivityStatus.Stopping : ActivityStatus.Running;
        }

        protected override void OnExit(in TickContext tick, ActivityOutcome outcome)
        {
            _generation++;
            _hasCompletedOutcome = false;
        }

        protected override void OnDispose()
        {
            _generation++;
        }

        protected abstract UnityEngine.Awaitable<ActivityOutcome> ExecuteAsync(CancellationToken cancellationToken);

        private async UnityEngine.Awaitable RunAwaitableAsync(long generation, CancellationToken ct)
        {
            ActivityOutcome outcome;
            try
            {
                outcome = await ExecuteAsync(ct);
            }
            catch (OperationCanceledException)
            {
                outcome = ActivityOutcome.Aborted(new OutcomeTag("awaitable.cancelled"));
            }
            catch (Exception)
            {
                outcome = ActivityOutcome.Failed(new OutcomeTag("awaitable.exception"));
            }

            _inbox.Post(static state =>
            {
                if (state.self._generation == state.gen)
                {
                    state.self._completedOutcome = state.outcome;
                    state.self._hasCompletedOutcome = true;
                }
            }, (self: this, gen: generation, outcome));
        }
    }
}
