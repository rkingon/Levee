using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Levee.Http;

/// <summary>
/// A connection's grant as no store sees it: encrypted by the app's Data Protection before it's handed to the store, and
/// bound to its key (the provider, the scope and the connection), so a grant moved to another row, or read as another's,
/// is unreadable rather than another tenant's.
/// </summary>
internal sealed class ProviderGrantProtection(IDataProtectionProvider protection)
{
    // Never changed: every grant kept under another purpose would read as none.
    private const string Purpose = "Levee.Http.ProviderGrant";

    // A connection's grant is read on every send. Each provider's protector is made once; a scope's and a connection's under
    // it at each read, which costs next to nothing beside the key derivation each payload has, and keeps nothing per connection.
    private readonly ConcurrentDictionary<string, IDataProtector> _providers = new(StringComparer.Ordinal);

    /// <summary>The provider grants are protected with, as registered: what the start holds to the ring.</summary>
    public IDataProtectionProvider Provider => protection;

    public byte[] Protect(ProviderGrantKey key, byte[] grant) => Protector(key).Protect(grant);

    /// <summary>The grant as it was written, or a <see cref="CryptographicException"/> when this ring can't read it.</summary>
    public byte[] Unprotect(ProviderGrantKey key, byte[] kept) => Protector(key).Unprotect(kept);

    private IDataProtector Protector(ProviderGrantKey key) =>
        _providers.GetOrAdd(key.Provider, p => protection.CreateProtector(Purpose, p)).CreateProtector(key.Scope).CreateProtector(key.Connection ?? "");

    /// <summary>The key a payload of Data Protection's was protected under, from its header; null for one that isn't such a payload.</summary>
    public static Guid? KeyOf(byte[] payload) =>
        payload is [0x09, 0xF0, 0xC9, 0xF0, ..] && payload.Length >= 20 ? new Guid(payload.AsSpan(4, 16)) : null;

    /// <summary>
    /// The app's Data Protection, and its ring kept by the grant store where the app keeps it nowhere else and the store is
    /// Levee's own (<see cref="IProviderGrantRing"/>): never the default, a directory on each node.
    /// </summary>
    public static void AddTo(IServiceCollection services)
    {
        services.AddDataProtection();
        services.AddOptions<KeyManagementOptions>().PostConfigure<IServiceProvider>((o, s) =>
            o.XmlRepository ??= s.GetService<IProviderGrantStore>() is IProviderGrantRing ring ? new Ring(ring) : null);
        services.TryAddSingleton(s => new ProviderGrantProtection(s.GetRequiredService<IDataProtectionProvider>()));
        StartChecks.Add(services, KeyRingAtStart.Instance);
    }

    /// <summary>The grant store's ring, as Data Protection's repository.</summary>
    internal sealed class Ring(IProviderGrantRing ring) : IXmlRepository
    {
        public IProviderGrantRing Kept { get; } = ring;

        public IReadOnlyCollection<XElement> GetAllElements() => [.. Kept.Elements().Select(XElement.Parse)];

        public void StoreElement(XElement element, string friendlyName) => Kept.Add(friendlyName, element.ToString(SaveOptions.DisableFormatting));
    }
}

/// <summary>What a Host that refreshes grants holds of the key ring they're encrypted with.</summary>
internal static class KeyRingChecks
{
    public static readonly StartupCheck RingPerNode = new("Vendor calls",
        "{0} by each connection's OAuth grant, encrypted with the app's Data Protection key ring, and no repository keeps the ring, "
        + "so each node keeps its own: one deployed onto a new node reads no grant. "
        + "Fix: keep grants in AddLeveePostgres<TContext>()'s store, which keeps the ring beside them in Levee's schema, "
        + "or keep the ring where every node reads it, on builder.Services.AddDataProtection(): "
        + ".PersistKeysToAzureBlobStorage(<yourBlobUri>, <yourCredential>), .PersistKeysToStackExchangeRedis(<yourRedis>), .PersistKeysToDbContext<YourKeysContext>().");

    public static readonly StartupCheck RingUnprotected = new("Vendor calls",
        "{0} by each connection's OAuth grant, encrypted with the app's Data Protection key ring, and the ring's keys are kept unprotected: "
        + "whoever reads where the ring is kept reads every grant (with Levee's grant store, that's the database: every backup and replica holds both). "
        + "Fix: protect the ring's keys with a key-encryption key every node has and the database doesn't, on builder.Services.AddDataProtection(): "
        + ".ProtectKeysWithAzureKeyVault(<yourKeyUri>, <yourCredential>), .ProtectKeysWithCertificate(<yourCertificate>), "
        + "or an IXmlEncryptor of the app's over its cloud's key service (AWS KMS), services.Configure<KeyManagementOptions>(o => o.XmlEncryptor = <yourEncryptor>). "
        + "Development alone may keep it unprotected.");

    public static readonly StartupCheck AppUnnamed = new("Vendor calls",
        "{0} by each connection's OAuth grant, encrypted with the app's Data Protection key ring, and no application name is set, "
        + "so Data Protection tells this app apart by its directory, {1}: a node deployed to another directory reads no grant. "
        + "Fix: name the app, the same on every node and never changed once grants are kept: builder.Services.AddDataProtection().SetApplicationName(\"<YourApp>\").");

    public static readonly StartupCheck AppNameBlank = new("Vendor calls",
        "{0} by each connection's OAuth grant, encrypted with the app's Data Protection key ring, and the app's Data Protection name is blank, "
        + "so its protectors are told apart from no other app's that shares the ring. "
        + "Fix: name the app, the same on every node and never changed once grants are kept: builder.Services.AddDataProtection().SetApplicationName(\"<YourApp>\").");

    public static readonly StartupCheck KeysUnprotected = new("Vendor calls",
        "{0} by each connection's OAuth grant, encrypted with the app's Data Protection key ring, and {1} of the ring's keys ({2}) are kept with their secret in the clear, "
        + "as Development keeps them (or NullXmlEncryptor wraps them): whoever reads where the ring is kept reads every grant written under them, whatever protects the keys made since. "
        + "Fix: Data Protection never protects a key once it's kept, so take them out: {3}. "
        + "That also ends whatever else the app protected with them (a web's sign-in cookies and antiforgery tokens, where it shares the ring); "
        + "the grants written under them read as none and are connected again once their owners consent, and the next start makes a protected key.");

    public static readonly StartupCheck RingWithoutKey = new("Vendor calls",
        "{0} by each connection's OAuth grant, encrypted with the app's Data Protection key ring, and the ring has no key in use while "
        + "KeyManagementOptions.AutoGenerateKeys is off, so no grant can be protected. "
        + "Fix: start once where it's on, so the start makes the ring's key, or make one with IKeyManager.CreateNewKey(<yourActivation>, <yourExpiration>) "
        + "from where the ring is written.");

    public static readonly StartupCheck ProtectorElsewhere = new("Vendor calls",
        "{0} by each connection's OAuth grant, and grants would be protected by an IDataProtectionProvider, {1}, that doesn't use the key ring the app keeps: "
        + "every grant it protects is lost with it, at the latest as the process ends. "
        + "Fix: leave grants to the ring builder.Services.AddDataProtection() keeps: remove UseEphemeralDataProtectionProvider(), "
        + "or the IDataProtectionProvider registered in place of Data Protection's own.");

    public static readonly StartupCheck RingUnreadable = new("Vendor calls",
        "{0} by each connection's OAuth grant, encrypted with the app's Data Protection key ring, and this node can't unprotect {1} of the ring's keys ({2}): "
        + "a grant written under one isn't read here, and a key this node made no other node would read. "
        + "Fix: give this node the key-encryption key the ring's keys are protected with, the one every other node has "
        + "(the same Key Vault key; the same certificate, and .UnprotectKeysWithAnyCertificate(<yourEarlierCertificate>) for one rotated out); "
        + "a key a misconfigured node made is revoked, IKeyManager.RevokeKey(<yourKeyId>, <yourReason>).");

    /// <summary>Its subject, as each message opens: the providers that refresh connections' grants.</summary>
    public static string Named(IServiceProvider services)
    {
        var uses = services.GetServices<ProviderGrantUse>().Select(u => u.Provider).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return uses switch
        {
            [] => "",
            [var one] => $"{one} authenticates",
            _ => $"{string.Join(", ", uses)} authenticate",
        };
    }

    /// <summary>
    /// What the ring's configuration says, outside Development: a repository keeps it (that every node reads the same one is
    /// the app's to hold, as Levee's own ring does), its keys are protected, and the app is named, since its directory may
    /// differ from node to node. Development may keep one ring per machine,
    /// unprotected.
    /// </summary>
    public static IEnumerable<string> Configured(IServiceProvider services, string named)
    {
        if (services.GetService<IHostEnvironment>() is not { } environment || environment.IsDevelopment())
        {
            yield break;
        }
        var keys = services.GetRequiredService<IOptions<KeyManagementOptions>>().Value;
        if (keys.XmlRepository is null)
        {
            yield return KeyRingChecks.RingPerNode.Format(named);
        }
        if (keys.XmlEncryptor is null or NullXmlEncryptor)
        {
            yield return KeyRingChecks.RingUnprotected.Format(named);
        }
        var directory = environment.ContentRootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var discriminator = services.GetRequiredService<IOptions<DataProtectionOptions>>().Value.ApplicationDiscriminator;
        if (string.IsNullOrWhiteSpace(discriminator))
        {
            yield return KeyRingChecks.AppNameBlank.Format(named);
        }
        else if (string.Equals(discriminator.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), directory, StringComparison.Ordinal))
        {
            yield return KeyRingChecks.AppUnnamed.Format(named, directory);
        }
    }
}

/// <summary>
/// The ring as the Host starts, before anything adds to it, holding it alone across nodes where it's the grant store's: every
/// key not revoked is one this node unprotects; outside Development, none is kept unprotected; a key is in use, made here
/// if none is; and grants are protected under that ring, not a provider of their own. A node with the wrong key-encryption
/// key would otherwise make a key only it reads and add it to every node's ring. Runs once the other checks hold, since it
/// reads the ring where they check it's installed.
/// </summary>
internal sealed class KeyRingAtStart : IStartCheck
{
    public static readonly KeyRingAtStart Instance = new();

    public bool AfterTheRest => true;

    public async Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        if (KeyRingChecks.Named(services) is not { Length: > 0 } named)
        {
            return [];
        }
        var keys = services.GetRequiredService<IKeyManager>();
        var options = services.GetRequiredService<IOptions<KeyManagementOptions>>().Value;
        var ring = options.XmlRepository as ProviderGrantProtection.Ring;
        // Data Protection makes a key at a node's first use where the ring has none in use, and reloads the ring for a key it
        // doesn't know only in its first two minutes: nodes starting at once on an empty ring would each make one, and after
        // those minutes read none of the others' grants until the ring's daily reload. Under the ring's hold the first node
        // makes it and the rest find it.
        await using var held = ring is null ? null : await ring.Kept.HoldAsync(ct);
        var all = keys.GetAllKeys();
        var unreadable = new List<Guid>();
        foreach (var key in all.Where(k => !k.IsRevoked))
        {
            try
            {
                _ = key.Descriptor;
            }
            catch (CryptographicException)
            {
                unreadable.Add(key.KeyId);
            }
        }
        if (unreadable.Count > 0)
        {
            return [KeyRingChecks.RingUnreadable.Format(named, unreadable.Count, string.Join(", ", unreadable.Order()))];
        }
        if (services.GetService<IHostEnvironment>() is { } environment && !environment.IsDevelopment() && options.XmlRepository is { } repository
            && Unprotected(repository) is { Count: > 0 } plain)
        {
            var removal = ring is null
                ? $"remove their elements (key ids above) from where {repository.GetType().Name} keeps the ring"
                : $"as the owner of {ring.Kept.Where()}, delete from {ring.Kept.Where()} where name in ({string.Join(", ", plain.Select(k => $"'key-{k}'"))})";
            return [KeyRingChecks.KeysUnprotected.Format(named, plain.Count, string.Join(", ", plain), removal)];
        }
        var now = DateTimeOffset.UtcNow;
        if (ring is not null && !all.Any(k => !k.IsRevoked && k.ActivationDate <= now && k.ExpirationDate > now))
        {
            if (!options.AutoGenerateKeys)
            {
                return [KeyRingChecks.RingWithoutKey.Format(named)];
            }
            keys.CreateNewKey(now, now + options.NewKeyLifetime);
        }
        // A provider registered in Data Protection's place (an ephemeral one) protects under keys the ring never holds.
        var protection = services.GetRequiredService<ProviderGrantProtection>();
        var probe = protection.Protect(new ProviderGrantKey("levee", "start", ""), [0]);
        return ProviderGrantProtection.KeyOf(probe) is { } used && keys.GetAllKeys().Any(k => k.KeyId == used)
            ? []
            : [KeyRingChecks.ProtectorElsewhere.Format(named, protection.Provider.GetType().Name)];
    }

    /// <summary>
    /// The keys the ring keeps with their secret in the clear: unwrapped (Development's), or wrapped by
    /// <see cref="NullXmlEncryptor"/>, whose envelope holds the secret as it was. Judged by the decryptor a key names.
    /// </summary>
    private static List<Guid> Unprotected(IXmlRepository repository) =>
    [
        .. repository.GetAllElements()
            .Where(e => e.Name.LocalName == "key" && !Wrapped(e))
            .Select(e => Guid.TryParse((string?)e.Attribute("id"), out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Order(),
    ];

    private static bool Wrapped(XElement key) => key.Descendants().Any(d => d.Name.LocalName == "encryptedSecret"
        && ((string?)d.Attribute("decryptorType"))?.Split(',')[0].Trim() is { Length: > 0 } decryptor
        && !string.Equals(decryptor, typeof(NullXmlDecryptor).FullName, StringComparison.Ordinal));
}
