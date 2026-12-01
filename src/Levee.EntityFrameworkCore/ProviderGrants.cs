using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// Vendors' OAuth grants in Levee's schema, each read and written in a transaction of its own on a connection apart from any
/// operation's (made as the app's context makes its own, in a pool of its own), so an operation's rollback never takes a
/// refreshed grant with it. Through Npgsql itself, never EF's interceptable commands, and only through Levee's writers, under
/// the key's scope. A lease is the row's lock, held by a transaction that's ended by the server once it's been idle for the
/// lease's hold, so a node that stops mid-refresh lets the next one have it, and writes nothing after.
/// </summary>
internal sealed class PostgresProviderGrantStore<TContext>(IServiceScopeFactory scopes, IsolationChecked isolated) : IProviderGrantStore
    where TContext : DbContext
{
    public bool Durable => true;

    public async Task<byte[]?> ReadAsync(ProviderGrantKey key, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(key);
        var (connection, schema) = await ConnectAsync(ct);
        await using (connection)
        {
            await using var tx = await connection.BeginTransactionAsync(ct);
            await ScopeAsync(connection, tx, key, hold: null, ct);
            await using var read = new NpgsqlCommand($"select grant_value from {schema}.levee_provider_grant_read($1, $2)", connection, tx)
            {
                Parameters = { new() { Value = key.Provider }, new() { Value = key.Connection ?? "" } },
            };
            var kept = await read.ExecuteScalarAsync(ct);
            await tx.CommitAsync(ct);
            return kept as byte[];
        }
    }

    public async Task<IProviderGrantLease> LeaseAsync(ProviderGrantKey key, TimeSpan hold, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (hold <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(hold), hold, "A lease is held for some time.");
        }
        var (connection, schema) = await ConnectAsync(ct);
        NpgsqlTransaction? tx = null;
        try
        {
            tx = await connection.BeginTransactionAsync(ct);
            await ScopeAsync(connection, tx, key, hold, ct);
            await using var lease = new NpgsqlCommand($"select grant_value, version from {schema}.levee_provider_grant_lease($1, $2)", connection, tx)
            {
                Parameters = { new() { Value = key.Provider }, new() { Value = key.Connection ?? "" } },
            };
            await using var read = await lease.ExecuteReaderAsync(ct);
            await read.ReadAsync(ct);
            var grant = read.IsDBNull(0) ? null : (byte[])read.GetValue(0);
            var version = read.GetInt64(1);
            await read.CloseAsync();
            return new Lease(connection, tx, schema, key, version, grant);
        }
        catch
        {
            if (tx is not null)
            {
                await tx.DisposeAsync();
            }
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// A connection apart from any operation's, made as the app's context makes its own, and held to reach what the context's
    /// passed the isolation check on: its server, database, role and search path. A connection string's list of hosts, or a
    /// physical connection initializer, could otherwise keep grants where no check of Levee's has looked.
    /// </summary>
    private async Task<(NpgsqlConnection Connection, string Schema)> ConnectAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var own = (NpgsqlConnection)db.Database.GetDbConnection();
        var schema = db.Model.FindEntityType(typeof(LeveeAuditRecord))?.GetSchema() ?? "public";
        var settings = new NpgsqlConnectionStringBuilder(own.ConnectionString) { Enlist = false };
        settings.ApplicationName = $"{settings.ApplicationName}{(string.IsNullOrEmpty(settings.ApplicationName) ? "" : " ")}levee:grants";
        var connection = await own.CloneWithAsync(settings.ConnectionString, ct);
        try
        {
            await connection.OpenAsync(ct);
            await HeldAsync(connection, db.Model, ct);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
        return (connection, schema);
    }

    private async Task HeldAsync(NpgsqlConnection connection, Microsoft.EntityFrameworkCore.Metadata.IModel model, CancellationToken ct)
    {
        var passed = isolated.Passed.Keys.Where(k => k.Item1 == model).Select(k => k.Item2).ToList();
        // Outside a Host nothing has been checked yet (a test of the store alone), so there's nothing to hold it to.
        if (passed.Count == 0)
        {
            return;
        }
        await using var where = new NpgsqlCommand("""
            select inet_server_addr()::text, inet_server_port()::text, extract(epoch from pg_postmaster_start_time())::text, current_database()::text,
              current_user::text, current_setting('search_path')
            """, connection);
        await using var read = await where.ExecuteReaderAsync(ct);
        await read.ReadAsync(ct);
        string? Text(int column) => read.IsDBNull(column) ? null : read.GetString(column);
        var here = new IsolationTarget(Text(0), Text(1), Text(2)!, Text(3)!, Text(4)!, Text(5)!);
        if (!passed.Contains(here))
        {
            var theirs = passed[0];
            throw new InvalidOperationException(ProviderGrantChecks.Elsewhere.Format(
                $"{here.Database} as {here.Role} on {here.Address}:{here.Port}, search path {here.SearchPath}",
                $"{theirs.Database} as {theirs.Role} on {theirs.Address}:{theirs.Port}, search path {theirs.SearchPath}"));
        }
    }

    /// <summary>
    /// The key's scope for the transaction, and a lease's hold: the server ends the session once the transaction has been idle
    /// that long, which lets its lock go and aborts whatever it would have written.
    /// </summary>
    private static async Task ScopeAsync(NpgsqlConnection connection, NpgsqlTransaction tx, ProviderGrantKey key, TimeSpan? hold, CancellationToken ct)
    {
        await using var set = new NpgsqlCommand(hold is { } held
            ? """
              select set_config('levee.scope', $1, true), set_config('levee.platform', 'off', true),
                set_config('idle_in_transaction_session_timeout', $2, true), set_config('lock_timeout', $2, true)
              """
            : "select set_config('levee.scope', $1, true), set_config('levee.platform', 'off', true)", connection, tx)
        {
            Parameters = { new() { Value = key.Scope } },
        };
        if (hold is { } ms)
        {
            set.Parameters.Add(new() { Value = ((long)Math.Ceiling(ms.TotalMilliseconds)).ToString(CultureInfo.InvariantCulture) });
        }
        await set.ExecuteNonQueryAsync(ct);
    }

    private sealed class Lease(NpgsqlConnection connection, NpgsqlTransaction tx, string schema, ProviderGrantKey key, long version, byte[]? grant) : IProviderGrantLease
    {
        private bool _written;

        public byte[]? Grant => grant;

        public async Task<bool> WriteAsync(byte[]? written, CancellationToken ct)
        {
            if (_written)
            {
                throw new InvalidOperationException($"{key}'s lease was written already: a lease writes once.");
            }
            _written = true;
            try
            {
                await using var write = new NpgsqlCommand($"select {schema}.levee_provider_grant_write($1, $2, $3, $4)", connection, tx)
                {
                    Parameters =
                    {
                        new() { Value = key.Provider }, new() { Value = key.Connection ?? "" }, new() { Value = version },
                        new() { Value = (object?)written ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Bytea },
                    },
                };
                if (await write.ExecuteScalarAsync(ct) is not true)
                {
                    await tx.RollbackAsync(ct);
                    return false;
                }
                await tx.CommitAsync(ct);
                return true;
            }
            catch (NpgsqlException) when (!ct.IsCancellationRequested)
            {
                // The session the lease was held in is gone (its hold ran out, the server or the network failed): it wrote nothing
                // a later lease can't see past, since a commit that went unanswered is read as the grant's next version.
                return false;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await tx.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}

internal static class ProviderGrantChecks
{
    public static readonly StartupCheck NotInstalled = new("Vendor calls",
        "{0} by each connection's OAuth grant, kept in {1}, and {2}: each grant is read and refreshed there, so the app doesn't start. "
        + "Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants "
        + "(LeveeSchema.Grants, dotnet levee db grants); the Host starts once both have run.");

    public static readonly RunTimeCheck Elsewhere = new("Vendor calls",
        "A vendor's OAuth grant would be kept somewhere else ({0}) than the app's operations run, and passed Levee's checks ({1}): grants are kept where the app's data is. "
        + "Fix: name the app's host, database, role and search path in its connection string, not a physical connection initializer or a list of hosts, so a connection made from it reaches what the operation's does.");

    public static readonly StartupCheck Readable = new("Vendor calls",
        "{0} by each connection's OAuth grant, and the runtime role holds a privilege on {1} itself, so a query of the app's could read or change a token there. "
        + "Fix: as the schema's owner, run this release's grants (LeveeSchema.Grants, dotnet levee db grants), which reset the role to the grants' writers alone.");

    /// <summary>What the runtime role, in its own transaction, finds of the grants' table and writers: null when they're there and its own.</summary>
    public static async Task<string?> MissingAsync(DbContext db, IEnumerable<ProviderGrantUse> uses, CancellationToken ct)
    {
        var providers = uses.Select(u => u.Provider).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (providers.Count == 0)
        {
            return null;
        }
        var schema = db.Model.FindEntityType(typeof(LeveeAuditRecord))?.GetSchema() ?? "public";
        var table = $"{schema}.{LeveeSchema.ProviderGrantTable}";
        var (read, lease, write) = ($"{schema}.levee_provider_grant_read(text, text)", $"{schema}.levee_provider_grant_lease(text, text)",
            $"{schema}.levee_provider_grant_write(text, text, bigint, bytea)");
        var found = await db.Database.SqlQuery<string>(FormattableStringFactory.Create($$"""
            select case
              when to_regclass('{{table}}') is null or to_regprocedure('{{read}}') is null or to_regprocedure('{{lease}}') is null or to_regprocedure('{{write}}') is null
                then 'missing'
              when not (has_function_privilege(to_regprocedure('{{read}}'), 'execute') and has_function_privilege(to_regprocedure('{{lease}}'), 'execute')
                and has_function_privilege(to_regprocedure('{{write}}'), 'execute'))
                then 'ungranted'
              -- Read from the ACLs, so a privilege a later Postgres adds (17's maintain) is one too: ownership, or any entry for
              -- the role, a role it belongs to or PUBLIC, on the table or a column of it.
              when exists (select 1 from pg_catalog.pg_class c where c.oid = to_regclass('{{table}}') and pg_has_role(current_user, c.relowner, 'member'))
                or exists (select 1 from pg_catalog.pg_class c cross join lateral aclexplode(c.relacl) x
                           where c.oid = to_regclass('{{table}}') and c.relacl is not null and (x.grantee = 0 or pg_has_role(current_user, x.grantee, 'member')))
                or exists (select 1 from pg_catalog.pg_attribute a cross join lateral aclexplode(a.attacl) x
                           where a.attrelid = to_regclass('{{table}}') and a.attacl is not null and (x.grantee = 0 or pg_has_role(current_user, x.grantee, 'member')))
                -- A predefined role reaches every table with no entry in any ACL: reading all data, writing it, or maintaining it (17).
                or exists (select 1 from pg_catalog.pg_roles r where r.rolname in ('pg_read_all_data', 'pg_write_all_data', 'pg_maintain')
                           and pg_has_role(current_user, r.oid, 'member'))
                then 'readable'
              else 'ok' end as "Value"
            """)).SingleAsync(ct);
        var named = providers.Count == 1 ? $"{providers[0]} authenticates" : $"{string.Join(", ", providers)} authenticate";
        return found switch
        {
            "missing" => ProviderGrantChecks.NotInstalled.Format(named, table, $"{schema}'s Levee schema has no {LeveeSchema.ProviderGrantTable} or its writers (an installation from before 0.0.1-alpha.6.1)"),
            "ungranted" => ProviderGrantChecks.NotInstalled.Format(named, table, "the runtime role isn't granted its writers"),
            "readable" => ProviderGrantChecks.Readable.Format(named, table),
            _ => null,
        };
    }
}
