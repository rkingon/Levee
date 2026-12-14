using System.Security.Cryptography;
using System.Text;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using OpenIddict.Abstractions;

namespace Levee.Identity;

/// <summary>
/// A guest's work to move into the person a web's sign-in proved, as <c>identity.levee_guest_moves</c> keeps it: recorded by
/// the web's merge, keyed by its transfer, and moved once.
/// </summary>
internal sealed record GuestMove(string Id, string Guest, string GuestSession, string Member, string Client, string? Promoter, string State, DateTimeOffset ExpiresAt)
{
    public const string Pending = "pending";
    public const string Moving = "moving";
    public const string Done = "done";
    public const string Abandoned = "abandoned";
    public const string Cancelled = "cancelled";

    /// <summary>Its guest was gone (moved by another sign-in, or removed) before it began: the person signs in without it.</summary>
    public const string Gone = "gone";
}

/// <summary>What a move came to.</summary>
internal enum Moved
{
    /// <summary>The guest's work is the member's.</summary>
    Done,

    /// <summary>The app's operation refused it, its claim burned: nothing of it committed, nor ever will.</summary>
    Abandoned,

    /// <summary>The guest's session the web carried it by ended first (signed out, or revoked): nothing moved.</summary>
    Ended,

    /// <summary>The guest was moved by another sign-in, or removed: nothing of this one's to move.</summary>
    Gone,

    /// <summary>Not settled now (another move of the guest under way, or a failure that may pass): asked again, it's settled then.</summary>
    Unsettled,

    /// <summary>Cancelled or past its time before it began: nothing moved.</summary>
    Over,

    /// <summary>Its web isn't registered to take it now (removed, changed, or no longer registered for guests): nothing moved.</summary>
    Unregistered,
}

/// <summary>
/// Guests' moves on the identity login: recorded pending, begun once under the guest's row (its session still the web's,
/// no other move of it under way), and settled by the app's claim alone.
/// </summary>
internal sealed class GuestMoveStore([FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity, TimeProvider time)
{
    private const string Columns = "id, guest, guest_session, member, client, promoter, state, expires_at";

    /// <summary>Records <paramref name="move"/> pending; one recorded under its id before (a retried proof) is answered instead.</summary>
    public async Task<GuestMove> RecordAsync(GuestMove move, CancellationToken ct)
    {
        await using (var insert = identity.CreateCommand("""
            insert into identity.levee_guest_moves (id, guest, guest_session, member, client, state, created_at, expires_at)
            values ($1, $2, $3, $4, $5, 'pending', $6, $7)
            on conflict (id) do nothing
            """))
        {
            insert.Parameters.Add(new() { Value = move.Id });
            insert.Parameters.Add(new() { Value = move.Guest });
            insert.Parameters.Add(new() { Value = move.GuestSession });
            insert.Parameters.Add(new() { Value = move.Member });
            insert.Parameters.Add(new() { Value = move.Client });
            insert.Parameters.Add(new() { Value = time.GetUtcNow() });
            insert.Parameters.Add(new() { Value = move.ExpiresAt });
            await insert.ExecuteNonQueryAsync(ct);
        }
        return await FindAsync(move.Id, ct) ?? throw new InvalidOperationException($"The guest's move {move.Id} was recorded and isn't there.");
    }

    public async Task<GuestMove?> FindAsync(string id, CancellationToken ct)
    {
        await using var command = identity.CreateCommand($"select {Columns} from identity.levee_guest_moves where id = $1");
        command.Parameters.Add(new() { Value = id });
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    /// <summary>
    /// The move that moved <paramref name="guest"/> by <paramref name="client"/>'s sign-in, if one did, whatever became of the guest
    /// since: a guest is moved once, and a web's guest is one browser's, so every later try of that web's is answered by it.
    /// </summary>
    public async Task<GuestMove?> DoneForAsync(string client, string guest, CancellationToken ct)
    {
        await using var command = identity.CreateCommand($"select {Columns} from identity.levee_guest_moves where guest = $1 and client = $2 and state = 'done' limit 1");
        command.Parameters.Add(new() { Value = guest });
        command.Parameters.Add(new() { Value = client });
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    /// <summary>
    /// <paramref name="id"/> begun, once: still pending and in time, the guest's session it carried still not ended, its guest
    /// live under its row's lock, and no other move of the guest under way; the guest's revision advanced, so the sweep that read
    /// it idle before removes nothing. Answers the move as it is now and what beginning it came to, the same to every asker:
    /// <see cref="Moved.Unsettled"/> where it's moving (begun here or before), else why it won't be.
    /// </summary>
    public async Task<(GuestMove? Move, Moved? Refused)> BeginAsync(string id, string promoter, CancellationToken ct)
    {
        await using var connection = await identity.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        GuestMove? move;
        await using (var read = new NpgsqlCommand($"select {Columns} from identity.levee_guest_moves where id = $1 for update", connection, transaction))
        {
            read.Parameters.Add(new() { Value = id });
            await using var reader = await read.ExecuteReaderAsync(ct);
            move = await reader.ReadAsync(ct) ? Read(reader) : null;
        }
        if (move is null)
        {
            return (null, Moved.Over);
        }
        if (move.State != GuestMove.Pending)
        {
            return (move, Settled(move.State));
        }
        if (move.ExpiresAt <= time.GetUtcNow())
        {
            return await RefuseAsync(GuestMove.Cancelled);
        }
        bool live, madeByTheWeb;
        await using (var guest = new NpgsqlCommand("""
            select promoted_at is null and deleted_at is null, web_client is not null from identity.levee_guests where subject = $1 for update
            """, connection, transaction))
        {
            guest.Parameters.Add(new() { Value = move.Guest });
            await using var reader = await guest.ExecuteReaderAsync(ct);
            (live, madeByTheWeb) = await reader.ReadAsync(ct) ? (reader.GetBoolean(0), reader.GetBoolean(1)) : (false, false);
        }
        // Its web's registration as it is now, held until the move has begun: a client removed or changed since the merge was asked
        // takes nothing, and one removed or changed meanwhile waits for this. A guest the web started is its only while it's
        // registered for guests.
        bool registered;
        await using (var client = new NpgsqlCommand("""
            select "ClientType" = 'confidential' and (coalesce("Properties", '{}')::jsonb -> $2) is null
                   and (not $4 or $3 in (select jsonb_array_elements_text(coalesce("Permissions", '[]')::jsonb)))
            from identity."OpenIddictApplications" where "ClientId" = $1 for share
            """, connection, transaction))
        {
            client.Parameters.Add(new() { Value = move.Client });
            client.Parameters.Add(new() { Value = ThirdParty.Property });
            client.Parameters.Add(new() { Value = OpenIddictConstants.Permissions.Prefixes.GrantType + IdentityEndpoints.GuestGrant });
            client.Parameters.Add(new() { Value = madeByTheWeb });
            registered = await client.ExecuteScalarAsync(ct) is true;
        }
        // Read after the guest's lock, which every end of its sessions takes too: a session ended first is the answer, whatever
        // became of the guest since.
        await using (var ended = new NpgsqlCommand("""
            select exists (select from identity.levee_ended_sessions where session = $1),
                   exists (select from identity.levee_guest_moves where guest = $2 and state = 'moving')
            """, connection, transaction))
        {
            ended.Parameters.Add(new() { Value = move.GuestSession });
            ended.Parameters.Add(new() { Value = move.Guest });
            await using var reader = await ended.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            var (sessionEnded, another) = (reader.GetBoolean(0), reader.GetBoolean(1));
            await reader.CloseAsync();
            // Nothing consumed, whatever else became of the guest: asked again once the web is registered again, it begins.
            if (!registered)
            {
                return (move, Moved.Unregistered);
            }
            if (sessionEnded)
            {
                return await RefuseAsync(GuestMove.Cancelled, Moved.Ended);
            }
            if (!live)
            {
                return await RefuseAsync(GuestMove.Gone);
            }
            if (another)
            {
                return (move, Moved.Unsettled);
            }
        }
        await using (var begin = new NpgsqlCommand(
            "update identity.levee_guest_moves set state = 'moving', promoter = $2 where id = $1 and state = 'pending'", connection, transaction))
        {
            begin.Parameters.Add(new() { Value = id });
            begin.Parameters.Add(new() { Value = promoter });
            await begin.ExecuteNonQueryAsync(ct);
        }
        await using (var revision = new NpgsqlCommand("update identity.levee_guests set revision = revision + 1 where subject = $1", connection, transaction))
        {
            revision.Parameters.Add(new() { Value = move.Guest });
            await revision.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return (move with { State = GuestMove.Moving, Promoter = promoter }, null);

        // Kept as what it came to, so its replay answers the same.
        async Task<(GuestMove?, Moved?)> RefuseAsync(string state, Moved? answered = null)
        {
            await SetAsync(connection, transaction, id, GuestMove.Pending, state, ct);
            await transaction.CommitAsync(ct);
            return (move with { State = state }, answered ?? Settled(state));
        }
    }

    // A move no longer pending, as every asker reads it.
    private static Moved? Settled(string state) => state switch
    {
        GuestMove.Moving => null,
        GuestMove.Done => Moved.Done,
        GuestMove.Abandoned => Moved.Abandoned,
        GuestMove.Gone => Moved.Gone,
        _ => Moved.Over,
    };

    /// <summary>The move settled done, and its guest merged with it, in one transaction: so a guest is merged exactly when a move of it is done.</summary>
    public async Task DoneAsync(GuestMove move, CancellationToken ct)
    {
        await using var connection = await identity.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await SetAsync(connection, transaction, move.Id, GuestMove.Moving, GuestMove.Done, ct);
        await using (var merged = new NpgsqlCommand("""
            update identity.levee_guests set promoted_at = coalesce(promoted_at, $2), deleted_at = coalesce(deleted_at, $2), revision = revision + 1
            where subject = $1
            """, connection, transaction))
        {
            merged.Parameters.Add(new() { Value = move.Guest });
            merged.Parameters.Add(new() { Value = time.GetUtcNow() });
            await merged.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    /// <summary>The move settled abandoned: its claim burned, so nothing of it committed or will. The guest's revision stays advanced.</summary>
    public async Task AbandonedAsync(GuestMove move, CancellationToken ct)
    {
        await using var connection = await identity.OpenConnectionAsync(ct);
        await SetAsync(connection, null, move.Id, GuestMove.Moving, GuestMove.Abandoned, ct);
    }

    /// <summary>Moves under way since before <paramref name="before"/>, a page after <paramref name="after"/>: the sweep's to settle.</summary>
    public async Task<IReadOnlyList<GuestMove>> UnderWayAsync(DateTimeOffset before, string? after, int page, CancellationToken ct)
    {
        await using var command = identity.CreateCommand($"""
            select {Columns} from identity.levee_guest_moves where state = 'moving' and created_at < $1 and id > $2 order by id limit $3
            """);
        command.Parameters.Add(new() { Value = before });
        command.Parameters.Add(new() { Value = after ?? "" });
        command.Parameters.Add(new() { Value = page });
        var moves = new List<GuestMove>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            moves.Add(Read(reader));
        }
        return moves;
    }

    /// <summary>Pending moves past their time cancelled; settled ones forgotten after <paramref name="kept"/>, long past any retry of their web's.</summary>
    public async Task SweepAsync(NpgsqlConnection connection, TimeSpan kept, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using (var cancel = new NpgsqlCommand(
            "update identity.levee_guest_moves set state = 'cancelled', resolved_at = $1 where state = 'pending' and expires_at <= $1", connection))
        {
            cancel.Parameters.Add(new() { Value = now });
            await cancel.ExecuteNonQueryAsync(ct);
        }
        await using var forget = new NpgsqlCommand(
            "delete from identity.levee_guest_moves where state in ('done', 'abandoned', 'cancelled', 'gone') and coalesce(resolved_at, created_at) < $1", connection);
        // Never sooner than a day after it settled: a web tries its sign-in carrying the guest again for an hour, and its member
        // recovers it by this.
        forget.Parameters.Add(new() { Value = now - (kept > TimeSpan.FromDays(1) ? kept : TimeSpan.FromDays(1)) });
        await forget.ExecuteNonQueryAsync(ct);
    }

    private async Task<bool> SetAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string id, string from, string to, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            "update identity.levee_guest_moves set state = $3, resolved_at = $4 where id = $1 and state = $2", connection, transaction);
        command.Parameters.Add(new() { Value = id });
        command.Parameters.Add(new() { Value = from });
        command.Parameters.Add(new() { Value = to });
        command.Parameters.Add(new() { Value = time.GetUtcNow() });
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    private static NpgsqlParameter Text(string? value) => new() { Value = (object?)value ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text };

    private static GuestMove Read(NpgsqlDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.GetString(6), reader.GetFieldValue<DateTimeOffset>(7));

    /// <summary>The id a move keyed by what it's for takes (a web's transfer), so the same request asked again finds the same move.</summary>
    public static string Keyed(string kind, string key) => Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes(kind + "\n" + key)))[..32];

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// A guest's work moved, by the app's <c>Guests(...)</c> operation sent once under a claim of the move's own, in the guest's
/// partition, in that operation's transaction alone: the claim committed is the receipt, and a refusal burns it, so whichever
/// commits it first is what happened, read alike by every finisher (the web's merge, its retry, the sweep), with no lock held
/// across the send and no window past which it can't be told.
/// </summary>
internal sealed partial class GuestMoves(GuestMoveStore store, SignInMethods methods, Dispatcher dispatcher, UserManager<IdentityUser> users,
    IOpenIddictAuthorizationManager authorizations, IOpenIddictTokenManager tokens, ILogger<GuestMoves> log)
{
    /// <summary>The claim a move's operation commits under.</summary>
    public static string Once(string move) => "guest-move:" + move;

    /// <summary>The promoter's name as a move records it: one sent for a move begun under another is never sent.</summary>
    public string? Promoter => methods.Guest?.Operation.FullName;

    /// <summary>Begins <paramref name="id"/> (<see cref="GuestMoveStore.BeginAsync"/>) and settles it; one begun before is settled as it is.</summary>
    public async Task<Moved> MoveAsync(string id, CancellationToken ct)
    {
        var (move, refused) = await store.BeginAsync(id, Promoter ?? "", ct);
        if (refused is not null || move is null)
        {
            if (refused == Moved.Done && move is not null)
            {
                await CompleteAsync(move, ct);
            }
            return refused ?? Moved.Over;
        }
        return await SettleAsync(move, ct);
    }

    /// <summary>
    /// A move under way settled by its claim alone, whatever happened to its session since: done once the operation committed,
    /// abandoned once its claim is burned, unsettled while neither is known (a failure that may pass).
    /// </summary>
    public async Task<Moved> SettleAsync(GuestMove move, CancellationToken ct)
    {
        var once = Once(move.Id);
        SentOnceState held;
        try
        {
            held = await SendAsync(move, once, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogUnsettled(log, e, move.Guest, move.Id);
            return Moved.Unsettled;
        }
        switch (held)
        {
            case SentOnceState.Committed:
                await CompleteAsync(move, ct);
                return Moved.Done;
            case SentOnceState.Burned:
                await store.AbandonedAsync(move, ct);
                return Moved.Abandoned;
            default:
                return Moved.Unsettled;
        }
    }

    // The operation sent, or, where it can't be (its promoter withdrawn, or another than the one the move began under), its
    // claim read and burned unless committed; a refusal that won't pass burns it too. Absent answers a failure that may.
    private async Task<SentOnceState> SendAsync(GuestMove move, string once, CancellationToken ct)
    {
        var operation = methods.Guest is { } promoter && promoter.Operation.FullName == move.Promoter ? Made(promoter, move) : null;
        if (operation is null)
        {
            return await dispatcher.SentOnceStateAsync(SignInCaller.Principal, move.Guest, once, ct) switch
            {
                SentOnceState.Absent => await dispatcher.BurnOnceAsync(SignInCaller.Principal, move.Guest, once, ct),
                var held => held,
            };
        }
        var sent = await dispatcher.SendOnceAsync(operation, SignInCaller.Principal, move.Guest, once, ct, alone: true);
        switch (sent)
        {
            case OnceSent.Done or OnceSent.DoneBefore:
                return SentOnceState.Committed;
            case OnceSent.Burned:
                return SentOnceState.Burned;
            case OnceSent.Failed { Error.Transient: true } failed:
                LogFailed(log, methods.Guest!.Operation.Name, move.Guest, failed.Error.Code, failed.Error.Message);
                return SentOnceState.Absent;
            case OnceSent.Failed failed:
                LogRefused(log, methods.Guest!.Operation.Name, move.Guest, failed.Error.Code, failed.Error.Message);
                return await dispatcher.BurnOnceAsync(SignInCaller.Principal, move.Guest, once, ct);
            default:
                return SentOnceState.Absent;
        }
    }

    private IOperation<Unit>? Made(SignInMethods.GuestPromoter promoter, GuestMove move)
    {
        try
        {
            var operation = promoter.Make(new GuestPromotion(move.Guest, move.Member));
            if (operation.GetType() == promoter.Operation && ((IScopedOperation)operation).ScopeKey == move.Guest)
            {
                return operation;
            }
            LogMisplaced(log, promoter.Operation.Name, move.Guest);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogUnmade(log, e, promoter.Operation.Name, move.Guest);
        }
        return null;
    }

    /// <summary>
    /// A move done finished on Identity's side: the move and the guest's merge recorded together, then its tokens and its
    /// account gone. Each step holds alone, so a stop between them is finished by the next finisher or the sweep.
    /// </summary>
    public async Task CompleteAsync(GuestMove move, CancellationToken ct)
    {
        await store.DoneAsync(move, ct);
        await foreach (var authorization in authorizations.FindBySubjectAsync(move.Guest, ct))
        {
            await authorizations.TryRevokeAsync(authorization, ct);
        }
        await tokens.RevokeBySubjectAsync(move.Guest, ct);
        if (await users.FindByIdAsync(move.Guest) is { } guest)
        {
            await users.DeleteAsync(guest);
        }
    }

    [LoggerMessage(LogLevel.Warning, "Guest {Guest}'s move {Move} couldn't be settled just now; it's settled when it's next asked, or by the sweep.")]
    private static partial void LogUnsettled(ILogger logger, Exception exception, string guest, string move);

    [LoggerMessage(LogLevel.Warning, "{Operation} for guest {Guest} answered {Code}: {Message}. The move is sent again.")]
    private static partial void LogFailed(ILogger logger, string operation, string guest, string code, string message);

    [LoggerMessage(LogLevel.Warning, "{Operation} refused guest {Guest}'s move ({Code}: {Message}): the guest is kept as it was.")]
    private static partial void LogRefused(ILogger logger, string operation, string guest, string code, string message);

    [LoggerMessage(LogLevel.Error, "{Operation}, made for guest {Guest}'s move, isn't the declared operation in the guest's own partition, so it isn't sent: the move is abandoned.")]
    private static partial void LogMisplaced(ILogger logger, string operation, string guest);

    [LoggerMessage(LogLevel.Error, "{Operation} couldn't be made for guest {Guest}'s move: the move is abandoned.")]
    private static partial void LogUnmade(ILogger logger, Exception exception, string operation, string guest);
}
