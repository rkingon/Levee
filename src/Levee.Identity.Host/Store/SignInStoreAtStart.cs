using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.Identity;

/// <summary>
/// Sign-in's store, as a Host starts: what the newest migration of each of its contexts made is there, read through the
/// identity login from the catalog alone, which every role reads (the migrations' history is the owner's). A store a later
/// release migrated further holds it too. What the role may do with each table is readiness's to say.
/// </summary>
internal sealed class SignInStoreAtStart : ILeveeStartCheck
{
    public static SignInStoreAtStart Instance { get; } = new();

    /// <summary>
    /// The newest migration of each of sign-in's contexts, what it made, and a catalog query answering whether that's there. The
    /// next migration of a context moves its line here, and keeps what an earlier release's line reads (a name renamed would
    /// refuse that release's Hosts on the newer store).
    /// </summary>
    internal static readonly (Type Context, string Migration, string Made, string Present)[] Newest =
    [
        (typeof(LeveeUsersDb), "20261220000000_ChallengeLifecycle", "the first-party challenges' lifecycle constraints", $"""
            select count(*) = 3 from pg_constraint k join pg_class c on c.oid = k.conrelid join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = '{IdentitySchema.Name}' and c.relname = 'levee_sign_in_challenges'
              and k.conname in ('levee_sign_in_challenges_attempts', 'levee_sign_in_challenges_verified', 'levee_sign_in_challenges_redeemed')
            """),
        (typeof(LeveeIdentityServerDb), "20261206164405_Server", "OpenIddict's tables", $"""
            select count(*) = 4 from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = '{IdentitySchema.Name}' and c.relkind = 'r'
              and c.relname in ('OpenIddictApplications', 'OpenIddictAuthorizations', 'OpenIddictScopes', 'OpenIddictTokens')
            """),
    ];

    public async Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        if (services.GetService<LeveeIdentityOptions>() is null)
        {
            return [];
        }
        NpgsqlDataSource identity;
        try
        {
            identity = services.GetRequiredKeyedService<NpgsqlDataSource>(IdentitySchema.Login);
        }
        // What it lacks (a setting) is the other checks' to name, as they reach it.
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            return [];
        }
        var missing = new List<string>();
        try
        {
            await using var command = identity.CreateCommand("select " + string.Join(", ", Newest.Select(n => $"({n.Present})")));
            await using var reader = await command.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            for (var i = 0; i < Newest.Length; i++)
            {
                if (!reader.GetBoolean(i))
                {
                    missing.Add($"{Newest[i].Made} ({Newest[i].Migration})");
                }
            }
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            return [SignInStoreChecks.Unchecked.Format(IdentitySchema.Login, e.Message)];
        }
        return missing.Count == 0 ? [] : [SignInStoreChecks.Unmigrated.Format(string.Join("; ", missing))];
    }
}

internal static class SignInStoreChecks
{
    public static readonly StartupCheck Unmigrated = new("Sign-in",
        "Sign-in's store in this database lacks what its newest migrations make: {0}, so a sign-in that needs it would fail. "
        + "Fix: run the Tool as every deploy runs it, before the Hosts: as the owner, LeveeIdentitySetup.MigrateAsync(owner, ct), then "
        + "LeveeIdentitySetup.Grants(\"identity\").");

    public static readonly StartupCheck Unchecked = new("Sign-in",
        "Sign-in's store couldn't be checked as the Host started, connecting as the {0} login ({1}), so whether it's migrated is unknown, "
        + "and the Host doesn't start. Fix: start the Host once the database is reachable as that login (Postgres:Logins:{0}) and the Tool "
        + "has migrated sign-in's store, LeveeIdentitySetup.MigrateAsync(owner, ct) then LeveeIdentitySetup.Grants(\"identity\") as the owner.");
}
