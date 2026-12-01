namespace Levee.Http;

/// <summary>
/// A credential chosen per call (a tenant's own key, the platform's), with the connection the app keeps it under: sent where
/// the vendor reads it, on every attempt, and nowhere else. It prints as its connection alone, so no log, exception or
/// record that writes it holds the credential; a billed send's record names the connection.
/// </summary>
public sealed class ProviderCredential
{
    private ProviderCredential(string connection, CredentialPlace place, string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (string.Equals(connection, value, StringComparison.Ordinal) || value.EndsWith($" {connection}", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(ProviderChecks.CredentialIsConnection.Format());
        }
        Connection = connection;
        Place = place;
        Name = name;
        Value = value;
    }

    /// <summary>The connection's OAuth grant, kept by Levee: its value is the token Levee has for each send.</summary>
    private ProviderCredential(string connection)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        Connection = connection;
        Place = CredentialPlace.Grant;
        Name = "Authorization";
        Value = "";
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
    /// The connection's OAuth grant, where its provider authenticates by each connection's
    /// (<c>AddLeveeOAuth</c>, <see cref="OAuthGrant.RefreshToken"/>): Levee has, keeps and refreshes its token, and sends it
    /// as <c>Authorization: Bearer</c>. The grant is the one <see cref="ProviderGrants{TClient}"/> connected under this id,
    /// in the sending operation's scope.
    /// </summary>
    public static ProviderCredential OAuth(string connection) => new(connection);

    public override string ToString() => $"{Connection}'s credential";
}

internal enum CredentialPlace
{
    Header,
    Query,

    /// <summary>A connection's OAuth grant: no value of its own, sent as the bearer token Levee had for it.</summary>
    Grant,
}
