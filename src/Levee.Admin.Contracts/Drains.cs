[assembly: Levee.AccessWord("levee.events.read", "See each drain's place and the events it rejected")]
[assembly: Levee.AccessWord("levee.events.write", "Ask a drain to deliver a rejected event again, each call approved by a person")]

namespace Levee.Admin;

/// <summary>Each drain's place in the audit, what it rejected and what it was asked to deliver again.</summary>
[LeveeModuleOperation("events")]
[Operation("levee.events.drains", "levee.events.read", Summary = "Each drain's place, and how many events it rejected.", Platform = true)]
public sealed record ListDrains : IOperation<IReadOnlyList<AdminDrain>>;

/// <summary>The events a drain rejected, newest first: which, never why its receiver refused them nor what they held.</summary>
[LeveeModuleOperation("events")]
[Operation("levee.events.rejected", "levee.events.read", Summary = "The events drains rejected, newest first.", Platform = true)]
public sealed record ListRejectedEvents(string? Drain = null, string? Before = null, int Take = 50) : IOperation<AdminRejectedEventsPage>;

/// <summary>Asks a drain to deliver an event it rejected again, as the owner's replay asks.</summary>
[LeveeModuleOperation("events")]
[Operation("levee.events.replay", "levee.events.write", Summary = "Asks a drain to deliver a rejected event again.", Platform = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Destructive = true)]
public sealed record ReplayRejectedEvent(string Drain, string EventId) : IOperation<EventReplayOutcome>;

/// <summary>A drain's place: the audit record its cursor names, when that's a record, and a batch it has in flight.</summary>
public sealed record AdminDrain(string Drain, AdminDrainPhase Phase, Guid? At, DateTimeOffset? AtRecordedAt, DateTimeOffset? Before, bool InFlight, int Rejected,
    int Asked, bool Declared);

public enum AdminDrainPhase
{
    NotStarted,
    Before,
    Txid,
    Pass,
}

public sealed record AdminRejectedEventsPage(IReadOnlyList<AdminRejectedEvent> Events, string? Next);

/// <summary>An event a drain rejected: which, never why nor what it held.</summary>
public sealed record AdminRejectedEvent(string Drain, string? EventId, string Source, DateTimeOffset RejectedAt, string? Event, string? Kind, string? Operation,
    string? Scope, DateTimeOffset? OccurredAt, bool Asked);

public enum EventReplayOutcome
{
    NotFound,
    Requested,
    Asked,
}
