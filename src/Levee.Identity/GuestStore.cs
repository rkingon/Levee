using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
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
internal sealed class GuestStore([FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity, IDataProtectionProvider protection, TimeProvider time,
    ILookupNormalizer normalizer)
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

    /// <summary>
    /// Spends <paramref name="proof"/> for <paramref name="client"/>: once, before it expires, while its guest is live and
    /// undecided. Answers whether it was spent, and the session it's bound to.
    /// </summary>
    public async Task<(bool Spent, string? Authorization)> SpendAsync(string proof, string client, CancellationToken ct)
    {
        if (Handoff(proof) is not var (subject, secret))
        {
            return (false, null);
        }
        await using var command = identity.CreateCommand("""
            update identity.levee_guests g set handoff_hash = null, handoff_client = null, handoff_authorization = null, handoff_until = null
            from (select subject, handoff_authorization from identity.levee_guests where subject = $1) kept
            where g.subject = kept.subject and g.handoff_hash = $2 and g.handoff_client = $3 and g.handoff_until > $4
              and g.member is null and g.promoted_at is null and g.deleted_at is null and g.web_client is null
            returning kept.handoff_authorization
            """);
        command.Parameters.Add(new() { Value = subject });
        command.Parameters.Add(new() { Value = SHA256.HashData(secret) });
        command.Parameters.Add(new() { Value = client });
        command.Parameters.Add(new() { Value = time.GetUtcNow() });
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (true, reader.IsDBNull(0) ? null : reader.GetString(0)) : (false, null);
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
        await using var command = identity.CreateCommand(
            "select subject, member, proof, decided_at, promoted_at, deleted_at, keeps, web_client from identity.levee_guests where subject = $1");
        command.Parameters.Add(new() { Value = subject });
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    /// <summary>
    /// Decides the guest's promotion: to <paramref name="member"/>, on <paramref name="proof"/> (the address or credential that
    /// verified it), keeping <paramref name="keeps"/> beside it (<c>password</c>: one its registration set before its code). The
    /// first decision stands: answers the decision as it now is, which may be an earlier one's; null when the guest is gone, or
    /// the proof is another pending guest's.
    /// </summary>
    public async Task<GuestRow?> DecideAsync(string subject, string member, string proof, CancellationToken ct, string? keeps = null)
    {
        try
        {
            await using var connection = await identity.OpenConnectionAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            // A guest becoming the account its address names claims the address first: decided only while no other account
            // holds it confirmed, so nothing confirms it apart from this promotion until it's finished.
            var claimed = true;
            if (member == subject && Accounts.Address(proof) is var (channel, address))
            {
                var claim = await AddressClaim.TakeAsync(connection, transaction, normalizer, channel, address, ct);
                claimed = await claim.StateAsync(subject, ct) is { Holder: null, Reserved: false };
            }
            if (claimed)
            {
                await using var command = new NpgsqlCommand("""
                    update identity.levee_guests set member = $2, proof = $3, decided_at = $4, keeps = $5
                    where subject = $1 and member is null and promoted_at is null and deleted_at is null
                    """, connection, transaction);
                command.Parameters.Add(new() { Value = subject });
                command.Parameters.Add(new() { Value = member });
                command.Parameters.Add(new() { Value = proof });
                command.Parameters.Add(new() { Value = time.GetUtcNow() });
                command.Parameters.Add(new() { Value = (object?)keeps ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
                await command.ExecuteNonQueryAsync(ct);
            }
            await transaction.CommitAsync(ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return null;
        }
        return await FindAsync(subject, ct) is { DeletedAt: null, Member: not null } decided ? decided : null;
    }

    /// <summary>Whether another guest's pending promotion holds <paramref name="proof"/> (an address it will confirm).</summary>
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

    /// <summary>The promotion done: promoted in place, or <paramref name="removed"/> (its account merged into another's).</summary>
    public async Task FinishAsync(string subject, bool removed, CancellationToken ct)
    {
        await using var command = identity.CreateCommand(removed
            ? "update identity.levee_guests set promoted_at = coalesce(promoted_at, $2), deleted_at = coalesce(deleted_at, $2) where subject = $1"
            : "update identity.levee_guests set promoted_at = coalesce(promoted_at, $2) where subject = $1");
        command.Parameters.Add(new() { Value = subject });
        command.Parameters.Add(new() { Value = time.GetUtcNow() });
        await command.ExecuteNonQueryAsync(ct);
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
