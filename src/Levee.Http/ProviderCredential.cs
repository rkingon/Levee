using System.Linq.Expressions;
using System.Reflection;
using Microsoft.AspNetCore.DataProtection;

namespace Levee.Http;

/// <summary>
/// A credential chosen per call (a tenant's own key, the platform's), with the connection the app keeps it under: sent where
/// the vendor reads it, on every attempt, and nowhere else. It prints as its connection alone, so no log, exception or
/// record that writes it holds the credential; a billed send's record names the connection.
/// </summary>
[Brief("A vendor credential chosen per call (a tenant's own key, the platform's), where the vendor reads it: a bearer token, a header, the query, or a segment of the URL's path",
    Shape = "The action takes a ProviderCredential made at the adapter's edge from the connection the app chose, ProviderCredential.Bearer(<yourConnectionId>, <yourToken>), .Header(...), .Query(...), or .Path(<yourConnectionId>, <yourKey>) into the segment the action's path names ProviderCredential.InPath (ProviderRequest.Get($\"{ProviderCredential.InPath}/<your-path>\")), and sends it WithCredential(credential): it goes to the wire alone, escaped as a path segment where it's one, and no log, span, exception or VendorSend shows it; the billed send's record names the connection. A vendor that refuses it is answered reply.CredentialRefused() in the action's read. Never a key interpolated into the path by hand, or set by WithHeader or WithQuery.",
    Index = "`WithCredential(ProviderCredential.Bearer(connection, token))`, `.Header`, `.Query`, or `.Path` into the path's `ProviderCredential.InPath`",
    Doc = "docs/providers.md#Which connection it was made with")]
[Brief("A vendor credential read from several headers together (an account's id and its key), chosen per call",
    Shape = "ProviderCredential.Headers(<yourConnectionId>, (\"<Your-Account-Header>\", <yourAccountId>), (\"<Your-Key-Header>\", <yourKey>)), sent WithCredential(credential): one connection on the billed send's record, every part held to the wire on every attempt, none in a log, span, exception or VendorSend, refused as a whole by reply.CredentialRefused() and had again whole by a ProviderCredentialExchange. Never a part set by WithHeader beside it.",
    Index = "`ProviderCredential.Headers(connection, (name, value), ...)`: one connection, every part held to the wire",
    Doc = "docs/providers.md#A credential in several headers")]
[Brief("A vendor token the app exchanges itself, per connection (its connections in its own database, so not one registration's client credentials), had again when the vendor refuses it",
    Shape = "The action takes a ProviderCredentialExchange and sends WithCredential(exchange), its read answering reply.CredentialRefused() where the vendor refuses the token (a 401): Levee has the credential from the exchange before the send, and on that refusal has it again (the refused one handed in, never handed back) and sends once more, the second billed send recorded as a retry of the first (BilledSend.RetryOf), the first's Failure provider.credential_refused. The adapter passes (refused, ct) => <yourTokens>.TokenAsync(<yourConnectionId>, refused, ct), answering ProviderCredential.Bearer(<yourConnectionId>, <yourToken>). No 401 loop, second send or retry link of the app's own.",
    Index = "`WithCredential(exchange)` and `reply.CredentialRefused()`: Levee has the token again and sends once more, linked",
    Doc = "docs/providers.md#A token the app exchanges itself")]
public sealed class ProviderCredential
{
    /// <summary>
    /// The segment of an action's path a <see cref="Path"/> credential is put in, <c>{credential}</c>, written into the path
    /// as it's interpolated: <c>ProviderRequest.Get($"{ProviderCredential.InPath}/info.json/{zip}")</c>.
    /// </summary>
    public const string InPath = "{credential}";

    private ProviderCredential(string connection, CredentialPlace place, CredentialPart[] parts)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        if (parts.Length == 0)
        {
            throw new ArgumentException("A credential is sent in one header or more: name each, (\"<Your-Header>\", <yourValue>).", nameof(parts));
        }
        foreach (var (name, value) in parts)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            // Resolved into the address, a segment of dots would climb out of the action's path.
            if (place == CredentialPlace.Path && value is "." or "..")
            {
                throw new ArgumentException("A credential in the path is a key, never a segment of dots.", nameof(parts));
            }
            if (string.Equals(connection, value, StringComparison.Ordinal) || value.EndsWith($" {connection}", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(ProviderChecks.CredentialIsConnection.Format());
            }
            // The last handler before the wire takes these off every request: the vendor would never read the part.
            if (place == CredentialPlace.Header && TransportEdge.Propagated(name))
            {
                throw new InvalidOperationException(ProviderChecks.CredentialHeaderPropagated.Format(connection, name));
            }
        }
        if (parts.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { Key: var twice })
        {
            throw new InvalidOperationException(ProviderChecks.CredentialHeaderTwice.Format(connection, twice));
        }
        Connection = connection;
        Place = place;
        Parts = parts;
    }

    private ProviderCredential(ISealed source, CredentialPlace place, SealedPart[] parts)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (place == CredentialPlace.Header && parts.Select(p => p.Name).FirstOrDefault(TransportEdge.Propagated) is { } propagated)
        {
            throw new InvalidOperationException(ProviderChecks.CredentialHeaderPropagated.Format("a sealed credential", propagated));
        }
        if (parts.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { Key: var twice })
        {
            throw new InvalidOperationException(ProviderChecks.CredentialHeaderTwice.Format("a sealed credential", twice));
        }
        Source = source;
        Selected = parts;
        Connection = source.Slot?.Connection ?? $"a {source.Credential.Name} from no row";
        Place = place;
        Parts = [];
    }

    /// <summary>The app's id for the connection the credential is kept under, which a billed send's record names.</summary>
    internal string Connection { get; }

    /// <summary>The sealed credential it's opened from as it's sent, and what of it goes where; null for one made from its values.</summary>
    internal ISealed? Source { get; }

    internal IReadOnlyList<SealedPart> Selected { get; } = [];

    internal CredentialPlace Place { get; }

    /// <summary>Where the vendor reads it (a header's name, the query's) and what's sent there: one part, but for <see cref="Headers"/>.</summary>
    internal IReadOnlyList<CredentialPart> Parts { get; }

    /// <summary>A bearer token, sent as <c>Authorization: Bearer</c>.</summary>
    public static ProviderCredential Bearer(string connection, string token) => new(connection, CredentialPlace.Header, [new("Authorization", $"Bearer {token}")]);

    /// <summary>A key in a header of the vendor's (<c>X-Api-Key</c>, say).</summary>
    public static ProviderCredential Header(string connection, string name, string value) => new(connection, CredentialPlace.Header, [new(name, value)]);

    /// <summary>
    /// A credential the vendor reads from several headers together (an account's id and its key): one connection, every
    /// part held to the wire, kept out of every log, span and exception, refused and had again as a whole.
    /// </summary>
    public static ProviderCredential Headers(string connection, params (string Name, string Value)[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        return new(connection, CredentialPlace.Header, [.. parts.Select(p => new CredentialPart(p.Name, p.Value))]);
    }

    /// <summary>A key in the query, where the vendor takes it there alone.</summary>
    public static ProviderCredential Query(string connection, string name, string value) => new(connection, CredentialPlace.Query, [new(name, value)]);

    /// <summary>
    /// A key in the URL's path, where the vendor takes it there alone: put where the action's path names
    /// <see cref="InPath"/>, once, escaped as a segment's data. The path Levee shows (a test's <c>VendorSend.Path</c>)
    /// keeps the placeholder.
    /// </summary>
    public static ProviderCredential Path(string connection, string value) => new(connection, CredentialPlace.Path, [new(InPath, value)]);

    /// <summary>
    /// A bearer token from a credential an entity keeps sealed, its member named by <paramref name="token"/>
    /// (<c>c =&gt; c.Token</c>): opened as it's sent, in the operation that loaded it, and the send names its row.
    /// </summary>
    public static ProviderCredential Bearer<TCredential>(Sealed<TCredential> credential, Expression<Func<TCredential, string?>> token)
        where TCredential : class => new(credential, CredentialPlace.Header, [new("Authorization", Member(token), "Bearer ")]);

    /// <summary>A key in a header of the vendor's, from a credential an entity keeps sealed.</summary>
    public static ProviderCredential Header<TCredential>(Sealed<TCredential> credential, string name, Expression<Func<TCredential, string?>> value)
        where TCredential : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new(credential, CredentialPlace.Header, [new(name, Member(value))]);
    }

    /// <summary>A credential the vendor reads from several headers together, from one an entity keeps sealed.</summary>
    public static ProviderCredential Headers<TCredential>(Sealed<TCredential> credential, params (string Name, Expression<Func<TCredential, string?>> Value)[] parts)
        where TCredential : class
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Length == 0)
        {
            throw new ArgumentException("A credential is sent in one header or more: name each, (\"<Your-Header>\", c => c.<YourMember>).", nameof(parts));
        }
        foreach (var (name, _) in parts)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
        }
        return new(credential, CredentialPlace.Header, [.. parts.Select(p => new SealedPart(p.Name, Member(p.Value)))]);
    }

    /// <summary>A key in the query, from a credential an entity keeps sealed.</summary>
    public static ProviderCredential Query<TCredential>(Sealed<TCredential> credential, string name, Expression<Func<TCredential, string?>> value)
        where TCredential : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new(credential, CredentialPlace.Query, [new(name, Member(value))]);
    }

    /// <summary>A key in the URL's path, where the action's path names <see cref="InPath"/>, from a credential an entity keeps sealed.</summary>
    public static ProviderCredential Path<TCredential>(Sealed<TCredential> credential, Expression<Func<TCredential, string?>> value)
        where TCredential : class => new(credential, CredentialPlace.Path, [new(InPath, Member(value))]);

    /// <summary>
    /// The connection's own OAuth 2.0 client, from a credential an entity keeps sealed: Levee exchanges it for a token at the
    /// token endpoint the provider's <c>AddLeveeConnectionClientCredentials</c> registers, which also names the client's id
    /// and secret among its members, keeps the token per connection, and sends it as a bearer token.
    /// </summary>
    public static ProviderCredential ClientCredentials<TCredential>(Sealed<TCredential> credential)
        where TCredential : class => new(credential, CredentialPlace.Client, []);

    /// <summary>
    /// The member a selection names, one of the record's positional parameters, by its name: what's read from the sealed
    /// payload, so no code of the app's runs as it's opened.
    /// </summary>
    internal static string Member<TCredential>(Expression<Func<TCredential, string?>> selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (selection.Body is MemberExpression { Member: PropertyInfo property, Expression: ParameterExpression on } && on == selection.Parameters[0]
            && SealedPayload.Members(typeof(TCredential)).Any(m => m.Name == property.Name))
        {
            return property.Name;
        }
        throw new ArgumentException(SealedChecks.SealedSelectionNotAMember.Format(typeof(TCredential).Name, selection), nameof(selection));
    }

    /// <summary>
    /// The credential as it's sent: opened with the key ring, its parts read from the payload by name. Only in the operation
    /// whose unit of work loaded it, never one that sealed it (it may still roll back), and only from a row.
    /// </summary>
    internal ProviderCredential Open(IDataProtectionProvider? protection, object? unit, string provider, string action)
    {
        var (slot, payload) = Opened(protection, unit, provider, action);
        var parts = new CredentialPart[Selected.Count];
        for (var i = 0; i < parts.Length; i++)
        {
            parts[i] = new(Selected[i].Name, Selected[i].Prefix + Required(payload, Selected[i].Member, slot, provider, action));
        }
        return new(slot.Connection, Place, parts);
    }

    /// <summary>
    /// The sealed credential's members and the row it's from, authenticated by the key ring: held to the operation that loaded
    /// it, never one that sealed it, and only from a row.
    /// </summary>
    internal (SealedSlot Slot, IReadOnlyDictionary<string, string?> Payload) Opened(IDataProtectionProvider? protection, object? unit, string provider, string action)
    {
        var source = Source!;
        if (source.Pending is not null)
        {
            throw new InvalidOperationException(SealedChecks.SealedSentBeforeSaved.Format(provider, action, source.Credential.Name));
        }
        if (source.Slot is not { } slot)
        {
            throw new InvalidOperationException(SealedChecks.SealedSentFromNoRow.Format(provider, action, source.Credential.Name));
        }
        if (unit is null || !ReferenceEquals(source.LoadedBy, unit))
        {
            throw new InvalidOperationException(SealedChecks.SealedSentOutsideItsOperation.Format(provider, action, slot.Connection));
        }
        if (SealedHere.In(unit, slot))
        {
            throw new InvalidOperationException(SealedChecks.SealedSentWhereItWasSealed.Format(provider, action, slot.Connection));
        }
        var protector = (protection ?? throw new InvalidOperationException(SealedChecks.SealedSentWithNoKeyRing.Format(provider, action, slot.Connection)))
            .CreateProtector(slot.Purposes);
        try
        {
            return (slot, SealedPayload.Read(protector.Unprotect(source.Ciphertext!)));
        }
        catch (System.Security.Cryptography.CryptographicException e) when (Unreachable(e))
        {
            // Not a bug: its call may succeed once the key's store or its protection answers again.
            throw new InvalidOperationException(SealedChecks.SealedKeyUnreachable.Format(provider, action, slot.Connection), e);
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or FormatException or System.Text.Json.JsonException)
        {
            throw new RepeatedBugException(SealedChecks.SealedUnreadable.Format(provider, action, slot.Connection));
        }
    }

    /// <summary>
    /// Whether the ring couldn't reach a key (its store, the KMS protecting it), which Data Protection wraps with the cause
    /// inside, apart from a payload that doesn't authenticate or a key the ring no longer has, which is cryptographic all through.
    /// </summary>
    private static bool Unreachable(Exception e)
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

    /// <summary>A member the send puts on the wire: there, and more than whitespace, before anything is formatted, recorded or exchanged.</summary>
    internal static string Required(IReadOnlyDictionary<string, string?> payload, string member, SealedSlot slot, string provider, string action) =>
        payload.GetValueOrDefault(member) is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new RepeatedBugException(SealedChecks.SealedPartMissing.Format(provider, action, slot.Connection, member));

    /// <summary>A query or path credential's one part.</summary>
    internal CredentialPart Single => Parts[0];

    /// <summary>Whether a header of <paramref name="name"/> is one of its parts, in any case, as HTTP reads a header's name.</summary>
    internal bool InHeader(string name) =>
        Place == CredentialPlace.Header && Parts.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The same credential where the vendor reads it: each header's name in any case, every value exactly, in any order.</summary>
    internal bool Same(ProviderCredential other)
    {
        var names = Place == CredentialPlace.Header ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        return Place == other.Place && Parts.Count == other.Parts.Count
            && Parts.All(p => other.Parts.Any(o => names.Equals(p.Name, o.Name) && string.Equals(p.Value, o.Value, StringComparison.Ordinal)));
    }

    public override string ToString() => $"{Connection}'s credential";
}

/// <summary>One place a credential is sent: a header's name, or the query's, and its value.</summary>
internal readonly record struct CredentialPart(string Name, string Value);

/// <summary>One place a sealed credential is sent, and the member of its record that goes there, after a prefix (<c>Bearer </c>).</summary>
internal readonly record struct SealedPart(string Name, string Member, string Prefix = "");

internal enum CredentialPlace
{
    Header,
    Query,
    Path,

    /// <summary>A connection's own OAuth client, exchanged for the token that's sent: what goes where is the registration's.</summary>
    Client,
}

/// <summary>
/// The app's own exchange for a call's credential (a token for one of its connections, which live in its database, so no
/// registration's): had before the send, and had again, once, when the action's read answers
/// <see cref="ProviderReply.CredentialRefused"/>, the request then sent once more and recorded as a retry of the refused
/// send. <paramref name="refused"/> is the credential the vendor refused, which the exchange never hands back; null for the
/// call's first. A failure it answers is the call's, nothing sent.
/// </summary>
public delegate Task<Result<ProviderCredential>> ProviderCredentialExchange(ProviderCredential? refused, CancellationToken ct);
