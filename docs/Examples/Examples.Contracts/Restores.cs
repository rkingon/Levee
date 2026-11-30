using Levee;

namespace Examples.Contracts;

[Operation("notes.restore", "member", Summary = "Restores a tenant's notes from an export, every line or none.", Effects = Effects.Write,
    Idempotency = Idempotency.None, Errors = ["notes.too_long"])]
public sealed record RestoreNotes(string Tenant, string Export, IReadOnlyList<string> Lines) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// begin-snippet: outliving-record-operation
// The record that has to outlive the restore's rollback: the platform's own bookkeeping, sent by no client, run as the
// system, with who tried the restore carried as data.
[Operation("notes.restore_attempted", "system", Summary = "Records that a restore was tried, whether or not it committed.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record RecordRestoreAttempt(Guid Id, string Tenant, string Export, int Lines, string TriedBy) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
// end-snippet
