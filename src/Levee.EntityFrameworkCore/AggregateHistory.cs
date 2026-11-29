using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Levee.EntityFrameworkCore;

/// <summary>An aggregate's history, read from the audit on the operation's own context, so row-level security holds it to its scope.</summary>
internal sealed class PostgresAggregateHistory<TContext>(TContext db) : IAggregateHistory
    where TContext : DbContext
{
    private static string TypedId(string root) =>
        $"a typed id in Kernel over a Guid (public readonly record struct {root}Id(Guid Value), its key mapped with HasConversion(id => id.Value, value => new {root}Id(value)))";

    public async Task<IReadOnlyList<AggregateChange>> OfAsync<TId>(TId id, CancellationToken ct)
        where TId : notnull
    {
        ArgumentNullException.ThrowIfNull(id);
        var (root, key) = Root(typeof(TId).Name);
        var schema = db.Model.FindEntityType(typeof(LeveeAuditRecord))?.GetSchema() ?? "public";
        var named = AuditedAggregate.Of(root, key, id);
        // Its table resolved as the writes' were; the aggregate's rows found by text equality, which row-level security lets the index serve.
        var rows = await db.Database.SqlQuery<Row>(FormattableStringFactory.Create($$"""
            select a.at as "At", a.subject as "Subject", a.operation as "Operation"
            from {{schema}}.{{LeveeSchema.AuditAggregateTable}} g
            join {{schema}}.{{LeveeSchema.AuditTable}} a on a.id = g.audit_id
            where g.root_id = {1} and (g.root_schema, g.root_table) = (
              select s.nspname::text, c.relname::text from pg_catalog.pg_class c join pg_catalog.pg_namespace s on s.oid = c.relnamespace
              where c.oid = to_regclass({0}))
            order by a.at, a.id
            """, named.Relation, named.Id)).ToListAsync(ct);
        return [.. rows.Select(r => new AggregateChange(r.At, r.Subject, r.Operation))];

        (IEntityType Root, IProperty Key) Root(string idName) => KeyedRoot.Of(db.Model, typeof(TId)) switch
        {
            KeyedRoot.One { Root: var one } => AuditedAggregate.Keyed(one) is { } keyed
                ? (one, keyed)
                : throw new InvalidOperationException(
                    $"{one.ClrType.Name} is keyed by a {idName} stored as {AuditedAggregate.StoreType(one.FindPrimaryKey()!.Properties[0])}, not a uuid or an integer, so its "
                    + $"changes aren't named in the audit and its history isn't kept. Fix: key it by {TypedId(one.ClrType.Name)}, "
                    + "minted by context.NewId(), and read it by that."),
            KeyedRoot.Several { Roots: var several } => throw new InvalidOperationException(
                $"A {idName} keys {string.Join(" and ", several.Select(k => k.ClrType.Name))} in {db.GetType().Name}, so whose history to read can't be "
                + $"told. Fix: key each root by an id of its own type, {TypedId(several[0].ClrType.Name)}, "
                + "and read it by that."),
            KeyedRoot.Composite { Root: var composite } => throw new InvalidOperationException(
                $"A {idName} is one part of {composite.ClrType.Name}'s composite key ({string.Join(", ", composite.FindPrimaryKey()!.Properties.Select(p => p.Name))}), "
                + $"which one id can't name, so its history isn't kept. Fix: key {composite.ClrType.Name} by one id, "
                + $"{TypedId(composite.ClrType.Name)}, the rest of its key kept as values on its row."),
            _ => throw new InvalidOperationException(
                $"No aggregate root in {db.GetType().Name} is keyed by a {idName}, so there's no history to read by one. Fix: read it by the type of the "
                + $"root's key, {TypedId("WorkOrder")} when it has one: history.OfAsync(order.Id, ct)."),
        };
    }

    private sealed class Row
    {
        public DateTimeOffset At { get; init; }

        public string Subject { get; init; } = "";

        public string Operation { get; init; } = "";
    }
}
