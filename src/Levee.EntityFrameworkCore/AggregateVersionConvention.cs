using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// Maps each root's version onto <c>xmin</c>, a system column migrations leave alone, beside any token of the app's own;
/// auto-includes each child collection, so a root is never loaded without its parts; and leaves a child's Guid id the app's. At an attribute's precedence, so a
/// naming convention (snake_case), whichever runs last, can't move them; what the app writes itself still can, and is refused
/// at start.
/// </summary>
internal sealed class AggregateVersionConvention : IModelFinalizingConvention
{
    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        var versioned = new List<IConventionEntityType>();
        foreach (var root in modelBuilder.Metadata.GetEntityTypes().Where(e => Aggregates.IsRoot(e) && e.BaseType is null).ToList())
        {
            versioned.Add(root);
            foreach (var children in root.GetNavigations().Where(n => n.IsCollection && !n.TargetEntityType.IsOwned() && !Aggregates.IsRoot(n.TargetEntityType)))
            {
                children.Builder.AutoInclude(true, fromDataAnnotation: true);
                // A child's id is the app's (context.NewId()): left to EF's convention for a Guid key, a new child with its id set
                // would be taken for one already written.
                if (children.TargetEntityType.FindPrimaryKey()?.Properties is [{ ClrType: var id } key] && (id == typeof(Guid) || key.GetValueConverter()?.ProviderClrType == typeof(Guid)))
                {
                    key.Builder.ValueGenerated(ValueGenerated.Never, fromDataAnnotation: true);
                }
                versioned.Add(children.TargetEntityType);
            }
        }
        // A child row's version is its own row's xmin too: what says, under its root's lock, whether it's the one this operation read.
        foreach (var type in versioned.Distinct())
        {
            if (type.GetProperties().Any(p => Aggregates.IsVersion(p, p.GetColumnName())))
            {
                continue;
            }
            var declared = type.ClrType.GetProperty(Aggregates.VersionName);
            var version = declared?.PropertyType == typeof(uint)
                ? type.Builder.Property(declared)
                : type.Builder.Property(typeof(uint), "xmin");
            version?.HasColumnName("xmin", fromDataAnnotation: true);
            version?.HasColumnType("xid", fromDataAnnotation: true);
            version?.IsConcurrencyToken(true, fromDataAnnotation: true);
            version?.ValueGenerated(ValueGenerated.OnAddOrUpdate, fromDataAnnotation: true);
        }
    }
}
