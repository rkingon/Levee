using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Levee.Identity;

/// <summary>
/// What of third-party clients is the app's to choose. A client is known by its metadata document (an <c>https</c> client id
/// the provider fetches) or, where the app allows it, by registering itself; either is a public client, a member's consent
/// away from acting for them.
/// </summary>
public sealed class LeveeThirdPartyClients
{
    /// <summary>Whether a client id that's an <c>https</c> URL is fetched as the client's metadata document. On by default.</summary>
    public bool MetadataDocuments { get; set; } = true;

    /// <summary>How many clients the provider learns of by their metadata documents in an hour, across the Host.</summary>
    public int MetadataClientsPerHour { get; set; } = 100;

    /// <summary>How many clients a client address registers in an hour, where <see cref="DynamicRegistration"/> allows it.</summary>
    public int RegistrationsPerAddressPerHour { get; set; } = 10;

    /// <summary>How long a client no one uses is kept, its consents and tokens with it.</summary>
    public TimeSpan UnusedClientLifetime { get; set; } = TimeSpan.FromDays(30);

    internal bool Registers { get; private set; }

    /// <summary>Whether a metadata document may be fetched from loopback: Development's alone.</summary>
    internal bool Localhost { get; init; }

    internal PartitionNamer? Names { get; private set; }

    /// <summary>
    /// What the consent page and Connected apps call a partition, where the key alone would mean nothing to its member (a
    /// workspace's id): <paramref name="name"/> makes the app's internal read in that partition, sent as the system
    /// (<c>levee.identity</c>) for each partition the member belongs to as the page shows them. The key stands in where
    /// it answers nothing, or fails.
    /// </summary>
    public LeveeThirdPartyClients PartitionNames<TOperation>(Func<string, TOperation> name) where TOperation : IOperation<string>, IScopedOperation
    {
        ArgumentNullException.ThrowIfNull(name);
        Names = new(typeof(TOperation), partition => name(partition));
        return this;
    }

    internal sealed record PartitionNamer(Type Operation, Func<string, IOperation<string>> Make);

    /// <summary>Whether a member may connect a client to a whole parent (an organization) of theirs: off unless the app turns it on.</summary>
    internal bool Parents { get; private set; }

    internal PartitionNamer? ParentNamer { get; private set; }

    /// <summary>
    /// Lets a member connect a client once to a whole parent they're a member of (an organization): the consent page offers each
    /// such parent beside their partitions, nothing chosen for them but the client's earlier connection, and the client then acts in every partition under it, those
    /// made later included, and at its own level (inviting, changing roles), as the app's <c>[SignedIn(Caller.ParentDelegate)]</c>
    /// record. Every call is held, in its own unit of work, to the member's membership of that parent then, the partition's
    /// parent then, their roles there and the words they consented to. Every Host that validates, redeems or revokes tokens,
    /// and every queue worker, runs this release before it's turned on.
    /// </summary>
    public LeveeThirdPartyClients ParentConnections()
    {
        Parents = true;
        return this;
    }

    /// <summary>
    /// What the consent page and Connected apps call a parent a member may connect a client to (an organization): <paramref name="name"/>
    /// makes the app's internal read at that parent's level, sent by sign-in as a caller that only reads that one parent's own
    /// rows, for each parent the member belongs to as the page shows them. Its key is never shown: where it answers nothing, or
    /// fails, the page says "an organization you belong to".
    /// </summary>
    public LeveeThirdPartyClients ParentNames<TOperation>(Func<string, TOperation> name) where TOperation : IOperation<string>, IParentScopedOperation
    {
        ArgumentNullException.ThrowIfNull(name);
        ParentNamer = new(typeof(TOperation), parent => name(parent));
        return this;
    }

    internal SubscopeOffer Offer { get; private set; } = SubscopeOffer.PartitionAlone;

    /// <summary>
    /// The sub-scopes of each partition a consent offers beside the partition itself (<c>live</c>, <c>test</c>): the member
    /// chooses one key, <c>acme</c> or <c>acme:live</c>, and the delegate acts at that key alone, compared exactly; a consent
    /// in <c>acme</c> reaches none of its sub-scopes. Each consent's offer is kept as it's asked.
    /// </summary>
    public LeveeThirdPartyClients Subscopes(params string[] names)
    {
        Offer = new(Named(names, nameof(Subscopes)), Partition: true);
        return this;
    }

    /// <summary>
    /// As <see cref="Subscopes"/>, the partition itself never offered: for an app that runs no work at <c>acme</c>, only at
    /// <c>acme:live</c> and <c>acme:test</c>. A client already connected at the partition keeps that connection until it's
    /// revoked. Of the two, the last called decides. Every Host serving sign-in runs this release before it's turned on: an
    /// earlier one still offers the partition.
    /// </summary>
    public LeveeThirdPartyClients SubscopesOnly(params string[] names)
    {
        Offer = new(Named(names, nameof(SubscopesOnly)), Partition: false);
        return this;
    }

    private static string[] Named(string[] names, string method)
    {
        ArgumentNullException.ThrowIfNull(names);
        // A key is posted back from a form and kept as text: a control character (a line break, a NUL) wouldn't come back as it went.
        if (names.Length == 0 || names.Any(n => string.IsNullOrWhiteSpace(n) || n.Any(char.IsControl)))
        {
            throw new ArgumentException($"A consent's sub-scopes are each named, none blank or holding a control character. Fix: t.{method}(\"live\", \"test\"), the names "
                + "WorkScope.Partitioned(partition, subscope) makes the app's keys of.", nameof(names));
        }
        return [.. names.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The platform's staff connecting clients of their own, where the app takes them; null where it doesn't.</summary>
    internal LeveeStaffConnections? StaffConnections { get; private set; }

    /// <summary>
    /// Lets the platform's staff connect a client too (any client a member could), for the access words a resource offers
    /// staff (<c>.LeveeStaffAccess(...)</c>): each connection begun by a fresh sign-in, under a platform staff grant
    /// (<c>o.Staff()</c>), held to the words the staff selected, to that grant and to the connection as each token is used.
    /// Its lifetime and whether it refreshes are <paramref name="configure"/>'s: an hour, with no refresh, by default.
    /// </summary>
    public LeveeThirdPartyClients Staff(Action<LeveeStaffConnections>? configure = null)
    {
        StaffConnections = new();
        configure?.Invoke(StaffConnections);
        // Set in either order, the two are held together once both are.
        if (StaffConnections.Lasting is { } lasting && lasting < StaffConnections.Duration)
        {
            StaffConnections.Refreshes(lasting);
        }
        return this;
    }

    /// <summary>
    /// Lets any client register itself at <c>connect/register</c> (RFC 7591): off by default, since anyone may then make a client
    /// that names itself whatever it likes; the MCP authorization specification keeps it for clients that have no metadata
    /// document.
    /// </summary>
    public LeveeThirdPartyClients DynamicRegistration()
    {
        Registers = true;
        return this;
    }
}

/// <summary>
/// How long a connection the platform's staff make lasts, and whether it refreshes. A connection begins with a fresh sign-in
/// and ends at a deadline counted from it, whatever refreshes it: with no refresh, <see cref="Duration"/> from the sign-in;
/// refreshing, <see cref="Refreshes"/>' lasting. Each access token lasts <see cref="Duration"/> at most, and never past it.
/// </summary>
public sealed class LeveeStaffConnections
{
    /// <summary>The longest a connection is ever kept going by its refresh tokens.</summary>
    internal static readonly TimeSpan LongestLasting = TimeSpan.FromDays(90);

    /// <summary>The longest one access token of a connection lasts.</summary>
    internal static readonly TimeSpan LongestDuration = TimeSpan.FromHours(24);

    /// <summary>How long a connection's access token lasts, and with no refresh the connection itself, from its fresh sign-in: an hour by default.</summary>
    public TimeSpan Duration
    {
        get;
        set => field = value >= TimeSpan.FromMinutes(1) && value <= LongestDuration ? value
            : throw new ArgumentOutOfRangeException(nameof(Duration), value,
                $"A staff connection's Duration is a minute to {LongestDuration.TotalHours:0} hours: how long one access token lasts. "
                + "Fix: t.Staff(s => s.Duration = TimeSpan.FromHours(1)), and s.Refreshes(<how long the connection lasts>) to keep it going past that.");
    } = TimeSpan.FromHours(1);

    /// <summary>How long a refreshing connection lasts from its fresh sign-in; null when it doesn't refresh, the default.</summary>
    internal TimeSpan? Lasting { get; set; }

    /// <summary>
    /// Issues the connection refresh tokens, keeping it going for <paramref name="lasting"/> from its fresh sign-in (a deadline
    /// no refresh moves), then the staff sign in afresh. At least <see cref="Duration"/>, at most <see cref="LongestLasting"/>.
    /// </summary>
    public LeveeStaffConnections Refreshes(TimeSpan lasting)
    {
        if (lasting < Duration || lasting > LongestLasting)
        {
            throw new ArgumentOutOfRangeException(nameof(lasting), lasting,
                $"A refreshing staff connection lasts at least its Duration ({Duration}) and at most {LongestLasting.TotalDays:0} days from its fresh sign-in. "
                + "Fix: t.Staff(s => s.Refreshes(TimeSpan.FromDays(7))), longer than s.Duration.");
        }
        Lasting = lasting;
        return this;
    }

    /// <summary>The deadline a connection signed in at <paramref name="signedIn"/> ends at, under this configuration.</summary>
    internal DateTimeOffset Deadline(DateTimeOffset signedIn) => signedIn + (Lasting ?? Duration);
}

/// <summary>Which keys of a partition a consent offers: its <paramref name="Subscopes"/>, and whether the <paramref name="Partition"/> itself.</summary>
internal sealed record SubscopeOffer(IReadOnlyCollection<string> Subscopes, bool Partition)
{
    public static readonly SubscopeOffer PartitionAlone = new([], Partition: true);

    /// <summary>Whether <paramref name="scope"/> is one of them.</summary>
    public bool Holds(WorkScope scope) => scope.Subscope is { } subscope ? Subscopes.Contains(subscope, StringComparer.Ordinal) : Partition;
}

/// <summary>Third-party clients' names, as the provider keeps and routes them.</summary>
internal static class ThirdParty
{
    /// <summary>An application's property naming how a third-party client became known: <see cref="Metadata"/> or <see cref="Registered"/>.</summary>
    public const string Property = "levee_third_party";

    public const string Metadata = "metadata";

    public const string Registered = "registered";

    /// <summary>
    /// Whether a client's document is fetched from this machine (<c>ThirdPartyClients(localhost: true)</c>): never while
    /// <c>dotnet levee dev</c> serves the Host at a public URL, where anyone reaching the tunnel could start the fetch.
    /// </summary>
    public static bool FetchesLocalhost(LeveeIdentityOptions options, IServiceProvider services) =>
        options.ThirdParty is { Localhost: true } && services.GetService<DevPublicUrl>() is null;

    /// <summary>An authorization's properties: the partition and the resource a consent is for.</summary>
    public const string ScopeProperty = "levee_scope";

    public const string ResourceProperty = "levee_resource";

    /// <summary>
    /// An authorization's property for a consent at a parent (an organization): the parent, in place of <see cref="ScopeProperty"/>,
    /// which such a consent never carries, so a partition and a parent of the same key are never one consent's.
    /// </summary>
    public const string ParentProperty = "levee_parent";

    /// <summary>
    /// What a consent page's radio posts for a parent (<c>levee_partition</c>'s value): the parent after a separator no
    /// partition's key begins with, so a parent is never read as the partition of the same key.
    /// </summary>
    public static string ParentChoice(string parent) => $"{WorkScope.PartitionSeparator}{WorkScope.PartitionSeparator}{parent}";

    /// <summary>The parent <paramref name="posted"/> chooses, where it's a parent's choice (<see cref="ParentChoice"/>); null for a partition's.</summary>
    public static string? ChosenParent(string? posted) =>
        posted is { Length: > 2 } && posted[0] == WorkScope.PartitionSeparator && posted[1] == WorkScope.PartitionSeparator ? posted[2..] : null;

    public const string ProtectedResource = "/.well-known/oauth-protected-resource";

    /// <summary>The consent's own fields on the authorization request it posts back.</summary>
    public const string ConsentField = "levee_consent";

    public const string DecisionField = "levee_decision";

    public const string PartitionField = "levee_partition";

    /// <summary>The access words a consent asked for, as they were resolved when it was asked: what the page shows and the answer grants.</summary>
    public const string WordsField = "levee_words";

    /// <summary>A staff connection's consent asked for: the platform's staff grant it's asked under, kept with the request as the words are.</summary>
    public const string StaffField = "levee_staff";

    /// <summary>
    /// A member's consent shown with the words each partition grants (0.33.0): kept with the request, never posted back, so a Host
    /// of an earlier release, which doesn't know it for the provider's own, finds the request posted isn't the one kept, and
    /// answers nothing it didn't show.
    /// </summary>
    public const string ReachField = "levee_reach";

    /// <summary>The words a staff member selected on the consent page, one field each: what their answer grants.</summary>
    public const string WordField = "levee_word";

    /// <summary>The writes a staff consent's page showed, sealed to the consent (<see cref="ConsentShown"/>).</summary>
    public const string ShownField = "levee_shown";

    /// <summary>A member's answer that comes back to the consent page, what it would grant having changed since it was shown: the page's query marker.</summary>
    public const string ChangedMarker = "changed";

    /// <summary>A selection on the consent page, posted to the page itself and never to the authorization endpoint: nothing is answered.</summary>
    public const string SelectField = "levee_select";

    /// <summary>An authorization's properties for a staff connection: the grant, the deadline (unix seconds), each token's duration and whether it refreshes.</summary>
    public const string GrantProperty = "levee_staff";

    public const string DeadlineProperty = "levee_deadline";

    public const string SignedInProperty = "levee_signed_in";

    public const string RefreshProperty = "levee_refresh";

    /// <summary>How long each of the connection's access tokens lasts (seconds), bound as it's granted.</summary>
    public const string DurationProperty = "levee_duration";

    /// <summary>Fields the provider adds to a request it keeps, never a client's: a request naming one is refused.</summary>
    public static readonly string[] ServerAdded = [WordsField, StaffField, ReachField];

    /// <summary>
    /// Whether <paramref name="field"/> is one the consent page adds to the request it posts back, never the client's: its own,
    /// or the antiforgery token under the name the Host configured.
    /// </summary>
    public static bool Answers(HttpContext http, string field) =>
        // As a form reads a field, its name in any case: a client's own field can't be read back as the consent's answer.
        new[] { ConsentField, DecisionField, PartitionField, WordField, ShownField, SelectField, http.RequestServices.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.FormFieldName }
            .Contains(field, StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="field"/> is one the provider adds to a request it keeps, its name in any case.</summary>
    public static bool Added(string field) => ServerAdded.Contains(field, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The protocol's scopes a connector asks beside the words it wants, or instead of them: never access words, so a request
    /// naming only these asks for what one naming none does.
    /// </summary>
    public static readonly string[] Protocol = ["openid", "profile", "offline_access"];

    /// <summary>The OAuth scopes a consent never names as access words.</summary>
    public static readonly string[] Reserved = ["openid", "profile", "email", "phone", "address", "offline_access"];

    /// <summary>Whether <paramref name="word"/> is an access word a client can ask for as an OAuth scope (RFC 6749 §3.3).</summary>
    public static bool ScopeToken(string word) =>
        word.Length > 0 && word.All(c => c is '!' or >= '#' and <= '[' or >= ']' and <= '~') && !Reserved.Contains(word, StringComparer.Ordinal);

    /// <summary>Whether the request is a consent's answer, posted back from its page.</summary>
    public static bool Answering(HttpContext http) => http.Request.HasFormContentType && http.Request.Form.ContainsKey(ConsentField);

    /// <summary>
    /// The client's own parameters of an authorization request: what a fresh sign-in's proof is bound to, and what a consent's
    /// answer must repeat. Never the consent's answer, the fields the provider adds to a request it keeps, or a proof, but where
    /// <paramref name="proof"/> asks for it, as <see cref="LoginProofs.Holds"/> reads it.
    /// </summary>
    public static IEnumerable<KeyValuePair<string, Microsoft.Extensions.Primitives.StringValues>> ClientParameters(HttpContext http, bool proof) =>
        (http.Request.HasFormContentType ? http.Request.Form.AsEnumerable() : http.Request.Query.AsEnumerable())
            .Where(p => !Answers(http, p.Key) && !Added(p.Key) && (proof || p.Key != LoginProofs.Parameter));

    /// <summary>Whether a token's caller is a third-party client's: a member's delegate (at a partition or a parent), or a staff delegate.</summary>
    public static bool Delegated(System.Security.Claims.ClaimsPrincipal token) =>
        token.FindFirst(LeveeClaims.Caller)?.Value is { } caller
        && (caller == LeveeClaims.Of(Caller.Delegate) || caller == LeveeClaims.Of(Caller.ParentDelegate) || caller == LeveeClaims.Of(Caller.StaffDelegate));

    /// <summary>Whether a token's caller is a member's delegate at a parent.</summary>
    public static bool AtParent(System.Security.Claims.ClaimsPrincipal token) => token.FindFirst(LeveeClaims.Caller)?.Value == LeveeClaims.Of(Caller.ParentDelegate);

    /// <summary>Whether a token's caller is a member's delegate, at a partition or a parent: one whose consent is checked on every request.</summary>
    public static bool Member(System.Security.Claims.ClaimsPrincipal token) =>
        token.FindFirst(LeveeClaims.Caller)?.Value is { } caller && (caller == LeveeClaims.Of(Caller.Delegate) || caller == LeveeClaims.Of(Caller.ParentDelegate));

    /// <summary>Whether a token's caller is a staff delegate.</summary>
    public static bool Staff(System.Security.Claims.ClaimsPrincipal token) => token.FindFirst(LeveeClaims.Caller)?.Value == LeveeClaims.Of(Caller.StaffDelegate);

    /// <summary>How a third-party client became known, from its application's properties; null for the Tool's own clients.</summary>
    public static string? Kind(System.Collections.Immutable.ImmutableDictionary<string, System.Text.Json.JsonElement> properties) =>
        properties.TryGetValue(Property, out var kind) && kind.ValueKind == System.Text.Json.JsonValueKind.String ? kind.GetString() : null;
}
