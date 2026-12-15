using System.Security.Cryptography;
using System.Text;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.Identity;

/// <summary>
/// A guest as <c>identity.levee_guests</c> keeps it: who it is, what 0.14 decided for it, if it did, the web that started it
/// server-to-server (<see cref="Web"/>), if one did, and whether a move of it is under way.
/// </summary>
internal sealed record GuestRow(string Subject, string? Member, string? Proof, DateTimeOffset? DecidedAt, DateTimeOffset? PromotedAt, DateTimeOffset? DeletedAt,
    string? Web = null, bool Moving = false)
{
    /// <summary>Still a guest: not moved, not removed.</summary>
    public bool Live => PromotedAt is null && DeletedAt is null;
}

/// <summary>
/// Guests, in <c>identity.levee_guests</c> on the identity role: started a few an hour per client address, or per attested
/// device, on every replica.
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

    public async Task<GuestRow?> FindAsync(string subject, CancellationToken ct)
    {
        await using var command = identity.CreateCommand(Select);
        command.Parameters.Add(new() { Value = subject });
        return await FoundAsync(command, ct);
    }

    public const string Select = """
        select g.subject, g.member, g.proof, g.decided_at, g.promoted_at, g.deleted_at, g.web_client,
               exists (select from identity.levee_guest_moves m where m.guest = g.subject and m.state = 'moving')
        from identity.levee_guests g where g.subject = $1
        """;

    public static async Task<GuestRow?> FoundAsync(NpgsqlCommand command, CancellationToken ct)
    {
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    /// <summary>
    /// <paramref name="session"/> of <paramref name="subject"/> ended for every client it reached, under its guest's row, so a
    /// move the session carries begins before it or never. An end always holds, the session's end being all it asks, however it
    /// ended. In <paramref name="within"/>'s transaction where given, else one of its own.
    /// </summary>
    public async Task EndSessionAsync(string subject, string session, CancellationToken ct, GuestWrite? within = null)
    {
        if (within is not null)
        {
            await EndInAsync(within, subject, session, ct);
            return;
        }
        await using var connection = await identity.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await EndInAsync(new GuestWrite(connection, transaction), subject, session, ct);
        await transaction.CommitAsync(ct);
    }

    private async Task EndInAsync(GuestWrite within, string subject, string session, CancellationToken ct)
    {
        await using (var guest = new NpgsqlCommand("select from identity.levee_guests where subject = $1 for update", within.Connection, within.Transaction))
        {
            guest.Parameters.Add(new() { Value = subject });
            await guest.ExecuteNonQueryAsync(ct);
        }
        await using var command = new NpgsqlCommand("""
            insert into identity.levee_ended_sessions (session, subject, ended_at) values ($1, $2, $3) on conflict (session) do nothing
            """, within.Connection, within.Transaction);
        command.Parameters.Add(new() { Value = session });
        command.Parameters.Add(new() { Value = subject });
        command.Parameters.Add(new() { Value = time.GetUtcNow() });
        await command.ExecuteNonQueryAsync(ct);
    }

    private static GuestRow Read(NpgsqlDataReader reader) => new(
        reader.GetString(0),
        reader.IsDBNull(1) ? null : reader.GetString(1),
        reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3),
        reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
        reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
        reader.IsDBNull(6) ? null : reader.GetString(6),
        !reader.IsDBNull(7) && reader.GetBoolean(7));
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
