using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.Identity;

/// <summary>A guest as <c>identity.levee_guests</c> keeps it: who it is, and the promotion decided for it, if one was.</summary>
internal sealed record GuestRow(string Subject, string? Member, string? Proof, DateTimeOffset? DecidedAt, DateTimeOffset? PromotedAt, DateTimeOffset? DeletedAt,
    string? Keeps = null)
{
    /// <summary>Still a guest: not promoted, not removed.</summary>
    public bool Live => PromotedAt is null && DeletedAt is null;
}

/// <summary>
/// Guests, in <c>identity.levee_guests</c> on the identity role: started a few an hour per client address on every replica,
/// and a promotion decided once, before the app's operation is sent, so a stop between the two resumes rather than loses
/// what the guest made or grants it twice.
/// </summary>
internal sealed class GuestStore([FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity, TimeProvider time)
{
    /// <summary>Records a new guest unless <paramref name="client"/> started its hour's guests already: false then.</summary>
    public async Task<bool> StartAsync(string subject, string? client, int perClient, CancellationToken ct)
    {
        await using var connection = await identity.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var now = time.GetUtcNow();
        if (client is not null)
        {
            await using var turn = new NpgsqlCommand("select pg_advisory_xact_lock(hashtextextended('levee_guests:' || $1, 0))", connection, transaction);
            turn.Parameters.Add(new() { Value = client });
            await turn.ExecuteNonQueryAsync(ct);
            await using var count = new NpgsqlCommand("select count(*) from identity.levee_guests where client = $1 and created_at > $2", connection, transaction);
            count.Parameters.Add(new() { Value = client });
            count.Parameters.Add(new() { Value = now.AddHours(-1) });
            if ((long)(await count.ExecuteScalarAsync(ct))! >= perClient)
            {
                return false;
            }
        }
        await using var insert = new NpgsqlCommand("insert into identity.levee_guests (subject, client, created_at) values ($1, $2, $3)", connection, transaction);
        insert.Parameters.Add(new() { Value = subject });
        insert.Parameters.Add(new() { Value = (object?)client ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        insert.Parameters.Add(new() { Value = now });
        await insert.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task<GuestRow?> FindAsync(string subject, CancellationToken ct)
    {
        await using var command = identity.CreateCommand(
            "select subject, member, proof, decided_at, promoted_at, deleted_at, keeps from identity.levee_guests where subject = $1");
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
            await using var command = identity.CreateCommand("""
                update identity.levee_guests set member = $2, proof = $3, decided_at = $4, keeps = $5
                where subject = $1 and member is null and promoted_at is null and deleted_at is null
                """);
            command.Parameters.Add(new() { Value = subject });
            command.Parameters.Add(new() { Value = member });
            command.Parameters.Add(new() { Value = proof });
            command.Parameters.Add(new() { Value = time.GetUtcNow() });
            command.Parameters.Add(new() { Value = (object?)keeps ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
            await command.ExecuteNonQueryAsync(ct);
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

    /// <summary>Decisions made but not finished, decided before <paramref name="before"/>: the sweep's to resume.</summary>
    public async Task<IReadOnlyList<GuestRow>> PendingAsync(DateTimeOffset before, CancellationToken ct)
    {
        await using var command = identity.CreateCommand("""
            select subject, member, proof, decided_at, promoted_at, deleted_at, keeps from identity.levee_guests
            where member is not null and promoted_at is null and deleted_at is null and decided_at < $1
            order by decided_at limit 100
            """);
        command.Parameters.Add(new() { Value = before });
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
        reader.IsDBNull(6) ? null : reader.GetString(6));
}
