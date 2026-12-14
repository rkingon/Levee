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
    string? Web = null, long Revision = 0, bool Moving = false)
{
    /// <summary>Still a guest: not moved, not removed.</summary>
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
    /// bound to the grant (<paramref name="authorization"/>) and the sign-in (<paramref name="session"/>) the token that asked was
    /// issued under; a new one ends the last. Null when it's no live guest.
    /// </summary>
    public async Task<string?> HandoffAsync(string subject, string client, string? authorization, string? session, DateTimeOffset until, CancellationToken ct)
    {
        var secret = RandomNumberGenerator.GetBytes(32);
        await using var command = identity.CreateCommand("""
            update identity.levee_guests set handoff_hash = $2, handoff_client = $3, handoff_authorization = $4, handoff_until = $5, handoff_session = $6
            where subject = $1 and promoted_at is null and deleted_at is null and web_client is null
            """);
        command.Parameters.Add(new() { Value = subject });
        command.Parameters.Add(new() { Value = SHA256.HashData(secret) });
        command.Parameters.Add(new() { Value = client });
        command.Parameters.Add(new() { Value = (object?)authorization ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        command.Parameters.Add(new() { Value = until });
        command.Parameters.Add(new() { Value = (object?)session ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        return await command.ExecuteNonQueryAsync(ct) == 1 ? $"{subject}.{Base64Url.EncodeToString(secret)}" : null;
    }

    // Its grant and its sign-in read as the spend is, so one revoked or signed out while the page waited spends nothing.
    private const string Spendable = """
        g.handoff_hash = $2 and g.handoff_client = $3 and g.handoff_until > $4
        and g.promoted_at is null and g.deleted_at is null and g.web_client is null
        and (g.handoff_authorization is null
             or exists (select 1 from identity."OpenIddictAuthorizations" a where a."Id" = g.handoff_authorization and a."Status" = 'valid'))
        and (g.handoff_session is null or not exists (select 1 from identity.levee_ended_sessions e where e.session = g.handoff_session))
        """;

    /// <summary>
    /// Spends <paramref name="proof"/> for <paramref name="client"/>: once, before it expires, while its guest is live and the
    /// grant and sign-in it's bound to hold; in <paramref name="within"/>'s transaction. Answers whether it was spent.
    /// </summary>
    public async Task<bool> SpendAsync(string proof, string client, CancellationToken ct, GuestWrite? within = null)
    {
        if (Handoff(proof) is not var (subject, secret))
        {
            return false;
        }
        const string Spend = $"""
            update identity.levee_guests g set handoff_hash = null, handoff_client = null, handoff_authorization = null, handoff_until = null
            where g.subject = $1 and {Spendable}
            """;
        await using var command = within is null ? identity.CreateCommand(Spend) : new NpgsqlCommand(Spend, within.Connection, within.Transaction);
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

    public const string Select = """
        select g.subject, g.member, g.proof, g.decided_at, g.promoted_at, g.deleted_at, g.web_client, g.revision,
               exists (select from identity.levee_guest_moves m where m.guest = g.subject and m.state = 'moving')
        from identity.levee_guests g where g.subject = $1
        """;

    public static async Task<GuestRow?> FoundAsync(NpgsqlCommand command, CancellationToken ct)
    {
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    /// <summary>
    /// <paramref name="session"/> of <paramref name="subject"/> ended for every client it reached, <paramref name="replacement"/>
    /// the session replacing it on its browser, if one is, recorded beside it; under its guest's row, whose revision it advances,
    /// so a move begins only over a session not ended. An outright end (a sign-out, a revocation) always holds, the session's end
    /// being all it asks, however it ended; a replacement only where it ended the session, or that same replacement did before,
    /// and, given the <paramref name="revision"/> it first read, only while that's still the guest's and no move of it is under way:
    /// a replacement begun before a move, refused since or not, writes nothing. In <paramref name="within"/>'s transaction where
    /// given, else one of its own.
    /// </summary>
    public async Task<SessionEnd> EndSessionAsync(string subject, string session, string? replacement, CancellationToken ct, long? revision = null,
        GuestWrite? within = null)
    {
        if (within is not null)
        {
            return await EndInAsync(within, subject, session, replacement, revision, ct);
        }
        await using var connection = await identity.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var ended = await EndInAsync(new GuestWrite(connection, transaction), subject, session, replacement, revision, ct);
        await transaction.CommitAsync(ct);
        return ended;
    }

    private async Task<SessionEnd> EndInAsync(GuestWrite within, string subject, string session, string? replacement, long? revision, CancellationToken ct)
    {
        await using (var guest = new NpgsqlCommand("""
            select g.revision, exists (select from identity.levee_guest_moves m where m.guest = g.subject and m.state = 'moving')
            from identity.levee_guests g where g.subject = $1 for update
            """, within.Connection, within.Transaction))
        {
            guest.Parameters.Add(new() { Value = subject });
            await using var reader = await guest.ExecuteReaderAsync(ct);
            // A replacement never lands over a guest a move of which is under way: the move began over the session it would end.
            if (await reader.ReadAsync(ct) && (revision is { } observed && reader.GetInt64(0) != observed || replacement is not null && reader.GetBoolean(1)))
            {
                return SessionEnd.Moved;
            }
        }
        // Compared in the conflict's own action, on the row as it's committed: a statement's snapshot wouldn't see one a
        // concurrent replay of the same replacement inserted.
        await using var command = new NpgsqlCommand("""
            insert into identity.levee_ended_sessions as e (session, subject, ended_at, replaced_by) values ($1, $2, $3, $4)
            on conflict (session) do update set ended_at = e.ended_at where $4::text is null or e.replaced_by = $4
            returning true
            """, within.Connection, within.Transaction);
        command.Parameters.Add(new() { Value = session });
        command.Parameters.Add(new() { Value = subject });
        command.Parameters.Add(new() { Value = time.GetUtcNow() });
        command.Parameters.Add(new() { Value = (object?)replacement ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        if (await command.ExecuteScalarAsync(ct) is not true)
        {
            return SessionEnd.Over;
        }
        await using var advance = new NpgsqlCommand("update identity.levee_guests set revision = revision + 1 where subject = $1", within.Connection, within.Transaction);
        advance.Parameters.Add(new() { Value = subject });
        await advance.ExecuteNonQueryAsync(ct);
        return SessionEnd.Ended;
    }

    /// <summary>A transaction on the identity login what's written for a guest joins (a handoff's spend and the end it replaces).</summary>
    public async Task<GuestWrite> BeginAsync(CancellationToken ct)
    {
        var connection = await identity.OpenConnectionAsync(ct);
        try
        {
            return new GuestWrite(connection, await connection.BeginTransactionAsync(ct));
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static GuestRow Read(NpgsqlDataReader reader) => new(
        reader.GetString(0),
        reader.IsDBNull(1) ? null : reader.GetString(1),
        reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3),
        reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
        reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
        reader.IsDBNull(6) ? null : reader.GetString(6),
        reader.IsDBNull(7) ? 0 : reader.GetInt64(7),
        !reader.IsDBNull(8) && reader.GetBoolean(8));
}

/// <summary>A transaction on the identity login, and its connection, for what's written for a guest together.</summary>
internal sealed record GuestWrite(NpgsqlConnection Connection, NpgsqlTransaction Transaction) : IAsyncDisposable
{
    public Task CommitAsync(CancellationToken ct) => Transaction.CommitAsync(ct);

    public async ValueTask DisposeAsync()
    {
        await Transaction.DisposeAsync();
        await Connection.DisposeAsync();
    }
}

/// <summary>What ending a session came to (<see cref="GuestStore.EndSessionAsync"/>).</summary>
internal enum SessionEnd
{
    /// <summary>
    /// Ended, now or before, as asked: an outright end however it ended, a replacement where it ended the session or that same
    /// replacement did before, its leave to write that successor over the browser's.
    /// </summary>
    Ended,

    /// <summary>
    /// Ended before, outright (a sign-out) or by another successor, where a replacement asks: nothing is written, since the
    /// browser may hold another's session since.
    /// </summary>
    Over,

    /// <summary>A replacement begun before a move of its guest (begun, refused or done since, or under way): nothing is written.</summary>
    Moved,
}
