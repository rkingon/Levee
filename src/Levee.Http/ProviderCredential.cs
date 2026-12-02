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

    private ProviderCredential(string connection, CredentialPlace place, string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        // Resolved into the address, a segment of dots would climb out of the action's path.
        if (place == CredentialPlace.Path && value is "." or "..")
        {
            throw new ArgumentException("A credential in the path is a key, never a segment of dots.", nameof(value));
        }
        if (string.Equals(connection, value, StringComparison.Ordinal) || value.EndsWith($" {connection}", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(ProviderChecks.CredentialIsConnection.Format());
        }
        Connection = connection;
        Place = place;
        Name = name;
        Value = value;
    }

    /// <summary>The app's id for the connection the credential is kept under, which a billed send's record names.</summary>
    internal string Connection { get; }

    internal CredentialPlace Place { get; }

    internal string Name { get; }

    internal string Value { get; }

    /// <summary>A bearer token, sent as <c>Authorization: Bearer</c>.</summary>
    public static ProviderCredential Bearer(string connection, string token) => new(connection, CredentialPlace.Header, "Authorization", $"Bearer {token}");

    /// <summary>A key in a header of the vendor's (<c>X-Api-Key</c>, say).</summary>
    public static ProviderCredential Header(string connection, string name, string value) => new(connection, CredentialPlace.Header, name, value);

    /// <summary>A key in the query, where the vendor takes it there alone.</summary>
    public static ProviderCredential Query(string connection, string name, string value) => new(connection, CredentialPlace.Query, name, value);

    /// <summary>
    /// A key in the URL's path, where the vendor takes it there alone: put where the action's path names
    /// <see cref="InPath"/>, once, escaped as a segment's data. The path Levee shows (a test's <c>VendorSend.Path</c>)
    /// keeps the placeholder.
    /// </summary>
    public static ProviderCredential Path(string connection, string value) => new(connection, CredentialPlace.Path, InPath, value);

    public override string ToString() => $"{Connection}'s credential";
}

internal enum CredentialPlace
{
    Header,
    Query,
    Path,
}

/// <summary>
/// The app's own exchange for a call's credential (a token for one of its connections, which live in its database, so no
/// registration's): had before the send, and had again, once, when the action's read answers
/// <see cref="ProviderReply.CredentialRefused"/>, the request then sent once more and recorded as a retry of the refused
/// send. <paramref name="refused"/> is the credential the vendor refused, which the exchange never hands back; null for the
/// call's first. A failure it answers is the call's, nothing sent.
/// </summary>
public delegate Task<Result<ProviderCredential>> ProviderCredentialExchange(ProviderCredential? refused, CancellationToken ct);
