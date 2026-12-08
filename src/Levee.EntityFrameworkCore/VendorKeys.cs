using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// The installation's secret a vendor's key is made under, read once per installation beside the operation's unit, on a
/// connection held to resolve where the operation's own does, and kept: by the server, its start, database, role and search
/// path the operation's isolation check found, so a configuration that comes to reach another installation reads that one's.
/// </summary>
internal sealed class PostgresVendorKeyring : IVendorKeyring
{
    private readonly ConcurrentDictionary<(object Target, string Schema), byte[]> _read = new();

    public async Task<Result<byte[]>> SecretAsync(ICallContext call, CancellationToken ct)
    {
        var unit = (call as OperationContext)?.Unit
            ?? throw new InvalidOperationException($"{call.Descriptor.Name} sends a keyed action from no unit of work to read its key's secret beside.");
        var (beside, schema, target) = await unit.BesideAsync(ct);
        await using var connection = (NpgsqlConnection)beside;
        if (_read.TryGetValue((target, schema), out var kept))
        {
            return kept;
        }
        try
        {
            await connection.OpenAsync(ct);
            await using var tx = await connection.BeginTransactionAsync(ct);
            await PostgresBilledSendLedger.ScopeAsync(connection, tx, call.Scope, target, ct);
            await using var read = new NpgsqlCommand($"select {LeveeSchema.VendorKeySecretFunction(schema)}", connection, tx);
            if (await read.ExecuteScalarAsync(ct) is not byte[] { Length: 32 } secret)
            {
                throw new InvalidOperationException($"{schema}'s secret for vendors' keys is missing: run this release's LeveeSchema.Upgrade as the schema's owner.");
            }
            await tx.CommitAsync(ct);
            return _read.GetOrAdd((target, schema), secret);
        }
        catch (NpgsqlException e) when (!ct.IsCancellationRequested && (e.IsTransient || e is not PostgresException))
        {
            return Error.Unavailable(LeveeErrors.StoreUnavailable, $"{call.Descriptor.Name}'s keyed send couldn't read the secret its key is made under, so it wasn't sent; try again.");
        }
    }
}

internal static class VendorKeyStartChecks
{
    public static readonly StartupCheck NotInstalled = new("Vendor calls",
        "{0} keyed, and {1}: each key the vendor is sent is made under the installation's secret, so the app doesn't start. "
        + "Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants "
        + "(LeveeSchema.Grants, dotnet levee db grants); the Host starts once both have run. Until then, a provider may send its keys unscoped, as before 0.11.0, ProviderOptions.UnscopedKeys = true where its options are set.");

    public static readonly StartupCheck Reachable = new("Vendor calls",
        "{0} keyed, and the runtime role holds a privilege on {1} itself, where only levee_vendor_key_secret() should read it. "
        + "Fix: as the schema's owner, run this release's grants (LeveeSchema.Grants, dotnet levee db grants), which reset the role to the function alone, "
        + "and take the role out of any predefined role that reads or writes every table (pg_read_all_data, pg_write_all_data, pg_maintain).");

    /// <summary>What the runtime role, in its own transaction, finds of the secret and its reader: null when it's there and reached through the reader alone.</summary>
    public static async Task<string?> MissingAsync(DbContext db, IEnumerable<KeyedActions> keyed, CancellationToken ct)
    {
        var actions = keyed.SelectMany(k => k.Actions.Select(a => $"{k.Provider} {a}")).Order(StringComparer.Ordinal).ToList();
        if (actions.Count == 0)
        {
            return null;
        }
        var schema = db.LeveeSchemaName();
        var table = $"{schema}.{LeveeSchema.VendorKeySecretTable}";
        var function = LeveeSchema.VendorKeySecretFunction(schema);
        var found = await db.Database.SqlQuery<string>(FormattableStringFactory.Create($$"""
            select case
              when to_regclass('{{table}}') is null or to_regprocedure('{{function}}') is null then 'missing'
              when not has_function_privilege(to_regprocedure('{{function}}'), 'execute') then 'ungranted'
              when has_table_privilege(to_regclass('{{table}}'), 'select, insert, update, delete, truncate, references, trigger')
                or has_any_column_privilege(to_regclass('{{table}}'), 'select, insert, update, references') then 'reachable'
              else 'ok' end as "Value"
            """)).SingleAsync(ct);
        var named = actions.Count == 1 ? $"{actions[0]} is" : $"{string.Join(", ", actions)} are";
        return found switch
        {
            "missing" => VendorKeyStartChecks.NotInstalled.Format(named, $"{schema}'s Levee schema has no secret for vendors' keys (an installation from before 0.11.0)"),
            "ungranted" => VendorKeyStartChecks.NotInstalled.Format(named, $"the runtime role isn't granted {function}"),
            "reachable" => VendorKeyStartChecks.Reachable.Format(named, table),
            _ => null,
        };
    }
}
