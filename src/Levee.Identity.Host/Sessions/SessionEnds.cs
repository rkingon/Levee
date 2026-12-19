using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Levee.Identity;

/// <summary>
/// A provider sign-in (<c>sid</c>) ended for every client it reached, in <c>identity.levee_ended_sessions</c>: by a web
/// revoking its refresh token, or by its person signing out, which tells the app's declared operation once
/// (<see cref="SignInMethods.SignsOut{TOperation}"/>). Every token carrying an ended sid is refused as it's used.
/// </summary>
internal sealed partial class SessionEnds(LeveeUsersDb db, SignInMethods methods, Dispatcher dispatcher, LeveeOptions levee, TimeProvider time,
    ILogger<SessionEnds> log)
{
    /// <summary>The key the app's sign-out operation is sent under: one send per session, whoever asks again.</summary>
    public static string Key(string session) => "levee.signed-out:" + session;

    public async Task<bool> EndedAsync(string session, CancellationToken ct) =>
        await db.Database.SqlQuery<bool>($"select exists (select from identity.levee_ended_sessions where session = {session}) as \"Value\"").SingleAsync(ct);

    /// <summary>
    /// <paramref name="session"/>'s person signed out, confirmed: ended if it wasn't, recorded as signed out, and the app's
    /// operation told, unless it already was.
    /// </summary>
    public async Task SignedOutAsync(string subject, string session, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await db.Database.ExecuteSqlAsync($"""
            insert into identity.levee_ended_sessions as e (session, subject, ended_at, signed_out_at) values ({session}, {subject}, {now}, {now})
            on conflict (session) do update set signed_out_at = coalesce(e.signed_out_at, excluded.signed_out_at)
            """, ct);
        await TellAsync(subject, session, ct);
    }

    /// <summary>
    /// <paramref name="session"/>'s person signed out, recorded within <paramref name="transaction"/> (the write that ends it), so
    /// the app's operation is told even if nothing after the commit runs: by <see cref="TellAsync"/> then, or the sweep.
    /// </summary>
    public static async Task RecordSignedOutAsync(Npgsql.NpgsqlConnection connection, Npgsql.NpgsqlTransaction transaction, string subject, string session,
        DateTimeOffset now, CancellationToken ct)
    {
        await using var command = new Npgsql.NpgsqlCommand("""
            insert into identity.levee_ended_sessions as e (session, subject, ended_at, signed_out_at) values ($1, $2, $3, $3)
            on conflict (session) do update set signed_out_at = coalesce(e.signed_out_at, excluded.signed_out_at)
            """, connection, transaction);
        command.Parameters.Add(new() { Value = session });
        command.Parameters.Add(new() { Value = subject });
        command.Parameters.Add(new() { Value = now });
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Each confirmed sign-out the app's operation wasn't told of (a failed send, a stop between), told now while the
    /// dispatcher still answers a send again from its first; past that it's never sent, and an operator is told. A lifetime
    /// that leaves no sweep inside that window refuses the start (<see cref="SignInCaller.ShortestLifetime"/>), so each sweep
    /// visits every one settled, page after page, each once: a send that fails waits for the next sweep, not the rest.
    /// </summary>
    public async Task RetryAsync(CancellationToken ct, int page = 100)
    {
        if (methods.SignOut is null)
        {
            return;
        }
        var settled = time.GetUtcNow() - SignInCaller.Settle;
        await SweepPages.VisitAsync<Untold>(async (after, size, token) => await db.Database.SqlQuery<Untold>($"""
                select subject as "Subject", session as "Session", signed_out_at as "SignedOutAt" from identity.levee_ended_sessions
                where signed_out_at is not null and told_at is null and stranded_at is null and signed_out_at < {settled}
                  and (signed_out_at, session) > ({after?.SignedOutAt ?? DateTimeOffset.UnixEpoch}, {after?.Session ?? ""})
                order by signed_out_at, session limit {size}
                """).ToListAsync(token),
            (row, token) => TellAsync(row.Subject, row.Session, token), page, ct);
    }

    /// <summary>The app's operation told of a sign-out recorded, unless it already was.</summary>
    public async Task TellAsync(string subject, string session, CancellationToken ct)
    {
        if (methods.SignOut is not { } signOut)
        {
            return;
        }
        // Held to the window as each send is about to go, whichever path asks: past it, the dispatcher's key no longer
        // answers a send that committed before as its first.
        var stranded = await db.Database.SqlQuery<bool>($"""
            update identity.levee_ended_sessions set stranded_at = {time.GetUtcNow()}
            where session = {session} and signed_out_at is not null and told_at is null and stranded_at is null
              and signed_out_at < {time.GetUtcNow() - SignInCaller.ReplayWindow(levee)}
            returning true as "Value"
            """).ToListAsync(ct);
        if (stranded.Count > 0)
        {
            LogStranded(log, session, subject);
            return;
        }
        if (!await db.Database.SqlQuery<bool>($"""
                select exists (select from identity.levee_ended_sessions
                  where session = {session} and signed_out_at is not null and told_at is null and stranded_at is null) as "Value"
                """).SingleAsync(ct))
        {
            return;
        }
        var operation = signOut.Make(new SessionEnded(subject, session));
        if (operation.GetType() != signOut.Operation)
        {
            LogMisplaced(log, operation.GetType().Name, signOut.Operation.Name);
            return;
        }
        var sent = await dispatcher.SendAsync(operation, SignInCaller.Principal, Key(session), ct);
        if (!sent.IsSuccess)
        {
            LogFailed(log, signOut.Operation.Name, session, sent.Error.Code, sent.Error.Message);
            return;
        }
        await db.Database.ExecuteSqlAsync($"update identity.levee_ended_sessions set told_at = {time.GetUtcNow()} where session = {session} and told_at is null", ct);
    }

    private sealed class Untold
    {
        public required string Subject { get; init; }

        public required string Session { get; init; }

        public required DateTimeOffset SignedOutAt { get; init; }
    }

    [LoggerMessage(LogLevel.Error, "o.SignIn.SignsOut made {Made}, not the declared {Declared}, so it isn't sent.")]
    private static partial void LogMisplaced(ILogger logger, string made, string declared);

    [LoggerMessage(LogLevel.Warning, "{Operation} for the session {Session} that signed out answered {Code}: {Message}; it's sent again by the provider's sweep.")]
    private static partial void LogFailed(ILogger logger, string operation, string session, string code, string message);

    [LoggerMessage(LogLevel.Error, "The session {Session} of {Subject} signed out longer ago than the dispatcher keeps its answer, and the app's sign-out "
        + "operation was never told, so it isn't sent: whatever it keeps for that session is for an operator to end.")]
    private static partial void LogStranded(ILogger logger, string session, string subject);
}

/// <summary>
/// The cookie of a sign-in that ended, as the request that found it ended read it: who it was and its session, kept for that
/// request alone, so a sign-out it's ending in still names who's signing out. It signs no one in.
/// </summary>
internal static class EndedCookie
{
    /// <summary>
    /// Kept by the cookie's validation just before it refuses the ended sign-in; as that refusal is answered, the cookie as its
    /// handler read it says who it was.
    /// </summary>
    public static void Keep(HttpContext http) => LeveeEvidence.Of(http).Pend(EndedSignIn.Key, new EndedSignIn());

    /// <summary>Who the ended sign-in the request's cookie refused was, for the sign-out that ends in it; null where none.</summary>
    public static (string Subject, string? Session)? Of(HttpContext http)
    {
        var userId = http.RequestServices.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.UserIdClaimType;
        return LeveeEvidence.Existing(http)?.Captures().LastOrDefault(c => c.Kind == EvidenceKind.EndedBrowser) is { } ended
            && ended.Claims().FindFirst(userId)?.Value is { Length: > 0 } subject && ended.Item(Accounts.SignInId) is { Length: > 0 } session
            ? (subject, session)
            : null;
    }
}
