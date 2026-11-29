using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Levee.EntityFrameworkCore;

/// <summary>An aggregate's history, read from the audit on the operation's own context, so row-level security holds it to its scope.</summary>
internal sealed class PostgresAggregateHistory<TContext>(TContext db) : IAggregateHistory
    where TContext : DbContext
{
    public async Task<IReadOnlyList<AggregateChange>> OfAsync<TId>(TId id, CancellationToken ct)
        where TId : notnull
    {
        ArgumentNullException.ThrowIfNull(id);
        var root = Aggregates.KeyedBy(db.Model, typeof(TId)) switch
        {
            [var one] => one,
            [] => throw new InvalidOperationException(
                $"No aggregate root in {db.GetType().Name} is keyed by a {typeof(TId).Name}, so there's no history to read by one. Fix: name the root by "
                + "the type of its key, a typed id in Kernel when it has one (public readonly record struct WorkOrderId(Guid Value), its key mapped with "
                + "HasConversion(id => id.Value, value => new WorkOrderId(value))): history.OfAsync(order.Id, ct)."),
            var several => throw new InvalidOperationException(
                $"A {typeof(TId).Name} keys {string.Join(" and ", several.Select(k => k.ClrType.Name))} in {db.GetType().Name}, so whose history to read "
                + $"can't be told. Fix: key each root by an id of its own type, a typed id in Kernel (public readonly record struct {several[0].ClrType.Name}Id(Guid Value), "
                + $"its key mapped with HasConversion(id => id.Value, value => new {several[0].ClrType.Name}Id(value))), and read it by that."),
        };
        var schema = db.Model.FindEntityType(typeof(LeveeAuditRecord))?.GetSchema() ?? "public";
        var named = AuditedAggregate.Json([AuditedAggregate.Of(root, [id])]);
        var rows = await db.Database.SqlQuery<Row>(FormattableStringFactory.Create(
            $$"""select at as "At", subject as "Subject", operation as "Operation" from {{schema}}.{{LeveeSchema.AuditTable}} where aggregates @> {0}::jsonb order by at, id""",
            named)).ToListAsync(ct);
        return [.. rows.Select(r => new AggregateChange(r.At, r.Subject, r.Operation))];
    }

    private sealed class Row
    {
        public DateTimeOffset At { get; init; }

        public string Subject { get; init; } = "";

        public string Operation { get; init; } = "";
    }
}
