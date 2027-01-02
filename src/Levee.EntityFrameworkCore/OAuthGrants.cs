using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// Connections' OAuth grants in Levee's schema, through its writers alone: each decision, consent and refresh's end committed
/// in a transaction of its own beside the operation's (<see cref="IUnitOfWork.BesideAsync"/>), so the operation's rollback never
/// takes a code recorded as spent or a token the vendor rotated; a disconnect in the operation's own, with its write.
/// </summary>
internal sealed class PostgresOAuthGrantLedger : IOAuthGrantLedger
{
    public bool Durable => true;

    public async Task<OAuthConsentBegun> BeginConsentAsync(OAuthGrantKey key, byte[] codeDigest, OperationContext call, CancellationToken ct)
    {
        await using var beside = await BesideAsync(call, key, ct);
        return await beside.RunAsync<OAuthConsentBegun>("* from {0}.levee_oauth_consent_begin($1, $2, $3, $4, $5, $6, $7)", () => [.. Key(beside.Scope, key), new() { Value = codeDigest }],
            async read => !await read.ReadAsync(ct) ? throw new InvalidOperationException("levee_oauth_consent_begin answered nothing.")
                : !read.IsDBNull(0) ? new OAuthConsentBegun.Taken(new OAuthConsentTurn(read.GetInt64(0), read.GetString(1)))
                // A turn's home is never null: none at all is a retired grant's answer.
                : read.IsDBNull(1) ? new OAuthConsentBegun.Retired()
                : new OAuthConsentBegun.Delivered(), ct);
    }

    public async Task<bool> EndConsentAsync(OAuthGrantKey key, long turn, OAuthSealedTokens tokens, OperationContext call, CancellationToken ct)
    {
        await using var beside = await BesideAsync(call, key, ct);
        return await beside.RunAsync("{0}.levee_oauth_consent_end($1, $2, $3, $4, $5, $6, $7, $8, $9, $10)",
            () => [.. Key(beside.Scope, key), new() { Value = turn }, .. Tokens(tokens)], async read => await read.ReadAsync(ct) && read.GetBoolean(0), ct);
    }

    public async Task<bool> StageConsentAsync(OAuthGrantKey key, long turn, OAuthSealedTokens tokens, TimeSpan lifetime, OperationContext call, CancellationToken ct)
    {
        await using var beside = await BesideAsync(call, key, ct);
        return await beside.RunAsync("{0}.levee_oauth_consent_stage($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11)",
            () => [.. Key(beside.Scope, key), new() { Value = turn }, .. Tokens(tokens), new() { Value = lifetime }], async read => await read.ReadAsync(ct) && read.GetBoolean(0), ct);
    }

    public async Task<OAuthConfirmed> ConfirmAsync(OAuthGrantKey key, long turn, long? continues, OperationContext call, CancellationToken ct)
    {
        var db = (call.Unit as PostgresUnitOfWork)?.Context ?? throw new InvalidOperationException(OAuthGrantChecks.NoUnit.Format(call.Descriptor.Name, key.Provider));
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        var tx = (NpgsqlTransaction?)db.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException(OAuthGrantChecks.NoUnit.Format(call.Descriptor.Name, key.Provider));
        if (AttemptRows.Of(db, key.Row) is not { } row)
        {
            return OAuthConfirmed.Superseded;
        }
        // The grant before the row, as a disconnect and the removal after it take them; the row then held until the confirm
        // commits, so one given another holder since the consent began waits for it, or is seen here and undoes the confirm.
        const string before = "levee_oauth_consent_confirm";
        await tx.SaveAsync(before, ct);
        string answered;
        try
        {
            // A confirm continuing nothing is 0.21's, so it runs on a schema whose 0.22 migration hasn't yet.
            answered = continues is { } replaced
                ? await db.Database.SqlQuery<string>(FormattableStringFactory.Create(
                    $"select {db.LeveeSchemaName()}.levee_oauth_consent_confirm({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}, {{6}}, {{7}}) as \"Value\"",
                    call.Scope.Key ?? "", key.Provider, key.Row.Schema, key.Row.Table, key.Row.Key, key.Row.Grant, turn, replaced)).SingleAsync(ct)
                : await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
                    $"select {db.LeveeSchemaName()}.levee_oauth_consent_confirm({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}, {{6}}) as \"Value\"",
                    call.Scope.Key ?? "", key.Provider, key.Row.Schema, key.Row.Table, key.Row.Key, key.Row.Grant, turn)).SingleAsync(ct) ? "confirmed" : "superseded";
        }
        catch (PostgresException e) when (continues is not null && e.SqlState == PostgresErrorCodes.UndefinedFunction)
        {
            var schema = db.LeveeSchemaName();
            throw new InvalidOperationException(OAuthGrantChecks.ContinueUninstalled.Format(call.Descriptor.Name, key.Provider, schema,
                schema == "public" ? "" : $"\"{schema}\""), e);
        }
        catch (PostgresException e) when (Refusal(e, call.Descriptor.Name, call.Scope, key) is { } refused)
        {
            throw refused;
        }
        var confirmed = answered switch
        {
            "confirmed" => OAuthConfirmed.Confirmed,
            "discontinued" => OAuthConfirmed.Discontinued,
            _ => OAuthConfirmed.Superseded,
        };
        // A row given another holder is superseded however the grant answered, a declared continuation included.
        if (confirmed != OAuthConfirmed.Superseded && !await row.StandsAsync(connection, tx, key.Row, key.Holder, ct, share: true))
        {
            await tx.RollbackAsync(before, ct);
            return OAuthConfirmed.Superseded;
        }
        // Refused for what it declared, it wrote nothing: the grant's lock let go, so the pending consent is the handler's as before.
        if (confirmed == OAuthConfirmed.Discontinued)
        {
            await tx.RollbackAsync(before, ct);
            return confirmed;
        }
        await tx.ReleaseAsync(before, ct);
        return confirmed;
    }

    public async Task RejectAsync(OAuthGrantKey key, long turn, OperationContext call, CancellationToken ct)
    {
        await using var beside = await BesideAsync(call, key, ct);
        await beside.RunAsync("{0}.levee_oauth_consent_reject($1, $2, $3, $4, $5, $6, $7)", () => [.. Key(beside.Scope, key), new() { Value = turn }],
            async read => await read.ReadAsync(ct), ct);
    }

    public async Task<long> GenerationAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct)
    {
        var db = (call.Unit as PostgresUnitOfWork)?.Context ?? throw new InvalidOperationException(OAuthGrantChecks.NoUnit.Format(call.Descriptor.Name, key.Provider));
        try
        {
            return await db.Database.SqlQuery<long>(FormattableStringFactory.Create(
                $"select {db.LeveeSchemaName()}.levee_oauth_grant_generation({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}) as \"Value\"",
                call.Scope.Key ?? "", key.Provider, key.Row.Schema, key.Row.Table, key.Row.Key, key.Row.Grant)).SingleAsync(ct);
        }
        catch (PostgresException e) when (Refusal(e, call.Descriptor.Name, call.Scope, key) is { } refused)
        {
            throw refused;
        }
    }

    public async Task<OAuthStaged?> StagedAsync(OAuthGrantKey key, long turn, OperationContext call, CancellationToken ct)
    {
        var row = AttemptRows.Of((call.Unit as PostgresUnitOfWork)?.Context, key.Row);
        await using var beside = await BesideAsync(call, key, ct);
        return await beside.TransactAsync<OAuthStaged?>(async (connection, tx) =>
        {
            OAuthStaged? staged;
            await using (var command = new NpgsqlCommand($"select s.home, s.access_token from {beside.Schema}.levee_oauth_staged_read($1, $2, $3, $4, $5, $6, $7) s", connection, tx))
            {
                command.Parameters.AddRange(Key(beside.Scope, key));
                command.Parameters.Add(new NpgsqlParameter { Value = turn });
                await using var read = await command.ExecuteReaderAsync(ct);
                staged = await read.ReadAsync(ct) ? new OAuthStaged(read.GetString(0), read.GetFieldValue<byte[]>(1)) : null;
            }
            // Then the row, as the caller reaches it: still naming the grant, held as the consent was begun. Read, never locked:
            // the finish that reads may have written the row in its own transaction.
            return (staged is not null && row is not null && await row.StandsAsync(connection, tx, key.Row, key.Holder, ct) ? staged : null, true);
        }, ct);
    }

    public async Task<bool> StagedHandAsync(OAuthGrantKey key, long turn, OperationContext call, CancellationToken ct)
    {
        var row = AttemptRows.Of((call.Unit as PostgresUnitOfWork)?.Context, key.Row);
        await using var beside = await BesideAsync(call, key, ct);
        return await beside.TransactAsync(async (connection, tx) =>
        {
            bool stands;
            await using (var command = new NpgsqlCommand($"select {beside.Schema}.levee_oauth_staged_hand($1, $2, $3, $4, $5, $6, $7)", connection, tx))
            {
                command.Parameters.AddRange(Key(beside.Scope, key));
                command.Parameters.Add(new NpgsqlParameter { Value = turn });
                stands = (bool)(await command.ExecuteScalarAsync(ct))!;
            }
            // The grant held first, then the row read fresh in the same transaction: a holder change that committed while the
            // grant was waited on is seen.
            return (stands && row is not null && await row.StandsAsync(connection, tx, key.Row, key.Holder, ct), true);
        }, ct);
    }

    public async Task<OAuthDecided> DecideAsync(OAuthGrantKey key, OAuthAsk ask, TimeSpan lease, TimeSpan skew, OperationContext call, CancellationToken ct)
    {
        var (generation, refused) = ask switch
        {
            OAuthAsk.Fresh => ((long?)null, (long?)null),
            OAuthAsk.Held held => (held.Generation, held.Refused),
            _ => throw new UnreachableException($"{ask} is no ask of a send's."),
        };
        var beside = await BesideAsync(call, key, ct);
        var owned = false;
        try
        {
            var decided = await beside.DecideAsync(key, "send", generation, refused, claim: null, outcome: null, tokens: null, lease, skew,
                (claimedUnder, claim) =>
                {
                    owned = true;
                    return new End(beside, key, claim, claimedUnder);
                }, ct);
            return decided;
        }
        finally
        {
            // A claim's end owns the connection it was claimed on: nothing of the operation's is needed to end it.
            if (!owned)
            {
                await beside.DisposeAsync();
            }
        }
    }

    public async Task<OAuthHanded> HandAsync(OAuthGrantKey key, long generation, OperationContext call, CancellationToken ct)
    {
        await using var beside = await BesideAsync(call, key, ct);
        return Handed(await beside.RowAsync(key, "hand", generation, refused: null, claim: null, outcome: null, tokens: null, null, null, ct), key);
    }

    public async Task DisconnectAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct)
    {
        var db = (call.Unit as PostgresUnitOfWork)?.Context ?? throw new InvalidOperationException(OAuthGrantChecks.NoUnit.Format(call.Descriptor.Name, key.Provider));
        try
        {
            await db.Database.ExecuteSqlAsync(FormattableStringFactory.Create($"select {db.LeveeSchemaName()}.levee_oauth_disconnect({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}})",
                call.Scope.Key ?? "", key.Provider, key.Row.Schema, key.Row.Table, key.Row.Key, key.Row.Grant), ct);
        }
        catch (PostgresException e) when (Refusal(e, call.Descriptor.Name, call.Scope, key) is { } refused)
        {
            throw refused;
        }
    }

    public async Task<bool> BeginAttemptAsync(OAuthGrantKey key, OAuthAttempt attempt, OperationContext call, CancellationToken ct)
    {
        var db = (call.Unit as PostgresUnitOfWork)?.Context ?? throw new InvalidOperationException(OAuthGrantChecks.NoUnit.Format(call.Descriptor.Name, key.Provider));
        try
        {
            return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
                $"select {db.LeveeSchemaName()}.levee_oauth_attempt_begin({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}}, {{6}}, {{7}}, {{8}}, {{9}}, {{10}}, {{11}}, {{12}}, {{13}}, {{14}}, {{15}}, {{16}}) as \"Value\"",
                call.Scope.Key ?? "", key.Provider, key.Row.Schema, key.Row.Table, key.Row.Key, key.Row.Grant,
                new NpgsqlParameter { Value = (object?)key.Holder ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text }, attempt.Id, attempt.StateDigest, attempt.Caller.Subject,
                attempt.ClientId, attempt.RedirectUri, attempt.Verifier, attempt.Until, attempt.Caller.Consenting,
                Nullable(attempt.Caller.Session, NpgsqlDbType.Text), Nullable(attempt.Caller.Access, NpgsqlDbType.Text))).SingleAsync(ct);
        }
        catch (PostgresException e) when (Refusal(e, call.Descriptor.Name, call.Scope, key) is { } refused)
        {
            throw refused;
        }
    }

    public async Task<OAuthAttemptFound?> ReadAttemptAsync(string provider, byte[] stateDigest, OAuthAttemptCaller caller, OperationContext call, CancellationToken ct)
    {
        await using var beside = await BesideAsync(call, provider, ct);
        return await beside.RunAsync("* from {0}.levee_oauth_attempt_read($1, $2, $3, $4, $5, $6, $7)",
            () => [new() { Value = beside.Scope.Key ?? "" }, new() { Value = provider }, new() { Value = stateDigest }, .. Caller(caller)],
            async read => !await read.ReadAsync(ct) ? null
                : new OAuthAttemptFound(new OAuthConnectionRow(read.GetString(0), read.GetString(1), read.GetString(2), read.GetGuid(3), read.GetGuid(4)),
                    read.IsDBNull(5) ? null : read.GetString(5), read.GetGuid(6), read.GetString(7), read.GetString(8), read.GetFieldValue<byte[]>(9),
                    read.GetFieldValue<DateTimeOffset>(10)), ct);
    }

    public async Task<OAuthAttemptFinished> FinishAttemptAsync(OAuthGrantKey key, OAuthAttemptFound attempt, OAuthAttemptCaller caller, byte[] codeDigest, bool staged,
        OperationContext call, CancellationToken ct)
    {
        var row = AttemptRows.Of((call.Unit as PostgresUnitOfWork)?.Context, key.Row);
        await using var beside = await BesideAsync(call, key, ct);
        try
        {
            return await Finished(beside);
        }
        catch (PostgresException e) when (Refusal(e, call.Descriptor.Name, call.Scope, key) is { } refused)
        {
            throw refused;
        }

        Task<OAuthAttemptFinished> Finished(Beside beside) => beside.TransactAsync<OAuthAttemptFinished>(async (connection, tx) =>
        {
            OAuthAttemptFinished finished;
            await using (var command = new NpgsqlCommand(
                $"select t.turn, t.home, t.taken, t.busy from {beside.Schema}.levee_oauth_attempt_finish($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14) t", connection, tx))
            {
                command.Parameters.AddRange(Key(beside.Scope, key));
                command.Parameters.AddRange(new NpgsqlParameter[] { new() { Value = attempt.Id }, new() { Value = attempt.Until }, new() { Value = caller.Subject }, new() { Value = codeDigest } });
                command.Parameters.AddRange(Caller(caller)[1..]);
                command.Parameters.Add(new NpgsqlParameter { Value = staged });
                await using var read = await command.ExecuteReaderAsync(ct);
                finished = !await read.ReadAsync(ct) ? new OAuthAttemptFinished.Gone()
                    : read.GetBoolean(3) ? new OAuthAttemptFinished.Busy()
                    : !read.GetBoolean(2) ? new OAuthAttemptFinished.Gone()
                    : new OAuthAttemptFinished.Taken(!read.IsDBNull(0) ? new OAuthConsentBegun.Taken(new OAuthConsentTurn(read.GetInt64(0), read.GetString(1)))
                        : read.IsDBNull(1) ? new OAuthConsentBegun.Retired()
                        : new OAuthConsentBegun.Delivered());
            }
            // Then the row, as the caller reaches it: still there, naming this grant, held as when the attempt was begun; one that
            // doesn't stand takes nothing. A removal or another grant committing after this read retires the grant, fencing the turn.
            if (finished is OAuthAttemptFinished.Taken && (row is null || !await row.StandsAsync(connection, tx, key.Row, attempt.RowHolder, ct)))
            {
                return (new OAuthAttemptFinished.Gone(), false);
            }
            return (finished, true);
        }, ct);
    }

    /// <summary>
    /// The store's decision as it answered it, each variant with exactly what it carries: one that answers without what its
    /// variant needs is a broken writer, never read as another answer.
    /// </summary>
    internal static OAuthDecided Decode(DecidedRow row, Func<long, Guid, IOAuthGrantEnd> claimed)
    {
        static T Carried<T>(T? value, string label, string column) where T : struct =>
            value ?? throw new InvalidOperationException($"levee_oauth_grant_decide answered {label} with no {column}.");
        static byte[] Bytes(byte[]? value, string label, string column) =>
            value ?? throw new InvalidOperationException($"levee_oauth_grant_decide answered {label} with no {column}.");
        return row.Verdict switch
        {
            "send" => new OAuthDecided.Send(row.Home, Carried(row.Generation, "send", "generation"), Carried(row.Issuance, "send", "issuance"),
                Bytes(row.Access, "send", "access_token"), row.AccessFor),
            "claimed" => new OAuthDecided.Claimed(row.Home, Carried(row.Generation, "claimed", "generation"), Carried(row.Claim, "claimed", "claim"),
                Bytes(row.Refresh, "claimed", "refresh_token"), claimed(Carried(row.Generation, "claimed", "generation"), Carried(row.Claim, "claimed", "claim"))),
            "wait" => new OAuthDecided.Wait(Carried(row.Generation, "wait", "generation")),
            "released" => new OAuthDecided.Released(),
            "superseded" => new OAuthDecided.Superseded(),
            "required" => new OAuthDecided.Required(),
            var other => throw new InvalidOperationException($"levee_oauth_grant_decide answered {other}, which levee_oauth_verdict doesn't name."),
        };
    }

    /// <summary>One row of <c>levee_oauth_grant_decide</c>'s answer, as it came.</summary>
    internal sealed record DecidedRow(string Verdict, string Home, long? Generation, long? Issuance, Guid? Claim, byte[]? Access, TimeSpan? AccessFor, byte[]? Refresh);

    private static readonly Func<long, Guid, IOAuthGrantEnd> NoClaim = (_, _) => throw new InvalidOperationException("A refresh's end claimed a refresh.");

    /// <summary>A handoff's answer: whether the consent stands, never a token.</summary>
    private static OAuthHanded Handed(DecidedRow row, OAuthGrantKey key) => row.Verdict switch
    {
        "send" => OAuthHanded.Stands,
        "superseded" => OAuthHanded.Superseded,
        "required" => OAuthHanded.Required,
        var other => throw new InvalidOperationException($"{key}'s grant store answered a handoff {other}, which a handoff is never answered."),
    };

    private static Task<Beside> BesideAsync(OperationContext call, OAuthGrantKey key, CancellationToken ct) => BesideAsync(call, key.Provider, ct);

    private static async Task<Beside> BesideAsync(OperationContext call, string provider, CancellationToken ct)
    {
        var beside = await (call.Unit?.BesideAsync(ct)
            ?? throw new InvalidOperationException(OAuthGrantChecks.NoUnit.Format(call.Descriptor.Name, provider)));
        return new Beside((NpgsqlConnection)beside.Connection, beside.Schema, beside.Target, call.Scope, call.Descriptor.Name, beside.Of);
    }

    private static NpgsqlParameter[] Key(WorkScope scope, OAuthGrantKey key) =>
    [
        new() { Value = scope.Key ?? "" }, new() { Value = key.Provider }, new() { Value = key.Row.Schema }, new() { Value = key.Row.Table },
        new() { Value = key.Row.Key }, new() { Value = key.Row.Grant },
    ];

    private static NpgsqlParameter[] Tokens(OAuthSealedTokens? tokens) =>
    [
        new() { Value = (object?)tokens?.Access ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Bytea },
        new() { Value = (object?)(tokens?.Access is null ? null : tokens.AccessLeft()) ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Interval },
        new() { Value = (object?)tokens?.Refresh ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Bytea },
    ];

    private static NpgsqlParameter Nullable(object? value, NpgsqlDbType type) => new() { Value = value ?? DBNull.Value, NpgsqlDbType = type };

    /// <summary>Who began an attempt, as its writers take it: the subject, then consenting, the sign-in and the access word.</summary>
    private static NpgsqlParameter[] Caller(OAuthAttemptCaller caller) =>
    [
        new() { Value = caller.Subject }, new() { Value = caller.Consenting }, Nullable(caller.Session, NpgsqlDbType.Text), Nullable(caller.Access, NpgsqlDbType.Text),
    ];

    /// <summary>The store's refusal of where the grant was asked from, as the run-time check that names its fix.</summary>
    private static InvalidOperationException? Refusal(PostgresException e, string operation, WorkScope scope, OAuthGrantKey key) => e.SqlState switch
    {
        LeveeSchema.GrantUnisolatedState => new(OAuthGrantChecks.GrantOnUnisolatedRoot.Format(operation, key.Provider, key.Row.Connection), e),
        LeveeSchema.GrantElsewhereState => new(OAuthGrantChecks.GrantKeptElsewhere.Format(operation, key.Provider, key.Row.Connection, scope.Key ?? ""), e),
        _ => null,
    };

    /// <summary>
    /// A connection of the grant's own, held to the operation's scope and its database, each use a transaction of its own that's
    /// committed before the connection goes back to the pool: what a claim's end keeps once the operation has ended.
    /// </summary>
    private sealed class Beside(NpgsqlConnection connection, string schema, object target, WorkScope scope, string operation, int of) : IAsyncDisposable
    {
        public WorkScope Scope => scope;

        public string Schema => schema;

        public Task<T> RunAsync<T>(string writer, Func<NpgsqlParameter[]> parameters, Func<NpgsqlDataReader, Task<T>> read, CancellationToken ct) =>
            TransactAsync(async (connection, tx) =>
            {
                await using var command = new NpgsqlCommand($"select {string.Format(System.Globalization.CultureInfo.InvariantCulture, writer, schema)}", connection, tx);
                command.Parameters.AddRange(parameters());
                await using var reader = await command.ExecuteReaderAsync(ct);
                return (await read(reader), true);
            }, ct);

        /// <summary>Work in a transaction of its own, committed only where it says so.</summary>
        public async Task<T> TransactAsync<T>(Func<NpgsqlConnection, NpgsqlTransaction, Task<(T Answer, bool Commit)>> work, CancellationToken ct)
        {
            await connection.OpenAsync(ct);
            try
            {
                // Read committed whatever the database's default: each writer sees a retirement that committed while it waited.
                await using var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
                // Its caller named, so a partition's ending deciding to disconnect at the vendor uses its own grant (levee_partition_unended).
                await PostgresBilledSendLedger.ScopeAsync(connection, tx, scope, target, ct, besideOf: of);
                var (answer, commit) = await work(connection, tx);
                if (commit)
                {
                    await tx.CommitAsync(ct);
                }
                return answer;
            }
            finally
            {
                await connection.CloseAsync();
            }
        }

        public async Task<OAuthDecided> DecideAsync(OAuthGrantKey key, string ask, long? generation, long? refused, Guid? claim, string? outcome, OAuthSealedTokens? tokens,
            TimeSpan? lease, TimeSpan? skew, Func<long, Guid, IOAuthGrantEnd> claimed, CancellationToken ct) =>
            Decode(await RowAsync(key, ask, generation, refused, claim, outcome, tokens, lease, skew, ct), claimed);

        public async Task<DecidedRow> RowAsync(OAuthGrantKey key, string ask, long? generation, long? refused, Guid? claim, string? outcome, OAuthSealedTokens? tokens,
            TimeSpan? lease, TimeSpan? skew, CancellationToken ct)
        {
            try
            {
                return await RunAsync("d.verdict::text, d.home, d.generation, d.issuance, d.claim, d.access_token, d.access_for, d.refresh_token "
                    + "from {0}.levee_oauth_grant_decide($1, $2, $3, $4, $5, $6, $7::{0}.levee_oauth_ask, $8, $9, $10, $11::{0}.levee_oauth_refresh_outcome, "
                    + "$12, $13, $14, $15, $16) d",
                    () => [
                        .. Key(scope, key), new() { Value = ask }, Nullable(generation, NpgsqlDbType.Bigint), Nullable(refused, NpgsqlDbType.Bigint),
                        Nullable(claim, NpgsqlDbType.Uuid), Nullable(outcome, NpgsqlDbType.Text), .. Tokens(tokens), Nullable(lease, NpgsqlDbType.Interval),
                        Nullable(skew, NpgsqlDbType.Interval),
                    ],
                    async read => await read.ReadAsync(ct)
                        ? new DecidedRow(read.GetString(0), read.GetString(1), read.IsDBNull(2) ? null : read.GetInt64(2), read.IsDBNull(3) ? null : read.GetInt64(3),
                            read.IsDBNull(4) ? null : read.GetGuid(4), Bytes(read, 5), read.IsDBNull(6) ? null : read.GetFieldValue<TimeSpan>(6), Bytes(read, 7))
                        : throw new InvalidOperationException("levee_oauth_grant_decide answered nothing."), ct);
            }
            catch (PostgresException e) when (Refusal(e, operation, scope, key) is { } refusal)
            {
                throw refusal;
            }
        }

        public ValueTask DisposeAsync() => connection.DisposeAsync();

        private static byte[]? Bytes(NpgsqlDataReader read, int column) => read.IsDBNull(column) ? null : read.GetFieldValue<byte[]>(column);
    }

    /// <summary>A claimed refresh's handoff and end, on the connection it was claimed on, under the consent it was claimed in.</summary>
    private sealed class End(Beside beside, OAuthGrantKey key, Guid claim, long generation) : IOAuthGrantEnd
    {
        public async Task<OAuthHanded> HandAsync(CancellationToken ct) =>
            Handed(await beside.RowAsync(key, "hand", generation, refused: null, claim, outcome: null, tokens: null, null, null, ct), key);

        public Task<OAuthDecided> EndAsync(OAuthEnd end, CancellationToken ct)
        {
            var (outcome, tokens) = end switch
            {
                OAuthEnd.Refreshed refreshed => ("refreshed", refreshed.Tokens),
                OAuthEnd.Unsent => ("unsent", (OAuthSealedTokens?)null),
                OAuthEnd.Spent => ("spent", null),
                _ => throw new UnreachableException($"{end} is no refresh's end."),
            };
            return beside.DecideAsync(key, "end", generation, refused: null, claim, outcome, tokens, null, TimeSpan.Zero, NoClaim, ct);
        }

        public ValueTask DisposeAsync() => beside.DisposeAsync();
    }
}

/// <summary>A grant's tokens sealed under the app's Data Protection key ring, by the purposes <see cref="OAuthGrants"/> binds each to.</summary>
internal sealed class DataProtectionOAuthGrantSeal(IDataProtectionProvider? protection) : IOAuthGrantSeal
{
    public byte[] Seal(string[] purposes, byte[] plain) => Protector(purposes).Protect(plain);

    public byte[] Open(string[] purposes, byte[] ciphertext) => Protector(purposes).Unprotect(ciphertext);

    private IDataProtector Protector(string[] purposes) =>
        (protection ?? throw new InvalidOperationException(OAuthGrantStoreChecks.NoKeyRing.Format("A connection's OAuth grant is")))
        .CreateProtector(purposes[0], purposes[1..]);
}

internal static class OAuthGrantStoreChecks
{
    private const string Area = "Vendor calls";

    public static readonly StartupCheck NotInstalled = new(Area,
        "{0} by each connection's OAuth grant, and {1}: each grant is kept there, so the app doesn't start. "
        + "Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants "
        + "(LeveeSchema.Grants, dotnet levee db grants); the Host starts once both have run.");

    public static readonly StartupCheck Reachable = new(Area,
        "{0} by each connection's OAuth grant, and the runtime role holds a privilege on {1} itself, so a query of the app's could read or change "
        + "a grant past Levee's writers. Fix: as the schema's owner, run this release's grants (LeveeSchema.Grants, dotnet levee db grants), which "
        + "reset the role to the writers alone, and take the role out of any predefined role that reads or writes every table "
        + "(pg_read_all_data, pg_write_all_data, pg_maintain).");

    public static readonly StartupCheck NoKeyRing = new(Area,
        "{0} sealed under the app's Data Protection key ring, and none is registered. Fix: register the key ring every node shares, persisted "
        + "and protected at rest, under one application name: services.AddDataProtection().SetApplicationName(\"<your-app>\").PersistKeysTo...(...).");

    public static readonly StartupCheck RingPerNode = new(Area,
        "{0} by each connection's OAuth grant, sealed under the app's Data Protection key ring, and no repository keeps the ring, so each node "
        + "keeps its own (a directory of its own, or memory): a grant one node keeps is unreadable to the next. Fix: keep the ring where every node "
        + "reads it, on services.AddDataProtection(): .PersistKeysToDbContext<YourKeysContext>(), .PersistKeysToStackExchangeRedis(<yourRedis>), "
        + ".PersistKeysToAzureBlobStorage(<yourBlobUri>, <yourCredential>).");

    public static readonly StartupCheck AppUnnamed = new(Area,
        "{0} by each connection's OAuth grant, sealed under the app's Data Protection key ring, and no application name is set, so Data Protection "
        + "tells this app apart by its directory, {1}: a node deployed to another directory reads no grant. Fix: name the app, the same on every node "
        + "and never changed once grants are kept: services.AddDataProtection().SetApplicationName(\"<your-app>\").");

    public static readonly StartupCheck ProtectorElsewhere = new(Area,
        "{0} by each connection's OAuth grant, and grants would be sealed by an IDataProtectionProvider, {1}, that doesn't use the key ring "
        + "the app keeps: every grant it seals is lost with it, at the latest as the process ends. Fix: leave grants to the ring "
        + "services.AddDataProtection() keeps: remove UseEphemeralDataProtectionProvider(), or the IDataProtectionProvider registered in place of "
        + "Data Protection's own.");

    public static readonly StartupCheck RingThatDoesntSeal = new(Area,
        "{0} by each connection's OAuth grant, but the Data Protection key ring doesn't open what it seals: {1}. Fix: make the ring readable and "
        + "writable by every node (its key store reachable, its keys' protection, a KMS key or a certificate, available here).");

    /// <summary>Its subject, as each message opens: the providers whose connections' grants Levee keeps; empty when there are none.</summary>
    public static string Named(IEnumerable<OAuthGrantUse> uses)
    {
        var providers = uses.Select(u => u.Provider).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return providers switch
        {
            [] => "",
            [var one] => $"{one} authenticates",
            _ => $"{string.Join(", ", providers)} authenticate",
        };
    }

    /// <summary>
    /// What the runtime role, in its own transaction, finds of the grants' tables and writers: null when they're there and
    /// reached through the writers alone. Asked only where a provider's grants are Levee's to keep.
    /// </summary>
    public static async Task<string?> MissingAsync(DbContext db, IEnumerable<OAuthGrantUse> uses, CancellationToken ct)
    {
        if (Named(uses) is not { Length: > 0 } named)
        {
            return null;
        }
        var schema = db.LeveeSchemaName();
        var tables = new[]
        {
            $"{schema}.{LeveeSchema.OAuthGrantTable}", $"{schema}.{LeveeSchema.OAuthCodeTable}", $"{schema}.{LeveeSchema.OAuthRetiredTable}",
            $"{schema}.{LeveeSchema.OAuthAttemptTable}",
        };
        var writers = LeveeSchema.OAuthGrantFunctions(schema).Concat(LeveeSchema.OAuthAttemptFunctions(schema)).ToArray();
        // Read from the ACLs, so a privilege a later Postgres adds is one too: ownership, or any entry for the role, a role it
        // belongs to or PUBLIC, on the table or a column of it; or a predefined role that reaches every table with no entry.
        static string Held(string relation) => $"""
            (exists (select 1 from pg_catalog.pg_class c where c.oid = to_regclass('{relation}') and pg_has_role(current_user, c.relowner, 'member'))
              or exists (select 1 from pg_catalog.pg_class c cross join lateral aclexplode(c.relacl) x
                         where c.oid = to_regclass('{relation}') and c.relacl is not null and (x.grantee = 0 or pg_has_role(current_user, x.grantee, 'member')))
              or exists (select 1 from pg_catalog.pg_attribute a cross join lateral aclexplode(a.attacl) x
                         where a.attrelid = to_regclass('{relation}') and a.attacl is not null and (x.grantee = 0 or pg_has_role(current_user, x.grantee, 'member'))))
            """;
        var found = await db.Database.SqlQuery<string>(FormattableStringFactory.Create($$"""
            select case
              when {{string.Join(" or ", tables.Select(t => $"to_regclass('{t}') is null"))}}
                or {{string.Join(" or ", writers.Select(w => $"to_regprocedure('{w}') is null"))}}
                or to_regprocedure('{{schema}}.{{LeveeSchema.GrantRetireTrigger}}()') is null
                then 'missing'
              when exists (select 1 from pg_catalog.pg_roles r where r.rolname in ('pg_read_all_data', 'pg_write_all_data', 'pg_maintain')
                           and pg_has_role(current_user, r.oid, 'member')) then 'every table'
              when {{Held(tables[0])}} then '{{tables[0]}}'
              when {{Held(tables[1])}} then '{{tables[1]}}'
              when {{Held(tables[2])}} then '{{tables[2]}}'
              when {{Held(tables[3])}} then '{{tables[3]}}'
              when not ({{string.Join(" and ", writers.Select(w => $"has_function_privilege(to_regprocedure('{w}'), 'execute')"))}}) then 'ungranted'
              else 'ok' end as "Value"
            """)).SingleAsync(ct);
        return found switch
        {
            "ok" => null,
            "missing" => OAuthGrantStoreChecks.NotInstalled.Format(named, $"{schema}'s Levee schema lacks {LeveeSchema.OAuthGrantTable}, {LeveeSchema.OAuthCodeTable}, {LeveeSchema.OAuthRetiredTable}, {LeveeSchema.OAuthAttemptTable} or their writers (an installation from before 0.17.0)"),
            "ungranted" => OAuthGrantStoreChecks.NotInstalled.Format(named, "the runtime role isn't granted their writers"),
            "every table" => OAuthGrantStoreChecks.Reachable.Format(named, $"every table, {tables[0]} among them,"),
            _ => OAuthGrantStoreChecks.Reachable.Format(named, found),
        };
    }
}

/// <summary>
/// The key ring a Host keeping connections' grants seals them under, as it starts: registered, Data Protection's own and
/// sealing what it opens; outside Development, kept where every node reads it and under an application name of the app's,
/// not its directory.
/// </summary>
internal sealed class OAuthKeyRingAtStart : ILeveeStartCheck
{
    public static readonly OAuthKeyRingAtStart Instance = new();

    private static readonly byte[] Probe = "levee:oauth-at-start"u8.ToArray();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        if (OAuthGrantStoreChecks.Named(services.GetServices<OAuthGrantUse>()) is not { Length: > 0 } named)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
        if (services.GetService<IDataProtectionProvider>() is not { } protection)
        {
            return Task.FromResult<IReadOnlyList<string>>([OAuthGrantStoreChecks.NoKeyRing.Format($"{named} by each connection's OAuth grant,")]);
        }
        var problems = new List<string>();
        if (services.GetService<IHostEnvironment>() is { } environment && !environment.IsDevelopment())
        {
            if (services.GetService<IOptions<KeyManagementOptions>>()?.Value.XmlRepository is null)
            {
                problems.Add(OAuthGrantStoreChecks.RingPerNode.Format(named));
            }
            var directory = environment.ContentRootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var discriminator = services.GetService<IOptions<DataProtectionOptions>>()?.Value.ApplicationDiscriminator;
            if (string.IsNullOrWhiteSpace(discriminator)
                || string.Equals(discriminator.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), directory, StringComparison.Ordinal))
            {
                problems.Add(OAuthGrantStoreChecks.AppUnnamed.Format(named, directory));
            }
        }
        try
        {
            var protector = protection.CreateProtector(OAuthGrants.Purpose, "levee:start");
            var probe = protector.Protect(Probe);
            if (!protector.Unprotect(probe).AsSpan().SequenceEqual(Probe))
            {
                problems.Add(OAuthGrantStoreChecks.RingThatDoesntSeal.Format(named, "what it sealed opened as something else"));
            }
            // Data Protection's payload names its key after a magic header: one the ring's key manager doesn't hold was made by a
            // provider in its place (an ephemeral one).
            else if (!(probe is [0x09, 0xF0, 0xC9, 0xF0, ..] && probe.Length >= 20 && services.GetService<IKeyManager>() is { } keys
                && keys.GetAllKeys().Any(k => k.KeyId == new Guid(probe.AsSpan(4, 16)))))
            {
                problems.Add(OAuthGrantStoreChecks.ProtectorElsewhere.Format(named, protection.GetType().Name));
            }
        }
        catch (System.Security.Cryptography.CryptographicException e)
        {
            problems.Add(OAuthGrantStoreChecks.RingThatDoesntSeal.Format(named, e.Message));
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }
}
