using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Caching.Hybrid;

namespace Levee.Caching;

/// <summary>
/// A key type as it's declared, checked once, the first time it's used: what it caches, for how long, whether every scope
/// shares it, and the shape of its value as the wire writes it.
/// </summary>
internal sealed class KeyType
{
    private static readonly ConcurrentDictionary<Type, KeyType> Declared = new();

    // Hashed with no scope of its own: where an entry is held is the holder's, written beside it.
    private static readonly WorkScope Unheld = new(null, ReadOnly: true) { Unscoped = true };

    private readonly string _shape;

    private KeyType(Type key, CacheKeyAttribute? declared)
    {
        Key = key;
        Name = NameOf(key);
        Shared = declared?.Shared == true;
        ByPartition = declared?.ByPartition == true;
        Expires = declared?.ExpirySeconds > 0;
        _shape = Shape(key.GetInterfaces().Single(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICacheKey<>)).GetGenericArguments()[0]);
        var expiry = Expires ? TimeSpan.FromSeconds(declared!.ExpirySeconds) : (TimeSpan?)null;
        Local = declared?.LocalExpirySeconds > 0 ? TimeSpan.FromSeconds(declared.LocalExpirySeconds) : null;
        Fill = new HybridCacheEntryOptions { Expiration = expiry, LocalCacheExpiration = Local };
    }

    public Type Key { get; }

    /// <summary>The key type's name without its assembly: what every entry and generation of it starts with, and what its metric is dimensioned by.</summary>
    public string Name { get; }

    public bool Shared { get; }

    public bool ByPartition { get; }

    /// <summary>Whether the key declares how long an entry is kept, which [Personal] data needs.</summary>
    public bool Expires { get; }

    /// <summary>How long this process keeps what it read of the key's, its generations included: what bounds another process's staleness.</summary>
    public TimeSpan? Local { get; }

    /// <summary>A published entry.</summary>
    public HybridCacheEntryOptions Fill { get; }

    public static KeyType Of(Type key) => Declared.GetOrAdd(key, Declare);

    private static KeyType Declare(Type key)
    {
        var values = key.GetInterfaces().Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICacheKey<>))
            .Select(i => i.GetGenericArguments()[0]).ToList();
        if (values.Count != 1)
        {
            throw new InvalidOperationException(CacheChecks.KeyOfOneValue.Format(key.Name, string.Join(" and ", values.Select(v => v.Name))));
        }
        var value = values[0];
        var declared = key.GetCustomAttribute<CacheKeyAttribute>(inherit: false);
        if (declared is { } d && (d.ExpirySeconds < 0 || d.LocalExpirySeconds < 0 || (d.ExpirySeconds > 0 && d.LocalExpirySeconds > d.ExpirySeconds)))
        {
            throw new InvalidOperationException(CacheChecks.ExpiryRefused.Format(key.Name, d.ExpirySeconds, d.LocalExpirySeconds));
        }
        if (declared is { Shared: true, ByPartition: true })
        {
            throw new InvalidOperationException(CacheChecks.SharedByPartition.Format(key.Name));
        }
        // A member the wire drops (a tuple's fields) or can't read back would make two keys one, or one key two.
        if (OperationCatalog.Outside(key, input: true, owner: null) is { } outside)
        {
            // What's wrong in the contract's words; the fix is a key's.
            throw new InvalidOperationException(CacheChecks.KeyOutsideLanguage.Format(key.Name, outside.Split(" Fix: ")[0]));
        }
        if (LeveeJson.FindSecret(value) is { } secret)
        {
            throw new InvalidOperationException(CacheChecks.CachedSecret.Format(key.Name, value.Name, secret));
        }
        if (!(declared?.ExpirySeconds > 0) && LeveeJson.FindMarked(value) is { } personal)
        {
            throw new InvalidOperationException(CacheChecks.PersonalWithoutExpiry.Format(key.Name, value.Name, personal));
        }
        return new KeyType(key, declared);
    }

    /// <summary>
    /// Whose entries a read in <paramref name="scope"/> against <paramref name="target"/> sees: the database it reads, then its whole
    /// scope key's, the platform's or no one's, so an entry is answered only to an operation that could have read the rows it was
    /// made from. A shared key's, every scope's of the target; one kept by partition, every subscope's of the scope's partition.
    /// </summary>
    public string Holder(string target, WorkScope scope) =>
        $"{target}\n" + (Shared ? "shared"
            : ByPartition && scope.Partition is { } partition ? $"partition:{partition}"
            : scope.Key is { } key ? $"scope:{key}"
            : scope.Unscoped ? "unscoped" : "platform");

    /// <summary>The platform's holder on <paramref name="target"/>, whose entries read every scope's rows.</summary>
    public static string PlatformHolder(string target) => $"{target}\nplatform";

    /// <summary>The key's members as the wire writes them, canonically (a map's entries in any order are one key), hashed.</summary>
    public string Members(ICacheKey key) => Convert.ToHexString(Dispatcher.StepHash(Unheld, key, Key));

    /// <summary>The generation of every entry of this key type <paramref name="holder"/> holds: what <see cref="ICache.InvalidateAll"/> moves on.</summary>
    public string TypeGeneration(string holder) => $"levee:gen:{Name}:{Hash(holder)}";

    /// <summary>The generation of one entry, apart from its value's shape: what <see cref="ICache.Invalidate"/> moves on, whatever release wrote it.</summary>
    public string EntryGeneration(string holder, string members) => $"levee:gen:{Name}:{Hash($"{holder}\n{members}")}";

    /// <summary>
    /// The entry's key: its type's name, then a hash of where it's held, its members, its value's shape, and the generations it
    /// was read under. No scope's key or member's text reaches the store's key space; a release with another shape reads none
    /// of an earlier one's; and a fill that lost a race with an invalidation publishes under generations no reader asks for.
    /// </summary>
    public string Entry(string holder, string members, Generation type, Generation entry) =>
        $"levee:{Name}:{Hash($"{holder}\n{members}\n{_shape}\n{type}\n{entry}")}";

    private static string Hash(string text) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string NameOf(Type type) =>
        type.IsGenericType
            ? $"{type.Namespace}.{string.Join('+', Nesting(type).Select(t => t.Name))}[{string.Join(',', type.GetGenericArguments().Select(NameOf))}]"
            : type.FullName ?? type.Name;

    private static IEnumerable<Type> Nesting(Type type) => (type.DeclaringType is { } outer ? Nesting(outer) : []).Append(type);

    /// <summary>
    /// The value as the wire writes it: each member's name, what it requires and allows, and its own shape; a list's items, a
    /// map's keys and values, an enum's names, a polymorphic base's cases. Not its types' names, so a view renamed reads on.
    /// </summary>
    private static string Shape(Type value)
    {
        var shape = new StringBuilder();
        Write(value, shape, []);
        return Hash(shape.ToString());
    }

    private static void Write(Type type, StringBuilder shape, HashSet<Type> seen)
    {
        if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            shape.Append('?');
            type = underlying;
        }
        if (type.IsEnum)
        {
            shape.Append("enum(").AppendJoin(',', Enum.GetNames(type)).Append(')');
            return;
        }
        if (!seen.Add(type))
        {
            shape.Append('^').Append(type.Name);
            return;
        }
        var info = LeveeJson.Options.GetTypeInfo(type);
        switch (info.Kind)
        {
            case JsonTypeInfoKind.Object:
                if (info.PolymorphismOptions is { } choice)
                {
                    shape.Append('<').Append(choice.TypeDiscriminatorPropertyName).Append('>');
                }
                foreach (var derived in info.PolymorphismOptions?.DerivedTypes ?? [])
                {
                    // A number and its text are two discriminators on the wire.
                    shape.Append('|').Append(derived.TypeDiscriminator is string named ? $"\"{named}\"" : derived.TypeDiscriminator).Append(':');
                    Write(derived.DerivedType, shape, seen);
                }
                shape.Append('{');
                foreach (var property in info.Properties)
                {
                    shape.Append(property.Name).Append(property.IsRequired ? "!" : "").Append(property.IsSetNullable ? "?" : "").Append(':');
                    Write(property.PropertyType, shape, seen);
                    shape.Append(';');
                }
                shape.Append('}');
                break;
            case JsonTypeInfoKind.Enumerable:
                shape.Append('[');
                Write(info.ElementType!, shape, seen);
                shape.Append(']');
                break;
            case JsonTypeInfoKind.Dictionary:
                shape.Append('{');
                Write(info.KeyType!, shape, seen);
                shape.Append("=>");
                Write(info.ElementType!, shape, seen);
                shape.Append('}');
                break;
            default:
                // A value written whole: a primitive, or a value object by its converter, as the scalar it declares.
                shape.Append(type.GetCustomAttribute<ValueObjectAttribute>(inherit: false)?.Wire.Name ?? type.Name);
                break;
        }
        seen.Remove(type);
    }
}

/// <summary>
/// Where an entry's generation stands: an id, and when an invalidation made it (milliseconds since the epoch), 0 for one a read
/// made where there was none. An invalidation writes a new one; an entry is published under the generations its fill read.
/// </summary>
internal readonly record struct Generation(string Id, long At)
{
    public static Generation Made() => new(Guid.NewGuid().ToString("N"), 0);

    public static Generation Invalidated(DateTimeOffset at) => new(Guid.NewGuid().ToString("N"), at.ToUnixTimeMilliseconds());

    public override string ToString() => $"{Id}@{At}";

    public static Generation? Parse(string? text) =>
        text?.Split('@') is [var id, var at] && long.TryParse(at, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ms)
            ? new Generation(id, ms)
            : null;
}
