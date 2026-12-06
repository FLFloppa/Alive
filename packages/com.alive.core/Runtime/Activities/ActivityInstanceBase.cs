#nullable enable
using System;
using System.Threading;
using R3;

namespace Alive.Core
{
    /// <summary>
    /// Pragmatic base class for custom Activity Instances.
    /// Enforces lifecycle phase invariants, provides zero-boilerplate instant Soft Stop by default,
    /// manages lazy CancellationToken lifecycle for async operations, and disposes R3 bind subscriptions.
    /// </summary>
    public abstract class ActivityInstanceBase : IActivityInstance
    {
        private CancellationTokenSource? _executionCts;
        private DisposableBag _bindSubscriptions;
        private bool _disposed;

        public NodePath Path { get; }
        public ActivityPhase Phase { get; private set; } = ActivityPhase.Idle;
        public ActivityOutcome LastOutcome { get; private set; }

        protected ActivityInstanceBase(NodePath path)
        {
            Path = path;
        }

        /// <summary>
        /// Lazy CancellationToken scoped to the current active execution (Enter -> Completed/ForceAbort).
        /// Not allocated if never accessed.
        /// </summary>
        protected CancellationToken ExecutionToken
        {
            get
            {
                if (_executionCts == null || _executionCts.IsCancellationRequested)
                {
                    _executionCts?.Dispose();
                    _executionCts = new CancellationTokenSource();
                }

                return _executionCts.Token;
            }
        }

        /// <summary>
        /// Registers a subscription created during Bind Phase so it is automatically disposed
        /// when this Activity Instance is disposed.
        /// </summary>
        protected void AddBindSubscription(IDisposable subscription)
        {
            if (subscription == null)
            {
                throw new ArgumentNullException(nameof(subscription));
            }

            _bindSubscriptions.Add(subscription);
        }

        public ActivityStatus Enter(in TickContext tick)
        {
            ThrowIfDisposed();
            if (Phase == ActivityPhase.Running || Phase == ActivityPhase.Stopping)
            {
                throw new InvalidOperationException(
                    $"Cannot call Enter() on '{Path}' while in phase '{Phase}'.");
            }

            ResetExecutionTokenIfUsed();
            Phase = ActivityPhase.Running;
            LastOutcome = default;

            var status = OnEnter(in tick);
            return ApplyTransition(status, in tick, callExitOnCompletion: true);
        }

        public ActivityStatus Tick(in TickContext tick)
        {
            ThrowIfDisposed();
            if (Phase != ActivityPhase.Running && Phase != ActivityPhase.Stopping)
            {
                throw new InvalidOperationException(
                    $"Cannot call Tick() on '{Path}' while in phase '{Phase}'.");
            }

            var status = OnTick(in tick);
            return ApplyTransition(status, in tick, callExitOnCompletion: true);
        }

        public ActivityStatus RequestStop(in TickContext tick, OutcomeTag reason = default)
        {
            ThrowIfDisposed();
            if (Phase == ActivityPhase.Idle || Phase == ActivityPhase.Completed)
            {
                return ActivityStatus.Completed(Phase == ActivityPhase.Completed
                    ? LastOutcome
                    : ActivityOutcome.Stopped(reason));
            }

            var status = OnRequestStop(in tick, reason);
            if (status.Phase == ActivityPhase.Running)
            {
                // RequestStop cannot revert to Running; escalate to Stopping.
                status = ActivityStatus.Stopping;
            }

            return ApplyTransition(status, in tick, callExitOnCompletion: true);
        }

        public void ForceAbort(in TickContext tick, OutcomeTag reason = default)
        {
            if (_disposed)
            {
                return;
            }

            if (Phase == ActivityPhase.Idle || Phase == ActivityPhase.Completed)
            {
                return;
            }

            CancelExecutionToken();
            var outcome = ActivityOutcome.Aborted(reason);
            try
            {
                OnForceAbort(in tick, reason);
            }
            finally
            {
                Phase = ActivityPhase.Completed;
                LastOutcome = outcome;
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CancelExecutionToken();
            _executionCts?.Dispose();
            _executionCts = null;
            _bindSubscriptions.Dispose();
            OnDispose();
        }

        protected virtual ActivityStatus OnEnter(in TickContext tick) => ActivityStatus.Running;
        protected abstract ActivityStatus OnTick(in TickContext tick);

        /// <summary>
        /// Default Soft Stop completes immediately with Stopped.
        /// Override to return <see cref="ActivityStatus.Stopping"/> when inside a non-interruptible commit window.
        /// </summary>
        protected virtual ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
            => ActivityStatus.Stopped(reason);

        /// <summary>
        /// Called when an execution finishes via Succeeded, Failed, or Stopped.
        /// </summary>
        protected virtual void OnExit(in TickContext tick, ActivityOutcome outcome) { }

        /// <summary>
        /// Called on hard immediate abort. By default forwards to OnExit(Aborted).
        /// </summary>
        protected virtual void OnForceAbort(in TickContext tick, OutcomeTag reason)
        {
            OnExit(in tick, ActivityOutcome.Aborted(reason));
        }

        protected virtual void OnDispose() { }

        private ActivityStatus ApplyTransition(ActivityStatus status, in TickContext tick, bool callExitOnCompletion)
        {
            if (status.IsCompleted)
            {
                CancelExecutionToken();
                Phase = ActivityPhase.Completed;
                LastOutcome = status.Outcome;
                if (callExitOnCompletion)
                {
                    OnExit(in tick, status.Outcome);
                }

                return status;
            }

            Phase = status.Phase;
            return status;
        }

        private void ResetExecutionTokenIfUsed()
        {
            if (_executionCts != null && _executionCts.IsCancellationRequested)
            {
                _executionCts.Dispose();
                _executionCts = null;
            }
        }

        private void CancelExecutionToken()
        {
            if (_executionCts != null && !_executionCts.IsCancellationRequested)
            {
                _executionCts.Cancel();
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(GetType().Name, $"Activity '{Path}' has been disposed.");
            }
        }
    }
}
