// fires: LEVEE123
// role: Contracts
using Levee;

namespace Examples.Wrong.Levee123;

// begin-snippet: levee123-wrong
// A client could send the discard itself, and mark a reminder failed that never was.
[Operation("notes.remind_followers", "member", Summary = "Mails the tenant's followers a reminder of a note.", Internal = true,
    Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record RemindFollowers(Guid NoteId, string Tenant, string SendId) : IOperation<Unit>, IScopedOperation, IDiscardedAs<RecordReminderFailed>
{
    string IScopedOperation.ScopeKey => Tenant;

    public RecordReminderFailed Discarded(JobDiscarded discarded) => new(NoteId, Tenant, discarded.ErrorCode);
}

[Operation("notes.record_reminder_failed", "member", Summary = "Records that a note's reminder didn't go out.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record RecordReminderFailed(Guid NoteId, string Tenant, string Code) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet
