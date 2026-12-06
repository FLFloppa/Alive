#nullable enable
using System;

namespace Alive.Core
{
    /// <summary>
    /// Closed transport lifecycle phase of an Activity Instance.
    /// </summary>
    public enum ActivityPhase : byte
    {
        Idle = 0,
        Running = 1,
        Stopping = 2,
        Completed = 3
    }

    /// <summary>
    /// Closed lifecycle completion kind. Domain-specific failure or exit reasons
    /// belong in the open <see cref="OutcomeTag"/> rather than extending this enum.
    /// </summary>
    public enum CompletionKind : byte
    {
        Succeeded = 0,
        Failed = 1,
        Stopped = 2,
        Aborted = 3
    }

    /// <summary>
    /// Open typed descriptor of a domain-specific completion or failure reason
    /// (e.g. "nav.path_blocked", "combat.out_of_ammo", "llm.timeout").
    /// </summary>
    public readonly struct OutcomeTag : IEquatable<OutcomeTag>
    {
        public static readonly OutcomeTag None = default;

        public string Id { get; }
        public bool IsSet => !string.IsNullOrEmpty(Id);

        public OutcomeTag(string id)
        {
            Id = id ?? string.Empty;
        }

        public bool Equals(OutcomeTag other) => string.Equals(Id, other.Id, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is OutcomeTag other && Equals(other);
        public override int GetHashCode() => Id == null ? 0 : StringComparer.Ordinal.GetHashCode(Id);
        public override string ToString() => Id ?? string.Empty;

        public static bool operator ==(OutcomeTag left, OutcomeTag right) => left.Equals(right);
        public static bool operator !=(OutcomeTag left, OutcomeTag right) => !left.Equals(right);
    }

    /// <summary>
    /// Outcome produced when an Activity Instance reaches <see cref="ActivityPhase.Completed"/>.
    /// </summary>
    public readonly struct ActivityOutcome : IEquatable<ActivityOutcome>
    {
        public CompletionKind Kind { get; }
        public OutcomeTag Tag { get; }

        public bool IsSucceeded => Kind == CompletionKind.Succeeded;
        public bool IsFailed => Kind == CompletionKind.Failed;
        public bool IsStopped => Kind == CompletionKind.Stopped;
        public bool IsAborted => Kind == CompletionKind.Aborted;

        public ActivityOutcome(CompletionKind kind, OutcomeTag tag = default)
        {
            Kind = kind;
            Tag = tag;
        }

        public static ActivityOutcome Succeeded(OutcomeTag tag = default) => new ActivityOutcome(CompletionKind.Succeeded, tag);
        public static ActivityOutcome Failed(OutcomeTag tag = default) => new ActivityOutcome(CompletionKind.Failed, tag);
        public static ActivityOutcome Stopped(OutcomeTag tag = default) => new ActivityOutcome(CompletionKind.Stopped, tag);
        public static ActivityOutcome Aborted(OutcomeTag tag = default) => new ActivityOutcome(CompletionKind.Aborted, tag);

        public bool Equals(ActivityOutcome other) => Kind == other.Kind && Tag.Equals(other.Tag);
        public override bool Equals(object? obj) => obj is ActivityOutcome other && Equals(other);
        public override int GetHashCode() => HashCode.Combine((int)Kind, Tag);
        public override string ToString() => Tag.IsSet ? $"{Kind}({Tag.Id})" : Kind.ToString();

        public static bool operator ==(ActivityOutcome left, ActivityOutcome right) => left.Equals(right);
        public static bool operator !=(ActivityOutcome left, ActivityOutcome right) => !left.Equals(right);
    }

    /// <summary>
    /// Value returned by Activity Instance lifecycle transitions (zero allocations).
    /// </summary>
    public readonly struct ActivityStatus : IEquatable<ActivityStatus>
    {
        public ActivityPhase Phase { get; }
        public ActivityOutcome Outcome { get; }

        public bool IsRunning => Phase == ActivityPhase.Running;
        public bool IsStopping => Phase == ActivityPhase.Stopping;
        public bool IsActive => Phase == ActivityPhase.Running || Phase == ActivityPhase.Stopping;
        public bool IsCompleted => Phase == ActivityPhase.Completed;

        private ActivityStatus(ActivityPhase phase, ActivityOutcome outcome)
        {
            Phase = phase;
            Outcome = outcome;
        }

        public static ActivityStatus Running => new ActivityStatus(ActivityPhase.Running, default);
        public static ActivityStatus Stopping => new ActivityStatus(ActivityPhase.Stopping, default);
        public static ActivityStatus Completed(ActivityOutcome outcome) => new ActivityStatus(ActivityPhase.Completed, outcome);
        public static ActivityStatus Succeeded(OutcomeTag tag = default) => Completed(ActivityOutcome.Succeeded(tag));
        public static ActivityStatus Failed(OutcomeTag tag = default) => Completed(ActivityOutcome.Failed(tag));
        public static ActivityStatus Stopped(OutcomeTag tag = default) => Completed(ActivityOutcome.Stopped(tag));
        public static ActivityStatus Aborted(OutcomeTag tag = default) => Completed(ActivityOutcome.Aborted(tag));

        public bool Equals(ActivityStatus other) => Phase == other.Phase && Outcome.Equals(other.Outcome);
        public override bool Equals(object? obj) => obj is ActivityStatus other && Equals(other);
        public override int GetHashCode() => HashCode.Combine((int)Phase, Outcome);
        public override string ToString() => IsCompleted ? $"Completed:{Outcome}" : Phase.ToString();

        public static bool operator ==(ActivityStatus left, ActivityStatus right) => left.Equals(right);
        public static bool operator !=(ActivityStatus left, ActivityStatus right) => !left.Equals(right);
    }
}
