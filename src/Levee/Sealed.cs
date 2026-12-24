using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;

namespace Levee;

/// <summary>
/// A vendor credential an entity keeps (a tenant's own key, its OAuth client): a sealed partial record whose every member
/// is text, its secrets <see cref="SecretAttribute"/>. The build writes how it prints with the secrets left out, and holds
/// its shape (LEVEE125). Kept on an entity as <see cref="Sealed{TCredential}"/>, never as its members.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class CredentialAttribute : Attribute;

/// <summary>Seals a credential an entity keeps: <c>Key = Sealed.Of(new AcmeKey(account, key))</c>.</summary>
public static class Sealed
{
    /// <summary>
    /// <paramref name="credential"/>, to be sealed as the unit of work saves the entity holding it: held in memory until then,
    /// and readable by no code of the app's, before or after.
    /// </summary>
    public static Sealed<TCredential> Of<TCredential>(TCredential credential)
        where TCredential : class
    {
        ArgumentNullException.ThrowIfNull(credential);
        return new(SealedPayload.Write(credential));
    }
}

/// <summary>
/// A vendor credential an entity keeps, sealed at rest: encrypted as the unit of work saves it, under the app's Data
/// Protection key ring, bound to the row and column it's saved in, so a copy in another row doesn't open. Nothing of the
/// app's reads it: an adapter sends it, as a <c>ProviderCredential</c> made from it, in the operation that loaded it, and
/// the send names the row it came from.
/// </summary>
/// <typeparam name="TCredential">The credential's record, marked <see cref="CredentialAttribute"/>.</typeparam>
[Brief("A vendor credential chosen per call (a tenant's key, the platform's), as a bearer token, headers, the query or the path",
    Shape = "A [Credential] sealed partial record, secrets [property: Secret]; Sealed<TCredential> on the connection, set with Sealed.Of(credential); the port takes it, the adapter sends ProviderCredential.Bearer(sealed, c => c.<YourKey>); its first send a job loading the committed connection; opens told to an ICredentialOpenings. Never a plain column or text.",
    Index = "a tenant's own: `Sealed<TCredential>` on the app's aggregate",
    Doc = "docs/connections.md#You write")]
public sealed class Sealed<TCredential> : ISealed
    where TCredential : class
{
    internal Sealed(byte[] pending) => Pending = pending;

    private Sealed(byte[] ciphertext, SealedSlot? slot, object? loadedBy, Type? root, string? heldTo, bool platform, bool withheld, string? holder)
    {
        Ciphertext = ciphertext;
        Holder = holder;
        Slot = slot;
        LoadedBy = loadedBy;
        Root = root;
        HeldTo = heldTo;
        Platform = platform;
        Withheld = withheld;
    }

    /// <summary>The payload not yet sealed: set by <see cref="Sealed.Of"/>, until the save that seals it.</summary>
    private byte[]? Pending { get; }

    private byte[]? Ciphertext { get; }

    private SealedSlot? Slot { get; }

    private object? LoadedBy { get; }

    private Type? Root { get; }

    private string? HeldTo { get; }

    private string? Holder { get; }

    private bool Platform { get; }

    private bool Withheld { get; }

    Type ISealed.Credential => typeof(TCredential);

    byte[]? ISealed.Pending => Pending;

    byte[]? ISealed.Ciphertext => Ciphertext;

    SealedSlot? ISealed.Slot => Slot;

    object? ISealed.LoadedBy => LoadedBy;

    Type? ISealed.Root => Root;

    string? ISealed.HeldTo => HeldTo;

    string? ISealed.Holder => Holder;

    bool ISealed.Platform => Platform;

    bool ISealed.Withheld => Withheld;

    /// <summary>As the store reads it: ciphertext from no row yet, until the entity it's on binds it.</summary>
    internal static Sealed<TCredential> Read(byte[] ciphertext) => new(ciphertext, null, null, null, null, platform: false, withheld: false, holder: null);

    ISealed ISealed.Bind(byte[] ciphertext, SealedSlot slot, object? loadedBy, Type root, string? heldTo, bool platform, bool withheld, string? holder) =>
        new Sealed<TCredential>(ciphertext, slot, loadedBy, root, heldTo, platform, withheld, holder);

    public override string ToString() => $"[sealed {typeof(TCredential).Name}]";
}

/// <summary>A <see cref="Sealed{TCredential}"/> whatever its credential, for Levee's packages that seal, bind and open it.</summary>
internal interface ISealed
{
    Type Credential { get; }

    byte[]? Pending { get; }

    byte[]? Ciphertext { get; }

    /// <summary>The row and column it was loaded from or saved to: what opens it, and what a send names.</summary>
    SealedSlot? Slot { get; }

    /// <summary>The unit of work that loaded it: it opens only there.</summary>
    object? LoadedBy { get; }

    /// <summary>The entity it's kept on, as the model maps it: what an opening names, never what opens it.</summary>
    Type? Root { get; }

    /// <summary>The origin of the endpoint on its row, which it's sealed under beside its slot, or null on a row with none.</summary>
    string? HeldTo { get; }

    /// <summary>
    /// Whether its row's table was proven <c>ShareAcrossScopes</c> as it was bound: only the platform's operations write a row
    /// there, so what it holds is the platform's, never a tenant's.
    /// </summary>
    bool Platform { get; }

    /// <summary>
    /// Whether its row's table was proven <c>ShareAcrossScopes</c> only in a snapshot taken before anything held that table's
    /// policy (a read held to a member or a parent, under a fill holding no lock on the table where it read): not the platform's.
    /// </summary>
    bool Withheld { get; }

    /// <summary>The holder of the row it was loaded from or saved to (<c>EnableScopeHolderIsolation</c>), which it's sealed under; null for none.</summary>
    string? Holder { get; }

    /// <summary>What opens it: its slot's purposes, the origin it's held to, and its row's holder.</summary>
    string[] Purposes => Slot!.PurposesHeldTo(HeldTo, Holder);

    ISealed Bind(byte[] ciphertext, SealedSlot slot, object? loadedBy, Type root, string? heldTo, bool platform, bool withheld, string? holder = null);
}

/// <summary>
/// Where a sealed credential is kept: its database, the schema its table resolves to, its table, its column and its row's key. The
/// encryption context it's sealed under, so ciphertext copied anywhere else doesn't open; and, as <see cref="Connection"/>,
/// the connection a send made with it names.
/// </summary>
internal sealed record SealedSlot(string Database, string Schema, string Table, string Column, Guid Key)
{
    public const string Purpose = "Levee.Sealed.v1";

    // Each its own purpose, never joined: a schema and a table with a dot in either would otherwise name another's.
    public string[] Purposes => [Purpose, Database, Schema, Table, Column, Key.ToString("D")];

    /// <summary>
    /// Its purposes and, for a credential on a row with a tenant's endpoint, that endpoint's origin: a changed endpoint doesn't open
    /// it; and on a row with a holder, that holder (0.17.0), so only what holds the row opens it. A row with neither keeps its
    /// purposes as they were before either was, and so every ciphertext sealed under them opens.
    /// </summary>
    public string[] PurposesHeldTo(string? origin, string? holder = null) =>
        [.. Purposes, .. origin is null ? [] : new[] { $"origin:{origin}" }, .. holder is null ? [] : new[] { $"holder:{holder}" }];

    /// <summary>Whether <paramref name="other"/> is on the same row, whichever column.</summary>
    public bool SameRow(SealedSlot other) => Database == other.Database && Schema == other.Schema && Table == other.Table && Key == other.Key;

    public string Connection => $"{Schema}.{Table}/{Key:D}";
}

/// <summary>
/// A credential as it's sealed: a version, then its record's members by name, each text or null. Read back by name, never
/// into the record, so opening one runs no code of the app's.
/// </summary>
internal static class SealedPayload
{
    private const byte Version = 1;

    public static byte[] Write<TCredential>(TCredential credential)
        where TCredential : class
    {
        using var buffer = new MemoryStream();
        buffer.WriteByte(Version);
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            foreach (var (name, property) in Members(typeof(TCredential)))
            {
                if (property.GetValue(credential) is string value)
                {
                    json.WriteString(name, value);
                }
                else
                {
                    json.WriteNull(name);
                }
            }
            json.WriteEndObject();
        }
        return buffer.ToArray();
    }

    public static IReadOnlyDictionary<string, string?> Read(ReadOnlySpan<byte> payload)
    {
        if (payload.Length == 0 || payload[0] != Version)
        {
            throw new FormatException("A sealed credential of a version this release doesn't read.");
        }
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        var json = new Utf8JsonReader(payload[1..]);
        json.Read();
        while (json.Read() && json.TokenType == JsonTokenType.PropertyName)
        {
            var name = json.GetString()!;
            json.Read();
            values[name] = json.TokenType == JsonTokenType.Null ? null : json.GetString();
        }
        return values;
    }

    /// <summary>
    /// The member a selection names, one of the record's positional parameters, by its name: what's read from the sealed
    /// payload, so no code of the app's runs as it's opened.
    /// </summary>
    public static string Member<TCredential>(Expression<Func<TCredential, string?>> selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (selection.Body is MemberExpression { Member: PropertyInfo property, Expression: ParameterExpression on }
            && on == selection.Parameters[0] && Members(typeof(TCredential)).Any(m => m.Name == property.Name))
        {
            return property.Name;
        }
        throw new ArgumentException(SealedChecks.SealedSelectionNotAMember.Format(typeof(TCredential).Name, selection), nameof(selection));
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, IReadOnlyList<(string Name, PropertyInfo Property)>> Positional = new();

    /// <summary>The record's positional members, by their parameters' names: what's sealed, and all that's sealed.</summary>
    public static IReadOnlyList<(string Name, PropertyInfo Property)> Members(Type credential) => Positional.GetOrAdd(credential, Find);

    private static IReadOnlyList<(string Name, PropertyInfo Property)> Find(Type credential)
    {
        // The build refuses one it can see; a helper generic over what it seals hands this one it can't.
        if (!credential.IsDefined(typeof(CredentialAttribute), inherit: false)
            || !credential.Assembly.GetCustomAttributes<LeveeCredentialAttribute>().Any(a => a.Type == credential))
        {
            throw new InvalidOperationException(SealedChecks.SealedOfAnUnprintedRecord.Format(credential.Name));
        }
        var positional = credential.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Where(c => c.GetParameters() is { Length: > 0 } ps && ps.All(p => credential.GetProperty(p.Name!, BindingFlags.Public | BindingFlags.Instance)?.PropertyType == typeof(string)))
            .OrderByDescending(c => c.GetParameters().Length)
            .FirstOrDefault()
            ?? throw new InvalidOperationException(
                $"{credential.Name} has no positional member to seal. Fix: [Credential] public sealed partial record {credential.Name}(string <YourAccount>, [property: Secret] string <YourKey>);");
        return [.. positional.GetParameters().Select(p => (p.Name!, credential.GetProperty(p.Name!, BindingFlags.Public | BindingFlags.Instance)!))];
    }
}

/// <summary>How a sealed credential's ciphertext opened: its members, or why it didn't, apart.</summary>
internal enum SealedOutcome
{
    Opened,

    /// <summary>The ring couldn't reach its key now (its store, the KMS protecting it): another try may open it.</summary>
    Unreachable,

    /// <summary>It doesn't authenticate, its key is gone, or what opened isn't a credential's payload: no try will open it.</summary>
    Unreadable,
}

/// <summary>
/// The one judgement of a sealed credential's open, shared by every package that opens one: a key the ring can't reach now
/// apart from ciphertext that will never open, since the first is retried and the second isn't.
/// </summary>
internal static class SealedOpen
{
    // unprotect makes the slot's protector as well as opening with it: a ring that can't reach a key may fail as the
    // protector is made, which is judged too.
    public static (SealedOutcome Outcome, IReadOnlyDictionary<string, string?>? Payload, Exception? Failure) Open(Func<byte[], byte[]> unprotect, byte[] ciphertext)
    {
        byte[]? plain = null;
        try
        {
            plain = unprotect(ciphertext);
            return (SealedOutcome.Opened, SealedPayload.Read(plain), null);
        }
        catch (System.Security.Cryptography.CryptographicException e) when (Unreachable(e))
        {
            return (SealedOutcome.Unreachable, null, e);
        }
        // A payload that authenticated but holds a member that isn't text reads as InvalidOperationException.
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or FormatException or JsonException or InvalidOperationException)
        {
            return (SealedOutcome.Unreadable, null, e);
        }
        finally
        {
            // Read into its members by now: the decrypted payload isn't left for the collector to find.
            if (plain is not null)
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    /// <summary>
    /// Whether the ring couldn't reach a key (its store, the KMS protecting it), which Data Protection wraps with the cause
    /// inside, apart from a payload that doesn't authenticate or a key the ring no longer has, which is cryptographic all through.
    /// </summary>
    public static bool Unreachable(Exception e)
    {
        for (var inner = e.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (inner is not System.Security.Cryptography.CryptographicException)
            {
                return true;
            }
        }
        return false;
    }
}

/// <summary>
/// A credential on a held row (<c>EnableScopeHolderIsolation</c>) is its holder's: opened only by a call holding that holder, never
/// by one reaching every holder's rows (<see cref="Holders.Any"/>), which lists, rotates and disconnects credentials and opens none.
/// </summary>
internal static class HeldOpen
{
    /// <summary>Why the running call may not open a credential from a row held by <paramref name="holder"/>; null where it may.</summary>
    public static string? Refusal(WorkScope running, string? holder) =>
        running.EveryHolder ? "it reaches every holder's rows (Holders = Holders.Any), which manages a credential and never sends with one"
        : running.Consenting ? $"it consents for {running.Holder} (Holders = Holders.Consent), which begins and finishes that holder's grant's consent and opens no credential"
        : holder is not null && running.Holder != holder ? $"its row is held by {holder}, and it holds {running.Holder ?? "none"}"
        : null;
}

/// <summary>
/// The slots each unit of work sealed a credential into: none of them is sent before that unit ends, since it may still
/// roll back, however the credential is had again (a query after a flush).
/// </summary>
internal static class SealedHere
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, HashSet<SealedSlot>> Slots = [];

    public static void Remember(object unit, SealedSlot slot)
    {
        var slots = Slots.GetOrCreateValue(unit);
        lock (slots)
        {
            slots.Add(slot);
        }
    }

    public static bool In(object unit, SealedSlot slot)
    {
        if (!Slots.TryGetValue(unit, out var slots))
        {
            return false;
        }
        lock (slots)
        {
            return slots.Contains(slot);
        }
    }
}
