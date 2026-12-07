using System.Collections.Concurrent;
using System.Linq.Expressions;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>A tenant's CLI account, as the vendor issued it.</summary>
[Credential]
public sealed partial record CliKey(string Account, [property: Secret] string Secret, string? Region = null);

/// <summary>A CLI account a tenant brought, its key sealed on the row, maybe held to an endpoint.</summary>
public sealed class CliConnection : IAggregateRoot
{
    private CliConnection(Guid id, string tenant, Sealed<CliKey> key)
    {
        Id = id;
        Tenant = tenant;
        Key = key;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public TenantEndpoint? Endpoint { get; private set; }

    public Sealed<CliKey> Key { get; private set; }

    public uint Version { get; private set; }

    public static CliConnection Connect(Guid id, string tenant, CliKey key) => new(id, tenant, Sealed.Of(key));

    public void PointTo(TenantEndpoint endpoint) => Endpoint = endpoint;
}

/// <summary>A CLI account only the platform reaches (EnablePlatformOnly).</summary>
public sealed class PlatformCliConnection : IAggregateRoot
{
    private PlatformCliConnection(Guid id, Sealed<CliKey> key)
    {
        Id = id;
        Key = key;
    }

    public Guid Id { get; private set; }

    public Sealed<CliKey> Key { get; private set; }

    public uint Version { get; private set; }

    public static PlatformCliConnection Connect(Guid id, CliKey key) => new(id, Sealed.Of(key));
}

/// <summary>A tenant's CLI account on a table whose policies a test changes while the host runs.</summary>
public sealed class MovingCliConnection : IAggregateRoot
{
    private MovingCliConnection(Guid id, string tenant, Sealed<CliKey> key)
    {
        Id = id;
        Tenant = tenant;
        Key = key;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public Sealed<CliKey> Key { get; private set; }

    public uint Version { get; private set; }

    public static MovingCliConnection Connect(Guid id, string tenant, CliKey key) => new(id, tenant, Sealed.Of(key));
}

internal sealed class HandoverDb(DbContextOptions<HandoverDb> options) : DbContext(options)
{
    public const string Table = "cli_connections";

    public const string PlatformTable = "platform_cli_connections";

    public const string MovingTable = "moving_cli_connections";

    public static string Sql { get; } = $"""
        create table {Table} (id uuid primary key, tenant text not null, endpoint text, key bytea not null);
        {LeveeSchema.Isolation(Table, "tenant")}
        create table {PlatformTable} (id uuid primary key, key bytea not null);
        {LeveeSchema.PlatformOnly(PlatformTable)}
        create table {MovingTable} (id uuid primary key, tenant text not null, key bytea not null);
        {LeveeSchema.Isolation(MovingTable, "tenant")}
        """;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddLeveeAudit();
        modelBuilder.Entity<CliConnection>(e =>
        {
            e.ToTable(Table);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Tenant).HasColumnName("tenant");
            e.Property(c => c.Endpoint).HasColumnName("endpoint");
            e.Property(c => c.Key).HasColumnName("key");
        });
        modelBuilder.Entity<PlatformCliConnection>(e =>
        {
            e.ToTable(PlatformTable);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Key).HasColumnName("key");
        });
        modelBuilder.Entity<MovingCliConnection>(e =>
        {
            e.ToTable(MovingTable);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Tenant).HasColumnName("tenant");
            e.Property(c => c.Key).HasColumnName("key");
        });
    }
}

/// <summary>The connections, as the handlers reach them: an interface, so every other test's host gets no second context.</summary>
internal interface ICliConnections
{
    IQueryable<CliConnection> Tenants { get; }

    void Add(object connection);
}

internal sealed class EfCliConnections(HandoverDb db) : ICliConnections
{
    public IQueryable<CliConnection> Tenants => db.Set<CliConnection>();

    public void Add(object connection) => db.Add(connection);
}

public enum HandoverMode
{
    /// <summary>Opens the tenant's connection, holds its members, and answers.</summary>
    Opens,

    /// <summary>Opens it, then waits in its use until released.</summary>
    Blocks,

    /// <summary>Opens it and answers its key as the step's result.</summary>
    Returns,

    /// <summary>Hands it to another instance of the adapter than the step's.</summary>
    Another,

    /// <summary>Leaves a task that asks for it once the step has ended.</summary>
    Late,

    /// <summary>Selects the account's region, which the connection may not have.</summary>
    Region,

    /// <summary>Throws from its use, having been handed valid material.</summary>
    Throws,

    /// <summary>Asks for it on a task it doesn't await, and returns while that waits.</summary>
    Abandons,

    /// <summary>Waits to be let go before it asks for it.</summary>
    Gated,

    /// <summary>Through a long port whose adapter isn't marked.</summary>
    Unmarked,

    /// <summary>The platform's connection.</summary>
    Platform,

    /// <summary>A connection on the table whose policies a test changes.</summary>
    Moving,
}

/// <summary>What one run's adapter saw and did, by the run's key.</summary>
internal sealed class HandoverRun
{
    private static readonly ConcurrentDictionary<string, HandoverRun> All = new();

    public static HandoverRun For(string key) => All.GetOrAdd(key, _ => new HandoverRun());

    private int _used;

    public int Used => Volatile.Read(ref _used);

    public void Use() => Interlocked.Increment(ref _used);

    public string? Account { get; set; }

    public string? Secret { get; set; }

    public string? Connection { get; set; }

    public string? Refused { get; set; }

    public Error? Error { get; set; }

    public Exception? Thrown { get; set; }

    public Task? Abandoned { get; set; }

    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Proceed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Go { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource StepEnded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource<string?> Late { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public sealed record HandoverInput(string Key, Guid Connection, HandoverMode Mode);

[Port(RunsLong = true)]
public interface ICliRuns
{
    Task<Result<string>> RunAsync(HandoverInput input, CancellationToken ct);
}

[Port(RunsLong = true)]
public interface IUnmarkedCliRuns
{
    Task<Result<string>> RunAsync(HandoverInput input, CancellationToken ct);
}

[Adapter(TakesCredentials = true)]
internal sealed class CliRuns(ICredentialHandover handover) : ICliRuns
{
    public async Task<Result<string>> RunAsync(HandoverInput input, CancellationToken ct)
    {
        var run = HandoverRun.For(input.Key);
        try
        {
            switch (input.Mode)
            {
                case HandoverMode.Another:
                    return await new CliRuns(handover).OpenAsync(input, run, ct);
                case HandoverMode.Late:
                    _ = Task.Run(async () =>
                    {
                        await run.StepEnded.Task;
                        try
                        {
                            await OpenAsync(input, run, CancellationToken.None);
                            run.Late.TrySetResult(null);
                        }
                        catch (InvalidOperationException e)
                        {
                            run.Late.TrySetResult(e.Message);
                        }
                    }, CancellationToken.None);
                    return "left";
                case HandoverMode.Abandons:
                    run.Started.TrySetResult();
                    await run.Go.Task.WaitAsync(ct);
                    run.Abandoned = Task.Run(() => OpenAsync(input, run, CancellationToken.None), CancellationToken.None);
                    await run.Release.Task.WaitAsync(ct);
                    return "abandoned";
                case HandoverMode.Gated:
                    run.Started.TrySetResult();
                    await run.Proceed.Task.WaitAsync(ct);
                    return await OpenAsync(input, run, ct);
                default:
                    return await OpenAsync(input, run, ct);
            }
        }
        catch (InvalidOperationException e)
        {
            run.Refused = e.Message;
            return "refused";
        }
        catch (Exception e)
        {
            run.Thrown = e;
            throw;
        }
    }

    private Task<Result<string>> OpenAsync(HandoverInput input, HandoverRun run, CancellationToken ct) => input.Mode switch
    {
        HandoverMode.Platform => handover.OpenAsync(this, input.Connection, (PlatformCliConnection c) => c.Key, [k => k.Account, k => k.Secret], (key, t) => UseAsync(input, run, key, t), ct),
        HandoverMode.Moving => handover.OpenAsync(this, input.Connection, (MovingCliConnection c) => c.Key, [k => k.Account, k => k.Secret], (key, t) => UseAsync(input, run, key, t), ct),
        HandoverMode.Region => handover.OpenAsync(this, input.Connection, (CliConnection c) => c.Key, [k => k.Secret, k => k.Region], (key, t) => UseAsync(input, run, key, t), ct),
        _ => handover.OpenAsync(this, input.Connection, (CliConnection c) => c.Key, [k => k.Account, k => k.Secret], (key, t) => UseAsync(input, run, key, t), ct),
    };

    private static async Task<Result<string>> UseAsync(HandoverInput input, HandoverRun run, HandedCredential<CliKey> key, CancellationToken ct)
    {
        run.Use();
        run.Connection = key.Connection;
        run.Secret = key.Of(k => k.Secret);
        if (input.Mode != HandoverMode.Region)
        {
            run.Account = key.Of(k => k.Account);
        }
        run.Started.TrySetResult();
        switch (input.Mode)
        {
            case HandoverMode.Blocks:
                await run.Release.Task.WaitAsync(ct);
                break;
            case HandoverMode.Returns:
                return $"ran with {run.Secret}";
            case HandoverMode.Throws:
                throw new IOException("The CLI wasn't found.");
        }
        return "ran";
    }
}

[Adapter]
internal sealed class UnmarkedCliRuns(ICredentialHandover handover) : IUnmarkedCliRuns
{
    public async Task<Result<string>> RunAsync(HandoverInput input, CancellationToken ct)
    {
        try
        {
            return await handover.OpenAsync(this, input.Connection, (CliConnection c) => c.Key, [k => k.Secret], (key, t) => Task.FromResult(Result<string>.Success("ran")), ct);
        }
        catch (InvalidOperationException e)
        {
            HandoverRun.For(input.Key).Refused = e.Message;
            return "refused";
        }
    }
}

internal sealed class HandoverProcess : IProcess<HandoverInput>
{
    public async Task RunAsync(HandoverInput input, ProcessContext context, CancellationToken ct)
    {
        var run = HandoverRun.For(input.Key);
        var ran = input.Mode == HandoverMode.Unmarked
            ? await context.LongStepAsync<IUnmarkedCliRuns, string>("run", (cli, t) => cli.RunAsync(input, t), ct)
            : await context.LongStepAsync<ICliRuns, string>("run", (cli, t) => cli.RunAsync(input, t), ct);
        run.StepEnded.TrySetResult();
        run.Error = ran.IsSuccess ? null : ran.Error;
        if (input.Mode == HandoverMode.Abandons)
        {
            // Kept alive past the step, as a process going on to its next would be.
            await run.Proceed.Task.WaitAsync(ct);
        }
    }
}

[Operation("probe.cli_connect", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ConnectCli(Guid Id, string Tenant, string Account, [property: Secret] string Secret, string? Region = null, string? Endpoint = null)
    : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ConnectCliHandler(ICliConnections connections) : IOperationHandler<ConnectCli, Unit>
{
    public Task<Result<Unit>> HandleAsync(ConnectCli operation, OperationContext context, CancellationToken ct)
    {
        var connection = CliConnection.Connect(operation.Id, operation.Tenant, new CliKey(operation.Account, operation.Secret, operation.Region));
        if (operation.Endpoint is { } endpoint)
        {
            connection.PointTo(TenantEndpoint.Of(endpoint).Value);
        }
        connections.Add(connection);
        return Task.FromResult(Result<Unit>.Success(Unit.Value));
    }
}

[Operation("probe.cli_connect_platform", "platform", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true)]
public sealed record ConnectPlatformCli(Guid Id, string Account, [property: Secret] string Secret) : IOperation<Unit>;

internal sealed class ConnectPlatformCliHandler(ICliConnections connections) : IOperationHandler<ConnectPlatformCli, Unit>
{
    public Task<Result<Unit>> HandleAsync(ConnectPlatformCli operation, OperationContext context, CancellationToken ct)
    {
        connections.Add(PlatformCliConnection.Connect(operation.Id, new CliKey(operation.Account, operation.Secret)));
        return Task.FromResult(Result<Unit>.Success(Unit.Value));
    }
}

[Operation("probe.cli_connect_moving", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ConnectMovingCli(Guid Id, string Tenant, string Account, [property: Secret] string Secret) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ConnectMovingCliHandler(ICliConnections connections) : IOperationHandler<ConnectMovingCli, Unit>
{
    public Task<Result<Unit>> HandleAsync(ConnectMovingCli operation, OperationContext context, CancellationToken ct)
    {
        connections.Add(MovingCliConnection.Connect(operation.Id, operation.Tenant, new CliKey(operation.Account, operation.Secret)));
        return Task.FromResult(Result<Unit>.Success(Unit.Value));
    }
}

[Operation("probe.cli_start", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record StartCliRun(string Tenant, string Key, Guid Connection, HandoverMode Mode) : IOperation<long>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class StartCliRunHandler(IJobs jobs) : IOperationHandler<StartCliRun, long>
{
    public async Task<Result<long>> HandleAsync(StartCliRun operation, OperationContext context, CancellationToken ct) =>
        (await jobs.StartAsync(new HandoverInput(operation.Key, operation.Connection, operation.Mode),
            new JobOptions(Queue: "handover", MaxAttempts: 1) { Timeout = TimeSpan.FromSeconds(60) }, ct)).JobId;
}

[Operation("probe.cli_start_platform", "platform", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true)]
public sealed record StartPlatformCliRun(string Key, Guid Connection, HandoverMode Mode) : IOperation<long>;

internal sealed class StartPlatformCliRunHandler(IJobs jobs) : IOperationHandler<StartPlatformCliRun, long>
{
    public async Task<Result<long>> HandleAsync(StartPlatformCliRun operation, OperationContext context, CancellationToken ct) =>
        (await jobs.StartAsync(new HandoverInput(operation.Key, operation.Connection, operation.Mode),
            new JobOptions(Queue: "handover", MaxAttempts: 1) { Timeout = TimeSpan.FromSeconds(60) }, ct)).JobId;
}

[Operation("probe.cli_start_unscoped", "system", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Unscoped = true)]
public sealed record StartUnscopedCliRun(string Key, Guid Connection) : IOperation<long>;

internal sealed class StartUnscopedCliRunHandler(IJobs jobs) : IOperationHandler<StartUnscopedCliRun, long>
{
    public async Task<Result<long>> HandleAsync(StartUnscopedCliRun operation, OperationContext context, CancellationToken ct) =>
        (await jobs.StartAsync(new HandoverInput(operation.Key, operation.Connection, HandoverMode.Opens),
            new JobOptions(Queue: "handover", MaxAttempts: 1) { Timeout = TimeSpan.FromSeconds(60) }, ct)).JobId;
}

/// <summary>A CLI run now, from an operation's handler, with the connection it loads.</summary>
[Port]
public interface ICliNow
{
    Task<Result<string>> RunAsync(Sealed<CliKey> key, bool region, CancellationToken ct);
}

[Adapter(TakesCredentials = true)]
internal sealed class CliNow(ICredentialHandover handover) : ICliNow
{
    public async Task<Result<string>> RunAsync(Sealed<CliKey> key, bool region, CancellationToken ct)
    {
        IReadOnlyList<Expression<Func<CliKey, string?>>> members = region ? [k => k.Region] : [k => k.Account, k => k.Secret];
        try
        {
            return await handover.OpenAsync(this, key, members,
                (handed, t) => Task.FromResult(Result<string>.Success(region ? $"in {handed.Of(k => k.Region)}" : $"{handed.Of(k => k.Account)}:{handed.Of(k => k.Secret)}")), ct);
        }
        catch (InvalidOperationException e)
        {
            return $"refused: {e.Message}";
        }
    }
}

public enum CliNowMode
{
    /// <summary>The connection loaded whole.</summary>
    Loaded,

    /// <summary>Loaded untracked.</summary>
    Untracked,

    /// <summary>Its column selected alone.</summary>
    Projected,

    /// <summary>Its region, which it may not have.</summary>
    Region,

    /// <summary>Kept from an earlier operation.</summary>
    Kept,
}

[Operation("probe.cli_now", "member", Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record RunCliNow(string Tenant, Guid Connection, CliNowMode Mode = CliNowMode.Loaded) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class RunCliNowHandler(ICliConnections connections, ICliNow cli) : IOperationHandler<RunCliNow, string>
{
    /// <summary>Each connection's credential as an earlier operation loaded it, kept past it.</summary>
    private static readonly ConcurrentDictionary<Guid, Sealed<CliKey>> Kept = new();

    public async Task<Result<string>> HandleAsync(RunCliNow operation, OperationContext context, CancellationToken ct)
    {
        var key = operation.Mode switch
        {
            CliNowMode.Projected => await connections.Tenants.Where(c => c.Id == operation.Connection).Select(c => c.Key).SingleAsync(ct),
            CliNowMode.Untracked => (await connections.Tenants.AsNoTracking().SingleAsync(c => c.Id == operation.Connection, ct)).Key,
            CliNowMode.Kept => Kept[operation.Connection],
            _ => (await connections.Tenants.SingleAsync(c => c.Id == operation.Connection, ct)).Key,
        };
        Kept.TryAdd(operation.Connection, key);
        return await cli.RunAsync(key, operation.Mode == CliNowMode.Region, ct);
    }
}

/// <summary>Reads only, so its handler isn't one a credential is handed in.</summary>
[Operation("probe.cli_now_read", "member")]
public sealed record ReadCliNow(string Tenant, Guid Connection) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ReadCliNowHandler(ICliConnections connections, ICliNow cli) : IOperationHandler<ReadCliNow, string>
{
    public async Task<Result<string>> HandleAsync(ReadCliNow operation, OperationContext context, CancellationToken ct) =>
        await cli.RunAsync((await connections.Tenants.SingleAsync(c => c.Id == operation.Connection, ct)).Key, false, ct);
}

/// <summary>Connects, flushes, reads the connection back and hands it, all in the operation that sealed it.</summary>
[Operation("probe.cli_connect_and_run", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record ConnectAndRunCli(Guid Id, string Tenant, string Account, [property: Secret] string Secret) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ConnectAndRunCliHandler(ICliConnections connections, IFlush flush, ICliNow cli) : IOperationHandler<ConnectAndRunCli, string>
{
    public async Task<Result<string>> HandleAsync(ConnectAndRunCli operation, OperationContext context, CancellationToken ct)
    {
        connections.Add(CliConnection.Connect(operation.Id, operation.Tenant, new CliKey(operation.Account, operation.Secret)));
        await flush.FlushAsync(ct);
        var reread = await connections.Tenants.AsNoTracking().SingleAsync(c => c.Id == operation.Id, ct);
        return await cli.RunAsync(reread.Key, false, ct);
    }
}
