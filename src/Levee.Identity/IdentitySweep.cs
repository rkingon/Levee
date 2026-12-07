using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using OpenIddict.Abstractions;

namespace Levee.Identity;

/// <summary>
/// Sign-in's own sweep, every ten minutes on one replica at a time (a session advisory lock on the identity role's
/// connection), as the identity role: codes past their hour, guests unused past their lifetime, promotions decided and not
/// finished, tokens of guests gone, and OpenIddict's own expired tokens and authorizations. Stops between steps on shutdown.
/// </summary>
internal sealed partial class IdentitySweep(IServiceScopeFactory scopes, [FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity,
    SignInMethods methods, TimeProvider time, ILogger<IdentitySweep> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(10);

    private const long Lock = 0x4c65766565_5357; // "LeveeSW"

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, time);
        do
        {
            try
            {
                await SweepAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException)
            {
                LogFailed(log, e);
            }
        }
        while (await Next(timer, stoppingToken));
    }

    private static async Task<bool> Next(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>One sweep, if no other replica is sweeping.</summary>
    internal async Task SweepAsync(CancellationToken ct)
    {
        await using var connection = await identity.OpenConnectionAsync(ct);
        await using (var take = new NpgsqlCommand($"select pg_try_advisory_lock({Lock})", connection))
        {
            if (!(bool)(await take.ExecuteScalarAsync(ct))!)
            {
                return;
            }
        }
        try
        {
            var now = time.GetUtcNow();
            await using (var codes = new NpgsqlCommand("delete from identity.levee_sign_in_codes where created_at < $1", connection))
            {
                codes.Parameters.Add(new() { Value = now.AddHours(-1) });
                await codes.ExecuteNonQueryAsync(ct);
            }
            await using var scope = scopes.CreateAsyncScope();
            await ResumeAsync(scope.ServiceProvider, now, ct);
            await ExpireGuestsAsync(scope.ServiceProvider, connection, now, ct);
            ct.ThrowIfCancellationRequested();
            await scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>().PruneAsync(now.AddDays(-1), ct);
            await scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>().PruneAsync(now.AddDays(-1), ct);
        }
        finally
        {
            await using var release = new NpgsqlCommand($"select pg_advisory_unlock({Lock})", connection);
            await release.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    // A promotion decided a while ago and not finished (a stop between its steps): finished now.
    private static async Task ResumeAsync(IServiceProvider services, DateTimeOffset now, CancellationToken ct)
    {
        var guests = services.GetRequiredService<GuestStore>();
        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        var accounts = services.GetRequiredService<Accounts>();
        foreach (var pending in await guests.PendingAsync(now.AddMinutes(-5), ct))
        {
            ct.ThrowIfCancellationRequested();
            if (await users.FindByIdAsync(pending.Subject) is { } guest)
            {
                await accounts.ResumeAsync(pending, guest, ct);
            }
        }
    }

    // A guest unused past its lifetime (no token of its own unexpired), with no promotion decided, is removed, its row kept an
    // hour more for its client's quota; tokens a guest gone still holds (one issued as it went) are revoked.
    private async Task ExpireGuestsAsync(IServiceProvider services, NpgsqlConnection connection, DateTimeOffset now, CancellationToken ct)
    {
        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        var tokens = services.GetRequiredService<IOpenIddictTokenManager>();
        var idle = new List<string>();
        await using (var find = new NpgsqlCommand("""
            select g.subject from identity.levee_guests g
            where g.member is null and g.promoted_at is null and g.deleted_at is null and g.created_at < $1
              and not exists (select 1 from identity."OpenIddictTokens" t where t."Subject" = g.subject and t."Status" = 'valid' and t."ExpirationDate" > $2)
            limit 500
            """, connection))
        {
            find.Parameters.Add(new() { Value = now - methods.GuestLifetime });
            find.Parameters.Add(new() { Value = now.UtcDateTime });
            await using var reader = await find.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                idle.Add(reader.GetString(0));
            }
        }
        foreach (var subject in idle)
        {
            ct.ThrowIfCancellationRequested();
            // Only if it's still idle and undecided as it's removed: a promotion that began since keeps it.
            await using var gone = new NpgsqlCommand("""
                update identity.levee_guests set deleted_at = $2 where subject = $1 and member is null and promoted_at is null and deleted_at is null
                """, connection);
            gone.Parameters.Add(new() { Value = subject });
            gone.Parameters.Add(new() { Value = now });
            if (await gone.ExecuteNonQueryAsync(ct) == 1 && await users.FindByIdAsync(subject) is { } user)
            {
                await users.DeleteAsync(user);
            }
        }
        var orphaned = new List<string>();
        await using (var find = new NpgsqlCommand("""
            select distinct t."Subject" from identity."OpenIddictTokens" t join identity.levee_guests g on g.subject = t."Subject"
            where t."Status" = 'valid' and (g.deleted_at is not null or g.promoted_at is not null and g.member <> g.subject)
            """, connection))
        {
            await using var reader = await find.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                orphaned.Add(reader.GetString(0));
            }
        }
        foreach (var subject in orphaned)
        {
            await tokens.RevokeBySubjectAsync(subject, ct);
        }
        await using var forget = new NpgsqlCommand("delete from identity.levee_guests where (deleted_at < $1 or promoted_at < $1)", connection);
        forget.Parameters.Add(new() { Value = now.AddHours(-1) });
        await forget.ExecuteNonQueryAsync(ct);
    }

    [LoggerMessage(LogLevel.Warning, "Sign-in's sweep failed; it runs again in ten minutes.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
