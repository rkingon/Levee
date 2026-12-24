using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using Levee.EntityFrameworkCore;
using Levee.Http;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>An agent's connection at a vendor, held to the agent, consented to for it by a signed-in admin.</summary>
public sealed class AgentLink : IAggregateRoot
{
    private AgentLink(Guid id, string tenant, string holder)
    {
        Id = id;
        Tenant = tenant;
        Holder = holder;
        Grant = OAuthGrant.New();
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public string? Holder { get; private set; }

    public OAuthGrant Grant { get; private set; }

    /// <summary>The vendor account its consent reached, as its one read of who consented said, and the generation it's kept under.</summary>
    public string? Account { get; private set; }

    public string? Generation { get; private set; }

    public uint Version { get; private set; }

    public static AgentLink Make(Guid id, string tenant, string holder) => new(id, tenant, holder);

    public void Reached(string account, ConsentGeneration generation) => (Account, Generation) = (account, generation.ToString());
}

internal sealed class AgentLinksDb(DbContextOptions<AgentLinksDb> options) : DbContext(options)
{
    public const string Table = "agent_links";

    public static string Sql { get; } = $"""
        create table {Table} (id uuid primary key, tenant text not null, holder text, grant_id uuid not null, account text, generation text);
        {LeveeSchema.Isolation(Table, "tenant")}
        {LeveeSchema.HolderIsolation(Table, "holder")}
        """;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<AgentLink>(e =>
        {
            e.ToTable(Table);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Tenant).HasColumnName("tenant");
            e.Property(c => c.Holder).HasColumnName("holder");
            e.Property(c => c.Grant).HasColumnName("grant_id");
            e.Property(c => c.Account).HasColumnName("account");
            e.Property(c => c.Generation).HasColumnName("generation");
            e.HasScopeIsolation(c => c.Tenant);
            e.HasScopeHolderIsolation(c => c.Holder);
        });
    }
}

[Provider("agent_drive", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AgentDriveApi(ProviderClient<AgentDriveApi> drive)
{
    [ProviderAction("files.count", Acts.Reads)]
    public Task<Result<LinkFiles>> FilesAsync(OAuthGrant grant, CancellationToken ct) =>
        drive.SendAsync<LinkFiles>(ProviderRequest.Get("files").WithCredential(ProviderCredential.Granted(grant)), ct);

    [ProviderAction("me", Acts.Reads, ReadsWhoConsented = true)]
    public Task<Result<AgentAccount>> MeAsync(PendingConsent pending, CancellationToken ct) =>
        drive.SendAsync<AgentAccount>(ProviderRequest.Get("me").WithCredential(ProviderCredential.Pending(pending)), ct);
}

internal sealed record AgentAccount(string Email);

internal sealed record AgentDriveSettings(Uri AuthorizeUrl, Uri TokenUrl);

/// <summary>A person signed in, by the sign-in its session names: the admin who consents for an agent.</summary>
public sealed record SignedInMember(string Subject, string Tenant, string SessionId) : Principal(Subject), ISessionPrincipal;

/// <summary>What a test has a consent's finish do once it's read who consented, by the link's id: confirm, unless told otherwise.</summary>
internal static class FinishPlans
{
    public static readonly ConcurrentDictionary<Guid, FinishPlan> ByLink = new();

    public static FinishPlan Of(Guid link) => ByLink.TryGetValue(link, out var plan) ? plan : new FinishPlan(FinishStep.Confirm);

    /// <summary>What a continuing confirm answered, by the link's id: its error's code, or <c>confirmed</c>.</summary>
    public static readonly ConcurrentDictionary<Guid, string> Continued = new();
}

internal enum FinishStep
{
    Confirm,

    /// <summary>Confirmed with the app's write, then the operation answers an error: both roll back.</summary>
    ConfirmThenFail,

    /// <summary>Rejected, then the operation answers an error: the rejection stands.</summary>
    RejectThenFail,

    /// <summary>Confirmed with no write of the app's: what Levee itself checks of the row is all that holds it.</summary>
    ConfirmAlone,

    /// <summary>
    /// The same account read again: confirmed as continuing the consent kept with it, and where that's refused, confirmed
    /// without, as the refusal's fix says.
    /// </summary>
    Continue,
}

/// <summary>A finish's plan, and where it waits (after its read, before its decision; after its decision, before its commit).</summary>
internal sealed record FinishPlan(FinishStep Step, Gate? BeforeDecision = null, Gate? AfterDecision = null);

internal sealed record Gate(TaskCompletionSource Reached, TaskCompletionSource Go)
{
    public static Gate New() => new(new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously));

    public async Task PassAsync()
    {
        Reached.TrySetResult();
        await Go.Task;
    }
}

/// <summary>An admin's consent for an agent's connection: the row made, held to the agent, the first time, and the consent begun.</summary>
[Operation("probe.agent_connect", "admin", Effects = Effects.Write, Idempotency = Idempotency.None, Holders = Holders.Consent, Errors = ["probe.unknown_link"])]
public sealed record ConnectAgentLink(Guid Id, string Tenant, string Agent) : IOperation<OAuthConsentRequest>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Tenant;

    string? IHeldOperation.HolderKey => Agent;
}

/// <summary>The consent's callback, for the agent the begin named.</summary>
[Operation("probe.agent_consent", "admin", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, Holders = Holders.Consent,
    Errors = ["probe.unknown_link", "probe.refused"])]
public sealed record FinishAgentLink(OAuthConsentCallback Callback) : IOperation<Unit>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Callback.Scope;

    string? IHeldOperation.HolderKey => Callback.Holder;
}

/// <summary>The same callback, finished under another access word than the begin's.</summary>
[Operation("probe.agent_consent_member", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, Holders = Holders.Consent,
    Errors = ["probe.unknown_link", "probe.refused"])]
public sealed record FinishAgentLinkAsMember(OAuthConsentCallback Callback) : IOperation<Unit>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Callback.Scope;

    string? IHeldOperation.HolderKey => Callback.Holder;
}

/// <summary>The agent's own send with its connection's grant.</summary>
[Operation("probe.agent_files", "agent", Errors = ["probe.unknown_link"])]
public sealed record AgentLinkFiles(Guid Id, string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>An admin consenting for the agent, trying to use what the agent's connection holds instead of managing it.</summary>
[Operation("probe.agent_files_by_admin", "admin", Effects = Effects.Write, Idempotency = Idempotency.None, Holders = Holders.Consent, Errors = ["probe.unknown_link"])]
public sealed record AdminAgentLinkFiles(Guid Id, string Tenant, string Agent) : IOperation<int>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Tenant;

    string? IHeldOperation.HolderKey => Agent;
}

/// <summary>An admin consenting for the agent, trying to enqueue a job as the agent's.</summary>
[Operation("probe.agent_enqueue_by_admin", "admin", Effects = Effects.Write, Idempotency = Idempotency.None, Holders = Holders.Consent)]
public sealed record AdminAgentEnqueue(string Tenant, string Agent) : IOperation<Unit>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Tenant;

    string? IHeldOperation.HolderKey => Agent;
}

/// <summary>An admin consenting for the agent disconnects its connection.</summary>
[Operation("probe.agent_disconnect", "admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Holders = Holders.Consent, Errors = ["probe.unknown_link"])]
public sealed record DisconnectAgentLink(Guid Id, string Tenant, string Agent) : IOperation<Unit>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Tenant;

    string? IHeldOperation.HolderKey => Agent;
}

/// <summary>What manages every agent's connections disconnects one.</summary>
[Operation("probe.agent_links_manage", "admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Holders = Holders.Any, Errors = ["probe.unknown_link"])]
public sealed record ManageAgentLink(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal interface IAgentLinks
{
    IQueryable<AgentLink> Links { get; }

    void Add(AgentLink link);

    void Remove(AgentLink link);
}

internal sealed class EfAgentLinks(AgentLinksDb db) : IAgentLinks
{
    public IQueryable<AgentLink> Links => db.Set<AgentLink>();

    public void Add(AgentLink link) => db.Add(link);

    public void Remove(AgentLink link) => db.Remove(link);
}

/// <summary>What manages every agent's connections removes one: disconnected, then gone.</summary>
[Operation("probe.agent_link_remove", "admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Holders = Holders.Any, Errors = ["probe.unknown_link"])]
public sealed record RemoveAgentLink(Guid Id, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class RemoveAgentLinkHandler(IAgentLinks links, AuthorizationCode<AgentDriveApi> consents) : IOperationHandler<RemoveAgentLink, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RemoveAgentLink operation, OperationContext context, CancellationToken ct)
    {
        if (await links.Links.SingleOrDefaultAsync(l => l.Id == operation.Id, ct) is not { } link)
        {
            return Error.NotFound("probe.unknown_link", "No such link.");
        }
        await consents.DisconnectAsync(link.Grant, ct);
        links.Remove(link);
        return Unit.Value;
    }
}

internal sealed class ConnectAgentLinkHandler(IAgentLinks links, IFlush flush, AuthorizationCode<AgentDriveApi> consents)
    : IOperationHandler<ConnectAgentLink, OAuthConsentRequest>
{
    public async Task<Result<OAuthConsentRequest>> HandleAsync(ConnectAgentLink operation, OperationContext context, CancellationToken ct)
    {
        // Another agent's row is one the database shows none of here: made again under its key, it's refused.
        if (await links.Links.SingleOrDefaultAsync(l => l.Id == operation.Id, ct) is not { } link)
        {
            links.Add(link = AgentLink.Make(operation.Id, operation.Tenant, operation.Agent));
            await flush.FlushAsync(ct);
        }
        return await consents.BeginAsync(link.Grant, ct);
    }
}

/// <summary>The finish: pending, read once to learn who consented, kept on the row with its generation, then decided as the test's plan says.</summary>
internal abstract class FinishingAgentLink(IAgentLinks links, IFlush flush, AuthorizationCode<AgentDriveApi> consents, AgentDriveApi drive)
{
    protected async Task<Result<Unit>> FinishAsync(OAuthConsentCallback callback, CancellationToken ct)
    {
        var finished = await consents.FinishPendingAsync(callback, ct);
        if (!finished.IsSuccess)
        {
            return finished.Error;
        }
        var pending = finished.Value;
        var plan = FinishPlans.Of(pending.Connection);
        var who = await drive.MeAsync(pending, ct);
        if (!who.IsSuccess || await links.Links.SingleOrDefaultAsync(l => l.Id == pending.Connection, ct) is not { } link)
        {
            await consents.RejectAsync(pending, ct);
            return who.IsSuccess ? Error.NotFound("probe.unknown_link", "No such link.") : who.Error;
        }
        if (plan.BeforeDecision is { } before)
        {
            await before.PassAsync();
        }
        if (plan.Step == FinishStep.RejectThenFail)
        {
            await consents.RejectAsync(pending, ct);
            return Error.Forbidden("probe.refused", "Not the account this agent may use.");
        }
        var (account, kept) = (link.Account, link.Generation);
        if (plan.Step != FinishStep.ConfirmAlone)
        {
            link.Reached(who.Value.Email, pending.Generation);
            await flush.FlushAsync(ct);
        }
        Result<ConsentGeneration> confirmed;
        if (plan.Step == FinishStep.Continue && account == who.Value.Email && kept is not null)
        {
            try
            {
                confirmed = await consents.ConfirmContinuingAsync(pending, ConsentGeneration.Parse(kept), ct);
            }
            catch (InvalidOperationException e)
            {
                FinishPlans.Continued[pending.Connection] = e.Message;
                throw;
            }
            FinishPlans.Continued[pending.Connection] = confirmed.Error?.Code ?? "confirmed";
            if (confirmed.Error?.Code == LeveeErrors.ProviderConsentDiscontinued)
            {
                confirmed = await consents.ConfirmAsync(pending, ct);
            }
        }
        else
        {
            confirmed = await consents.ConfirmAsync(pending, ct);
        }
        if (plan.AfterDecision is { } after)
        {
            await after.PassAsync();
        }
        return !confirmed.IsSuccess ? confirmed.Error
            : plan.Step == FinishStep.ConfirmThenFail ? Error.Forbidden("probe.refused", "Refused after confirming: everything rolls back.")
            : Unit.Value;
    }
}

internal sealed class FinishAgentLinkHandler(IAgentLinks links, IFlush flush, AuthorizationCode<AgentDriveApi> consents, AgentDriveApi drive)
    : FinishingAgentLink(links, flush, consents, drive), IOperationHandler<FinishAgentLink, Unit>
{
    public Task<Result<Unit>> HandleAsync(FinishAgentLink operation, OperationContext context, CancellationToken ct) => FinishAsync(operation.Callback, ct);
}

internal sealed class FinishAgentLinkAsMemberHandler(IAgentLinks links, IFlush flush, AuthorizationCode<AgentDriveApi> consents, AgentDriveApi drive)
    : FinishingAgentLink(links, flush, consents, drive), IOperationHandler<FinishAgentLinkAsMember, Unit>
{
    public Task<Result<Unit>> HandleAsync(FinishAgentLinkAsMember operation, OperationContext context, CancellationToken ct) => FinishAsync(operation.Callback, ct);
}

internal sealed class AgentLinkFilesHandler(IAgentLinks links, AgentDriveApi drive) : IOperationHandler<AgentLinkFiles, int>
{
    public async Task<Result<int>> HandleAsync(AgentLinkFiles operation, OperationContext context, CancellationToken ct) =>
        await links.Links.SingleOrDefaultAsync(l => l.Id == operation.Id, ct) is { } link
            ? (await drive.FilesAsync(link.Grant, ct)).Map(f => f.Count)
            : Error.NotFound("probe.unknown_link", "No such link.");
}

internal sealed class AdminAgentLinkFilesHandler(IAgentLinks links, AgentDriveApi drive) : IOperationHandler<AdminAgentLinkFiles, int>
{
    public async Task<Result<int>> HandleAsync(AdminAgentLinkFiles operation, OperationContext context, CancellationToken ct) =>
        await links.Links.SingleOrDefaultAsync(l => l.Id == operation.Id, ct) is { } link
            ? (await drive.FilesAsync(link.Grant, ct)).Map(f => f.Count)
            : Error.NotFound("probe.unknown_link", "No such link.");
}

internal sealed class AdminAgentEnqueueHandler(IJobs jobs) : IOperationHandler<AdminAgentEnqueue, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AdminAgentEnqueue operation, OperationContext context, CancellationToken ct)
    {
        await jobs.EnqueueAsync(new AgentLinkFiles(Guid.CreateVersion7(), operation.Tenant), null, ct);
        return Unit.Value;
    }
}

internal sealed class DisconnectAgentLinkHandler(IAgentLinks links, AuthorizationCode<AgentDriveApi> consents) : IOperationHandler<DisconnectAgentLink, Unit>
{
    public async Task<Result<Unit>> HandleAsync(DisconnectAgentLink operation, OperationContext context, CancellationToken ct)
    {
        if (await links.Links.SingleOrDefaultAsync(l => l.Id == operation.Id, ct) is not { } link)
        {
            return Error.NotFound("probe.unknown_link", "No such link.");
        }
        await consents.DisconnectAsync(link.Grant, ct);
        return Unit.Value;
    }
}

internal sealed class ManageAgentLinkHandler(IAgentLinks links, AuthorizationCode<AgentDriveApi> consents) : IOperationHandler<ManageAgentLink, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ManageAgentLink operation, OperationContext context, CancellationToken ct)
    {
        if (await links.Links.SingleOrDefaultAsync(l => l.Id == operation.Id, ct) is not { } link)
        {
            return Error.NotFound("probe.unknown_link", "No such link.");
        }
        await consents.DisconnectAsync(link.Grant, ct);
        return Unit.Value;
    }
}

/// <summary>
/// An admin (a signed-in member whose subject says so) in their tenant, and an agent there; the subjects in
/// <see cref="Demoted"/> are admins no longer.
/// </summary>
[Refuses("access.tenant")]
internal sealed class AgentConsentAccess : IAccessPolicy
{
    public static readonly ConcurrentDictionary<string, bool> Demoted = new();

    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult(request.Principal switch
    {
        SignedInMember m when request.Scope.Key == m.Tenant
            && (request.Operation.Access == "member" || (m.Subject.StartsWith("admin-", StringComparison.Ordinal) && !Demoted.ContainsKey(m.Subject))) => null,
        TenantAgent a when request.Scope.Key == a.Tenant => null,
        _ => Error.Forbidden("access.tenant", "Not yours."),
    });
}

/// <summary>A stream of the agent's.</summary>
[Operation("probe.agent_watch", "agent")]
public sealed record AgentWatch(string Tenant) : ISubscription<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class AgentWatchHandler : ISubscriptionHandler<AgentWatch, int>
{
    public async IAsyncEnumerable<int> SubscribeAsync(AgentWatch subscription, SubscriptionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        yield return 1;
    }
}

/// <summary>Where a test leaves a stream it opened, for a consenting call to read.</summary>
internal static class OpenStreams
{
    public static readonly ConcurrentDictionary<string, IAsyncEnumerable<int>> ByTenant = new();
}

/// <summary>An admin consenting for the agent, opening the agent's stream, or reading one opened elsewhere: 1 where it read, -1 where it was refused.</summary>
[Operation("probe.agent_watch_by_admin", "admin", Holders = Holders.Consent)]
public sealed record AdminAgentWatch(string Tenant, string Agent, bool Opened) : IOperation<int>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Tenant;

    string? IHeldOperation.HolderKey => Agent;
}

internal sealed class AdminAgentWatchHandler(Dispatcher dispatcher) : IOperationHandler<AdminAgentWatch, int>
{
    public async Task<Result<int>> HandleAsync(AdminAgentWatch operation, OperationContext context, CancellationToken ct)
    {
        try
        {
            var stream = operation.Opened ? OpenStreams.ByTenant[operation.Tenant] : (await dispatcher.SubscribeAsync(new AgentWatch(operation.Tenant), context.Principal, ct)) switch
            {
                { IsSuccess: true } opened => opened.Value,
                _ => null,
            };
            if (stream is null)
            {
                return -1;
            }
            await foreach (var item in stream.WithCancellation(ct))
            {
                return item;
            }
            return 0;
        }
        catch (Exception e) when (e is OperationFailedException or InvalidOperationException)
        {
            return -1;
        }
    }
}

/// <summary>The agent's own write, enqueueing a person's consent for it as a job.</summary>
[Operation("probe.agent_enqueues_consent", "agent", Effects = Effects.Write, Idempotency = Idempotency.None)]
public sealed record AgentEnqueuesConsent(string Tenant, string Agent) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class AgentEnqueuesConsentHandler(IJobs jobs) : IOperationHandler<AgentEnqueuesConsent, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AgentEnqueuesConsent operation, OperationContext context, CancellationToken ct)
    {
        await jobs.EnqueueAsync(new DisconnectAgentLink(Guid.CreateVersion7(), operation.Tenant, operation.Agent), null, ct);
        return Unit.Value;
    }
}
