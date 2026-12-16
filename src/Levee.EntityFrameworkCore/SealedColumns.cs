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
/// The tables that keep a sealed credential, as a target resolves them: the schema each resolves to, which a slot's encryption
/// context names; and the tables whose sealed columns a fill's transaction may prove the platform's.
/// </summary>
internal sealed record SealedTables(IReadOnlyDictionary<IEntityType, string> Schemas, IReadOnlyList<SealedCandidate> Candidates);

/// <summary>
/// A table whose sealed columns are the platform's where it's proven <c>ShareAcrossScopes</c>: named as the model maps it, which
/// is what its rows are read by, the schema its slots were sealed under, and the columns each concrete entity maps in it.
/// </summary>
internal sealed record SealedCandidate(string Mapped, string Schema, string Table, IReadOnlyList<(IEntityType Type, IProperty Column)> Columns);

/// <summary>
/// What a unit of work seals a credential with, and where: the app's key ring, its transaction's database, the schema each table
/// that keeps one resolves to there, and the sealed columns its own transaction proved the platform's: none outside a fill,
/// where nothing reads the mark, nor for a credential sealed here, which this unit never sends.
/// </summary>
internal sealed record SealedUnit(IDataProtectionProvider? Protection, string Database, IReadOnlyDictionary<IEntityType, string> Schemas,
    IReadOnlySet<(IEntityType Type, IProperty Column)> Platform, object Work, IsolationTarget Target)
{
    /// <summary>The providers whose sends carry a connection's grant: each one's a grant replaced or removed is disconnected for.</summary>
    public IReadOnlyList<string> GrantProviders { get; init; } = [];

    /// <summary>
    /// The sealed columns whose table was proven the platform's in a snapshot nothing held the table's policy to (a read held
    /// to a member or a parent, under a fill whose units hold no lock on that table there): not the platform's, and said so.
    /// </summary>
    public IReadOnlySet<(IEntityType Type, IProperty Column)> Withheld { get; init; } = new HashSet<(IEntityType, IProperty)>();
}

/// <summary>
/// The <see cref="Sealed{TCredential}"/> columns of a model: each a <c>bytea</c> of ciphertext, sealed as the unit of work saves
/// its entity, bound to its row and column as the entity loads, and refused anywhere a row can't name it (a complex value, a
/// key the store generates, a key that isn't one UUID).
/// </summary>
internal static class SealedColumns
{
    private static readonly ConditionalWeakTable<IReadOnlyEntityType, IReadOnlyList<IProperty>> Columns = [];

    private static readonly ConditionalWeakTable<IReadOnlyEntityType, IReadOnlyList<IProperty>> Endpoints = [];

    private static readonly ConditionalWeakTable<IReadOnlyEntityType, IReadOnlyList<IProperty>> Grants = [];

    public static bool IsSealed(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Sealed<>);

    public static bool IsEndpoint(Type type) => type == typeof(TenantEndpoint);

    public static bool IsGrant(Type type) => type == typeof(OAuthGrant);

    public static IReadOnlyList<IProperty> Of(IEntityType type) =>
        Columns.GetValue(type, t => [.. ((IEntityType)t).GetProperties().Where(p => IsSealed(p.ClrType))]);

    /// <summary>The entity's tenant's endpoint, its path and query sealed as a credential is: one at most, which its credentials are held to.</summary>
    public static IReadOnlyList<IProperty> EndpointsOf(IEntityType type) =>
        Endpoints.GetValue(type, t => [.. ((IEntityType)t).GetProperties().Where(p => IsEndpoint(p.ClrType))]);

    /// <summary>The entity's OAuth grant: one at most, its tokens kept under its row by Levee's store.</summary>
    public static IReadOnlyList<IProperty> GrantsOf(IEntityType type) =>
        Grants.GetValue(type, t => [.. ((IEntityType)t).GetProperties().Where(p => IsGrant(p.ClrType))]);

    private static readonly ConditionalWeakTable<IReadOnlyEntityType, StrongBox<IProperty?>> Holders = [];

    /// <summary>The property the entity declares its row's holder in (<c>HasScopeHolderIsolation</c>): what its credentials are sealed under.</summary>
    public static IProperty? HolderOf(IEntityType type) =>
        Holders.GetValue(type, t => new(t.FindAnnotation(DeclaredHolders.Annotation)?.Value is string name ? ((IEntityType)t).FindProperty(name) : null)).Value;

    /// <summary>A holder as its column stores it, read as text, compared exactly: through the property's converter first; null for none.</summary>
    public static string? HolderText(IProperty property, object? value) =>
        (value is null ? null : property.GetTypeMapping().Converter is { } converter ? converter.ConvertToProvider(value) : value) switch
        {
            null => null,
            Guid id => id.ToString("D"),
            IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            var stored => stored.ToString(),
        };

    /// <summary>Whether the entity keeps anything under its row: a credential, an endpoint's path, or an OAuth grant.</summary>
    public static bool Keeps(IEntityType type) => Of(type).Count > 0 || EndpointsOf(type).Count > 0 || GrantsOf(type).Count > 0;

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
            if (EndpointsOf(type) is [var one, var two, ..])
            {
                return SealedChecks.EndpointTwice.Format(type.ClrType.Name, one.Name, two.Name);
            }
            if (GrantsOf(type) is [var grant, var other, ..])
            {
                return OAuthGrantChecks.GrantTwice.Format(type.ClrType.Name, grant.Name, other.Name);
            }
            if (Of(type).Concat(EndpointsOf(type)).Concat(GrantsOf(type)).FirstOrDefault() is not { } first)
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
                if (complex.ComplexType.GetProperties().FirstOrDefault(p => IsSealed(p.ClrType) || IsEndpoint(p.ClrType) || IsGrant(p.ClrType)) is { } sealedOne)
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

    public static bool Any(IModel model) => model.GetEntityTypes().Any(Keeps);

    /// <summary>
    /// As the save begins writing: each credential not yet sealed on an entity added or changed is sealed for its row and
    /// column, and remembered as sealed by this unit; one loaded from another row, or from no row, is refused, since
    /// ciphertext doesn't move.
    /// </summary>
    public static void Seal(DbContext db, SealedUnit? sealing)
    {
        foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList())
        {
            BindGrant(entry, sealing);
            if (entry.State == EntityState.Deleted)
            {
                continue;
            }
            var (holder, taken) = HolderAsSaved(entry);
            var origin = SealEndpoint(entry, sealing, holder, taken);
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
                    property.CurrentValue = value.Bind(protection.CreateProtector(slot.PurposesHeldTo(origin, holder)).Protect(pending), slot, sealing.Work, entry.Metadata.ClrType,
                        origin, platform: false, withheld: false, holder);
                    SealedHere.Remember(sealing.Work, slot);
                }
                else if (taken && value.Slot == slot && sealing.Protection is { } ring
                    && Rewrapped(ring, slot.PurposesHeldTo(origin), slot.PurposesHeldTo(origin, holder), value.Ciphertext!) is { } rewrapped)
                {
                    property.CurrentValue = value.Bind(rewrapped, slot, sealing.Work, entry.Metadata.ClrType, origin, platform: false, withheld: false, holder);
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
    /// The holder a held row is saved with, and whether this save takes it from none (an unheld row given a holder): what it seals
    /// under, and whether what it keeps sealed holding none becomes that holder's.
    /// </summary>
    private static (string? Holder, bool Taken) HolderAsSaved(EntityEntry entry)
    {
        if (HolderOf(entry.Metadata) is not { } column)
        {
            return (null, false);
        }
        var property = entry.Property(column);
        var holder = HolderText(column, property.CurrentValue);
        return (holder, holder is not null && entry.State == EntityState.Modified && HolderText(column, property.OriginalValue) is null);
    }

    /// <summary>
    /// What a row that holding none kept sealed, sealed again under the holder that takes it: a credential sealed holding none is the
    /// scope's, and taken with its row it's that holder's alone, so a later holder of the row never opens it. One that doesn't open
    /// holding none (sealed under a holder that gave the row up) is left as it is, opening for no one.
    /// </summary>
    private static byte[]? Rewrapped(Microsoft.AspNetCore.DataProtection.IDataProtectionProvider ring, string[] unheld, string[] held, byte[] ciphertext)
    {
        byte[]? plain = null;
        try
        {
            plain = ring.CreateProtector(unheld).Unprotect(ciphertext);
            return ring.CreateProtector(held).Protect(plain);
        }
        catch (System.Security.Cryptography.CryptographicException e) when (!SealedOpen.Unreachable(e))
        {
            return null;
        }
        finally
        {
            if (plain is not null)
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    /// <summary>
    /// The entity's OAuth grant as its save begins: a new one bound to its row and remembered as made by this unit, which never
    /// sends with it; one copied from another row refused; and one replaced, or removed with its row, refused unless this unit
    /// disconnected it at every provider that sends with grants, so no node sends with a grant its row no longer names. A platform's unit, which reaches no tenant's grant,
    /// may remove the row.
    /// </summary>
    private static void BindGrant(EntityEntry entry, SealedUnit? sealing)
    {
        if (GrantsOf(entry.Metadata) is not [var column])
        {
            return;
        }
        var property = entry.Property(column);
        var name = entry.Metadata.ClrType.Name;
        if (property.OriginalValue is OAuthGrant { } was && entry.State != EntityState.Added
            && (entry.State == EntityState.Deleted || property.CurrentValue is not OAuthGrant now || now.Id != was.Id)
            && sealing?.Work is PostgresUnitOfWork { Scope: { Platform: false, Parent: null } } work
            && SlotOf(entry.Metadata, column, entry.Property(entry.Metadata.FindPrimaryKey()!.Properties[0].Name).OriginalValue, sealing) is var row
            && !OAuthGrants.DisconnectedIn(work, new OAuthConnectionRow(row.Database, row.Schema, row.Table, row.Key, was.Id), sealing.GrantProviders))
        {
            throw new RepeatedBugException(OAuthGrantChecks.GrantLeftConnected.Format(name, column.Name,
                entry.State == EntityState.Deleted ? "removed" : "replaced"));
        }
        if (entry.State == EntityState.Deleted || property.CurrentValue is not OAuthGrant value)
        {
            return;
        }
        // Its tokens are sealed under its row's holder: given another, the grant is consented to again as that holder, never carried.
        if (entry.State == EntityState.Modified && HolderOf(entry.Metadata) is { } held && entry.Property(held) is var holderProperty
            && HolderText(held, holderProperty.OriginalValue) != HolderText(held, holderProperty.CurrentValue) && value.Slot is not null
            && !(sealing?.Work is PostgresUnitOfWork { Scope: { Platform: false, Parent: null } } changed
                && OAuthGrants.DisconnectedIn(changed, new OAuthConnectionRow(value.Slot.Database, value.Slot.Schema, value.Slot.Table, value.Slot.Key, value.Id),
                    sealing.GrantProviders)))
        {
            throw new RepeatedBugException(OAuthGrantChecks.GrantHolderChanged.Format(name, column.Name, held.Name));
        }
        if (sealing is null)
        {
            throw new RepeatedBugException(SealedChecks.SealedOutsideAUnit.Format(name, column.Name));
        }
        var slot = SlotOf(entry.Metadata, column, entry.Property(entry.Metadata.FindPrimaryKey()!.Properties[0].Name).CurrentValue, sealing);
        if (value.Slot is null)
        {
            // Set on the entity itself: the comparer holds the bound grant equal to the one it binds, so EF would write nothing.
            Set(column, entry.Entity, value.Bind(slot, sealing.Work, entry.Metadata.ClrType, HolderAsSaved(entry).Holder));
            SealedHere.Remember(sealing.Work, slot);
        }
        else if (value.Slot != slot)
        {
            throw new RepeatedBugException(SealedChecks.SealedCredentialMoved.Format(name, column.Name, nameof(OAuthGrant)));
        }
    }

    /// <summary>
    /// The entity's endpoint, its path and query sealed for its row and its origin where it's new, as its save begins: the
    /// origin its row's credentials are held to, or null for a row with none.
    /// </summary>
    private static string? SealEndpoint(EntityEntry entry, SealedUnit? sealing, string? holder, bool taken)
    {
        if (EndpointsOf(entry.Metadata) is not [var column] || entry.Property(column) is not { CurrentValue: TenantEndpoint value } property)
        {
            return null;
        }
        if (sealing is null)
        {
            throw new RepeatedBugException(SealedChecks.SealedOutsideAUnit.Format(entry.Metadata.ClrType.Name, column.Name));
        }
        var slot = SlotOf(entry.Metadata, column, entry.Property(entry.Metadata.FindPrimaryKey()!.Properties[0].Name).CurrentValue, sealing);
        if (value.Pending is { } pending)
        {
            var protection = sealing.Protection ?? throw new RepeatedBugException(SealedChecks.SealedWithNoKeyRing.Format(entry.Metadata.ClrType.Name, column.Name));
            property.CurrentValue = value.Sealed(protection.CreateProtector(value.Purposes(slot, holder)).Protect(System.Text.Encoding.UTF8.GetBytes(pending)), slot, sealing.Work,
                entry.Metadata.ClrType, holder);
            SealedHere.Remember(sealing.Work, slot);
        }
        else if (taken && value.Slot == slot && value.Ciphertext is { } ciphertext && sealing.Protection is { } ring
            && Rewrapped(ring, value.Purposes(slot, holder: null), value.Purposes(slot, holder), ciphertext) is { } rewrapped)
        {
            property.CurrentValue = value.Sealed(rewrapped, slot, sealing.Work, entry.Metadata.ClrType, holder);
        }
        else if (value.Slot is not { } from)
        {
            throw new RepeatedBugException(SealedChecks.SealedFromNoRow.Format(entry.Metadata.ClrType.Name, column.Name, nameof(TenantEndpoint)));
        }
        else if (from != slot)
        {
            throw new RepeatedBugException(SealedChecks.SealedCredentialMoved.Format(entry.Metadata.ClrType.Name, column.Name, nameof(TenantEndpoint)));
        }
        return value.Origin;
    }

    /// <summary>
    /// As an entity loads in a unit of work, tracked or not: each credential it holds, and its endpoint, bound to its row and
    /// column, and to the unit, which alone may send it; each credential held to the origin of the endpoint its row holds.
    /// </summary>
    public static void Bind(MaterializationInterceptionData data, object entity, SealedUnit? sealing)
    {
        if (sealing is null || data.EntityType is not IEntityType type || !Keeps(type))
        {
            return;
        }
        var key = data.GetPropertyValue(type.FindPrimaryKey()!.Properties[0]);
        var holder = HolderOf(type) is { } held ? HolderText(held, data.GetPropertyValue(held)) : null;
        string? origin = null;
        if (EndpointsOf(type) is [var endpoint] && data.GetPropertyValue(endpoint) is TenantEndpoint read)
        {
            origin = read.Origin;
            Set(endpoint, entity, read.Bind(SlotOf(type, endpoint, key, sealing), sealing.Work, type.ClrType, holder));
        }
        if (GrantsOf(type) is [var grant] && data.GetPropertyValue(grant) is OAuthGrant { } loaded)
        {
            Set(grant, entity, loaded.Bind(SlotOf(type, grant, key, sealing), sealing.Work, type.ClrType, holder));
        }
        foreach (var column in Of(type))
        {
            if (data.GetPropertyValue(column) is ISealed { Ciphertext: { } ciphertext } sealedOne)
            {
                Set(column, entity, sealedOne.Bind(ciphertext, SlotOf(type, column, key, sealing), sealing.Work, type.ClrType, origin,
                    sealing.Platform.Contains((type, column)), sealing.Withheld.Contains((type, column)), holder));
            }
        }
    }

    /// <summary>The origin of the endpoint a row holds, as its column's text holds it, for a reader of the row that isn't EF's.</summary>
    public static string? OriginOf(string? stored) => stored is null ? null : TenantEndpoint.Read(stored).Origin;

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
internal sealed class SealedAtStart<TContext> : ILeveeStartCheck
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

internal sealed class OAuthGrantConverter() : ValueConverter<OAuthGrant, Guid>(value => value.Id, stored => OAuthGrant.Read(stored));

internal sealed class OAuthGrantComparer() : ValueComparer<OAuthGrant>(
    (a, b) => ReferenceEquals(a, b) || (a != null && b != null && a.Id == b.Id), value => value.Id.GetHashCode(), value => value);

internal sealed class TenantEndpointConverter() : ValueConverter<TenantEndpoint, string>(value => value.Store(), stored => TenantEndpoint.Read(stored));

/// <summary>Compared by what's stored, never by the URL it seals: one not yet sealed is itself alone.</summary>
internal sealed class TenantEndpointComparer() : ValueComparer<TenantEndpoint>(
    (a, b) => Same(a, b), value => Hash(value), value => value)
{
    private static bool Same(TenantEndpoint? a, TenantEndpoint? b) =>
        ReferenceEquals(a, b) || (a?.Pending is null && b?.Pending is null && a?.Ciphertext is { } x && b?.Ciphertext is { } y && a.Origin == b.Origin
            && x.AsSpan().SequenceEqual(y));

    private static int Hash(TenantEndpoint value) =>
        value.Pending is not null || value.Ciphertext is null ? RuntimeHelpers.GetHashCode(value) : HashCode.Combine(value.Origin, value.Ciphertext.Length);
}
