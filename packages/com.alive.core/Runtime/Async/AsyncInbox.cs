#nullable enable
using System;
using System.Collections.Concurrent;

namespace Alive.Core
{
    /// <summary>
    /// Unit of work delivered from a background/async operation onto the Agent's simulation thread.
    /// </summary>
    public interface IAsyncDelivery
    {
        void DeliverOnSimulationThread();
    }

    /// <summary>
    /// Thread-safe bridge between async/background operations (LLM, HTTP, background planners)
    /// and the single-threaded deterministic simulation step of an Agent.
    /// </summary>
    public interface IAsyncInbox
    {
        int PendingCount { get; }

        /// <summary>
        /// Safe to call from any thread. Enqueues a delivery and wakes a sleeping Agent.
        /// </summary>
        void Enqueue(IAsyncDelivery delivery);

        /// <summary>
        /// Drains pending deliveries on the simulation thread. Called by AgentRuntime.Step().
        /// </summary>
        int Drain(int maxItems = int.MaxValue);
    }

    /// <summary>
    /// Typed delivery payload avoiding closure allocations when posting async results.
    /// </summary>
    public sealed class AsyncDelivery<TState> : IAsyncDelivery
    {
        private readonly Action<TState> _callback;
        private readonly TState _state;

        public AsyncDelivery(Action<TState> callback, TState state)
        {
            _callback = callback ?? throw new ArgumentNullException(nameof(callback));
            _state = state;
        }

        public void DeliverOnSimulationThread() => _callback(_state);
    }

    public sealed class AsyncInbox : IAsyncInbox
    {
        private readonly ConcurrentQueue<IAsyncDelivery> _queue = new ConcurrentQueue<IAsyncDelivery>();
        private readonly Action? _onWakeNotify;

        public int PendingCount => _queue.Count;

        public AsyncInbox(Action? onWakeNotify = null)
        {
            _onWakeNotify = onWakeNotify;
        }

        public void Enqueue(IAsyncDelivery delivery)
        {
            if (delivery == null)
            {
                throw new ArgumentNullException(nameof(delivery));
            }

            _queue.Enqueue(delivery);
            _onWakeNotify?.Invoke();
        }

        public int Drain(int maxItems = int.MaxValue)
        {
            int processed = 0;
            while (processed < maxItems && _queue.TryDequeue(out var delivery))
            {
                delivery.DeliverOnSimulationThread();
                processed++;
            }

            return processed;
        }

        /// <summary>
        /// Discards all pending async deliveries without executing them (used during zero-GC pool reuse).
        /// </summary>
        public int DiscardPending()
        {
            int discarded = 0;
            while (_queue.TryDequeue(out _))
            {
                discarded++;
            }

            return discarded;
        }
    }

    public static class AsyncInboxExtensions
    {
        public static void Post<TState>(this IAsyncInbox inbox, Action<TState> callback, TState state)
        {
            if (inbox == null)
            {
                throw new ArgumentNullException(nameof(inbox));
            }

            inbox.Enqueue(new AsyncDelivery<TState>(callback, state));
        }
    }
}
