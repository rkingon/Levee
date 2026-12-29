using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// A provider action's kept answers' tokens: read in the operation's own transaction, so they're of the snapshot the
/// credential it sends was loaded in, under a savepoint so a failure there leaves the handler's transaction as it was;
/// forgotten in that transaction, so a forget holds once its write commits and not at all if it rolls back; refreshed
/// beside it, committed at once, on a connection held to resolve where the operation's own does.
/// </summary>
internal sealed class PostgresKeptTokens : IKeptTokens
{
    private const string Savepoint = "levee_kept_tokens";

    public async Task<Result<KeptTokens>> ReadAsync(ICallContext call, byte[] account, byte[] request, ISealed? loaded, CancellationToken ct)
    {
        var db = Db(call);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        var tx = (NpgsqlTransaction?)db.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException(KeptTokenChecks.NoUnit.Format(call.Descriptor.Name));
        // In the statement that reads the tokens, so both are of one moment whatever the transaction's isolation.
        var compared = loaded is { Slot: { } slot, Root: { } root, Ciphertext: not null } && Row(db, root, slot) is { } row ? (Slot: slot, Row: row) : ((SealedSlot Slot, string Row)?)null;
        var current = compared is { } at
            ? $"coalesce((select {Identifiers.Quote(at.Slot.Column)} = $3 from {Identifiers.Quote(at.Slot.Schema)}.{Identifiers.Quote(at.Slot.Table)} where {Identifiers.Quote(at.Row)} = $4), false)"
            : loaded is null ? "true" : "false";
        await tx.SaveAsync(Savepoint, ct);
        try
        {
            await using var command = new NpgsqlCommand($"select {db.LeveeSchemaName()}.levee_kept_tokens($1, $2), {current}", connection, tx)
            {
                Parameters = { new() { Value = account }, new() { Value = request } },
            };
            if (compared is not null)
            {
                command.Parameters.Add(new() { Value = loaded!.Ciphertext });
                command.Parameters.Add(new() { Value = loaded.Slot!.Key });
            }
            KeptTokens tokens;
            await using (var answered = await command.ExecuteReaderAsync(ct))
            {
                if (!await answered.ReadAsync(ct) || answered.GetValue(0) is not Guid[] { Length: 2 } read)
                {
                    throw new InvalidOperationException($"{db.LeveeSchemaName()}.levee_kept_tokens answered no tokens: run this release's LeveeSchema.Upgrade as the schema's owner.");
                }
                tokens = new KeptTokens(read[0], read[1], answered.GetBoolean(1));
            }
            await tx.ReleaseAsync(Savepoint, ct);
            return tokens;
        }
        catch (NpgsqlException e) when (!ct.IsCancellationRequested)
        {
            await tx.RollbackAsync(Savepoint, CancellationToken.None);
            return Error.Unavailable(LeveeErrors.StoreUnavailable,
                $"{call.Descriptor.Name}'s kept answer's tokens couldn't be read ({(e is PostgresException p ? p.SqlState : e.GetType().Name)}).");
        }
    }

    /// <summary>The key column of the table <paramref name="root"/> maps to <paramref name="slot"/>'s, or null where the model maps none.</summary>
    private static string? Row(DbContext db, Type root, SealedSlot slot) =>
        db.Model.FindEntityType(root) is { } type && type.GetTableName() is { } table && table == slot.Table && type.FindPrimaryKey() is { Properties: [var key] }
            ? key.GetColumnName(Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier.Table(table, type.GetSchema()))
            : null;

    public async Task ForgetAsync(ICallContext call, byte[] account, byte[]? request, CancellationToken ct)
    {
        var db = Db(call);
        await db.Database.ExecuteSqlAsync(FormattableStringFactory.Create($"select {db.LeveeSchemaName()}.levee_kept_forget({{0}}, {{1}})", account, request ?? []), ct);
    }

    public async Task<Result<Guid?>> RefreshAsync(ICallContext call, byte[] account, byte[] request, KeptTokens seen, CancellationToken ct)
    {
        var unit = (call as OperationContext)?.Unit ?? throw new InvalidOperationException(KeptTokenChecks.NoUnit.Format(call.Descriptor.Name));
        var (beside, schema, target) = await unit.BesideAsync(ct);
        await using var connection = (NpgsqlConnection)beside;
        try
        {
            await connection.OpenAsync(ct);
            await using var tx = await connection.BeginTransactionAsync(ct);
            await PostgresBilledSendLedger.ScopeAsync(connection, tx, call.Scope, target, ct);
            await using var refresh = new NpgsqlCommand($"select {schema}.levee_kept_refresh($1, $2, $3, $4)", connection, tx)
            {
                Parameters = { new() { Value = account }, new() { Value = request }, new() { Value = seen.Account }, new() { Value = seen.Request } },
            };
            var fresh = await refresh.ExecuteScalarAsync(ct) as Guid?;
            await tx.CommitAsync(ct);
            return fresh;
        }
        catch (NpgsqlException e) when (!ct.IsCancellationRequested && (e.IsTransient || e is not PostgresException))
        {
            return Error.Unavailable(LeveeErrors.StoreUnavailable, $"{call.Descriptor.Name}'s fresh answer's token couldn't be written.");
        }
    }

    private static DbContext Db(ICallContext call) =>
        ((call as OperationContext)?.Unit as PostgresUnitOfWork)?.Context ?? throw new InvalidOperationException(KeptTokenChecks.NoUnit.Format(call.Descriptor.Name));
}

internal static class KeptTokenChecks
{
    /// <summary>What the runtime role, in its own transaction, finds of the tokens and their functions: null when they're there and reached through the functions alone.</summary>
    public static async Task<string?> MissingAsync(DbContext db, IEnumerable<KeptActions> kept, CancellationToken ct)
    {
        var actions = kept.SelectMany(k => k.Actions.Select(a => $"{k.Provider} {a}")).Order(StringComparer.Ordinal).ToList();
        if (actions.Count == 0)
        {
            return null;
        }
        var schema = db.LeveeSchemaName();
        var table = $"{schema}.{LeveeSchema.KeptTokenTable}";
        var read = LeveeSchema.KeptTokensFunction(schema);
        var forget = LeveeSchema.KeptForgetFunction(schema);
        var refresh = LeveeSchema.KeptRefreshFunction(schema);
        // Read from the ACLs, as the vendor key's check does.
        var found = await db.Database.SqlQuery<string>(FormattableStringFactory.Create($$"""
            select case
              when to_regclass('{{table}}') is null or to_regprocedure('{{read}}') is null or to_regprocedure('{{forget}}') is null or to_regprocedure('{{refresh}}') is null then 'missing'
              when exists (select 1 from pg_catalog.pg_roles r where r.rolname in ('pg_read_all_data', 'pg_write_all_data', 'pg_maintain')
                           and pg_has_role(current_user, r.oid, 'member')) then 'reachable'
              when exists (select 1 from pg_catalog.pg_class c where c.oid = to_regclass('{{table}}') and pg_has_role(current_user, c.relowner, 'member'))
                or exists (select 1 from pg_catalog.pg_class c cross join lateral aclexplode(c.relacl) x
                           where c.oid = to_regclass('{{table}}') and c.relacl is not null and (x.grantee = 0 or pg_has_role(current_user, x.grantee, 'member')))
                or exists (select 1 from pg_catalog.pg_attribute a cross join lateral aclexplode(a.attacl) x
                           where a.attrelid = to_regclass('{{table}}') and a.attacl is not null and (x.grantee = 0 or pg_has_role(current_user, x.grantee, 'member')))
                then 'reachable'
              when not has_function_privilege(to_regprocedure('{{read}}'), 'execute') or not has_function_privilege(to_regprocedure('{{forget}}'), 'execute')
                or not has_function_privilege(to_regprocedure('{{refresh}}'), 'execute') then 'ungranted'
              else 'ok' end as "Value"
            """)).SingleAsync(ct);
        var named = actions.Count == 1 ? $"{actions[0]} is" : $"{string.Join(", ", actions)} are";
        return found switch
        {
            "missing" => KeptTokenChecks.NotInstalled.Format(named, $"{schema}'s Levee schema keeps no kept answer's tokens (an installation from before 0.29.0)"),
            "ungranted" => KeptTokenChecks.NotInstalled.Format(named, $"the runtime role isn't granted {read}, {forget} and {refresh}"),
            "reachable" => KeptTokenChecks.Reachable.Format(named, table),
            _ => null,
        };
    }

    public static readonly RunTimeCheck NoUnit = new("Vendor calls",
        "{0} sends or forgets a kept action outside a unit of work, which its answers' tokens are read beside and forgotten in. "
        + "Fix: send it from an operation's handler, through the port its adapter implements.");

    public static readonly StartupCheck NotInstalled = new("Vendor calls",
        "{0} kept, and {1}: a kept answer is keyed under its tokens, so the app doesn't start. "
        + "Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants "
        + "(LeveeSchema.Grants, dotnet levee db grants); the Host starts once both have run.");

    public static readonly StartupCheck Reachable = new("Vendor calls",
        "{0} kept, and the runtime role holds a privilege on {1} itself, where only levee_kept_tokens(), levee_kept_forget() and levee_kept_refresh() should reach it. "
        + "Fix: as the schema's owner, run this release's grants (LeveeSchema.Grants, dotnet levee db grants), which reset the role to the functions alone, "
        + "and take the role out of any predefined role that reads or writes every table (pg_read_all_data, pg_write_all_data, pg_maintain).");
}
