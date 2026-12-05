using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// What a unit of work seals a credential with, and where: the app's key ring, its transaction's database, and the schema each
/// table that keeps one resolves to there, which the slot's encryption context names.
/// </summary>
internal sealed record SealedUnit(IDataProtectionProvider? Protection, string Database, IReadOnlyDictionary<IEntityType, string> Schemas, object Work,
    IsolationTarget Target);

/// <summary>
/// The <see cref="Sealed{TCredential}"/> columns of a model: each a <c>bytea</c> of ciphertext, sealed as the unit of work saves
/// its entity, bound to its row and column as the entity loads, and refused anywhere a row can't name it (a complex value, a
/// key the store generates, a key that isn't one UUID).
/// </summary>
internal static class SealedColumns
{
    private static readonly ConditionalWeakTable<IReadOnlyEntityType, IReadOnlyList<IProperty>> Columns = [];

    public static bool IsSealed(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Sealed<>);

    public static IReadOnlyList<IProperty> Of(IEntityType type) =>
        Columns.GetValue(type, t => [.. ((IEntityType)t).GetProperties().Where(p => IsSealed(p.ClrType))]);

    /// <summary>The ciphertext a column stores: never a credential not yet sealed, which reaching the store is a bug.</summary>
    public static byte[] Stored(ISealed value) => value.Ciphertext
        ?? throw new RepeatedBugException(SealedChecks.SealedCredentialStoredUnsealed.Format(value.Credential.Name));

    public static bool Same(ISealed? a, ISealed? b) =>
        ReferenceEquals(a, b) || (a?.Ciphertext is { } x && b?.Ciphertext is { } y && x.AsSpan().SequenceEqual(y));

    public static int Hash(ISealed value)
    {
        if (value.Ciphertext is not { } ciphertext)
        {
            return RuntimeHelpers.GetHashCode(value);
        }
        var hash = new HashCode();
        hash.AddBytes(ciphertext);
        return hash.ToHashCode();
    }

    /// <summary>What in the model's sealed columns no row can name, with its fix; null when every one is on a row keyed by one UUID.</summary>
    public static string? Problem(IModel model)
    {
        foreach (var type in model.GetEntityTypes().OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            foreach (var complex in Complex(type))
            {
                return SealedChecks.SealedInAComplexValue.Format(type.ClrType.Name, complex);
            }
            if (Of(type) is not [var first, ..])
            {
                continue;
            }
            if (type.GetTableName() is null || type.GetViewName() is not null || type.GetSqlQuery() is not null || type.GetFunctionName() is not null)
            {
                return SealedChecks.SealedOffATable.Format(type.ClrType.Name, first.Name);
            }
            if (type.FindPrimaryKey()?.Properties is not [var key] || Provider(key) != typeof(Guid))
            {
                return SealedChecks.SealedOnAKeyThatIsntOneUuid.Format(type.ClrType.Name, first.Name);
            }
            if (key.ValueGenerated != ValueGenerated.Never)
            {
                return SealedChecks.SealedOnAGeneratedKey.Format(type.ClrType.Name, first.Name, key.Name);
            }
        }
        return null;

        static IEnumerable<string> Complex(ITypeBase owner)
        {
            foreach (var complex in owner.GetComplexProperties())
            {
                if (complex.ComplexType.GetProperties().FirstOrDefault(p => IsSealed(p.ClrType)) is { } sealedOne)
                {
                    yield return $"{complex.Name}.{sealedOne.Name}";
                }
                foreach (var inner in Complex(complex.ComplexType))
                {
                    yield return $"{complex.Name}.{inner}";
                }
            }
        }
    }

    public static bool Any(IModel model) => model.GetEntityTypes().Any(t => Of(t).Count > 0);

    /// <summary>
    /// As the save begins writing: each credential not yet sealed on an entity added or changed is sealed for its row and
    /// column, and remembered as sealed by this unit; one loaded from another row, or from no row, is refused, since
    /// ciphertext doesn't move.
    /// </summary>
    public static void Seal(DbContext db, SealedUnit? sealing)
    {
        foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified).ToList())
        {
            foreach (var column in Of(entry.Metadata))
            {
                var property = entry.Property(column);
                if (property.CurrentValue is not ISealed value)
                {
                    continue;
                }
                if (sealing is null)
                {
                    throw new RepeatedBugException(SealedChecks.SealedOutsideAUnit.Format(entry.Metadata.ClrType.Name, column.Name));
                }
                var slot = SlotOf(entry.Metadata, column, entry.Property(entry.Metadata.FindPrimaryKey()!.Properties[0].Name).CurrentValue, sealing);
                if (value.Pending is { } pending)
                {
                    var protection = sealing.Protection ?? throw new RepeatedBugException(SealedChecks.SealedWithNoKeyRing.Format(entry.Metadata.ClrType.Name, column.Name));
                    property.CurrentValue = value.Bind(protection.CreateProtector(slot.Purposes).Protect(pending), slot, sealing.Work, entry.Metadata.ClrType);
                    SealedHere.Remember(sealing.Work, slot);
                }
                else if (value.Slot is not { } from)
                {
                    throw new RepeatedBugException(SealedChecks.SealedFromNoRow.Format(entry.Metadata.ClrType.Name, column.Name, value.Credential.Name));
                }
                else if (from != slot)
                {
                    throw new RepeatedBugException(SealedChecks.SealedCredentialMoved.Format(entry.Metadata.ClrType.Name, column.Name, value.Credential.Name));
                }
            }
        }
    }

    /// <summary>
    /// As an entity loads in a unit of work, tracked or not: each credential it holds is bound to its row and column, and to
    /// the unit, which alone may send it.
    /// </summary>
    public static void Bind(MaterializationInterceptionData data, object entity, SealedUnit? sealing)
    {
        if (sealing is null || data.EntityType is not IEntityType type || Of(type) is not { Count: > 0 } columns)
        {
            return;
        }
        var key = data.GetPropertyValue(type.FindPrimaryKey()!.Properties[0]);
        foreach (var column in columns)
        {
            if (data.GetPropertyValue(column) is ISealed { Ciphertext: { } ciphertext } read)
            {
                Set(column, entity, read.Bind(ciphertext, SlotOf(type, column, key, sealing), sealing.Work, type.ClrType));
            }
        }
    }

    private static void Set(IProperty column, object entity, object value)
    {
        if (column.FieldInfo is { } field)
        {
            field.SetValue(entity, value);
        }
        else
        {
            column.PropertyInfo!.SetValue(entity, value);
        }
    }

    private static SealedSlot SlotOf(IEntityType type, IProperty column, object? key, SealedUnit sealing)
    {
        var keyProperty = type.FindPrimaryKey()!.Properties[0];
        var stored = keyProperty.GetTypeMapping().Converter is { } converter ? converter.ConvertToProvider(key) : key;
        var table = type.GetTableName()!;
        return new SealedSlot(sealing.Database, sealing.Schemas[type], table, column.GetColumnName(StoreObjectIdentifier.Table(table, type.GetSchema())) ?? column.Name,
            stored is Guid id ? id : throw new RepeatedBugException(SealedChecks.SealedOnAKeyThatIsntOneUuid.Format(type.ClrType.Name, column.Name)));
    }

    private static Type Provider(IProperty key) => key.GetTypeMapping().Converter?.ProviderClrType ?? key.ClrType;
}

/// <summary>Maps every <see cref="Sealed{TCredential}"/> property to its ciphertext, compared by it, never by the credential.</summary>
internal sealed class SealedConvention : IModelFinalizingConvention
{
    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        foreach (var type in modelBuilder.Metadata.GetEntityTypes())
        {
            Map(type);
        }

        static void Map(IConventionTypeBase owner)
        {
            foreach (var property in owner.GetDeclaredProperties().Where(p => SealedColumns.IsSealed(p.ClrType)))
            {
                var credential = property.ClrType.GetGenericArguments()[0];
                property.Builder.HasConversion((ValueConverter)Activator.CreateInstance(typeof(SealedConverter<>).MakeGenericType(credential))!);
                property.Builder.HasValueComparer((ValueComparer)Activator.CreateInstance(typeof(SealedComparer<>).MakeGenericType(credential))!);
            }
            foreach (var complex in owner.GetDeclaredComplexProperties())
            {
                Map(complex.ComplexType);
            }
        }
    }
}

internal sealed class SealedConverter<TCredential>() : ValueConverter<Sealed<TCredential>, byte[]>(
    value => SealedColumns.Stored(value), stored => Sealed<TCredential>.Read(stored))
    where TCredential : class;

internal sealed class SealedComparer<TCredential>() : ValueComparer<Sealed<TCredential>>(
    (a, b) => SealedColumns.Same(a, b), value => SealedColumns.Hash(value), value => value)
    where TCredential : class;

/// <summary>
/// The key ring a model with sealed columns needs, as a Host starts: registered, and sealing what it opens, so the first
/// credential an operation saves isn't the first to find it missing.
/// </summary>
internal sealed class SealedAtStart<TContext> : IStartCheck
    where TContext : DbContext
{
    private static readonly byte[] Probe = "levee:sealed-at-start"u8.ToArray();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        if (!SealedColumns.Any(services.GetRequiredService<TContext>().Model))
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
        if (services.GetService<IDataProtectionProvider>() is not { } protection)
        {
            return Task.FromResult<IReadOnlyList<string>>([SealedChecks.NoKeyRingForSealedCredentials.Format(typeof(TContext).Name)]);
        }
        try
        {
            var protector = protection.CreateProtector(SealedSlot.Purpose, "levee:start");
            if (!protector.Unprotect(protector.Protect(Probe)).AsSpan().SequenceEqual(Probe))
            {
                return Task.FromResult<IReadOnlyList<string>>([SealedChecks.KeyRingThatDoesntSeal.Format(typeof(TContext).Name, "what it sealed opened as something else")]);
            }
        }
        catch (System.Security.Cryptography.CryptographicException e)
        {
            return Task.FromResult<IReadOnlyList<string>>([SealedChecks.KeyRingThatDoesntSeal.Format(typeof(TContext).Name, e.Message)]);
        }
        return Task.FromResult<IReadOnlyList<string>>([]);
    }
}
