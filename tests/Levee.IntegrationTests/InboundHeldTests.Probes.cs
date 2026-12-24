using Levee.EntityFrameworkCore;
using Levee.Inbound;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>An agent's line in its project: its row held by the agent, its webhook keys sealed under that holder.</summary>
public sealed class AgentLine : HookLine
{
    public Guid Id { get; private set; }

    public string Tenant { get; private set; } = "";

    public string? Agent { get; private set; }

    public static AgentLine Of(Guid id, string tenant, string? agent) => new() { Id = id, Tenant = tenant, Agent = agent };

    public void HeldBy(string? agent) => Agent = agent;
}

/// <summary>A project's own line, in a table no holder holds: polled beside agents' lines.</summary>
public sealed class TeamLine : IAggregateRoot
{
    public Guid Id { get; private set; }

    public string Tenant { get; private set; } = "";

    public bool Enabled { get; private set; }

    public uint Version { get; private set; }
}

/// <summary>A tag on an agent's line, polled on its own: its table isolated by scope alone until a test holds it by holder.</summary>
public sealed class AgentTag : IAggregateRoot
{
    public Guid Id { get; private set; }

    public Guid Line { get; private set; }

    public string Tenant { get; private set; } = "";

    public string Name { get; private set; } = "";

    public uint Version { get; private set; }

    public static AgentTag Of(Guid line, string tenant, string name) => new() { Id = Guid.CreateVersion7(), Line = line, Tenant = tenant, Name = name };
}

/// <summary>A number on an agent's line, polled on its own: held by the agent, as its line is.</summary>
public sealed class AgentNumber : IAggregateRoot
{
    public Guid Id { get; private set; }

    public Guid Line { get; private set; }

    public string Tenant { get; private set; } = "";

    public string? Agent { get; private set; }

    public string Number { get; private set; } = "";

    public uint Version { get; private set; }

    public static AgentNumber Of(Guid line, string tenant, string? agent, string number) =>
        new() { Id = Guid.CreateVersion7(), Line = line, Tenant = tenant, Agent = agent, Number = number };
}

/// <summary>What a delivery wrote, and the holder it wrote as.</summary>
public sealed class AgentHook : IAggregateRoot
{
    public Guid Id { get; private set; }

    public string Tenant { get; private set; } = "";

    public string? Agent { get; private set; }

    public string Source { get; private set; } = "";

    public string EventId { get; private set; } = "";

    public string Body { get; private set; } = "";

    public uint Version { get; private set; }

    public static AgentHook Of(string tenant, string? agent, string source, string eventId, string body) =>
        new() { Id = Guid.CreateVersion7(), Tenant = tenant, Agent = agent, Source = source, EventId = eventId, Body = body };
}

internal sealed class AgentLinesDb(DbContextOptions<AgentLinesDb> options) : DbContext(options)
{
    public static string Sql { get; } = $"""
        create table agent_lines (id uuid primary key, tenant text not null, agent text, key_a bytea, key_b bytea, newest_b boolean not null, enabled boolean not null);
        {LeveeSchema.Isolation("agent_lines", "tenant")}
        {LeveeSchema.HolderIsolation("agent_lines", "agent")}
        create table agent_numbers (id uuid primary key, line uuid not null, tenant text not null, agent text, number text not null);
        {LeveeSchema.Isolation("agent_numbers", "tenant")}
        {LeveeSchema.HolderIsolation("agent_numbers", "agent")}
        create table agent_tags (id uuid primary key, line uuid not null, tenant text not null, agent text, name text not null);
        {LeveeSchema.Isolation("agent_tags", "tenant")}
        create table team_lines (id uuid primary key, tenant text not null, enabled boolean not null);
        {LeveeSchema.Isolation("team_lines", "tenant")}
        create table agent_hooks (id uuid primary key, tenant text not null, agent text, source text not null, event_id text not null, body text not null);
        {LeveeSchema.Isolation("agent_hooks", "tenant")}
        {LeveeSchema.HolderIsolation("agent_hooks", "agent")}
        """;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<AgentLine>(e =>
        {
            e.ToTable("agent_lines");
            e.HasKey(l => l.Id);
            e.Property(l => l.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(l => l.Tenant).HasColumnName("tenant");
            e.Property(l => l.Agent).HasColumnName("agent");
            e.Property(l => l.KeyA).HasColumnName("key_a");
            e.Property(l => l.KeyB).HasColumnName("key_b");
            e.Property(l => l.NewestB).HasColumnName("newest_b");
            e.Property(l => l.Enabled).HasColumnName("enabled");
            e.HasScopeIsolation(l => l.Tenant);
            e.HasScopeHolderIsolation(l => l.Agent);
        });
        modelBuilder.Entity<AgentNumber>(e =>
        {
            e.ToTable("agent_numbers");
            e.HasKey(n => n.Id);
            e.Property(n => n.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(n => n.Line).HasColumnName("line");
            e.Property(n => n.Tenant).HasColumnName("tenant");
            e.Property(n => n.Agent).HasColumnName("agent");
            e.Property(n => n.Number).HasColumnName("number");
            e.HasScopeIsolation(n => n.Tenant);
            e.HasScopeHolderIsolation(n => n.Agent);
        });
        modelBuilder.Entity<AgentTag>(e =>
        {
            e.ToTable("agent_tags");
            e.HasKey(t => t.Id);
            e.Property(t => t.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(t => t.Line).HasColumnName("line");
            e.Property(t => t.Tenant).HasColumnName("tenant");
            e.Property(t => t.Name).HasColumnName("name");
            e.HasScopeIsolation(t => t.Tenant);
        });
        modelBuilder.Entity<TeamLine>(e =>
        {
            e.ToTable("team_lines");
            e.HasKey(t => t.Id);
            e.Property(t => t.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(t => t.Tenant).HasColumnName("tenant");
            e.Property(t => t.Enabled).HasColumnName("enabled");
            e.HasScopeIsolation(t => t.Tenant);
        });
        modelBuilder.Entity<AgentHook>(e =>
        {
            e.ToTable("agent_hooks");
            e.HasKey(h => h.Id);
            e.Property(h => h.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(h => h.Tenant).HasColumnName("tenant");
            e.Property(h => h.Agent).HasColumnName("agent");
            e.Property(h => h.Source).HasColumnName("source");
            e.Property(h => h.EventId).HasColumnName("event_id");
            e.Property(h => h.Body).HasColumnName("body");
            e.HasScopeIsolation(h => h.Tenant);
            e.HasScopeHolderIsolation(h => h.Agent);
        });
    }
}

/// <summary>The agents' lines and what their deliveries write, through the operation's own context.</summary>
[Port]
public interface IAgentLines
{
    void Add(object row);

    Task<AgentLine?> FindAsync(Guid id, CancellationToken ct);

    Task<string> HooksAsync(CancellationToken ct);
}

[Adapter]
internal sealed class EfAgentLines(AgentLinesDb db) : IAgentLines
{
    public void Add(object row) => db.Add(row);

    public Task<AgentLine?> FindAsync(Guid id, CancellationToken ct) => db.Set<AgentLine>().SingleOrDefaultAsync(l => l.Id == id, ct);

    public async Task<string> HooksAsync(CancellationToken ct) =>
        string.Join(",", await db.Set<AgentHook>().OrderBy(h => h.EventId).Select(h => h.EventId + "@" + (h.Agent ?? "none")).ToListAsync(ct));
}

/// <summary>An agent's own line, connected by the agent itself: held by its holder, its key sealed under it.</summary>
[Operation("probe.agent_line", "agent.manage", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ConnectAgentLine(string Tenant, Guid Id, [property: Secret] string Secret, string? Number = null, string? Tag = null) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ConnectAgentLineHandler(IAgentLines lines) : IOperationHandler<ConnectAgentLine, Unit>
{
    public Task<Result<Unit>> HandleAsync(ConnectAgentLine operation, OperationContext context, CancellationToken ct)
    {
        var line = AgentLine.Of(operation.Id, operation.Tenant, context.Scope.Holder);
        line.Rotate(new HookKey(operation.Secret));
        lines.Add(line);
        if (operation.Number is { } number)
        {
            lines.Add(AgentNumber.Of(operation.Id, operation.Tenant, context.Scope.Holder, number));
        }
        if (operation.Tag is { } tag)
        {
            lines.Add(AgentTag.Of(operation.Id, operation.Tenant, tag));
        }
        return Task.FromResult(Result<Unit>.Success(Unit.Value));
    }
}

/// <summary>What manages every agent's lines: gives one to another agent (or to none), its key rotated to <see cref="Secret"/>.</summary>
[Operation("probe.agent_line_give", "agent.admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Holders = Holders.Any)]
public sealed record GiveAgentLine(string Tenant, Guid Line, string? Agent, [property: Secret] string Secret) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class GiveAgentLineHandler(IAgentLines lines) : IOperationHandler<GiveAgentLine, Unit>
{
    public async Task<Result<Unit>> HandleAsync(GiveAgentLine operation, OperationContext context, CancellationToken ct)
    {
        var line = (await lines.FindAsync(operation.Line, ct))!;
        line.HeldBy(operation.Agent);
        line.Rotate(new HookKey(operation.Secret));
        line.EndOverlap();
        return Unit.Value;
    }
}

/// <summary>A delivery's write: what it wrote, as the holder it ran as.</summary>
[Operation("probe.agent_hook", "agent.hook", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RecordAgentHook(string Tenant, string Source, string EventId, string Body) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class RecordAgentHookHandler(IAgentLines lines) : IOperationHandler<RecordAgentHook, Unit>
{
    public Task<Result<Unit>> HandleAsync(RecordAgentHook operation, OperationContext context, CancellationToken ct)
    {
        lines.Add(AgentHook.Of(operation.Tenant, context.Scope.Holder, operation.Source, operation.EventId, operation.Body));
        return Task.FromResult(Result<Unit>.Success(Unit.Value));
    }
}

/// <summary>A delivery's write to a line it names: found only where its caller's holder reaches.</summary>
[Operation("probe.agent_touch", "agent.hook", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = ["probe.unseen"])]
public sealed record TouchAgentLine(string Tenant, Guid Line) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class TouchAgentLineHandler(IAgentLines lines) : IOperationHandler<TouchAgentLine, Unit>
{
    public async Task<Result<Unit>> HandleAsync(TouchAgentLine operation, OperationContext context, CancellationToken ct)
    {
        if (await lines.FindAsync(operation.Line, ct) is not { } line)
        {
            return Error.NotFound("probe.unseen", "No such line here.");
        }
        line.Disable();
        return Unit.Value;
    }
}

/// <summary>A delivery's write left to a job: the job runs as the delivery's holder, held where the delivery was.</summary>
[Operation("probe.agent_hook_later", "agent.hook", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RecordAgentHookLater(string Tenant, string Source, string EventId, string Body) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class RecordAgentHookLaterHandler(IJobs jobs) : IOperationHandler<RecordAgentHookLater, Unit>
{
    public async Task<Result<Unit>> HandleAsync(RecordAgentHookLater operation, OperationContext context, CancellationToken ct)
    {
        await jobs.EnqueueAsync(new RecordAgentHook(operation.Tenant, operation.Source, operation.EventId, $"{operation.Body} (job)"), null, ct);
        return Unit.Value;
    }
}

/// <summary>What the caller's deliveries of a source are, as it may see them: each event and how it ended.</summary>
[Operation("probe.agent_deliveries", "agent.manage")]
public sealed record AgentDeliveries(string Tenant, string Source) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class AgentDeliveriesHandler(IInboundDeliveries deliveries) : IOperationHandler<AgentDeliveries, string>
{
    public async Task<Result<string>> HandleAsync(AgentDeliveries operation, OperationContext context, CancellationToken ct) =>
        string.Join(",", (await deliveries.ListAsync(operation.Source, DateTimeOffset.MinValue, 100, ct)).OrderBy(d => d.EventId).Select(d => $"{d.EventId}:{d.State}"));
}

[Operation("probe.agent_replay", "agent.manage", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ReplayAgentDelivery(string Tenant, Guid Delivery) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ReplayAgentDeliveryHandler(IInboundDeliveries deliveries) : IOperationHandler<ReplayAgentDelivery, string>
{
    public async Task<Result<string>> HandleAsync(ReplayAgentDelivery operation, OperationContext context, CancellationToken ct) =>
        (await deliveries.ReplayAsync(operation.Delivery, ct)).ToString();
}

/// <summary>An agent's operation declaring only a vendor's effect that replays: writable, and declaring no write.</summary>
[Operation("probe.agent_replay_outside", "agent.manage", Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record ReplayAgentDeliveryOutside(string Tenant, Guid Delivery) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ReplayAgentDeliveryOutsideHandler(IInboundDeliveries deliveries) : IOperationHandler<ReplayAgentDeliveryOutside, string>
{
    public Task<Result<string>> HandleAsync(ReplayAgentDeliveryOutside operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => deliveries.ReplayAsync(operation.Delivery, ct));
}

/// <summary>An agent manages its own lines; a line's deliveries, and a job one enqueued, write as it.</summary>
[Refuses("access.denied")]
internal sealed class AgentLineAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult((request.Operation.Access, request.Principal) switch
        {
            ("agent.manage", TenantAgent a) when request.Scope.Key == a.Tenant => null,
            ("agent.manage" or "agent.admin", ApiKey k) when request.Scope.Key == k.Tenant => null,
            ("agent.hook", ConnectionInScope { Source: "agents" or "agent-polls" or "agent-numbers" or "agent-tags" or "agent-sockets" or "team-polls" } c) when request.Scope.Key == c.Scope => null,
            ("agent.hook", JobPrincipal { System: false } job) when job.Subject.StartsWith("connection/agents/", StringComparison.Ordinal) => null,
            _ => Error.Forbidden("access.denied", "No."),
        });
}

/// <summary>Standard Webhooks; each delivery written where its body names, or, told to, to the line it names.</summary>
internal class AgentHooks(string name = "agents") : IInboundSource<AgentBody>
{
    public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    public async Task<Result<Unit>> DeliverAsync(AgentBody record, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var written = record.Touch is { } line
            ? await send.WriteAsync("touch", new TouchAgentLine(record.Tenant, line), ct)
            : record.Text == "later"
                ? await send.WriteAsync("record", new RecordAgentHookLater(record.Tenant, name, delivery.EventId, record.Text), ct)
                : await send.WriteAsync("record", new RecordAgentHook(record.Tenant, name, delivery.EventId, record.Text), ct);
        return written.IsSuccess ? Unit.Value : written.Error;
    }
}

internal sealed class AgentPollHooks() : AgentHooks("agent-polls");

internal sealed class AgentNumberHooks() : AgentHooks("agent-numbers");

internal sealed class AgentSocketHooks() : AgentHooks("agent-sockets");

internal sealed class AgentTagHooks() : AgentHooks("agent-tags");

internal sealed class AgentSettingsHooks() : AgentHooks("agent-settings");

internal sealed class TeamPollHooks() : AgentHooks("team-polls");

/// <summary>What a vendor posts to an agent's line: the tenant, its text, and, to try, a line it names.</summary>
public sealed record AgentBody(string Tenant, string Text, Guid? Touch = null);

/// <summary>A poll of an agent's line, or one of its numbers: one event each, named by the vendor's id, which two agents' vendors may share.</summary>
internal sealed class AgentPoll : IInboundPoll<AgentBody>
{
    public static string Tenant { get; set; } = "";

    /// <summary>Where a child's read waits, told as it gets there, until the test lets it go on.</summary>
    public static System.Collections.Concurrent.ConcurrentDictionary<string, (TaskCompletionSource At, TaskCompletionSource Go)> Gates { get; } = new();

    public async Task<Result<InboundPage<AgentBody>>> PollAsync(InboundPoll poll, CancellationToken ct)
    {
        if (poll.Child is { } gated && Gates.TryGetValue(gated, out var gate))
        {
            gate.At.TrySetResult();
            await gate.Go.Task.WaitAsync(ct);
        }
        return poll.Cursor is null
            ? new InboundPage<AgentBody>([new InboundPolled<AgentBody>(poll.Child is { } child ? $"evt-{child}" : "evt-poll", new AgentBody(Tenant, "polled"))], "page-1")
            : new InboundPage<AgentBody>([], poll.Cursor);
    }
}

/// <summary>An agent's line's socket: the app's own port over Levee's, marked to run long.</summary>
[Port(RunsLong = true)]
public interface IAgentSocket : IInboundSocket;

/// <summary>What an agent's socket adapter was handed, by the line it held.</summary>
public static class AgentSockets
{
    public static System.Collections.Concurrent.ConcurrentDictionary<Guid, string> Opened { get; } = new();

    /// <summary>Where a line's adapter waits before it asks for its key, told as it gets there, until the test lets it go on.</summary>
    public static System.Collections.Concurrent.ConcurrentDictionary<Guid, (TaskCompletionSource At, TaskCompletionSource Go)> Gates { get; } = new();
}

/// <summary>Its line's key opened in its own call, one envelope accepted under it, then ended.</summary>
[Adapter(TakesCredentials = true)]
internal sealed class AgentSocket(ICredentialHandover handover) : IAgentSocket
{
    public async Task<Result<Unit>> HoldAsync(InboundSocket socket, CancellationToken ct)
    {
        if (AgentSockets.Gates.TryGetValue(socket.Connection, out var gate))
        {
            gate.At.TrySetResult();
            await gate.Go.Task.WaitAsync(ct);
        }
        return await handover.OpenAsync<AgentLine, HookKey, Unit>(this, socket.Connection, l => l.KeyA, [k => k.Secret], async (key, t) =>
        {
            AgentSockets.Opened[socket.Connection] = key.Of(k => k.Secret);
            await socket.AcceptAsync($"sock-{socket.Connection:N}", System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new AgentBody(AgentPoll.Tenant, "socket"),
                System.Text.Json.JsonSerializerOptions.Web), null, null, t);
            return Unit.Value;
        }, ct);
    }
}

/// <summary>A webhook's root reads, one of them gated: once the read that finds the gated line reaching every holder returns, it waits.</summary>
internal sealed class RootsGate
{
    public Guid? Line { get; set; }

    public TaskCompletionSource At { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Go { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

internal sealed class GatedRoots(IInboundRoots inner, RootsGate gate) : IInboundRoots
{
    public Task<bool> HeldAsync(string source, InboundRoot root, bool fresh, CancellationToken ct) => inner.HeldAsync(source, root, fresh, ct);

    public async Task<Connected?> ReadAsync(string source, InboundRoot root, Guid key, bool accepting, bool keyed, bool locking, CancellationToken ct,
        InboundBinding? expected = null)
    {
        var read = await inner.ReadAsync(source, root, key, accepting, keyed, locking, ct, expected);
        if (!accepting && keyed && gate.Line == key && read?.Binding.Holder is not null)
        {
            gate.Line = null;
            gate.At.TrySetResult();
            await gate.Go.Task.WaitAsync(ct);
        }
        return read;
    }

    public Task<IReadOnlyList<(Guid Key, InboundBinding Binding)>> ListAsync(string source, InboundRoot root, CancellationToken ct) => inner.ListAsync(source, root, ct);

    public Task<IReadOnlyList<(Guid Key, InboundBinding Binding, RootGrant? Grant)>> StandingAsync(string source, InboundRoot root, IReadOnlyCollection<Guid> keys,
        CancellationToken ct) => inner.StandingAsync(source, root, keys, ct);

    public Task<string> RowAsync(string source, InboundRoot root, CancellationToken ct) => inner.RowAsync(source, root, ct);

    public Task<IReadOnlyList<PolledChild>> ChildrenAsync(string source, InboundRoot root, IReadOnlyList<(Guid Key, InboundBinding Binding)> roots, CancellationToken ct) =>
        inner.ChildrenAsync(source, root, roots, ct);

    public Task<PolledChild?> ChildAsync(string source, InboundRoot root, Guid key, InboundBinding binding, string child, bool locking, CancellationToken ct) =>
        inner.ChildAsync(source, root, key, binding, child, locking, ct);
}
