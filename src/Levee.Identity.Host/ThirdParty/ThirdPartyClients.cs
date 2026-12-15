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

/// <summary>Third-party clients' names, as the provider keeps and routes them.</summary>
internal static class ThirdParty
{
    /// <summary>An application's property naming how a third-party client became known: <see cref="Metadata"/> or <see cref="Registered"/>.</summary>
    public const string Property = "levee_third_party";

    public const string Metadata = "metadata";

    public const string Registered = "registered";

    /// <summary>An authorization's properties: the partition and the resource a consent is for.</summary>
    public const string ScopeProperty = "levee_scope";

    public const string ResourceProperty = "levee_resource";

    public const string ProtectedResource = "/.well-known/oauth-protected-resource";

    /// <summary>The consent's own fields on the authorization request it posts back.</summary>
    public const string ConsentField = "levee_consent";

    public const string DecisionField = "levee_decision";

    public const string PartitionField = "levee_partition";

    /// <summary>The access words a consent asked for, as they were resolved when it was asked: what the page shows and the answer grants.</summary>
    public const string WordsField = "levee_words";

    /// <summary>
    /// Whether <paramref name="field"/> is one the consent page adds to the request it posts back, never the client's: its own,
    /// or the antiforgery token under the name the Host configured.
    /// </summary>
    public static bool Answers(HttpContext http, string field) =>
        field is ConsentField or DecisionField or PartitionField
        || field == http.RequestServices.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.FormFieldName;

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

    /// <summary>How a third-party client became known, from its application's properties; null for the Tool's own clients.</summary>
    public static string? Kind(System.Collections.Immutable.ImmutableDictionary<string, System.Text.Json.JsonElement> properties) =>
        properties.TryGetValue(Property, out var kind) && kind.ValueKind == System.Text.Json.JsonValueKind.String ? kind.GetString() : null;
}
