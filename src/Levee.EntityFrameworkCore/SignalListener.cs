using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>Where a Host listens for change signals: the data source handed to AddLeveePostgres's <c>listen</c>, or the context's own connection.</summary>
internal static class SignalListener
{
    /// <summary>The key of the listener's <see cref="NpgsqlDataSource"/>, registered only where the app hands one.</summary>
    public const string DataSource = "Levee.EntityFrameworkCore:listen";

    /// <summary>
    /// Why listening on <paramref name="listener"/>, or on <paramref name="db"/>'s connection where none is handed, holds no
    /// LISTEN: a declared transaction pool. Null where it holds.
    /// </summary>
    public static string? Pooled<TContext>(NpgsqlDataSource? listener, DbContext db, IServiceProvider services)
        where TContext : DbContext
    {
        if (listener is not null)
        {
            return TransactionPools.Holds(listener, services, out var login)
                ? SignalListenerChecks.Pooled.Format($"the data source AddLeveePostgres<{typeof(TContext).Name}> was handed to listen on", login, typeof(TContext).Name)
                : null;
        }
        return TransactionPools.Holds(DatabaseTls.Of(db), services, out var pooled)
            ? SignalListenerChecks.Pooled.Format($"{typeof(TContext).Name}'s own connection", pooled, typeof(TContext).Name)
            : null;
    }
}

/// <summary>
/// The signal listener, as a Host starts, where its catalog declares a subscription (only a subscription watches): a
/// declared transaction pool loses the LISTEN between transactions, and every signal with it, without an error; a listener
/// handed by the app is made here, so what it lacks is named now, not at the first watch; and its pool holds the LISTEN
/// beside readiness's probe.
/// </summary>
internal sealed class ListenerAtStart<TContext> : ILeveeStartCheck
    where TContext : DbContext
{
    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        if (services.GetService<OperationCatalog>()?.All.Any(o => o.Streams) != true)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
        NpgsqlDataSource? listener;
        try
        {
            listener = services.GetKeyedService<NpgsqlDataSource>(SignalListener.DataSource);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            return Task.FromResult<IReadOnlyList<string>>([e.Message]);
        }
        if (listener is not null && new NpgsqlConnectionStringBuilder(listener.ConnectionString) is { Pooling: true, MaxPoolSize: < 2 } settings)
        {
            return Task.FromResult<IReadOnlyList<string>>([SignalListenerChecks.PoolUnderTwo.Format(typeof(TContext).Name, settings.MaxPoolSize)]);
        }
        string? problem;
        try
        {
            problem = SignalListener.Pooled<TContext>(listener, services.GetRequiredService<TContext>(), services);
        }
        // What the context lacks (a setting, a connection string) is the other checks' to name, as they reach it.
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
        return Task.FromResult<IReadOnlyList<string>>(problem is null ? [] : [problem]);
    }
}

internal static class SignalListenerChecks
{
    public static readonly StartupCheck Pooled = new("Subscriptions",
        "Signals are listened for on {0}, the {1} login's, which Postgres:Logins:{1}:PoolMode declares a pooler in transaction mode: "
        + "it hands the backend to another client between transactions, and the LISTEN goes with it, so no subscription hears a change. "
        + "Fix: listen on a login reached at Postgres itself, the same database: AddLeveePostgres<{2}>(listen: _ => "
        + "LeveeDataSource.Create(builder.Configuration, builder.Environment, \"<YourDirectLogin>\")), its settings under "
        + "Postgres:Logins:<YourDirectLogin> with no PoolMode and its Host and Port Postgres's own, not the pooler's.");

    public static readonly StartupCheck PoolUnderTwo = new("Subscriptions",
        "The data source AddLeveePostgres<{0}> was handed to listen on pools {1} connection, and the LISTEN holds it for as long as the "
        + "Host runs, so readiness's probe of it waits for one that never comes. Fix: leave its pool at two or more: "
        + "LeveeDataSource.Create(builder.Configuration, builder.Environment, \"<YourDirectLogin>\") without a Maximum Pool Size, or "
        + "o => o.Builder = b => b.ConnectionStringBuilder.MaxPoolSize = 2.");
}
