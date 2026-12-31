using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>A third-party client a member consented to at an organization: every project under it, and its level, held to their membership there.</summary>
[SignedIn(Caller.ParentDelegate)]
public sealed record OrgConnector(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal;

/// <summary>An app's restorer that hands back a client of another consent, held to another organization.</summary>
public sealed record OtherOrgConnector(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal;

/// <summary>Every person by kind, and a client a member consented to at an organization: the database holds both to their memberships.</summary>
[Refuses("access.denied")]
internal sealed class ConnectionAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult((request.Operation.Access, request.Principal) switch
        {
            (_, Person or OrgConnector or OtherOrgConnector) => null,
            (_, JobPrincipal) => null,
            ("sign-in", ParentNamer) => null,
            ("org.create", SystemPrincipal) => null,
            _ => Error.Forbidden("access.denied", "No."),
        });
}

/// <summary>Restores a member's queued work as the member, or as whatever the test hands back.</summary>
internal sealed class ConnectionRestorer : IJobPrincipals
{
    public static Func<JobPrincipal, Principal>? Instead { get; set; }

    public ValueTask<Principal> RestoreAsync(JobPrincipal job, CancellationToken ct) =>
        ValueTask.FromResult(Instead?.Invoke(job) ?? (job.Member ? new Person(job.Subject) : job));
}

/// <summary>Project notes written in the unit of work of a context a started Host serves: the policies alone hold where.</summary>
[Port]
public interface IConnectionNotes
{
    Task AddAsync(Guid id, string project, CancellationToken ct);
}

[Adapter]
internal sealed class EfConnectionNotes(Sample.Adapters.SampleDbContext db) : IConnectionNotes
{
    public Task AddAsync(Guid id, string project, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"insert into project_notes (id, project, text) values ({id}, {project}, 'queued')", ct);
}

[Operation("org_probe.connection_note", "project.write", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddConnectionNote(string Project) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class AddConnectionNoteHandler(IConnectionNotes notes) : IOperationHandler<AddConnectionNote, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddConnectionNote operation, OperationContext context, CancellationToken ct)
    {
        await notes.AddAsync(context.NewId(), operation.Project, ct);
        return Unit.Value;
    }
}

/// <summary>A note added later, by a job the call enqueues in the same project.</summary>
[Operation("org_probe.connection_note_later", "project.write", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddConnectionNoteLater(string Project) : IOperation<long>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class AddConnectionNoteLaterHandler(IJobs jobs) : IOperationHandler<AddConnectionNoteLater, long>
{
    public async Task<Result<long>> HandleAsync(AddConnectionNoteLater operation, OperationContext context, CancellationToken ct)
    {
        var enqueued = await jobs.EnqueueAsync(new AddConnectionNote(operation.Project), null, ct);
        return enqueued.IsSuccess ? enqueued.Value.JobId : enqueued.Error;
    }
}
