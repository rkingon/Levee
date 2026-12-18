using System.Collections.Immutable;
using System.Text.Json;
using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;

namespace Levee.Identity;

/// <summary>An authorization as its row stands: whose, which client's, and what it was granted under.</summary>
internal sealed record ConsentRow(string? Subject, string? Client, ImmutableDictionary<string, JsonElement> Properties);

/// <summary>A consent asked for, as it waits for the member's answer: the authorization request it answers, and where it may act.</summary>
internal sealed record ConsentRequest(Guid Id, string Subject, string ClientId, IReadOnlyDictionary<string, string> Request, string[] Partitions);

/// <summary>
/// Third-party clients' rows and consents asked for, in the identity schema on the identity role: a client counted towards its
/// hour's limit as it's made, kept while it's used; a consent asked for answered once.
/// </summary>
internal sealed class ThirdPartyStore([FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity, TimeProvider time, HeldConnections held)
{
    /// <summary>
    /// The longest a hold of a consent waits, for an admission or its row: what it waits on may wait on what the holding call
    /// holds elsewhere, where Postgres sees no cycle.
    /// </summary>
    public static readonly TimeSpan HoldWait = TimeSpan.FromSeconds(5);

    /// <summary>How long a consent asked for waits for its answer.</summary>
    public static readonly TimeSpan ConsentLifetime = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Records a new client of <paramref name="kind"/>, unless its hour's limit is spent (per client address for a registration,
    /// across the Host for a metadata document): false then, and nothing is recorded.
    /// </summary>
    public async Task<bool> StartAsync(string clientId, string kind, string? address, int perHour, DateTimeOffset? freshUntil, CancellationToken ct)
    {
        await using var connection = await identity.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var now = time.GetUtcNow();
        var counted = kind == ThirdParty.Registered ? address ?? "" : "";
        await using (var turn = new NpgsqlCommand("select pg_advisory_xact_lock(hashtextextended('levee_third_party_clients:' || $1 || ':' || $2, 0))", connection, transaction))
        {
            turn.Parameters.Add(new() { Value = kind });
            turn.Parameters.Add(new() { Value = counted });
            await turn.ExecuteNonQueryAsync(ct);
        }
        await using (var count = new NpgsqlCommand(
            "select count(*) from identity.levee_third_party_clients where kind = $1 and created_at > $2 and ($3 = '' or address = $3)", connection, transaction))
        {
            count.Parameters.Add(new() { Value = kind });
            count.Parameters.Add(new() { Value = now.AddHours(-1) });
            count.Parameters.Add(new() { Value = counted });
            if ((long)(await count.ExecuteScalarAsync(ct))! >= perHour)
            {
                return false;
            }
        }
        await using (var insert = new NpgsqlCommand("""
            insert into identity.levee_third_party_clients (client_id, kind, address, created_at, fresh_until) values ($1, $2, $3, $4, $5)
            on conflict (client_id) do nothing
            """, connection, transaction))
        {
            insert.Parameters.Add(new() { Value = clientId });
            insert.Parameters.Add(new() { Value = kind });
            insert.Parameters.Add(new() { Value = (object?)address ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
            insert.Parameters.Add(new() { Value = now });
            insert.Parameters.Add(new() { Value = (object?)freshUntil ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.TimestampTz });
            await insert.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>Until when a metadata client's document stands, or null when the provider has none, or none fresh.</summary>
    public async Task<DateTimeOffset?> FreshUntilAsync(string clientId, CancellationToken ct)
    {
        await using var command = identity.CreateCommand("select fresh_until from identity.levee_third_party_clients where client_id = $1 and kind = 'metadata'");
        command.Parameters.Add(new() { Value = clientId });
        return await command.ExecuteScalarAsync(ct) is DateTime until ? new DateTimeOffset(until, TimeSpan.Zero) : null;
    }

    public async Task FetchedAsync(string clientId, DateTimeOffset freshUntil, CancellationToken ct)
    {
        await using var command = identity.CreateCommand("update identity.levee_third_party_clients set fresh_until = $2 where client_id = $1");
        command.Parameters.Add(new() { Value = clientId });
        command.Parameters.Add(new() { Value = freshUntil });
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>A client used (a consent, a token): kept another lifetime from now.</summary>
    public async Task UsedAsync(string clientId, CancellationToken ct)
    {
        await using var command = identity.CreateCommand("update identity.levee_third_party_clients set used_at = $2 where client_id = $1");
        command.Parameters.Add(new() { Value = clientId });
        command.Parameters.Add(new() { Value = time.GetUtcNow() });
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task ForgetAsync(string clientId, CancellationToken ct)
    {
        await using var command = identity.CreateCommand("delete from identity.levee_third_party_clients where client_id = $1");
        command.Parameters.Add(new() { Value = clientId });
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Clients no one has used for <paramref name="lifetime"/>.</summary>
    public async Task<IReadOnlyList<string>> UnusedAsync(TimeSpan lifetime, CancellationToken ct)
    {
        await using var command = identity.CreateCommand(
            "select client_id from identity.levee_third_party_clients where coalesce(used_at, created_at) < $1 limit 500");
        command.Parameters.Add(new() { Value = time.GetUtcNow() - lifetime });
        await using var reader = await command.ExecuteReaderAsync(ct);
        List<string> unused = [];
        while (await reader.ReadAsync(ct))
        {
            unused.Add(reader.GetString(0));
        }
        return unused;
    }

    /// <summary>Keeps a consent asked for, as the request it answers and the partitions it may act in, for its page.</summary>
    public async Task<Guid> AskAsync(string subject, string clientId, IReadOnlyDictionary<string, string> request, string[] partitions, CancellationToken ct)
    {
        var id = Guid.CreateVersion7();
        await using var command = identity.CreateCommand("""
            insert into identity.levee_consent_requests (id, subject, client_id, request, partitions, created_at) values ($1, $2, $3, $4, $5, $6)
            """);
        command.Parameters.Add(new() { Value = id });
        command.Parameters.Add(new() { Value = subject });
        command.Parameters.Add(new() { Value = clientId });
        command.Parameters.Add(new() { Value = JsonSerializer.Serialize(request), NpgsqlDbType = NpgsqlDbType.Jsonb });
        command.Parameters.Add(new() { Value = partitions });
        command.Parameters.Add(new() { Value = time.GetUtcNow() });
        await command.ExecuteNonQueryAsync(ct);
        return id;
    }

    /// <summary>
    /// Keeps the consent one sign-in's proof asks for, once: <paramref name="id"/> is the proof's own, so the request asked again with
    /// it opens the same consent, still waiting; false where that one was answered or let lapse, and nothing new is kept.
    /// </summary>
    public async Task<bool> AskOnceAsync(Guid id, string subject, string clientId, IReadOnlyDictionary<string, string> request, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using (var insert = identity.CreateCommand("""
            insert into identity.levee_consent_requests (id, subject, client_id, request, partitions, created_at) values ($1, $2, $3, $4, '{}', $5)
            on conflict (id) do nothing
            """))
        {
            insert.Parameters.Add(new() { Value = id });
            insert.Parameters.Add(new() { Value = subject });
            insert.Parameters.Add(new() { Value = clientId });
            insert.Parameters.Add(new() { Value = JsonSerializer.Serialize(request), NpgsqlDbType = NpgsqlDbType.Jsonb });
            insert.Parameters.Add(new() { Value = now });
            if (await insert.ExecuteNonQueryAsync(ct) == 1)
            {
                return true;
            }
        }
        // Kept by another visit of the same proof: read in a statement of its own, whose snapshot holds what that visit committed,
        // which the insert's own statement, waiting on it, never sees.
        await using var kept = identity.CreateCommand("""
            select exists (select from identity.levee_consent_requests
                           where id = $1 and subject = $2 and client_id = $3 and consumed_at is null and created_at > $4)
            """);
        kept.Parameters.Add(new() { Value = id });
        kept.Parameters.Add(new() { Value = subject });
        kept.Parameters.Add(new() { Value = clientId });
        kept.Parameters.Add(new() { Value = now - ConsentLifetime });
        return await kept.ExecuteScalarAsync(ct) is true;
    }

    /// <summary>A consent asked of <paramref name="subject"/> and not yet answered, for its page; null otherwise.</summary>
    public async Task<ConsentRequest?> AskedAsync(Guid id, string subject, CancellationToken ct) =>
        await ReadAsync("""
            select id, subject, client_id, request::text, partitions from identity.levee_consent_requests
            where id = $1 and subject = $2 and consumed_at is null and created_at > $3
            """, id, subject, ct);

    /// <summary>The consent asked of <paramref name="subject"/>, answered now and never again; null when it isn't one waiting.</summary>
    public async Task<ConsentRequest?> AnswerAsync(Guid id, string subject, CancellationToken ct) =>
        await ReadAsync("""
            update identity.levee_consent_requests set consumed_at = now()
            where id = $1 and subject = $2 and consumed_at is null and created_at > $3
            returning id, subject, client_id, request::text, partitions
            """, id, subject, ct);

    private async Task<ConsentRequest?> ReadAsync(string sql, Guid id, string subject, CancellationToken ct)
    {
        await using var command = identity.CreateCommand(sql);
        command.Parameters.Add(new() { Value = id });
        command.Parameters.Add(new() { Value = subject });
        command.Parameters.Add(new() { Value = time.GetUtcNow() - ConsentLifetime });
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(3))!, reader.GetFieldValue<string[]>(4))
            : null;
    }

    public async Task SweepAsync(CancellationToken ct)
    {
        await using var command = identity.CreateCommand("delete from identity.levee_consent_requests where created_at < $1");
        command.Parameters.Add(new() { Value = time.GetUtcNow() - TimeSpan.FromDays(1) });
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Whether the authorization <paramref name="id"/> is still valid, read from its row: never OpenIddict's entity cache, which
    /// another replica's revocation doesn't reach.
    /// </summary>
    public async Task<bool> ValidAsync(string id, CancellationToken ct)
    {
        await using var command = identity.CreateCommand("""select "Status" = 'valid' from identity."OpenIddictAuthorizations" where "Id" = $1""");
        command.Parameters.Add(new() { Value = id });
        return await command.ExecuteScalarAsync(ct) is true;
    }

    /// <summary>
    /// Revokes the authorization <paramref name="id"/> from inside a call, waiting on its row at most <see cref="HoldWait"/>, or not
    /// at all where <paramref name="now"/>: a call holding the consent may wait on what this call holds, where Postgres sees no
    /// cycle. True where it was revoked here, false where it wasn't valid; null where a call in flight holds it, nothing revoked.
    /// </summary>
    public async Task<bool?> RevokeWithinAsync(string id, bool now, CancellationToken ct)
    {
        await using var connection = await identity.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var bounded = new NpgsqlCommand($"set local lock_timeout = '{(now ? 1 : (int)HoldWait.TotalMilliseconds)}ms'", connection, transaction))
        {
            await bounded.ExecuteNonQueryAsync(ct);
        }
        await using var revoke = new NpgsqlCommand("""
            update identity."OpenIddictAuthorizations" set "Status" = 'revoked', "ConcurrencyToken" = $2 where "Id" = $1 and "Status" = 'valid'
            """, connection, transaction);
        revoke.Parameters.Add(new() { Value = id });
        revoke.Parameters.Add(new() { Value = Guid.NewGuid().ToString() });
        try
        {
            var revoked = await revoke.ExecuteNonQueryAsync(ct) > 0;
            await transaction.CommitAsync(ct);
            return revoked;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return null;
        }
    }

    /// <summary>
    /// The authorization <paramref name="id"/> as its row stands, valid; null where it isn't. Read from its row: never OpenIddict's
    /// entity cache, which another replica's revocation doesn't reach.
    /// </summary>
    public async Task<ConsentRow?> ConsentAsync(string id, CancellationToken ct)
    {
        await using var connection = await identity.OpenConnectionAsync(ct);
        return await ConsentAsync(connection, null, id, hold: false, ct);
    }

    /// <summary>
    /// The authorization <paramref name="id"/>, held valid until the returned hold's last lease ends: a share lock on its row, in a
    /// transaction of the store's own, so a revocation of it commits before this reads it or waits for the hold's end. What it
    /// is is read on the very connection that holds it, so a holder never asks the pool for another. Null where it isn't valid
    /// now, and nothing is held. Its admission, and its lock, are each waited for at most <see cref="HoldWait"/>; its admission
    /// not at all where <paramref name="underHold"/> (a call sending it holds one).
    /// </summary>
    public async Task<HeldConsent?> HoldValidAsync(string id, bool underHold, CancellationToken ct)
    {
        // The hold keeps one connection, and takes no other.
        var admission = underHold ? held.AdmitNow() : await held.AdmitWithinAsync(HoldWait, ct);
        NpgsqlConnection? connection = null;
        NpgsqlTransaction? transaction = null;
        try
        {
            connection = await identity.OpenConnectionAsync(ct);
            transaction = await connection.BeginTransactionAsync(ct);
            // A revocation holding the consent's row may itself wait on what the holder holds on another connection, where
            // Postgres sees no cycle: the holder gives up first.
            await using (var bounded = new NpgsqlCommand($"set local lock_timeout = '{(int)HoldWait.TotalMilliseconds}ms'", connection, transaction))
            {
                await bounded.ExecuteNonQueryAsync(ct);
            }
            if (await ConsentAsync(connection, transaction, id, hold: true, ct) is { } row)
            {
                return new HeldConsent(row, connection, transaction, admission);
            }
        }
        catch
        {
            await ReleaseAsync(connection, transaction, admission);
            throw;
        }
        await ReleaseAsync(connection, transaction, admission);
        return null;
    }

    private static async Task<ConsentRow?> ConsentAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string id, bool hold, CancellationToken ct)
    {
        await using var read = new NpgsqlCommand($"""
            select a."Subject", c."ClientId", a."Properties" from identity."OpenIddictAuthorizations" a
              left join identity."OpenIddictApplications" c on c."Id" = a."ApplicationId"
              where a."Id" = $1 and a."Status" = 'valid'{(hold ? " for share of a" : "")}
            """, connection, transaction);
        read.Parameters.Add(new() { Value = id });
        await using var reader = await read.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }
        var properties = reader.IsDBNull(2) ? null : JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(reader.GetString(2));
        return new(reader.IsDBNull(0) ? null : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1),
            properties?.ToImmutableDictionary(StringComparer.Ordinal) ?? ImmutableDictionary<string, JsonElement>.Empty);
    }

    // Its transaction read only: ended, nothing to commit.
    private static async Task ReleaseAsync(NpgsqlConnection? connection, NpgsqlTransaction? transaction, IAsyncDisposable admitted)
    {
        try
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }
            if (connection is not null)
            {
                await connection.DisposeAsync();
            }
        }
        finally
        {
            await admitted.DisposeAsync();
        }
    }

    /// <summary>
    /// A consent held valid (<see cref="HoldValidAsync"/>), as it was read under its hold, until its last lease ends: its taker's,
    /// and each a call it sent took with <see cref="TryLease"/>. Each lease is ended once, by disposing it.
    /// </summary>
    internal sealed class HeldConsent(ConsentRow row, NpgsqlConnection connection, NpgsqlTransaction transaction, IAsyncDisposable admitted) : IAsyncDisposable
    {
        private readonly Lock _lock = new();
        private int _leases = 1;

        public ConsentRow Row { get; } = row;

        /// <summary>Another lease, while any is still out; false once the hold has ended.</summary>
        public bool TryLease()
        {
            lock (_lock)
            {
                if (_leases == 0)
                {
                    return false;
                }
                _leases++;
                return true;
            }
        }

        public ValueTask DisposeAsync()
        {
            lock (_lock)
            {
                if (_leases == 0 || --_leases > 0)
                {
                    return ValueTask.CompletedTask;
                }
            }
            return new(ReleaseAsync(connection, transaction, admitted));
        }
    }

    /// <summary>
    /// Holds the consents of one member, client, partition and resource to one change at a time, on every replica, until the
    /// returned lock is disposed.
    /// </summary>
    public async Task<IAsyncDisposable> TurnAsync(string key, CancellationToken ct)
    {
        // The store takes another connection while the turn holds this one.
        var admitted = await held.AdmitAsync(ct);
        NpgsqlConnection? connection = null;
        try
        {
            connection = await identity.OpenConnectionAsync(ct);
            await using var take = new NpgsqlCommand("select pg_advisory_lock(hashtextextended('levee_consents:' || $1, 0))", connection);
            take.Parameters.Add(new() { Value = key });
            await take.ExecuteNonQueryAsync(ct);
        }
        catch
        {
            try
            {
                if (connection is not null)
                {
                    await connection.DisposeAsync();
                }
            }
            finally
            {
                await admitted.DisposeAsync();
            }
            throw;
        }
        return new Turn(connection, key, admitted);
    }

    private sealed class Turn(NpgsqlConnection connection, string key, IAsyncDisposable admitted) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using (connection)
                {
                    await using var release = new NpgsqlCommand("select pg_advisory_unlock(hashtextextended('levee_consents:' || $1, 0))", connection);
                    release.Parameters.Add(new() { Value = key });
                    await release.ExecuteNonQueryAsync(CancellationToken.None);
                }
            }
            finally
            {
                await admitted.DisposeAsync();
            }
        }
    }
}
