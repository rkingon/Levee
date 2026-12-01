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
internal sealed class PostgresProviderGrantStore<TContext>(IServiceScopeFactory scopes) : IProviderGrantStore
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

    /// <summary>A connection apart from any operation's, made as the app's context makes its own: its server, database, role and search path.</summary>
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
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
        return (connection, schema);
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
              when has_table_privilege(to_regclass('{{table}}'), 'select, insert, update, delete, truncate, references, trigger')
                or has_any_column_privilege(to_regclass('{{table}}'), 'select, insert, update, references')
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
