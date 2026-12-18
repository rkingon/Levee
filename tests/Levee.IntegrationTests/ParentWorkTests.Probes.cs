using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>An organization's webhook, authenticated for one of its vendor connections: held to the organization.</summary>
public sealed record Connection(string Subject, string Organization) : Principal(Subject), IParentScopedPrincipal
{
    string IParentScopedPrincipal.ParentKey => Organization;
}

/// <summary>A context mapping nothing of the app's: the probes write and read by SQL, so the policies alone hold what they reach.</summary>
internal sealed class ParentWorkDb(DbContextOptions<ParentWorkDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddLeveeAudit();
}

/// <summary>The probes' tables, by SQL, through the operation's own context: held by their policies alone.</summary>
[Port]
public interface IParentWorkStore
{
    Task WriteTextAsync(Guid id, string project, string? eventId, string body, CancellationToken ct);

    Task<string?> KeywordProjectAsync(string keyword, CancellationToken ct);

    Task<ProbeSeen> SeenAsync(CancellationToken ct);

    Task<long> TextsAsync(CancellationToken ct);

    Task AddPlanAsync(CancellationToken ct);
}

[Adapter]
internal sealed class EfParentWorkStore(ParentWorkDb db) : IParentWorkStore
{
    public Task WriteTextAsync(Guid id, string project, string? eventId, string body, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"insert into texts (id, project, event_id, body) values ({id}, {project}, {eventId}, {body})", ct);

    public Task<string?> KeywordProjectAsync(string keyword, CancellationToken ct) =>
        db.Database.SqlQuery<string?>($"select project as \"Value\" from org_keywords where word = {keyword}").SingleOrDefaultAsync(ct);

    public async Task<ProbeSeen> SeenAsync(CancellationToken ct) => new(
        await db.Database.SqlQuery<long>($"select count(*) as \"Value\" from org_keywords").SingleAsync(ct),
        await db.Database.SqlQuery<long>($"select count(*) as \"Value\" from plans").SingleAsync(ct),
        await db.Database.SqlQuery<long>($"select count(*) as \"Value\" from texts").SingleAsync(ct),
        await db.Database.SqlQuery<long>($"select count(*) as \"Value\" from levee_billed_send").SingleAsync(ct),
        await db.Database.SqlQuery<long>($"select count(*) as \"Value\" from projects").SingleAsync(ct),
        await db.Database.SqlQuery<string>($"select current_setting('levee.parent') as \"Value\"").SingleAsync(ct));

    public Task<long> TextsAsync(CancellationToken ct) => db.Database.SqlQuery<long>($"select count(*) as \"Value\" from texts").SingleAsync(ct);

    public Task AddPlanAsync(CancellationToken ct) => db.Database.ExecuteSqlAsync($"insert into plans (id, name) values ({Guid.NewGuid()}, 'parent')", ct);
}

/// <summary>What a test does as each probe reaches a point: a move as the policy decides, a wait inside a write.</summary>
[Port]
public interface IParentWorkHooks
{
    Func<Task>? Authorizing { get; }

    Func<Task>? Writing { get; }

    Func<Task>? Reading { get; }
}

[Adapter]
internal sealed class ParentWorkHooks : IParentWorkHooks
{
    public Func<Task>? Authorizing { get; set; }

    public Func<Task>? Writing { get; set; }

    public Func<Task>? Reading { get; set; }
}

[Refuses("access.denied")]
internal sealed class ParentWorkAccess(IParentWorkHooks hooks) : IAccessPolicy
{
    public async ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct)
    {
        if (hooks.Authorizing is { } authorizing)
        {
            await authorizing();
        }
        return (request.Operation.Access, request.Principal) switch
        {
            // The database holds a connection's work to its organization's projects, so the policy grants it by its kind alone.
            ("webhook", Connection) => null,
            // A staff member's own write, and one through a client they connected: what each may queue is Levee's to hold.
            ("webhook", StaffMember or StaffConnection) => null,
            ("system", SystemPrincipal) => null,
            _ => Error.Forbidden("access.denied", "No."),
        };
    }
}

public sealed record ProbeReceived(bool Duplicate);

/// <summary>An inbound text written into the project it's routed to, once per event across the organization.</summary>
[Operation("probe.text_receive", "webhook", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["routing.elsewhere"])]
public sealed record ReceiveProbeText(string Project, string EventId, string Conversation, string Body) : IOperation<ProbeReceived>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class ReceiveProbeTextHandler(IParentWorkStore store, IPartitionClaims claims, IParentWorkHooks hooks) : IOperationHandler<ReceiveProbeText, ProbeReceived>
{
    public async Task<Result<ProbeReceived>> HandleAsync(ReceiveProbeText operation, OperationContext context, CancellationToken ct)
    {
        if (!(await claims.ClaimAsync(ClaimKind.Dedup, $"event:{operation.EventId}", ct)).Acquired)
        {
            return new ProbeReceived(Duplicate: true);
        }
        var route = await claims.ClaimAsync(ClaimKind.Route, $"conversation:{operation.Conversation}", ct);
        if (route.Partition != context.Scope.Partition)
        {
            return Error.Conflict("routing.elsewhere", $"The conversation is {route.Partition}'s.")
                with { Fields = new Dictionary<string, IReadOnlyList<string>> { ["project"] = [route.Partition] } };
        }
        await store.WriteTextAsync(context.NewId(), operation.Project, operation.EventId, operation.Body, ct);
        if (hooks.Writing is { } writing)
        {
            await writing();
        }
        return new ProbeReceived(Duplicate: false);
    }
}

/// <summary>A write of a project's that claims nothing: held to the organization all the same.</summary>
[Operation("probe.project_note", "webhook", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record WriteProbeProjectNote(string Project, string Body) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class WriteProbeProjectNoteHandler(IParentWorkStore store, IParentWorkHooks hooks) : IOperationHandler<WriteProbeProjectNote, Unit>
{
    public async Task<Result<Unit>> HandleAsync(WriteProbeProjectNote operation, OperationContext context, CancellationToken ct)
    {
        await store.WriteTextAsync(context.NewId(), operation.Project, null, operation.Body, ct);
        if (hooks.Writing is { } writing)
        {
            await writing();
        }
        return Unit.Value;
    }
}

public sealed record ProbeTextsRead(long First, long Then);

/// <summary>A project's read, counting its texts twice, a hook between.</summary>
[Operation("probe.project_reads", "webhook")]
public sealed record ReadProbeProjectTexts(string Project) : IOperation<ProbeTextsRead>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class ReadProbeProjectTextsHandler(IParentWorkStore store, IParentWorkHooks hooks) : IOperationHandler<ReadProbeProjectTexts, ProbeTextsRead>
{
    public async Task<Result<ProbeTextsRead>> HandleAsync(ReadProbeProjectTexts operation, OperationContext context, CancellationToken ct)
    {
        var first = await store.TextsAsync(ct);
        if (hooks.Reading is { } reading)
        {
            await reading();
        }
        return new ProbeTextsRead(first, await store.TextsAsync(ct));
    }
}

public sealed record ProbeRoute(string? Project);

/// <summary>The routing read: the conversation's route, else the organization's keyword's project.</summary>
[Operation("probe.text_route", "webhook", Level = ScopeLevel.Parent)]
public sealed record RouteProbeText(string Conversation, string Keyword) : IOperation<ProbeRoute>;

internal sealed class RouteProbeTextHandler(IParentWorkStore store, IPartitionClaims claims) : IOperationHandler<RouteProbeText, ProbeRoute>
{
    public async Task<Result<ProbeRoute>> HandleAsync(RouteProbeText operation, OperationContext context, CancellationToken ct) =>
        new ProbeRoute(await claims.FindAsync($"conversation:{operation.Conversation}", ct)
            ?? await store.KeywordProjectAsync(operation.Keyword, ct));
}

public sealed record ProbeSeen(long Keywords, long Plans, long Texts, long BilledSends, long Projects, string Parent);

[Operation("probe.parent_sees", "webhook", Level = ScopeLevel.Parent)]
public sealed record ProbeParentSees : IOperation<ProbeSeen>;

internal sealed class ProbeParentSeesHandler(IParentWorkStore store) : IOperationHandler<ProbeParentSees, ProbeSeen>
{
    public async Task<Result<ProbeSeen>> HandleAsync(ProbeParentSees operation, OperationContext context, CancellationToken ct) => await store.SeenAsync(ct);
}

/// <summary>What a read at the parent's level tries and is refused, each answered as its refusal's code or message.</summary>
[Operation("probe.parent_tries", "webhook", Level = ScopeLevel.Parent, Errors = ["probe.refused"])]
public sealed record ProbeParentTries(string What) : IOperation<Unit>;

internal sealed class ProbeParentTriesHandler(IParentWorkStore store, IJobs jobs, IChangeSignals signals, MeterApi meter, IPartitionClaims claims)
    : IOperationHandler<ProbeParentTries, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ProbeParentTries operation, OperationContext context, CancellationToken ct)
    {
        try
        {
            switch (operation.What)
            {
                case "write":
                    await store.AddPlanAsync(ct);
                    return Unit.Value;
                case "enqueue":
                    var queued = await jobs.EnqueueAsync(new WriteProbeProjectNote("any", "queued"), null, ct);
                    return queued.IsSuccess ? Unit.Value : queued.Error;
                case "signal":
                    await signals.RaiseAsync("texts.changed", null, ct);
                    return Unit.Value;
                case "billed":
                    var read = await meter.ReadAsync("p-1", ct);
                    return read.IsSuccess ? Unit.Value : read.Error;
                default:
                    await claims.ClaimAsync(ClaimKind.Route, "conversation:any", ct);
                    return Unit.Value;
            }
        }
        catch (InvalidOperationException refused)
        {
            return Error.Validation("probe.refused", refused.Message);
        }
    }
}

/// <summary>What a project's write a connection sends tries, past what it may: a job, a process.</summary>
[Operation("probe.project_tries", "webhook", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["probe.refused"])]
public sealed record ProbeProjectTries(string Project, string What) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class ProbeProjectTriesHandler(IJobs jobs, IPartitionClaims claims, IParentWorkStore store) : IOperationHandler<ProbeProjectTries, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ProbeProjectTries operation, OperationContext context, CancellationToken ct)
    {
        try
        {
            switch (operation.What)
            {
                case "enqueue":
                    var queued = await jobs.EnqueueAsync(new WriteProbeProjectNote(operation.Project, "queued"), null, ct);
                    return queued.IsSuccess ? Unit.Value : queued.Error;
                case "start":
                    await jobs.StartAsync(new NoteProcessInput(operation.Project, "started"), null, ct);
                    return Unit.Value;
                // A handler that writes, then makes nothing of its enqueue's refusal: its write is the caller's all the same.
                case "write, enqueue, swallow":
                    await store.WriteTextAsync(context.NewId(), operation.Project, null, "swallowed enqueue", ct);
                    _ = await jobs.EnqueueAsync(new WriteProbeProjectNote(operation.Project, "queued"), null, ct);
                    return Unit.Value;
                case "write, start, swallow":
                    await store.WriteTextAsync(context.NewId(), operation.Project, null, "swallowed start", ct);
                    try
                    {
                        await jobs.StartAsync(new NoteProcessInput(operation.Project, "started"), null, ct);
                    }
                    catch (OperationFailedException)
                    {
                    }
                    return Unit.Value;
                // A handler that writes, then catches the mistake its enqueue or start was refused for: one staff's own session would
                // make (a destructive operation queued, a process given a deadline) as well as a connection.
                case "write, enqueue destructive, catch":
                    await store.WriteTextAsync(context.NewId(), operation.Project, null, "caught enqueue", ct);
                    try
                    {
                        await jobs.EnqueueAsync(new OpsForget("queued"), null, ct);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    return Unit.Value;
                case "write, start late, catch":
                    await store.WriteTextAsync(context.NewId(), operation.Project, null, "caught start", ct);
                    try
                    {
                        await jobs.StartAsync(new NoteProcessInput(operation.Project, "started"), new JobOptions { Deadline = DateTimeOffset.UtcNow.AddHours(1) }, ct);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    return Unit.Value;
                default:
                    await claims.FindAsync("conversation:any", ct);
                    return Unit.Value;
            }
        }
        catch (InvalidOperationException refused)
        {
            return Error.Validation("probe.refused", refused.Message);
        }
    }
}

/// <summary>What a project's operation declaring only a vendor's effect tries: writable, it declares no write, so it claims and signals nothing.</summary>
[Operation("probe.project_outside", "webhook", Effects = Effects.External, Idempotency = Idempotency.Idempotent, Errors = ["probe.refused"])]
public sealed record ProbeProjectOutside(string Project, string What) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class ProbeProjectOutsideHandler(IChangeSignals signals, IPartitionClaims claims) : IOperationHandler<ProbeProjectOutside, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ProbeProjectOutside operation, OperationContext context, CancellationToken ct)
    {
        try
        {
            if (operation.What == "signal")
            {
                await signals.RaiseAsync("texts.changed", null, ct);
            }
            else
            {
                await claims.ClaimAsync(ClaimKind.Route, "conversation:outside", ct);
            }
            return Unit.Value;
        }
        catch (InvalidOperationException refused)
        {
            return Error.Validation("probe.refused", refused.Message);
        }
    }
}

/// <summary>A project's stream: never opened by a connection, since no unit of work would hold it to the organization.</summary>
[Operation("probe.texts_watch", "webhook")]
public sealed record WatchProbeTexts(string Project) : ISubscription<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class WatchProbeTextsHandler : ISubscriptionHandler<WatchProbeTexts, int>
{
    public async IAsyncEnumerable<int> SubscribeAsync(WatchProbeTexts subscription, SubscriptionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask;
        yield return 1;
    }
}

/// <summary>A claim made by a caller that isn't held to a parent: refused, whatever its policy granted.</summary>
[Operation("probe.member_claims", "system", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["probe.refused"])]
public sealed record ProbeMemberClaims(string Project) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Project;
}

internal sealed class ProbeMemberClaimsHandler(IPartitionClaims claims) : IOperationHandler<ProbeMemberClaims, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ProbeMemberClaims operation, OperationContext context, CancellationToken ct)
    {
        try
        {
            await claims.ClaimAsync(ClaimKind.Dedup, "event:member", ct);
            return Unit.Value;
        }
        catch (InvalidOperationException refused)
        {
            return Error.Validation("probe.refused", refused.Message);
        }
    }
}
