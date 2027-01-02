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
/// connection), as the identity role: codes past their hour, registrations whose code never came, guests unused past their
/// lifetime, guests' moves left under way, provisionings not sent, tokens of guests gone, accounts ended and not yet finished, and
/// OpenIddict's own expired tokens and authorizations. Stops between steps on shutdown.
/// </summary>
internal sealed partial class IdentitySweep(IServiceScopeFactory scopes, [FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity,
    SignInMethods methods, TimeProvider time, IHostApplicationLifetime lifetime, SweepTurns turns, HeldConnections held, ILogger<IdentitySweep> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(10);

    private const long Lock = 0x4c65766565_5357; // "LeveeSW"

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Not before the Host has started: one refused by a check made as it listens is disposed without being stopped, and a
        // sweep begun before then would fail on what's being disposed, logged beside the refusal as if the database had.
        using (var started = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStarted, stoppingToken))
        {
            await Task.Delay(Timeout.Infinite, started.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        if (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        using var timer = new PeriodicTimer(Every, time);
        do
        {
            try
            {
                await TurnAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
        while (await Next(timer, stoppingToken));
    }

    /// <summary>One turn, as the loop takes it: its end is what the sweep's readiness reads.</summary>
    internal async Task TurnAsync(CancellationToken ct)
    {
        try
        {
            var swept = await SweepAsync(ct);
            turns.Returned(time.GetUtcNow(), swept);
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException)
        {
            turns.Failed(time.GetUtcNow());
            LogFailed(log, e);
        }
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

    /// <summary>One sweep, if no other replica is sweeping: false when another was.</summary>
    internal async Task<bool> SweepAsync(CancellationToken ct)
    {
        await using var admitted = await held.AdmitAsync(ct);
        await using var connection = await identity.OpenConnectionAsync(ct);
        await using (var take = new NpgsqlCommand($"select pg_try_advisory_lock({Lock})", connection))
        {
            if (!(bool)(await take.ExecuteScalarAsync(ct))!)
            {
                return false;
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
            await SignInChallengeStore.SweepAsync(connection, now, ct);
            await using var scope = scopes.CreateAsyncScope();
            await ResumeAsync(scope.ServiceProvider, now, ct);
            await scope.ServiceProvider.GetRequiredService<GuestMoveStore>().SweepAsync(connection, methods.GuestLifetime, ct);
            await scope.ServiceProvider.GetRequiredService<Registrations>().SweepAsync(now, ct);
            await ExpireGuestsAsync(scope.ServiceProvider, connection, now, ct);
            await ForgetClientsAsync(scope.ServiceProvider, connection, ct);
            await WebSessions.SweepAsync(connection, now, ct);
            await WebRefreshes.SweepAsync(connection, now, scope.ServiceProvider.GetRequiredService<LeveeIdentityOptions>().RefreshTokenLifetime, ct);
            await AccountEndings.RetryAsync(connection, now, ct);
            await scope.ServiceProvider.GetRequiredService<SessionEnds>().RetryAsync(ct);
            await scope.ServiceProvider.GetRequiredService<Provisionings>().RetryAsync(ct);
            ct.ThrowIfCancellationRequested();
            await scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>().PruneAsync(now.AddDays(-1), ct);
            await scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>().PruneAsync(now.AddDays(-1), ct);
        }
        finally
        {
            await using var release = new NpgsqlCommand($"select pg_advisory_unlock({Lock})", connection);
            await release.ExecuteNonQueryAsync(CancellationToken.None);
        }
        return true;
    }

    // A guest's move begun a while ago and not settled (a stop, or a failure that may pass): settled now, by its claim; never
    // given up on, since the claim always says what happened.
    internal static async Task ResumeAsync(IServiceProvider services, DateTimeOffset now, CancellationToken ct, int page = 100)
    {
        var store = services.GetRequiredService<GuestMoveStore>();
        var moves = services.GetRequiredService<GuestMoves>();
        var settled = now - SignInCaller.Settle;
        await SweepPages.VisitAsync<GuestMove>((after, size, token) => store.UnderWayAsync(settled, after?.Id, size, token),
            (move, token) => moves.SettleAsync(move, token), page, ct);
    }

    // A guest unused past its lifetime (not started, or come back to by a 0.14 link, since, and no token of its own unexpired),
    // with no move of it under way, is removed, its row kept an hour more for its client's quota; tokens a guest gone still
    // holds (one issued as it went) are revoked. Whether it's still live is read again as it's removed.
    private const string Live = """
        g.member is null and g.promoted_at is null and g.deleted_at is null
        and (coalesce(g.used_at, g.created_at) >= @cutoff
             or exists (select 1 from identity."OpenIddictTokens" t where t."Subject" = g.subject and t."Status" = 'valid' and t."ExpirationDate" > @now))
        """;

    private async Task ExpireGuestsAsync(IServiceProvider services, NpgsqlConnection connection, DateTimeOffset now, CancellationToken ct)
    {
        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        var tokens = services.GetRequiredService<IOpenIddictTokenManager>();
        var idle = new List<(string Subject, long Revision)>();
        await using (var find = new NpgsqlCommand($"""
            select g.subject, g.revision from identity.levee_guests g
            where g.promoted_at is null and g.deleted_at is null and not ({Live})
              and not exists (select from identity.levee_guest_moves m where m.guest = g.subject and m.state = 'moving')
            limit 500
            """, connection))
        {
            find.Parameters.AddWithValue("cutoff", now - methods.GuestLifetime);
            find.Parameters.AddWithValue("now", now.UtcDateTime);
            await using var reader = await find.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                idle.Add((reader.GetString(0), reader.GetInt64(1)));
            }
        }
        foreach (var (subject, revision) in idle)
        {
            ct.ThrowIfCancellationRequested();
            // Only if it's still idle as it's removed, at the revision it was found at: a move begun since advances it, as its row
            // is locked, so the two are never both.
            await using var gone = new NpgsqlCommand($"""
                update identity.levee_guests g set deleted_at = @at
                where g.subject = @subject and g.revision = @revision and g.promoted_at is null and g.deleted_at is null and not ({Live})
                """, connection);
            gone.Parameters.AddWithValue("subject", subject);
            gone.Parameters.AddWithValue("revision", revision);
            gone.Parameters.AddWithValue("at", now);
            gone.Parameters.AddWithValue("cutoff", now - methods.GuestLifetime);
            gone.Parameters.AddWithValue("now", now.UtcDateTime);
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
        // An account a removal marked and didn't delete (a stop between the two, a delete that failed): deleted now, its row kept
        // until it is, so the merge it finished is still reported done and nothing is sent again.
        var undeleted = new List<string>();
        await using (var find = new NpgsqlCommand("""
            select g.subject from identity.levee_guests g join identity."AspNetUsers" u on u."Id" = g.subject where g.deleted_at is not null limit 500
            """, connection))
        {
            await using var reader = await find.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                undeleted.Add(reader.GetString(0));
            }
        }
        foreach (var subject in undeleted)
        {
            ct.ThrowIfCancellationRequested();
            if (await users.FindByIdAsync(subject) is { } user)
            {
                await users.DeleteAsync(user);
            }
        }
        await using var forget = new NpgsqlCommand("""
            delete from identity.levee_guests g where (g.deleted_at < $1 or g.promoted_at < $1)
              and not (g.deleted_at is not null and exists (select 1 from identity."AspNetUsers" u where u."Id" = g.subject))
            """, connection);
        forget.Parameters.Add(new() { Value = now.AddHours(-1) });
        await forget.ExecuteNonQueryAsync(ct);
    }

    // Third-party clients no one has used for their lifetime, and consents asked for and never answered: gone, with what they held.
    private static async Task ForgetClientsAsync(IServiceProvider services, NpgsqlConnection connection, CancellationToken ct)
    {
        if (services.GetService<LeveeIdentityOptions>()?.ThirdParty is not { } thirdParty)
        {
            return;
        }
        var store = services.GetRequiredService<ThirdPartyStore>();
        var applications = services.GetRequiredService<IOpenIddictApplicationManager>();
        await store.SweepAsync(ct);
        foreach (var clientId in await store.UnusedAsync(thirdParty.UnusedClientLifetime, ct))
        {
            ct.ThrowIfCancellationRequested();
            // Under the turn its staff connections are made under, still unused: none is made meanwhile that this misses. Taken on
            // the sweep's own connection, whose admission it already holds.
            await using var turn = await ThirdPartyStore.TurnOnAsync(connection, ThirdPartyStore.StaffTurn(clientId), ct);
            if (!await store.UnusedAsync(clientId, thirdParty.UnusedClientLifetime, ct))
            {
                continue;
            }
            if (await applications.FindByClientIdAsync(clientId, ct) is { } application && ThirdParty.Kind(await applications.GetPropertiesAsync(application, ct)) is not null)
            {
                // Its consents go with it: a staff connection's row ends first, as any revocation ends it.
                await services.GetRequiredService<StaffConnectionEnds>().EndAllAsync(clientId, ct);
                await applications.DeleteAsync(application, ct);
            }
            await store.ForgetAsync(clientId, ct);
        }
    }

    [LoggerMessage(LogLevel.Warning, "Sign-in's sweep failed; it runs again in ten minutes.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
