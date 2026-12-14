using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.Identity;

/// <summary>
/// The identity login's pool, as a Host starts. Two at least, however its size was set: a web's refresh, admitted to hold one in
/// its session's turn, takes another for its checks (<see cref="HeldConnections"/> admits one fewer than the pool, and never
/// none). Where a ceiling holds it and third-party clients consent or guests merge, three at least, so the sweep's run and a
/// consent's turn, each holding one while it takes another, are admitted beside each other, and a guest's turn, which does all
/// it does on its own connection, still finds one.
/// </summary>
internal sealed class IdentityCeilingAtStart : ILeveeStartCheck
{
    public const int Least = 4;

    public static IdentityCeilingAtStart Instance { get; } = new();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        if (services.GetService<LeveeIdentityOptions>() is not { } options)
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
        // The pool the stores take from, whatever set it: the ceiling, the app's builder, or a source registered in the default's place.
        var settings = new NpgsqlConnectionStringBuilder(identity.ConnectionString);
        var made = DatabaseTls.Made.TryGetValue(identity, out var found) ? found : null;
        var login = made?.Login ?? IdentitySchema.Login;
        if (settings.Pooling && settings.MaxPoolSize < 2)
        {
            return Task.FromResult<IReadOnlyList<string>>([IdentityChecks.PoolUnderTwo.Format(login, settings.MaxPoolSize)]);
        }
        return Task.FromResult<IReadOnlyList<string>>((options.ThirdParty is not null || options.SignIn.Guest is not null) && made?.Ceiling is not null
            && settings.MaxPoolSize < Least - 1
            ? [IdentityChecks.CeilingUnderLeast.Format(login, settings.MaxPoolSize, Least, Least - 1)]
            : []);
    }
}
