#nullable enable
using System;
using System.Threading;
using Alive.Core;
using Cysharp.Threading.Tasks;

namespace Alive.Async.UniTask
{
    /// <summary>
    /// Base Activity Instance for zero-allocation async/await Unity work via UniTask.
    /// Automatically ties CancellationToken to ForceAbort/Dispose and lands outcomes strictly
    /// onto the Agent's simulation tick via IAsyncInbox.
    /// </summary>
    public abstract class UniTaskActivityInstance : ActivityInstanceBase
    {
        private readonly IAsyncInbox _inbox;
        private long _generation;
        private bool _hasCompletedOutcome;
        private ActivityOutcome _completedOutcome;

        protected UniTaskActivityInstance(NodePath path, IAsyncInbox inbox) : base(path)
        {
            _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
        }

        protected sealed override ActivityStatus OnEnter(in TickContext tick)
        {
            _hasCompletedOutcome = false;
            _completedOutcome = default;
            long gen = ++_generation;
            var ct = ExecutionToken;

            RunUniTaskAsync(gen, ct).Forget();

            // Handle synchronous completion (already completed UniTask) immediately!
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

        protected abstract Cysharp.Threading.Tasks.UniTask<ActivityOutcome> ExecuteAsync(CancellationToken cancellationToken);

        private async Cysharp.Threading.Tasks.UniTaskVoid RunUniTaskAsync(long generation, CancellationToken ct)
        {
            ActivityOutcome outcome;
            try
            {
                outcome = await ExecuteAsync(ct);
            }
            catch (OperationCanceledException)
            {
                outcome = ActivityOutcome.Aborted(new OutcomeTag("unitask.cancelled"));
            }
            catch (Exception)
            {
                outcome = ActivityOutcome.Failed(new OutcomeTag("unitask.exception"));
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
