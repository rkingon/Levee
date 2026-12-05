using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// A column of a child row: one of its own properties, or a member of a complex value on it (<c>Standing.Rank</c>), with
/// every property on its path a mark (<c>[Secret]</c>, <c>[Personal]</c>) may be on.
/// </summary>
internal sealed record Column(string Path, IProperty Property, IReadOnlyList<IComplexProperty> Through)
{
    private static readonly ConditionalWeakTable<IEntityType, IReadOnlyList<Column>> Columns = [];

    public static IReadOnlyList<Column> Of(IEntityType type) => Columns.GetValue(type, t =>
    {
        var columns = new List<Column>();
        void Walk(ITypeBase owner, string prefix, IReadOnlyList<IComplexProperty> through)
        {
            columns.AddRange(owner.GetProperties().Where(p => !(p.IsConcurrencyToken && p.ClrType == typeof(uint) && p.ValueGenerated == ValueGenerated.OnAddOrUpdate))
                .Select(p => new Column(prefix + p.Name, p, through)));
            foreach (var complex in owner.GetComplexProperties())
            {
                Walk(complex.ComplexType, $"{prefix}{complex.Name}.", [.. through, complex]);
            }
        }
        Walk(t, "", []);
        return columns;
    });

    /// <summary>
    /// What the audit keeps in place of this column's value, when it or a complex value it's in is a secret or personal; a
    /// sealed credential is a secret, marked or not.
    /// </summary>
    public string? Marker => SealedColumns.IsSealed(Property.ClrType) ? "[secret]" : Marks.Select(m => LeveeJson.Redaction(m.Member, m.Owner)).FirstOrDefault(m => m is not null);

    public bool Marked => Marker is not null;

    /// <summary>The tracker's entry for this column of <paramref name="entry"/>'s row.</summary>
    public PropertyEntry Entry(EntityEntry entry)
    {
        if (Through is [])
        {
            return entry.Property(Property.Name);
        }
        var complex = entry.ComplexProperty(Through[0]);
        foreach (var inner in Through.Skip(1))
        {
            complex = complex.ComplexProperty(inner);
        }
        return complex.Property(Property);
    }

    /// <summary>The property itself and each complex value it's in, each with the type it's declared on.</summary>
    public IEnumerable<(System.Reflection.PropertyInfo? Member, Type Owner)> Marks =>
        Through.Select(c => (c.PropertyInfo, c.DeclaringType.ClrType)).Append((Property.PropertyInfo, Property.DeclaringType.ClrType));

}
