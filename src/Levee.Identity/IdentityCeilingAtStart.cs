using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.Identity;

/// <summary>
/// The identity login's pool, where third-party clients consent, as a Host starts: sign-in's sweep holds a connection for its
/// whole run while it takes another, as a consent does for its turn, so in a pool of two, the least another login's ceiling
/// leaves, the two wait on each other until the pool's timeout.
/// </summary>
internal sealed class IdentityCeilingAtStart : IStartCheck
{
    public const int Least = 4;

    public static IdentityCeilingAtStart Instance { get; } = new();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        if (services.GetService<LeveeIdentityOptions>()?.ThirdParty is null)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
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
        // Where a ceiling is set, the pool the stores take from, whatever set it under that: the ceiling, or a builder of a
        // source registered in the default's place. Unset, nothing changes.
        var pool = new NpgsqlConnectionStringBuilder(identity.ConnectionString).MaxPoolSize;
        return Task.FromResult<IReadOnlyList<string>>(DatabaseTls.Made.TryGetValue(identity, out var made) && made.Ceiling is not null && pool < Least - 1
            ? [IdentityChecks.CeilingUnderLeast.Format(IdentitySchema.Login, pool, Least, Least - 1)]
            : []);
    }
}
