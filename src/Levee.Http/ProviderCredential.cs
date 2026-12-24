using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;

namespace Levee.Http;

/// <summary>
/// A credential chosen per call (a tenant's own key, the platform's), with the connection the app keeps it under: sent where
/// the vendor reads it, on every attempt, and nowhere else. It prints as its connection alone, so no log, exception or
/// record that writes it holds the credential; a billed send's record names the connection.
/// </summary>
[Brief("A vendor credential chosen per call (a tenant's key, the platform's), as a bearer token, headers, the query or the path",
    Shape = "The action takes a ProviderCredential, sent WithCredential(credential): .Bearer(<yourConnectionId>, <yourToken>), .Basic, .Header, .Query or .Path ($\"{ProviderCredential.InPath}/<your-path>\" as the path); refused, reply.CredentialRefused(). Never a key by hand in the path, WithHeader or WithQuery.",
    Index = "`WithCredential(ProviderCredential.Bearer(connection, token))`, `.Header`, `.Query`, or `.Path`",
    Doc = "docs/providers.md#Which connection it was made with")]
[Brief("A vendor credential chosen per call (a tenant's key, the platform's), as a bearer token, headers, the query or the path",
    Shape = "ProviderCredential.Headers(<yourConnectionId>, (\"<Your-Account-Header>\", <yourAccountId>), (\"<Your-Key-Header>\", <yourKey>)): one connection, every part sent each attempt, refused and renewed whole (reply.CredentialRefused(), a ProviderCredentialExchange); never a part by WithHeader beside it.",
    Index = "`.Headers(connection, (name, value), ...)`",
    Doc = "docs/providers.md#A credential in several headers")]
[Brief("A vendor token the app exchanges itself per connection (not one registration's client credentials), had again when refused",
    Shape = "The action takes a ProviderCredentialExchange, sent WithCredential(exchange), its read answering reply.CredentialRefused() on a 401; the adapter passes the app's own exchange, (refused, ct) => a ProviderCredential.Bearer(<yourConnectionId>, <yourToken>) from its cache per connection, letting the refused one go. No 401 loop or resend of the app's.",
    Index = "`WithCredential(exchange)`, `reply.CredentialRefused()`: Levee refetches and resends once",
    Doc = "docs/providers.md#A token the app exchanges itself")]
public sealed class ProviderCredential
{
    /// <summary>
    /// The segment of an action's path a <see cref="Path"/> credential is put in, <c>{credential}</c>, written into the path
    /// as it's interpolated: <c>ProviderRequest.Get($"{ProviderCredential.InPath}/info.json/{zip}")</c>.
    /// </summary>
    public const string InPath = "{credential}";

    private ProviderCredential(string connection, CredentialPlace place, CredentialPart[] parts, bool allowRepeats = false)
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
        if (!allowRepeats && parts.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { Key: var twice })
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

    private ProviderCredential(OAuthGrant grant, ConsentGeneration? fence = null)
    {
        Grant = grant;
        Fence = fence;
        Connection = grant.Slot?.Connection ?? "an OAuth grant from no row";
        Place = CredentialPlace.Grant;
        Parts = [];
    }

    private ProviderCredential(PendingConsent pending)
    {
        Waiting = pending;
        Connection = pending.Key.Row.Connection;
        Place = CredentialPlace.Grant;
        Parts = [];
    }

    private ProviderCredential(IReadOnlyList<ISealed> sources, string member, Type credential)
    {
        Sources = sources;
        Source = sources.Count > 0 ? sources[0] : null;
        Selected = [new("webhook-signature", member)];
        Connection = Source?.Slot?.Connection ?? $"a {credential.Name} never set";
        Place = CredentialPlace.Signed;
        Parts = [];
    }

    /// <summary>A signed send's live slots, each a key it's signed with; none where no secret was ever set.</summary>
    internal IReadOnlyList<ISealed> Sources { get; } = [];

    /// <summary>The connection's OAuth grant, its token Levee's to have and send; null for every other credential.</summary>
    internal OAuthGrant? Grant { get; }

    /// <summary>The one consent of <see cref="Grant"/> it's sent under, where the send names it; null for whichever stands.</summary>
    internal ConsentGeneration? Fence { get; }

    /// <summary>A consent waiting for the app's decision, its token sent once to the action that reads who consented; null otherwise.</summary>
    internal PendingConsent? Waiting { get; }

    /// <summary>The app's id for the connection the credential is kept under, which a billed send's record names.</summary>
    internal string Connection { get; }

    /// <summary>The sealed credential it's opened from as it's sent, and what of it goes where; null for one made from its values.</summary>
    internal ISealed? Source { get; }

    /// <summary>
    /// Whether every credential it opens was loaded from a row of a table the platform alone writes, as its unit proved: the
    /// platform's own, never a tenant's. One made from text, or never loaded, isn't.
    /// </summary>
    internal bool Platform => (Place == CredentialPlace.Signed ? Sources : Source is null ? [] : [Source]) is { Count: > 0 } opened
        && opened.All(s => s.Platform);

    /// <summary>
    /// Whether it would be the platform's but for a table its unit couldn't hold as it read it (<see cref="ISealed.Withheld"/>):
    /// every credential it opens the platform's or so withheld, and one withheld.
    /// </summary>
    internal bool Withheld => (Place == CredentialPlace.Signed ? Sources : Source is null ? [] : [Source]) is { Count: > 0 } opened
        && opened.All(s => s.Platform || s.Withheld) && opened.Any(s => s.Withheld);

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
    /// HTTP Basic (RFC 7617): <c>Authorization: Basic</c>, the username and password joined by a colon as UTF-8, in base64.
    /// The username holds no colon, and neither holds a control character; the password may be empty, as a vendor that takes
    /// its key as the username has it.
    /// </summary>
    public static ProviderCredential Basic(string connection, string username, string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        ArgumentNullException.ThrowIfNull(password);
        if (BasicRefuses(username, password) is { } why)
        {
            throw new ArgumentException($"A Basic credential's {why}.", nameof(username));
        }
        // The constructor compares the connection with the value sent, which is encoded here: each part is compared as given.
        if (string.Equals(connection, username, StringComparison.Ordinal) || string.Equals(connection, password, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(ProviderChecks.CredentialIsConnection.Format());
        }
        return new(connection, CredentialPlace.Header, [new("Authorization", BasicValue(username, password))]);
    }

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
    /// HTTP Basic from a credential an entity keeps sealed, its username and password two of its members (the password may be
    /// empty): encoded as it's sent, never kept encoded. One whose username holds a colon, or either a control character, is
    /// <c>provider.credential_unreadable</c>, nothing sent.
    /// </summary>
    public static ProviderCredential Basic<TCredential>(Sealed<TCredential> credential, Expression<Func<TCredential, string?>> username,
        Expression<Func<TCredential, string?>> password)
        where TCredential : class => new(credential, CredentialPlace.Header, [new("Authorization", Member(username), Password: Member(password))]);

    /// <summary>
    /// The connection's own OAuth 2.0 client, from a credential an entity keeps sealed: Levee exchanges it for a token at the
    /// token endpoint the provider's <c>AddLeveeConnectionClientCredentials</c> registers, which also names the client's id
    /// and secret among its members, keeps the token per connection, and sends it as a bearer token.
    /// </summary>
    public static ProviderCredential ClientCredentials<TCredential>(Sealed<TCredential> credential)
        where TCredential : class => new(credential, CredentialPlace.Client, []);

    /// <summary>
    /// The connection's OAuth grant, a user's consent at the vendor: Levee has its access token from where it keeps the grant,
    /// refreshes it on whichever node needs it, and sends it as a bearer token, on a provider registered with
    /// <c>AddLeveeAuthorizationCode</c>.
    /// </summary>
    public static ProviderCredential Granted(OAuthGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        return new(grant);
    }

    /// <summary>
    /// As <see cref="Granted(OAuthGrant)"/>, sent only under the consent <paramref name="generation"/> names (one the app kept
    /// something under, as it confirmed it): a newer consent, a disconnect, or another grant on the row answers
    /// <c>provider.consent_superseded</c>, nothing sent.
    /// </summary>
    public static ProviderCredential Granted(OAuthGrant grant, ConsentGeneration generation)
    {
        ArgumentNullException.ThrowIfNull(grant);
        return new(grant, generation);
    }

    /// <summary>
    /// The token of a consent waiting for the app's decision (<c>AuthorizationCode&lt;TClient&gt;.FinishPendingAsync</c>), sent
    /// from the operation that finished it to the actions that read who consented
    /// (<see cref="ProviderActionAttribute.ReadsWhoConsented"/>) of its grant's provider or those sharing it, each once: never
    /// sent again past the wire, nor after a 401, and nothing after the app decides on it.
    /// </summary>
    public static ProviderCredential Pending(PendingConsent pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        return new(pending);
    }

    /// <summary>
    /// A send signed as Standard Webhooks signs it (standardwebhooks.com), the outbound twin of
    /// <see cref="InboundSignatures.StandardWebhooks"/>: <c>webhook-id</c>, <c>webhook-timestamp</c> and
    /// <c>webhook-signature</c>, <c>v1,</c> and the base64 HMAC-SHA256 of <c>id.timestamp.body</c> under each live slot of
    /// <paramref name="slots"/> (a rotation's two, either null), the secret its <paramref name="secret"/> member
    /// (<c>whsec_</c> and base64, or base64), marked <c>[property: Secret]</c>. Computed at the last handler before the wire
    /// for each attempt, so the secret opens in no code of the app's. <c>webhook-id</c> is an <see cref="Acts.ByKey"/>
    /// action's key, the same on every send of one act, which the tenant deduplicates on; a read's is minted for the call. A
    /// write that isn't keyed isn't signed.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720", Justification = "A send signed, as Standard Webhooks say it; no integer's sign.")]
    public static ProviderCredential Signed<TCredential>(IReadOnlyList<Sealed<TCredential>?> slots, Expression<Func<TCredential, string?>> secret)
        where TCredential : class
    {
        ArgumentNullException.ThrowIfNull(slots);
        if (slots.Count == 0)
        {
            throw new ArgumentException("A send is signed by a slot or more: [<yourConnection>.<YourSecret>], or a rotation's two.", nameof(slots));
        }
        var member = Member(secret);
        if (!typeof(TCredential).GetProperty(member)!.IsDefined(typeof(SecretAttribute), inherit: false))
        {
            throw new ArgumentException(ProviderChecks.SignedByAnUnmarkedMember.Format(typeof(TCredential).Name, member), nameof(secret));
        }
        return new([.. slots.OfType<ISealed>()], member, typeof(TCredential));
    }

    internal static string Member<TCredential>(Expression<Func<TCredential, string?>> selection) => SealedPayload.Member(selection);

    /// <summary>
    /// The credential as it's sent: opened with the key ring, its parts read from the payload by name and held to what the
    /// wire carries. One that doesn't open, or can't be sent, is answered, nothing sent.
    /// </summary>
    internal Result<ProviderCredential> Open(Opener opener) => Place == CredentialPlace.Signed ? OpenSigned(opener) : Judged<ProviderCredential>(opener, (slot, payload) =>
    {
        var parts = new CredentialPart[Selected.Count];
        for (var i = 0; i < parts.Length; i++)
        {
            var part = Selected[i];
            var value = Required(payload, part.Member, slot, opener);
            if (!value.IsSuccess)
            {
                return value.Error;
            }
            string sent;
            if (part.Password is { } member)
            {
                // An empty password is one: a vendor that takes its key as the username sends none.
                if (payload.GetValueOrDefault(member) is not { } password)
                {
                    return Unreadable(opener, slot, $"it has no {member}, which the send puts on the wire");
                }
                if (BasicRefuses(value.Value, password) is { } why)
                {
                    return Unreadable(opener, slot, $"its Basic {why}");
                }
                sent = BasicValue(value.Value, password);
            }
            else if (Place == CredentialPlace.Header && !InAHeader(value.Value))
            {
                return Unreadable(opener, slot, $"its {part.Member} holds a control character, which a header can't carry");
            }
            else if (Place == CredentialPlace.Path && value.Value is "." or "..")
            {
                return Unreadable(opener, slot, $"its {part.Member} is a segment of dots, which a path can't carry as a key");
            }
            else
            {
                sent = part.Prefix + value.Value;
            }
            parts[i] = new(part.Name, sent);
        }
        return new ProviderCredential(slot.Connection, Place, parts);
    });

    /// <summary>Each live slot's key, as the bytes it signs with: every one opens, or nothing is sent.</summary>
    private Result<ProviderCredential> OpenSigned(Opener opener)
    {
        var keys = new List<CredentialPart>();
        foreach (var source in Sources)
        {
            var key = Judged(opener, (slot, payload) => Required(payload, Selected[0].Member, slot, opener).Bind(text =>
                InboundRoot.Bytes(text, InboundKeyText.StandardWebhooks) is { Length: > 0 } bytes
                    ? Result<string>.Success(Convert.ToBase64String(bytes))
                    : Unreadable(opener, slot, $"its {Selected[0].Member} isn't a Standard Webhooks secret (whsec_ and base64)")), source);
            if (!key.IsSuccess)
            {
                return key.Error;
            }
            keys.Add(new("webhook-signature", key.Value));
        }
        return new ProviderCredential(Connection, CredentialPlace.Signed, [.. keys], allowRepeats: true);
    }

    /// <summary>A signed send whose every slot is empty: nothing it could be signed with, so nothing is sent.</summary>
    internal Error Unset(string provider, string action) =>
        Error.Forbidden(LeveeErrors.ProviderCredentialUnreadable,
            $"{provider} {action} wasn't sent: {Connection}, so there's no secret to sign it with. It's taken in again (the tenant enters it once more).");

    /// <summary>
    /// The sealed credential opened and read by <paramref name="read"/>, judged once: held to the operation that loaded it,
    /// never one that sealed it, and only from a row, each of which is a bug, thrown; then opened, and what it opened to
    /// answered, the app's <see cref="ICredentialOpenings"/> told how it came out.
    /// </summary>
    internal Result<T> Judged<T>(Opener opener, Func<SealedSlot, IReadOnlyDictionary<string, string?>, Result<T>> read, ISealed? one = null)
    {
        var source = one ?? Source!;
        if (source.Pending is not null)
        {
            throw new InvalidOperationException(SealedChecks.SealedSentBeforeSaved.Format(opener.Provider, opener.Action, source.Credential.Name));
        }
        if (source.Slot is not { } slot)
        {
            throw new InvalidOperationException(SealedChecks.SealedSentFromNoRow.Format(opener.Provider, opener.Action, source.Credential.Name));
        }
        var running = AmbientOperation.Current as OperationContext;
        if (running?.Unit is not { } unit || !ReferenceEquals(source.LoadedBy, unit))
        {
            throw new InvalidOperationException(SealedChecks.SealedSentOutsideItsOperation.Format(opener.Provider, opener.Action, slot.Connection));
        }
        if (SealedHere.In(unit, slot))
        {
            throw new InvalidOperationException(SealedChecks.SealedSentWhereItWasSealed.Format(opener.Provider, opener.Action, slot.Connection));
        }
        if (HeldOpen.Refusal(running.Scope, source.Holder) is { } elsewhere)
        {
            throw new InvalidOperationException(SealedChecks.OpenedByAnotherHolder.Format($"{opener.Provider} {opener.Action}", slot.Connection, elsewhere));
        }
        var protection = opener.Protection ?? throw new InvalidOperationException(SealedChecks.SealedSentWithNoKeyRing.Format(opener.Provider, opener.Action, slot.Connection));
        var (outcome, payload, failure) = SealedOpen.Open(bytes => protection.CreateProtector(source.Purposes).Unprotect(bytes), source.Ciphertext!);
        Result<T> judged;
        try
        {
            judged = outcome switch
            {
                SealedOutcome.Opened => read(slot, payload!),
                // Not a bug: its call may succeed once the key's store or its protection answers again.
                SealedOutcome.Unreachable => Unavailable(opener, slot, failure),
                _ => Unreadable(opener, slot, "it doesn't open (its key gone from the ring, its ciphertext changed or copied from another row, or its database restored or renamed)", failure),
            };
        }
        catch
        {
            // Opened, then refused as a bug (a part that names its own connection): still an opening, and nothing sent.
            Tell(opener, source, slot, running, CredentialOpened.Unreadable);
            throw;
        }
        Tell(opener, source, slot, running, judged.IsSuccess ? CredentialOpened.Opened
            : judged.Error.Code == LeveeErrors.ProviderCredentialUnavailable ? CredentialOpened.Unavailable : CredentialOpened.Unreadable);
        return judged;
    }

    private static void Tell(Opener opener, ISealed source, SealedSlot slot, OperationContext running, CredentialOpened outcome) =>
        opener.Told?.Tell(new CredentialOpening(source.Root!, slot.Schema, slot.Table, slot.Key, slot.Column, outcome, opener.Told.Time.GetUtcNow())
        {
            Operation = running.Descriptor, Scope = running.Scope, Caller = running.Principal, Provider = opener.Provider, Action = opener.Action,
        });

    /// <summary>A member the send puts on the wire: there, and more than whitespace, before anything is formatted, recorded or exchanged.</summary>
    internal static Result<string> Required(IReadOnlyDictionary<string, string?> payload, string member, SealedSlot slot, Opener opener) =>
        payload.GetValueOrDefault(member) is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : Unreadable(opener, slot, $"it has no {member}, which the send puts on the wire");

    private static Error Unreadable(Opener opener, SealedSlot slot, string why, Exception? failure = null)
    {
        ProviderCall.Unopened(opener.Log, failure, opener.Provider, opener.Action, slot.Connection, LeveeErrors.ProviderCredentialUnreadable);
        return Error.Forbidden(LeveeErrors.ProviderCredentialUnreadable,
            $"{opener.Provider} {opener.Action} wasn't sent: {slot.Connection}'s credential can't be sent, since {why}. It's taken in again (the tenant enters it once more), never copied.");
    }

    private static Error Unavailable(Opener opener, SealedSlot slot, Exception? failure)
    {
        ProviderCall.Unopened(opener.Log, failure, opener.Provider, opener.Action, slot.Connection, LeveeErrors.ProviderCredentialUnavailable);
        return Error.Unavailable(LeveeErrors.ProviderCredentialUnavailable,
            $"{opener.Provider} {opener.Action} wasn't sent: the key ring couldn't reach the key {slot.Connection}'s credential is sealed under (its store, or what protects it, didn't answer). It may be tried again.");
    }

    /// <summary>Why a username and password can't be sent as HTTP Basic (RFC 7617 §2), or null.</summary>
    private static string? BasicRefuses(string username, string password) =>
        username.Contains(':', StringComparison.Ordinal) ? "username holds a colon, which ends it"
        : username.Any(char.IsControl) ? "username holds a control character"
        : password.Any(char.IsControl) ? "password holds a control character"
        : null;

    private static string BasicValue(string username, string password) =>
        $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"))}";

    /// <summary>Whether a header's field value (RFC 9110 §5.5) carries it: no control character but a tab.</summary>
    private static bool InAHeader(string value) => !value.Any(c => char.IsControl(c) && c != '\t');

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

/// <summary>
/// One place a sealed credential is sent, and the member of its record that goes there, after a prefix (<c>Bearer </c>); with
/// <paramref name="Password"/>, HTTP Basic, <paramref name="Member"/> its username.
/// </summary>
internal readonly record struct SealedPart(string Name, string Member, string Prefix = "", string? Password = null);

/// <summary>What opens a sealed credential for a send, and who's told: the provider's key ring and its action.</summary>
internal readonly record struct Opener(IDataProtectionProvider? Protection, CredentialOpeningsTold? Told, ILogger Log, string Provider, string Action);

internal enum CredentialPlace
{
    Header,
    Query,
    Path,

    /// <summary>A connection's own OAuth client, exchanged for the token that's sent: what goes where is the registration's.</summary>
    Client,

    /// <summary>Standard Webhooks' signature, computed per attempt at the wire from each part's key: nothing of it is sent as it is.</summary>
    Signed,

    /// <summary>A connection's OAuth grant: the access token Levee has for it is what's sent, by the registration's rules.</summary>
    Grant,
}

/// <summary>
/// The app's own exchange for a call's credential (a token for one of its connections, which live in its database, so no
/// registration's): had before the send, and had again, once, when the action's read answers
/// <see cref="ProviderReply.CredentialRefused"/>, the request then sent once more and recorded as a retry of the refused
/// send. <paramref name="refused"/> is the credential the vendor refused, which the exchange never hands back; null for the
/// call's first. A failure it answers is the call's, nothing sent.
/// </summary>
public delegate Task<Result<ProviderCredential>> ProviderCredentialExchange(ProviderCredential? refused, CancellationToken ct);
