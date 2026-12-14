using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.Identity;

/// <summary>
/// A guest as <c>identity.levee_guests</c> keeps it: who it is, the promotion decided for it, if one was, and the web that
/// started it server-to-server (<see cref="Web"/>), if one did.
/// </summary>
internal sealed record GuestRow(string Subject, string? Member, string? Proof, DateTimeOffset? DecidedAt, DateTimeOffset? PromotedAt, DateTimeOffset? DeletedAt,
    string? Keeps = null, string? Web = null)
{
    /// <summary>Still a guest: not promoted, not removed.</summary>
    public bool Live => PromotedAt is null && DeletedAt is null;
}

/// <summary>
/// Guests, in <c>identity.levee_guests</c> on the identity role: started a few an hour per client address, or per attested
/// device, on every replica, and a promotion decided once, before the app's operation is sent, so a stop between the two
/// resumes rather than loses what the guest made or grants it twice.
/// </summary>
internal sealed class GuestStore([FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity, IDataProtectionProvider protection, TimeProvider time)
{
    private const string DevicePurpose = "guest_device";

    private readonly IDataProtector _keys = protection.CreateProtector("Levee.Identity.GuestDevices");

    /// <summary>
    /// Records a new guest unless <paramref name="client"/> started its hour's guests already: false then. <paramref name="web"/>
    /// is the web that started it server-to-server, if one did.
    /// </summary>
    public Task<bool> StartAsync(string subject, string? client, int perClient, CancellationToken ct, string? web = null) =>
        StartAsync(subject, client is null ? null : ("client", client), perClient, web, ct);

    /// <summary>Records a guest counted by its attested <paramref name="device"/> (<see cref="DeviceAsync"/>) alone.</summary>
    public Task<bool> StartOnDeviceAsync(string subject, byte[] device, int perDevice, CancellationToken ct, string? web = null) =>
        StartAsync(subject, ("device", device), perDevice, web, ct);

    // Counted and recorded under one lock per counted key, so two at once can't both fit under the hour's count.
    private async Task<bool> StartAsync(string subject, (string Column, object Key)? counted, int limit, string? web, CancellationToken ct)
    {
        await using var connection = await identity.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var now = time.GetUtcNow();
        if (counted is var (column, key))
        {
            var held = key is byte[] bytes ? "device:" + Convert.ToHexString(bytes) : (string)key;
            await using var turn = new NpgsqlCommand("select pg_advisory_xact_lock(hashtextextended('levee_guests:' || $1, 0))", connection, transaction);
            turn.Parameters.Add(new() { Value = held });
            await turn.ExecuteNonQueryAsync(ct);
            await using var count = new NpgsqlCommand($"select count(*) from identity.levee_guests where {column} = $1 and created_at > $2", connection, transaction);
            count.Parameters.Add(new() { Value = key });
            count.Parameters.Add(new() { Value = now.AddHours(-1) });
            if ((long)(await count.ExecuteScalarAsync(ct))! >= limit)
            {
                return false;
            }
        }
        await using var insert = new NpgsqlCommand("insert into identity.levee_guests (subject, client, device, created_at, web_client) values ($1, $2, $3, $4, $5)",
            connection, transaction);
        insert.Parameters.Add(new() { Value = subject });
        insert.Parameters.Add(new() { Value = counted is ("client", string c) ? c : DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        insert.Parameters.Add(new() { Value = counted is ("device", byte[] d) ? d : DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Bytea });
        insert.Parameters.Add(new() { Value = now });
        insert.Parameters.Add(new() { Value = (object?)web ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        await insert.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// A device key as it's kept: an HMAC under a key of its own, made once and kept protected by the key ring, so a copy of the
    /// table names no device. Null while the key ring can't open the key: it's never replaced, which would reset every count.
    /// </summary>
    public async Task<byte[]?> DeviceAsync(string deviceKey, CancellationToken ct)
    {
        await using (var make = identity.CreateCommand("insert into identity.levee_keys (purpose, key) values ($1, $2) on conflict (purpose) do nothing"))
        {
            make.Parameters.Add(new() { Value = DevicePurpose });
            make.Parameters.Add(new() { Value = _keys.Protect(RandomNumberGenerator.GetBytes(32)) });
            await make.ExecuteNonQueryAsync(ct);
        }
        await using var read = identity.CreateCommand("select key from identity.levee_keys where purpose = $1");
        read.Parameters.Add(new() { Value = DevicePurpose });
        try
        {
            return HMACSHA256.HashData(_keys.Unprotect((byte[])(await read.ExecuteScalarAsync(ct))!), Encoding.UTF8.GetBytes(deviceKey));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>How long a guest's proof is honored: long enough to open the system browser, never long enough to keep.</summary>
    public static readonly TimeSpan HandoffLifetime = TimeSpan.FromMinutes(5);

    /// <summary>
    /// A new proof that carries <paramref name="subject"/> into <paramref name="client"/>'s sign-in, until <paramref name="until"/>,
    /// bound to the session (<paramref name="authorization"/>) the token that asked was issued under; a new one ends the last.
    /// Null when it's no live, undecided guest.
    /// </summary>
    public async Task<string?> HandoffAsync(string subject, string client, string? authorization, DateTimeOffset until, CancellationToken ct)
    {
        var secret = RandomNumberGenerator.GetBytes(32);
        await using var command = identity.CreateCommand("""
            update identity.levee_guests set handoff_hash = $2, handoff_client = $3, handoff_authorization = $4, handoff_until = $5
            where subject = $1 and member is null and promoted_at is null and deleted_at is null and web_client is null
            """);
        command.Parameters.Add(new() { Value = subject });
        command.Parameters.Add(new() { Value = SHA256.HashData(secret) });
        command.Parameters.Add(new() { Value = client });
        command.Parameters.Add(new() { Value = (object?)authorization ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        command.Parameters.Add(new() { Value = until });
        return await command.ExecuteNonQueryAsync(ct) == 1 ? $"{subject}.{Base64Url.EncodeToString(secret)}" : null;
    }

    // Its session read as the spend is, so one revoked while the page waited spends nothing.
    private const string Spendable = """
        g.handoff_hash = $2 and g.handoff_client = $3 and g.handoff_until > $4
        and g.member is null and g.promoted_at is null and g.deleted_at is null and g.web_client is null
        and (g.handoff_authorization is null
             or exists (select 1 from identity."OpenIddictAuthorizations" a where a."Id" = g.handoff_authorization and a."Status" = 'valid'))
        """;

    /// <summary>
    /// Spends <paramref name="proof"/> for <paramref name="client"/>: once, before it expires, while its guest is live and
    /// undecided and the session it's bound to holds; on <paramref name="within"/>'s connection, in that turn. Answers whether
    /// it was spent.
    /// </summary>
    public async Task<bool> SpendAsync(string proof, string client, CancellationToken ct, GuestTurn? within = null)
    {
        if (Handoff(proof) is not var (subject, secret))
        {
            return false;
        }
        const string Spend = $"""
            update identity.levee_guests g set handoff_hash = null, handoff_client = null, handoff_authorization = null, handoff_until = null
            where g.subject = $1 and {Spendable}
            """;
        await using var command = within is null ? identity.CreateCommand(Spend) : new NpgsqlCommand(Spend, within.Connection);
        Spending(command, subject, secret, client);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    private void Spending(NpgsqlCommand command, string subject, byte[] secret, string client)
    {
        command.Parameters.Add(new() { Value = subject });
        command.Parameters.Add(new() { Value = SHA256.HashData(secret) });
        command.Parameters.Add(new() { Value = client });
        command.Parameters.Add(new() { Value = time.GetUtcNow() });
    }

    /// <summary>The guest a proof names, and its secret; null for anything that isn't one.</summary>
    public static (string Subject, byte[] Secret)? Handoff(string? proof)
    {
        if (proof?.Split('.') is not [{ Length: > 0 } subject, var encoded])
        {
            return null;
        }
        try
        {
            return Base64Url.DecodeFromChars(encoded) is { Length: 32 } secret ? (subject, secret) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public async Task<GuestRow?> FindAsync(string subject, CancellationToken ct)
    {
        await using var command = identity.CreateCommand(Select);
        command.Parameters.Add(new() { Value = subject });
        return await FoundAsync(command, ct);
    }

    public const string Select = "select subject, member, proof, decided_at, promoted_at, deleted_at, keeps, web_client from identity.levee_guests where subject = $1";

    public static async Task<GuestRow?> FoundAsync(NpgsqlCommand command, CancellationToken ct)
    {
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    /// <summary>How long a finisher waits for a guest's turn before it leaves the promotion to the next.</summary>
    private static readonly TimeSpan TurnPatience = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Holds <paramref name="subject"/>'s promotion to one finisher at a time, on every replica, until the returned turn is
    /// disposed: the sign-in deciding it, the browser's next page, a web's merge, the sweep. Waited for holding no connection,
    /// so finishers waiting never take the pool from the one whose turn it is; null when it didn't come within
    /// <see cref="TurnPatience"/>.
    /// </summary>
    public async Task<GuestTurn?> TurnAsync(string subject, CancellationToken ct)
    {
        var until = time.GetUtcNow() + TurnPatience;
        while (true)
        {
            var connection = await identity.OpenConnectionAsync(ct);
            try
            {
                await using var take = new NpgsqlCommand("select pg_try_advisory_lock(hashtextextended('levee_guest_turn:' || $1, 0))", connection);
                take.Parameters.Add(new() { Value = subject });
                if ((bool)(await take.ExecuteScalarAsync(ct))!)
                {
                    return new GuestTurn(connection, subject, time);
                }
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
            await connection.DisposeAsync();
            if (time.GetUtcNow() >= until)
            {
                return null;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(50), time, ct);
        }
    }

    /// <summary>
    /// Whether another guest's pending promotion holds <paramref name="proof"/>: an address an earlier release's in-place
    /// promotion will confirm, or one a merge into its holder was decided on.
    /// </summary>
    public async Task<bool> ReservedAsync(string proof, string? except, CancellationToken ct)
    {
        await using var command = identity.CreateCommand("""
            select exists (select 1 from identity.levee_guests
                           where proof = $1 and promoted_at is null and deleted_at is null and subject is distinct from $2)
            """);
        command.Parameters.Add(new() { Value = proof });
        command.Parameters.Add(new() { Value = (object?)except ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }

    /// <summary>The merge done: the guest's account merged into another's, and removed.</summary>
    public async Task MergedAsync(string subject, CancellationToken ct)
    {
        await using var command = identity.CreateCommand(
            "update identity.levee_guests set promoted_at = coalesce(promoted_at, $2), deleted_at = coalesce(deleted_at, $2) where subject = $1");
        command.Parameters.Add(new() { Value = subject });
        command.Parameters.Add(new() { Value = time.GetUtcNow() });
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// <paramref name="session"/> of <paramref name="subject"/> ended for every client it reached, <paramref name="replacement"/>
    /// the session replacing it on its browser, if one is, recorded beside it. Answers whether the end asked for holds: an
    /// outright end (a sign-out, a revocation) always does, the session's end being all it asks of the provider, however it
    /// ended; a replacement only where it ended the session, or that same replacement did before. One ended outright, or by
    /// another successor, answers false: what the browser holds since may be another guest's only credential.
    /// </summary>
    public async Task<bool> EndSessionAsync(string subject, string session, string? replacement, CancellationToken ct)
    {
        await using var connection = await identity.OpenConnectionAsync(ct);
        return await EndSessionAsync(connection, subject, session, replacement, time, ct);
    }

    internal static async Task<bool> EndSessionAsync(NpgsqlConnection connection, string subject, string session, string? replacement, TimeProvider time,
        CancellationToken ct)
    {
        // Compared in the conflict's own action, on the row as it's committed: a statement's snapshot wouldn't see one a
        // concurrent replay of the same replacement inserted.
        await using var command = new NpgsqlCommand("""
            insert into identity.levee_ended_sessions as e (session, subject, ended_at, replaced_by) values ($1, $2, $3, $4)
            on conflict (session) do update set ended_at = e.ended_at where $4::text is null or e.replaced_by = $4
            returning true
            """, connection);
        command.Parameters.Add(new() { Value = session });
        command.Parameters.Add(new() { Value = subject });
        command.Parameters.Add(new() { Value = time.GetUtcNow() });
        command.Parameters.Add(new() { Value = (object?)replacement ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        return await command.ExecuteScalarAsync(ct) is true;
    }

    /// <summary>Decisions made but not finished, decided before <paramref name="before"/>: the sweep's to resume, a page after <paramref name="after"/>.</summary>
    public async Task<IReadOnlyList<GuestRow>> PendingAsync(DateTimeOffset before, GuestRow? after, int page, CancellationToken ct)
    {
        await using var command = identity.CreateCommand("""
            select subject, member, proof, decided_at, promoted_at, deleted_at, keeps, web_client from identity.levee_guests
            where member is not null and promoted_at is null and deleted_at is null and decided_at < $1
              and (decided_at, subject) > ($2, $3)
            order by decided_at, subject limit $4
            """);
        command.Parameters.Add(new() { Value = before });
        command.Parameters.Add(new() { Value = after?.DecidedAt ?? DateTimeOffset.UnixEpoch });
        command.Parameters.Add(new() { Value = after?.Subject ?? "" });
        command.Parameters.Add(new() { Value = page });
        var rows = new List<GuestRow>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add(Read(reader));
        }
        return rows;
    }

    private static GuestRow Read(NpgsqlDataReader reader) => new(
        reader.GetString(0),
        reader.IsDBNull(1) ? null : reader.GetString(1),
        reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3),
        reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
        reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
        reader.IsDBNull(6) ? null : reader.GetString(6),
        reader.IsDBNull(7) ? null : reader.GetString(7));
}

/// <summary>
/// A guest's promotion held to one finisher (<see cref="GuestStore.TurnAsync"/>), on the connection that holds it, so what's
/// done in the turn is done only while it's held, and a finisher holding it never waits on the pool for another: finishers
/// and the sweep each holding one would otherwise wait on each other at the identity login's least.
/// </summary>
internal sealed class GuestTurn(NpgsqlConnection connection, string subject, TimeProvider time) : IAsyncDisposable
{
    /// <summary>The connection that holds the turn, for what's done in it.</summary>
    public NpgsqlConnection Connection => connection;

    /// <summary>
    /// Decides the guest's merge into <paramref name="member"/>, another account, on <paramref name="proof"/> (the address or
    /// credential that proved the sign-in), while <paramref name="session"/>, the guest's session the sign-in carried it by,
    /// holds: one ended (another guest replaced it there, or it signed out) decides nothing, answered <c>Ended</c>. Null for a
    /// guest no session carried (an earlier release's registration flow). The first decision stands: answers the decision as it
    /// now is, which may be an earlier one's, finished by now, and whether this call made it; null when the guest is gone, or
    /// the proof is another pending guest's.
    /// </summary>
    public async Task<(GuestRow? Decided, bool Here, bool Ended)> DecideAsync(string member, string proof, string? session, CancellationToken ct)
    {
        // Ahead of another attempt's decision too: a sign-in its browser no longer holds the guest for signs no one in. Every end
        // of a guest's session is in its turn, so it can't land between this and the decision.
        if (session is not null && await EndedAsync(session, ct))
        {
            return (null, false, true);
        }
        bool here;
        await using (var command = new NpgsqlCommand("""
            update identity.levee_guests set member = $2, proof = $3, decided_at = $4
            where subject = $1 and member is null and promoted_at is null and deleted_at is null
            """, connection))
        {
            command.Parameters.Add(new() { Value = subject });
            command.Parameters.Add(new() { Value = member });
            command.Parameters.Add(new() { Value = proof });
            command.Parameters.Add(new() { Value = time.GetUtcNow() });
            try
            {
                here = await command.ExecuteNonQueryAsync(ct) == 1;
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return (null, false, false);
            }
        }
        return await FindAsync(ct) is { Member: not null } decided ? (decided, here, false) : (null, false, false);
    }

    /// <summary>
    /// <paramref name="session"/>, the guest's, ended for every client it reached, in this turn: so no decision it would have
    /// carried is made after it. <paramref name="replacement"/> is the session that replaces it on its browser, if one does
    /// (<see cref="GuestStore.EndSessionAsync(string, string, string?, CancellationToken)"/>).
    /// </summary>
    public Task<bool> EndSessionAsync(string session, string? replacement, CancellationToken ct) =>
        GuestStore.EndSessionAsync(connection, subject, session, replacement, time, ct);

    /// <summary>Whether <paramref name="session"/> has ended.</summary>
    public async Task<bool> EndedAsync(string session, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("select exists (select from identity.levee_ended_sessions where session = $1)", connection);
        command.Parameters.Add(new() { Value = session });
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }

    /// <summary>The guest as it is now.</summary>
    public async Task<GuestRow?> FindAsync(CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(GuestStore.Select, connection);
        command.Parameters.Add(new() { Value = subject });
        return await GuestStore.FoundAsync(command, ct);
    }

    /// <summary>
    /// <paramref name="decided"/> undone, the guest live and undecided as before it, while it's still that decision: false when
    /// it isn't, or the turn's connection was lost, and its hold with it.
    /// </summary>
    public async Task<bool> UndecideAsync(GuestRow decided, CancellationToken ct)
    {
        try
        {
            await using var command = new NpgsqlCommand("""
                update identity.levee_guests set member = null, proof = null, decided_at = null, keeps = null
                where subject = $1 and member = $2 and proof is not distinct from $3 and decided_at = $4 and promoted_at is null and deleted_at is null
                """, connection);
            command.Parameters.Add(new() { Value = subject });
            command.Parameters.Add(new() { Value = (object?)decided.Member ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
            command.Parameters.Add(new() { Value = (object?)decided.Proof ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
            command.Parameters.Add(new() { Value = (object?)decided.DecidedAt ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.TimestampTz });
            return await command.ExecuteNonQueryAsync(ct) == 1;
        }
        catch (NpgsqlException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await using (connection)
        {
            try
            {
                await using var release = new NpgsqlCommand("select pg_advisory_unlock(hashtextextended('levee_guest_turn:' || $1, 0))", connection);
                release.Parameters.Add(new() { Value = subject });
                await release.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch (NpgsqlException)
            {
                // Its session gone, its hold went with it.
            }
        }
    }
}
