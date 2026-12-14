using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Levee.Inbound;

/// <summary>
/// The inbound module's part of the database as the Host's sources need it, asked on the app role's own connection: the inbox
/// and its functions, with the isolation check (each first operation of a Host never started too), since a delivery is kept and
/// processed through them; and, at start, each source's roots and children, held to what its deliveries are bound by: each
/// mapped, every column it names a column, its table isolated as one of Levee's own installers isolates one, so a binding is
/// never guessed, no two of one source's roots in one table, and a part of an aggregate named by its own key to its own root.
/// </summary>
internal sealed class InboundAtStartChecks(IEnumerable<InboundSource> registered) : IModuleCheck
{
    private readonly IReadOnlyList<InboundSource> sources = [.. registered.OrderBy(s => s.Name, StringComparer.Ordinal)];

    public async Task<IReadOnlyList<string>> IsolationAsync(DbContext db, CancellationToken ct) =>
        await InboxChecksAtStart.MissingAsync(db, [.. sources.Select(s => s.Name)], sources.Any(s => s.Options.Poll is not null),
            sources.Any(s => s.Options.Socket is not null), ct) is { } unkept ? [unkept] : [];

    public async Task<IReadOnlyList<string>> AtStartAsync(DbContext db, CancellationToken ct) => await RootsUnheldAsync(db, ct);

    private async Task<List<string>> RootsUnheldAsync(DbContext db, CancellationToken ct)
    {
        var problems = new List<string>();
        foreach (var source in sources.Where(s => s.Options.Roots.Count > 0))
        {
            var relations = new Dictionary<long, string>();
            foreach (var root in source.Options.Roots)
            {
                if (db.Model.FindEntityType(root.Type) is not { } type || type.GetTableName() is not { } table)
                {
                    problems.Add(InboundRootChecks.RootUnmapped.Format(source.Name, root.Type.Name, db.GetType().Name));
                    continue;
                }
                foreach (var column in root.Slots.Append(root.Account).OfType<string>())
                {
                    if (type.FindProperty(column) is not { } property || property.GetColumnName(Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier.Table(table, type.GetSchema())) is null)
                    {
                        problems.Add(InboundRootChecks.RootColumnUnmapped.Format(source.Name, root.Type.Name, column));
                    }
                }
                if (type.FindPrimaryKey() is not { Properties: [var key] } || Stored(key) != typeof(Guid))
                {
                    problems.Add(InboundRootChecks.RootKeyNotUuid.Format(source.Name, root.Type.Name));
                }
                var relation = AuditedAggregate.RelationOf(type);
                // As Postgres resolves it, so one table spelled two ways is one.
                var oid = await db.Database.SqlQuery<long>($"select coalesce(pg_catalog.to_regclass({relation})::oid::int8, 0) as \"Value\"").SingleAsync(ct);
                if (oid != 0 && relations.TryGetValue(oid, out var other))
                {
                    problems.Add(InboundRootChecks.RootsOneTable.Format(source.Name, $"{other} and {root.Type.Name}", relation));
                }
                relations[oid] = root.Type.Name;
                // Proven as a holder's reader would, so a held table is named as one, not as no isolation at all.
                var (isolation, problem) = await InboundRootIsolation.ProveAsync(db, relation, ct, held: true);
                if (isolation is null)
                {
                    problems.Add(InboundRootChecks.RootUnisolated.Format(source.Name, root.Type.Name, relation, problem));
                }
                else if (isolation.Holder is { } holder)
                {
                    problems.Add(InboundRootChecks.RootHeld.Format(source.Name, root.Type.Name, relation, holder));
                }
                else if (isolation.Level == RootLevel.Parent && source.Options.Socket is not null)
                {
                    problems.Add(InboundRootChecks.HeldUnderParent.Format(source.Name, root.Type.Name, relation));
                }
                if (root.Children is { } children)
                {
                    problems.AddRange(await ChildrenUnheldAsync(db, source.Name, type, children, ct));
                }
            }
        }
        return problems;
    }

    private static Type Stored(Microsoft.EntityFrameworkCore.Metadata.IProperty property) =>
        property.GetTypeMapping().Converter?.ProviderClrType ?? property.ClrType;

    private static async Task<List<string>> ChildrenUnheldAsync(DbContext db, string source, Microsoft.EntityFrameworkCore.Metadata.IEntityType root, InboundChildren children,
        CancellationToken ct)
    {
        if (db.Model.FindEntityType(children.Type) is not { } type || type.GetTableName() is not { } table || type.FindPrimaryKey() is not { Properties: [_] })
        {
            return [InboundRootChecks.ChildUnmapped.Format(source, children.Type.Name, db.GetType().Name)];
        }
        var problems = new List<string>();
        foreach (var column in new[] { children.RootKey, children.Name, children.Age }.OfType<string>())
        {
            if (type.FindProperty(column) is not { } property || property.GetColumnName(Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier.Table(table, type.GetSchema())) is null)
            {
                problems.Add(InboundRootChecks.RootColumnUnmapped.Format(source, children.Type.Name, column));
            }
        }
        if (type.FindProperty(children.RootKey) is { } rootKey && Stored(rootKey) != typeof(Guid))
        {
            problems.Add(InboundRootChecks.ChildKeyNotUuid.Format(source, children.Type.Name, children.RootKey, root.ClrType.Name));
        }
        if (AggregateLanguage.Of(db.Model).PartOf(type) is { } part
            && (part.Root != root || part.Parent.Properties is not [var own] || own.Name != children.RootKey))
        {
            problems.Add(InboundRootChecks.ChildNotItsRoots.Format(source, children.Type.Name, root.ClrType.Name, children.RootKey, part.Root.ClrType.Name,
                part.Parent.Properties[0].Name));
        }
        var relation = AuditedAggregate.RelationOf(type);
        var (isolation, problem) = await InboundRootIsolation.ProveAsync(db, relation, ct, held: true);
        if (isolation is null)
        {
            problems.Add(InboundRootChecks.ChildUnisolated.Format(source, children.Type.Name, relation, problem));
        }
        else if (isolation.Holder is { } holder)
        {
            problems.Add(InboundRootChecks.RootHeld.Format(source, children.Type.Name, relation, holder));
        }
        return problems;
    }
}
