using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.Identity;

/// <summary>
/// The identity login's pool, where third-party clients consent or guests merge, as a Host starts: sign-in's sweep holds a
/// connection for its whole run while it takes another (a guest's turn among them), as a consent does for its turn, so in a pool
/// of two, the least another login's ceiling leaves, the two wait on each other until the pool's timeout. A guest's merge does
/// all it does in its turn on the turn's own connection.
/// </summary>
internal sealed class IdentityCeilingAtStart : ILeveeStartCheck
{
    public const int Least = 4;

    public static IdentityCeilingAtStart Instance { get; } = new();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        if (services.GetService<LeveeIdentityOptions>() is not { } options || options.ThirdParty is null && options.SignIn.Guest is null)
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
            ? [IdentityChecks.CeilingUnderLeast.Format(made.Login, pool, Least, Least - 1)]
            : []);
    }
}
