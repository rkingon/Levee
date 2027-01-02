using System.Diagnostics;
using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.Identity;

/// <summary>
/// The accounts ended (<c>identity.levee_account_endings</c>), each written in the app's transaction by Levee's function and read
/// here on the identity login by every entry point, from that commit: a token as it's used, a cookie as it's presented, a sign-in
/// as it's tried. The provider's side of the ending too: its proof that the store it reaches is the app's, and the finisher.
/// </summary>
internal sealed class AccountEndings([FromKeyedServices(IdentitySchema.Login)] NpgsqlDataSource identity) : IProviderEndings
{
    public async Task<bool> EndedAsync(string subject, CancellationToken ct)
    {
        await using var command = identity.CreateCommand("select exists (select from identity.levee_account_endings where subject = $1)");
        command.Parameters.Add(new() { Value = subject });
        return await command.ExecuteScalarAsync(ct) is true;
    }

    public async Task<Guid> ProveAsync(string subject, CancellationToken ct)
    {
        var nonce = Guid.NewGuid();
        await using var command = identity.CreateCommand("insert into identity.levee_store_proofs (nonce, subject, made_at) values ($1, $2, clock_timestamp())");
        command.Parameters.Add(new() { Value = nonce });
        command.Parameters.Add(new() { Value = subject });
        await command.ExecuteNonQueryAsync(ct);
        return nonce;
    }

    // What the proof, the finisher (AccountFinisher) and its sweep (RetryAsync) read and change, each privilege apiece.
    private static readonly (string Table, string[] Privileges)[] Ending =
    [
        ("levee_account_endings", ["SELECT", "UPDATE"]),
        ("levee_store_proofs", ["SELECT", "INSERT", "DELETE"]),
        .. new[] { "levee_sign_in_codes", "levee_sign_in_challenges", "levee_consent_requests", "levee_staff_choices", "OpenIddictTokens",
            "OpenIddictAuthorizations", "AspNetUsers" }.Select(t => (t, new[] { "SELECT", "DELETE" })),
        ("OpenIddictApplications", ["SELECT"]),
    ];

    public async Task<string?> MissingAsync(CancellationToken ct)
    {
        await using var command = identity.CreateCommand($"""
            select case when not has_schema_privilege('{IdentitySchema.Name}', 'USAGE') then 'USAGE on schema {IdentitySchema.Name}' else
              (select string_agg(format('%s on %s', p, t), ', ' order by t, p)
               from unnest($1::text[], $2::text[]) g(t, p)
               where to_regclass(format('{IdentitySchema.Name}.%I', t)) is null or not has_table_privilege(format('{IdentitySchema.Name}.%I', t), p)) end
            """);
        command.Parameters.Add(new() { Value = Ending.SelectMany(n => n.Privileges.Select(_ => n.Table)).ToArray() });
        command.Parameters.Add(new() { Value = Ending.SelectMany(n => n.Privileges).ToArray() });
        return await command.ExecuteScalarAsync(ct) as string;
    }

    public async Task FinishAsync(string subject, CancellationToken ct)
    {
        await using var connection = await identity.OpenConnectionAsync(ct);
        await AccountFinisher.FinishAsync(connection, subject, ct);
    }

    /// <summary>
    /// The sweep's, on <paramref name="connection"/>, its own: each ending not finished within <see cref="SignInCaller.Settle"/>
    /// (a stop after the commit, a finisher that failed) finished, and each finished that something of the account's was kept
    /// behind (a consent, a sign-in or a token already past its check as the finisher ran) erased again; and proofs no ending spent.
    /// </summary>
    public static async Task RetryAsync(NpgsqlConnection connection, DateTimeOffset now, CancellationToken ct, int page = 100)
    {
        await using (var proofs = new NpgsqlCommand("delete from identity.levee_store_proofs where made_at < $1", connection))
        {
            proofs.Parameters.Add(new() { Value = now - IdentityModuleSchema.ProofLifetime - TimeSpan.FromMinutes(5) });
            await proofs.ExecuteNonQueryAsync(ct);
        }
        // What's left is found by a join, each table read once, never one lookup per ending.
        await SweepPages.VisitAsync<Due>(async (after, size, token) =>
            {
                await using var read = new NpgsqlCommand("""
                    select subject from (
                      select e.subject from identity.levee_account_endings e where e.finished_at is null and e.ended_at < $1
                      union select a."Subject" from identity."OpenIddictAuthorizations" a join identity.levee_account_endings e on e.subject = a."Subject"
                        where e.finished_at is not null
                      union select r.subject from identity.levee_consent_requests r join identity.levee_account_endings e on e.subject = r.subject
                        where e.finished_at is not null
                      union select u."Id" from identity."AspNetUsers" u join identity.levee_account_endings e on e.subject = u."Id"
                        where e.finished_at is not null
                      union select t."Subject" from identity."OpenIddictTokens" t join identity.levee_account_endings e on e.subject = t."Subject"
                        where e.finished_at is not null and t."AuthorizationId" is null
                          and not exists (select from identity."OpenIddictApplications" p where p."Id" = t."ApplicationId" and p."ClientId" = t."Subject")) due
                    where subject > $2 order by subject limit $3
                    """, connection);
                read.Parameters.Add(new() { Value = now - SignInCaller.Settle });
                read.Parameters.Add(new() { Value = after?.Subject ?? "" });
                read.Parameters.Add(new() { Value = size });
                var rows = new List<Due>();
                await using var reader = await read.ExecuteReaderAsync(token);
                while (await reader.ReadAsync(token))
                {
                    rows.Add(new Due(reader.GetString(0)));
                }
                return rows;
            },
            (due, token) => AccountFinisher.FinishAsync(connection, due.Subject, token), page, ct);
    }

    private sealed record Due(string Subject);
}

/// <summary>
/// An ended account's rest erased, in one transaction on the connection it's given, in the subject's turn (a finisher or a
/// sign-up at its address beside it waits, then finds it done; a turn held past <see cref="LeveeSchema.AccountEndingWait"/> seconds
/// leaves it to the sweep): the codes and first-party verifications sent to its addresses
/// (all of them Levee's, whenever sent: erasure errs on the side of more; a vendor's spent reference is kept, since its row is
/// what refuses that reference again, and swept past its hour), its consent requests, its authorizations and every token issued
/// under them or to it, and its user, whose own rows (logins, claims, passkeys, registrations, provisionings) go with it. A
/// client's own token, which names the client as its subject and was issued under no authorization, isn't the account's
/// whatever its subject reads. Whole or not at all, so it's run again as often as asked: after its user has gone it erases
/// what's left from the ending's row alone. Nothing for a subject not ended.
/// </summary>
internal static class AccountFinisher
{
    private const string Authorizations = "select a.\"Id\" from identity.\"OpenIddictAuthorizations\" a where a.\"Subject\" = $1";

    private static readonly string[] Erasures =
    [
        """
        with ending as (select coalesce(e.addresses, '{}') as addresses from identity.levee_account_endings e where e.subject = $1),
        codes as (delete from identity.levee_sign_in_codes c using ending e
          where c.address = any (e.addresses) and (c.consumed_at is null or c.reference is null))
        delete from identity.levee_sign_in_challenges c using ending e where c.address = any (e.addresses)
        """,
        "delete from identity.levee_consent_requests where subject = $1",
        $"delete from identity.levee_staff_choices s where s.authorization_id in ({Authorizations})",
        $"""
        delete from identity."OpenIddictTokens" t where t."AuthorizationId" in ({Authorizations})
          or t."Subject" = $1 and t."AuthorizationId" is null
             and not exists (select from identity."OpenIddictApplications" p where p."Id" = t."ApplicationId" and p."ClientId" = $1)
        """,
        $"delete from identity.\"OpenIddictAuthorizations\" where \"Id\" in ({Authorizations})",
        "delete from identity.\"AspNetUsers\" where \"Id\" = $1",
        "update identity.levee_account_endings set finished_at = coalesce(finished_at, clock_timestamp()), addresses = null where subject = $1",
    ];

    public static async Task FinishAsync(NpgsqlConnection connection, string subject, CancellationToken ct)
    {
        await using var transaction = await connection.BeginTransactionAsync(ct);
        if (!await TurnAsync(connection, transaction, subject, ct))
        {
            await transaction.RollbackAsync(ct);
            return;
        }
        await using (var ended = new NpgsqlCommand("select exists (select from identity.levee_account_endings where subject = $1)", connection, transaction))
        {
            ended.Parameters.Add(new() { Value = subject });
            if (await ended.ExecuteScalarAsync(ct) is not true)
            {
                await transaction.RollbackAsync(ct);
                return;
            }
        }
        foreach (var sql in Erasures)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.Add(new() { Value = subject });
            await command.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    // Polled, never queued, as the ending takes it: a queued exclusive request would hold up every shared one behind it.
    private static async Task<bool> TurnAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string subject, CancellationToken ct)
    {
        await using var turn = new NpgsqlCommand("select pg_try_advisory_xact_lock(hashtextextended('levee_account:' || $1, 0))", connection, transaction);
        turn.Parameters.Add(new() { Value = subject });
        var waited = Stopwatch.StartNew();
        var wait = TimeSpan.FromMilliseconds(5);
        while (await turn.ExecuteScalarAsync(ct) is not true)
        {
            if (waited.Elapsed >= TimeSpan.FromSeconds(LeveeSchema.AccountEndingWait))
            {
                return false;
            }
            await Task.Delay(wait, ct);
            wait = TimeSpan.FromTicks(Math.Min(wait.Ticks * 2, TimeSpan.FromMilliseconds(100).Ticks));
        }
        return true;
    }
}
