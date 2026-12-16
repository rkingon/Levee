using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.Identity;

/// <summary>
/// The identity login's data source, as a Host with sign-in starts: sign-in's sweep, and a consent's turn, hold a session
/// advisory lock across what they run on one connection, and through a declared transaction pool each statement may be
/// another backend's, the lock left held on one another client is handed.
/// </summary>
internal sealed class IdentityPoolAtStart : ILeveeStartCheck
{
    public static IdentityPoolAtStart Instance { get; } = new();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        NpgsqlDataSource identity;
        try
        {
            identity = services.GetRequiredKeyedService<NpgsqlDataSource>(IdentitySchema.Login);
        }
        // What it lacks (a setting) is the other checks' to name, as they reach it.
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
        return Task.FromResult<IReadOnlyList<string>>(TransactionPools.Holds(identity, services, out var login)
            ? [IdentityPoolChecks.Pooled.Format(login)]
            : []);
    }
}

internal static class IdentityPoolChecks
{
    public static readonly StartupCheck Pooled = new("Sign-in",
        "Sign-in's data source is the {0} login's, which Postgres:Logins:{0}:PoolMode declares a pooler in transaction mode: its sweep, "
        + "and a consent's turn, hold a session lock across what they run on one connection, and the pooler hands the backend to another "
        + "client between transactions, the lock still held on it. Fix: reach Postgres itself for the identity login, the same database: "
        + "Postgres:Logins:identity:Host and :Port Postgres's own, not the pooler's, with no PoolMode. The app's login stays behind the pooler.");
}
