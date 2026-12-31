using System.Collections.Immutable;
using System.Text.Json;
using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;

namespace Levee.Identity;

/// <summary>An authorization as its row stands: whose, which client's, what it was granted under, and the words it granted.</summary>
internal sealed record ConsentRow(string? Subject, string? Client, ImmutableDictionary<string, JsonElement> Properties, ImmutableArray<string> Scopes);

/// <summary>
/// What a staff member granted a client on a resource under a grant, by the authorization it made: its words, and those of them
/// that were writes as the page showed them.
/// </summary>
internal sealed record StaffChoice(string Subject, Guid Grant, string Application, string Resource, string Authorization,
    ImmutableArray<string> Granted, ImmutableArray<string> Writes);

/// <summary>A consent asked for, as it waits for the member's answer: the authorization request it answers, and where it may act.</summary>
internal sealed record ConsentRequest(Guid Id, string Subject, string ClientId, IReadOnlyDictionary<string, string> Request, string[] Partitions);

/// <summary>
/// Third-party clients' rows and consents asked for, in the identity schema on the identity role: a client counted towards its
/// hour's limit as it's made, kept while it's used; a consent asked for answered once.
/// </summary>
internal sealed class ThirdPartyStore([FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity, TimeProvider time, HeldConnections held)
{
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

    /// <summary>The turn a client's staff connections are made, and the client forgotten, under (<see cref="TurnAsync"/>).</summary>
    public static string StaffTurn(string clientId) => $"staff\n{clientId}";

    /// <summary>Whether no one has used <paramref name="clientId"/> for <paramref name="lifetime"/>, read now.</summary>
    public async Task<bool> UnusedAsync(string clientId, TimeSpan lifetime, CancellationToken ct)
    {
        await using var command = identity.CreateCommand(
            "select exists (select from identity.levee_third_party_clients where client_id = $1 and coalesce(used_at, created_at) < $2)");
        command.Parameters.Add(new() { Value = clientId });
        command.Parameters.Add(new() { Value = time.GetUtcNow() - lifetime });
        return await command.ExecuteScalarAsync(ct) is true;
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

    /// <summary>
    /// Marks a consent still waiting as one shown with the words each partition grants (<see cref="ThirdParty.ReachField"/>): a
    /// request an earlier release kept, from then on answered by none.
    /// </summary>
    public async Task MarkReachAsync(Guid id, string subject, CancellationToken ct)
    {
        await using var command = identity.CreateCommand($$"""
            update identity.levee_consent_requests set request = request || jsonb_build_object('{{ThirdParty.ReachField}}', '1')
            where id = $1 and subject = $2 and consumed_at is null and request->>'{{ThirdParty.ReachField}}' is null
            """);
        command.Parameters.Add(new() { Value = id });
        command.Parameters.Add(new() { Value = subject });
        await command.ExecuteNonQueryAsync(ct);
    }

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
        // A client forgotten is never met again under its application's id: what was chosen for it goes with it.
        await using var choices = identity.CreateCommand("""
            delete from identity.levee_staff_choices s
            where not exists (select from identity."OpenIddictApplications" a where a."Id" = s.application_id)
            """);
        await choices.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// What a staff member just granted a client on a resource under a grant, by the authorization it made: what their next
    /// connection there starts from, in place of the one before.
    /// </summary>
    public async Task RememberAsync(StaffChoice choice, CancellationToken ct)
    {
        await using var command = identity.CreateCommand("""
            insert into identity.levee_staff_choices (subject, grant_id, application_id, resource, authorization_id, granted, writes, recorded_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8)
            on conflict (subject, grant_id, application_id, resource) do update
              set authorization_id = excluded.authorization_id, granted = excluded.granted, writes = excluded.writes, recorded_at = excluded.recorded_at
            """);
        command.Parameters.Add(new() { Value = choice.Subject });
        command.Parameters.Add(new() { Value = choice.Grant });
        command.Parameters.Add(new() { Value = choice.Application });
        command.Parameters.Add(new() { Value = choice.Resource });
        command.Parameters.Add(new() { Value = choice.Authorization });
        command.Parameters.Add(new() { Value = choice.Granted.ToArray() });
        command.Parameters.Add(new() { Value = choice.Writes.ToArray() });
        command.Parameters.Add(new() { Value = time.GetUtcNow() });
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>What <paramref name="subject"/> last granted the client on the resource under <paramref name="grant"/>; null where nothing's remembered.</summary>
    public async Task<StaffChoice?> RememberedAsync(string subject, Guid grant, string application, string resource, CancellationToken ct)
    {
        await using var command = identity.CreateCommand("""
            select authorization_id, granted, writes from identity.levee_staff_choices
            where subject = $1 and grant_id = $2 and application_id = $3 and resource = $4
            """);
        command.Parameters.Add(new() { Value = subject });
        command.Parameters.Add(new() { Value = grant });
        command.Parameters.Add(new() { Value = application });
        command.Parameters.Add(new() { Value = resource });
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new(subject, grant, application, resource, reader.GetString(0), [.. reader.GetFieldValue<string[]>(1)], [.. reader.GetFieldValue<string[]>(2)])
            : null;
    }

    /// <summary>What was remembered of the authorization <paramref name="id"/>, forgotten: its person revoked it.</summary>
    public async Task ForgetChoicesAsync(string id, CancellationToken ct)
    {
        await using var command = identity.CreateCommand("delete from identity.levee_staff_choices where authorization_id = $1");
        command.Parameters.Add(new() { Value = id });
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
    /// The authorization <paramref name="id"/> as its row stands, valid; null where it isn't. Read from its row: never OpenIddict's
    /// entity cache, which another replica's revocation doesn't reach.
    /// </summary>
    public async Task<ConsentRow?> ConsentAsync(string id, CancellationToken ct)
    {
        await using var connection = await identity.OpenConnectionAsync(ct);
        return await ConsentAsync(connection, id, ct);
    }

    private static async Task<ConsentRow?> ConsentAsync(NpgsqlConnection connection, string id, CancellationToken ct)
    {
        await using var read = new NpgsqlCommand("""
            select a."Subject", c."ClientId", a."Properties", a."Scopes" from identity."OpenIddictAuthorizations" a
              left join identity."OpenIddictApplications" c on c."Id" = a."ApplicationId"
              where a."Id" = $1 and a."Status" = 'valid'
            """, connection);
        read.Parameters.Add(new() { Value = id });
        await using var reader = await read.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }
        var properties = reader.IsDBNull(2) ? null : JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(reader.GetString(2));
        var scopes = reader.IsDBNull(3) ? null : JsonSerializer.Deserialize<string[]>(reader.GetString(3));
        return new(reader.IsDBNull(0) ? null : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1),
            properties?.ToImmutableDictionary(StringComparer.Ordinal) ?? ImmutableDictionary<string, JsonElement>.Empty, [.. scopes ?? []]);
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

    /// <summary>
    /// As <see cref="TurnAsync"/>, waiting at most <paramref name="wait"/> on others, for its admission, its connection and the
    /// turn together (zero: one try, an idle connection or none): null where it ran out, nothing held, for a caller whose turn's
    /// holder may be waiting on it.
    /// </summary>
    public async Task<IAsyncDisposable?> TryTurnAsync(string key, TimeSpan wait, CancellationToken ct)
    {
        using var limit = new CancellationTokenSource(wait, time);
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, ct);
        if (await held.TryAdmitAsync(limit.Token, ct) is not { } admitted)
        {
            return null;
        }
        NpgsqlConnection? connection = null;
        try
        {
            // Unpooled, an open waits on no one, and a new connection is all there is.
            connection = await identity.OpenConnectionAsync(held.Capacity is null ? ct : bounded.Token);
            await using var take = new NpgsqlCommand("select pg_try_advisory_lock(hashtextextended('levee_consents:' || $1, 0))", connection);
            take.Parameters.Add(new() { Value = key });
            // Each try on the caller's token alone, never cut off in flight: the deadline bounds the waits between them.
            while (!(bool)(await take.ExecuteScalarAsync(ct))!)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), bounded.Token);
            }
        }
        catch (Exception e)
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
            if (e is OperationCanceledException && !ct.IsCancellationRequested)
            {
                return null;
            }
            throw;
        }
        return new Turn(connection, key, admitted);
    }

    /// <summary>
    /// As <see cref="TurnAsync"/>, on <paramref name="connection"/>, which its caller already holds with its admission: the turn
    /// let go when disposed, the connection kept.
    /// </summary>
    public static async Task<IAsyncDisposable> TurnOnAsync(NpgsqlConnection connection, string key, CancellationToken ct)
    {
        await using (var take = new NpgsqlCommand("select pg_advisory_lock(hashtextextended('levee_consents:' || $1, 0))", connection))
        {
            take.Parameters.Add(new() { Value = key });
            await take.ExecuteNonQueryAsync(ct);
        }
        return new HeldTurn(connection, key);
    }

    private sealed class HeldTurn(NpgsqlConnection connection, string key) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await using var release = new NpgsqlCommand("select pg_advisory_unlock(hashtextextended('levee_consents:' || $1, 0))", connection);
            release.Parameters.Add(new() { Value = key });
            await release.ExecuteNonQueryAsync(CancellationToken.None);
        }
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
