using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Levee.EntityFrameworkCore;

/// <summary>An aggregate's history, read from the audit on the operation's own context, so row-level security holds it to its scope.</summary>
internal sealed class PostgresAggregateHistory<TContext>(TContext db) : IAggregateHistory
    where TContext : DbContext
{
    public async Task<IReadOnlyList<AggregateChange>> OfAsync<TId>(TId id, CancellationToken ct)
        where TId : notnull
    {
        ArgumentNullException.ThrowIfNull(id);
        var (root, key) = Root(typeof(TId).Name);
        var schema = db.Model.FindEntityType(typeof(LeveeAuditRecord))?.GetSchema() ?? "public";
        var named = AuditedAggregate.Of(root, key, id);
        // Its table resolved as the writes' were; the aggregate's rows found by text equality, which row-level security lets the index serve.
        return await db.Database.SqlQuery<AggregateChange>(FormattableStringFactory.Create($$"""
            select a.at as "At", a.subject as "Subject", a.operation as "Operation"
            from {{schema}}.{{LeveeSchema.AuditAggregateTable}} g
            join {{schema}}.{{LeveeSchema.AuditTable}} a on a.id = g.audit_id
            where g.root_id = {1} and (g.root_schema, g.root_table) = (
              select s.nspname::text, c.relname::text from pg_catalog.pg_class c join pg_catalog.pg_namespace s on s.oid = c.relnamespace
              where c.oid = to_regclass({0}))
            order by a.at, a.id
            """, named.Relation, named.Id)).ToListAsync(ct);

        (IEntityType Root, IProperty Key) Root(string idName) => KeyedRoot.Of(db.Model, typeof(TId)) switch
        {
            KeyedRoot.One { Root: var one } => AuditedAggregate.Keyed(one) is { } keyed
                ? (one, keyed)
                : throw new InvalidOperationException(HistoryChecks.HistoryUnnamed.Format(
                    one.ClrType.Name, idName, AuditedAggregate.StoreType(one.FindPrimaryKey()!.Properties[0]))),
            KeyedRoot.Several { Roots: var several } => throw new InvalidOperationException(HistoryChecks.HistoryOfSeveralRoots.Format(
                idName, string.Join(" and ", several.Select(k => k.ClrType.Name)), db.GetType().Name, several[0].ClrType.Name)),
            KeyedRoot.Composite { Root: var composite } => throw new InvalidOperationException(HistoryChecks.HistoryOfACompositeKey.Format(
                idName, composite.ClrType.Name, string.Join(", ", composite.FindPrimaryKey()!.Properties.Select(p => p.Name)))),
            _ => throw new InvalidOperationException(HistoryChecks.HistoryOfNoRoot.Format(idName, db.GetType().Name)),
        };
    }
}

/// <summary>What reading an aggregate's history refuses: an id that names no one root the audit names.</summary>
internal static class HistoryChecks
{
    private const string Area = "Aggregates";

    private static string TypedId(string root) =>
        $"a typed id in Kernel over a Guid (public readonly record struct {root}Id(Guid Value), its key mapped with HasConversion(id => id.Value, value => new {root}Id(value)))";

    public static readonly RunTimeCheck HistoryUnnamed = new(Area,
        "{0} is keyed by a {1} stored as {2}, not a uuid or an integer, so its changes aren't named in the audit and its history isn't "
        + $"kept. Fix: key it by {TypedId("{0}")}, minted by context.NewId(), and read it by that.");

    public static readonly RunTimeCheck HistoryOfSeveralRoots = new(Area,
        "A {0} keys {1} in {2}, so whose history to read can't be told. "
        + $"Fix: key each root by an id of its own type, {TypedId("{3}")}, and read it by that.");

    public static readonly RunTimeCheck HistoryOfACompositeKey = new(Area,
        "A {0} is one part of {1}'s composite key ({2}), which one id can't name, so its history isn't kept. "
        + $"Fix: key {{1}} by one id, {TypedId("{1}")}, the rest of its key kept as values on its row.");

    public static readonly RunTimeCheck HistoryOfNoRoot = new(Area,
        "No aggregate root in {1} is keyed by a {0}, so there's no history to read by one. "
        + $"Fix: read it by the type of the root's key, {TypedId("Invoice")} when it has one: history.OfAsync(invoice.Id, ct).");
}
