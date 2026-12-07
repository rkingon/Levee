using Levee;

namespace Examples.Contracts;

[Operation("notes.post", "member", Summary = "Writes a note and tells the tenant's followers.", Effects = Effects.Write,
    Idempotency = Idempotency.Conflicts)]
public sealed record PostNote(Guid Id, string Tenant, string Text) : IOperation<NoteView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// begin-snippet: job-operation
// Run as a job, at least once: what it does outside the platform is held to a key the vendor answers once.
[Operation("notes.notify_followers", "member", Summary = "Mails a new note to the tenant's followers.", Internal = true,
    Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record NotifyFollowers(Guid NoteId, string Tenant, string SendId) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

[Operation("digests.start_nightly", "system", Summary = "Starts each tenant's nightly digest.", Internal = true, Platform = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record StartNightlyDigests(DateOnly Day) : IOperation<int>;

[Operation("digests.rerun", "member", Summary = "Sends a tenant's digest for a day again, if it didn't go out.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record RerunDigest(string Tenant, DateOnly Day) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("digests.sent", "member", Summary = "Whether a tenant's digest for a day went out.", Internal = true)]
public sealed record DigestSent(string Tenant, DateOnly Day) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// begin-snippet: process-mail
// A keyed vendor action is sent only from an External operation's handler, so the process's mail is one.
[Operation("digests.mail", "member", Summary = "Mails a tenant its digest for a day.", Internal = true,
    Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record MailDigest(string Tenant, string Subject, string Body, string SendId) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet

[Operation("digests.record", "member", Summary = "Records that a tenant's digest for a day went out.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RecordDigest(string Tenant, DateOnly Day, int Notes) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("digests.review_year", "member", Summary = "Mails a tenant a review of its year's notes.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record ReviewYear(string Tenant, int Year) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("digests.record_review_failed", "member", Summary = "Records that a tenant's review of its year didn't go out.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RecordReviewFailed(string Tenant, int Year, JobEnd End, string Code, bool MayHaveReached) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
