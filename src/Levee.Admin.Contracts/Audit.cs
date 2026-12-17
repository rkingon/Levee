[assembly: Levee.AccessWord("levee.audit.read", "Read the audit of every write: who, what, when and the events it tracked, never its input")]

namespace Levee.Admin;

/// <summary>
/// The audit's records of one tenant's scope (<see cref="Scope"/>), one parent's level (<see cref="Parent"/>) or, naming neither,
/// the platform's own, in [<see cref="From"/>, <see cref="To"/>) at most 31 days long, newest first, every holder's: who wrote
/// what and the events it tracked, never its input or result.
/// </summary>
[LeveeModuleOperation("admin")]
[Operation("levee.audit.query", "levee.audit.read", Summary = "The audit of a tenant's, a parent's or the platform's writes in a window: who, what, when and the events each tracked.",
    Platform = true, Holders = Holders.Any)]
public sealed record QueryAudit(DateTimeOffset From, DateTimeOffset To, string? Scope = null, string? Parent = null, string? Operation = null,
    string? Subject = null, string? Before = null, int Take = 50) : IOperation<AdminAuditPage>;

public sealed record AdminAuditPage(IReadOnlyList<AdminAuditRecord> Records, string? Next);

/// <summary>One write as the audit keeps it: who, what, how it came in, and the names of the events it tracked.</summary>
public sealed record AdminAuditRecord(Guid Id, DateTimeOffset At, string? Scope, string? Parent, string? Holder, string Subject, string? SubjectKind,
    string Operation, string? Entry, string? Client, string? CredentialKind, string? TraceId, string? AppVersion, IReadOnlyList<string> Events);
