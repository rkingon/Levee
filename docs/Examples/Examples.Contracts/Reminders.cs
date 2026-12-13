using Levee;

namespace Examples.Contracts;

// begin-snippet: operation-metadata-use
[Operation("notes.schedule_reminder", "member", Summary = "Reminds the tenant's followers of a note tomorrow morning.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
[Feature("reminders")]
public sealed record ScheduleReminder(Guid NoteId, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

// begin-snippet: job-discard
// Run as a job until its attempts or its deadline run out; then the tenant is told, once, that its followers weren't.
[Operation("notes.remind_followers", "member", Summary = "Mails the tenant's followers a reminder of a note.", Internal = true,
    Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record RemindFollowers(Guid NoteId, string Tenant, string SendId) : IOperation<Unit>, IScopedOperation,
    IDiscardedAs<RecordReminderFailed>
{
    string IScopedOperation.ScopeKey => Tenant;

    // Made from the input and the end's codes, once: what's recorded is what every delivery sends.
    public RecordReminderFailed Discarded(JobDiscarded discarded) =>
        new(NoteId, Tenant, discarded.End, discarded.ErrorCode, discarded.MayHaveReached);
}

[Operation("notes.record_reminder_failed", "member", Summary = "Records that a note's reminder didn't go out.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RecordReminderFailed(Guid NoteId, string Tenant, JobEnd End, string Code, bool MayHaveReached) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

[Operation("notes.call_off_reminder", "member", Summary = "Calls off a note's reminder, if it hasn't gone out.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record CallOffReminder(Guid NoteId, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
