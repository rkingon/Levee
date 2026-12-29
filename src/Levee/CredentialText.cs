using System.Security.Cryptography;

namespace Levee;

/// <summary>An API key's text: the app's lead for keys, its public id, then its secret, of which only a SHA-256 hash is kept.</summary>
internal static class ApiKeyText
{
    /// <summary>The scheme a presented key authenticates with.</summary>
    public const string Scheme = "Levee.ApiKeys";

    /// <summary>The system subject whose read-only platform unit alone resolves a presented key.</summary>
    public const string Resolver = "levee.keys";

    /// <summary>The public id's length: 16 of 32 letters and digits, 80 bits, never reused.</summary>
    public const int PrefixLength = 16;

    /// <summary>A public id's letters: no 0, 1, l or o, so one read aloud or copied by hand stays one.</summary>
    public const string Alphabet = "abcdefghijkmnpqrstuvwxyz23456789";

    public static (string Prefix, string Key, byte[] Hash) Make(string lead)
    {
        var prefix = RandomNumberGenerator.GetString(Alphabet, PrefixLength);
        var secret = Base64Url(RandomNumberGenerator.GetBytes(32));
        return (prefix, $"{lead}{prefix}_{secret}", Hash(secret));
    }

    public static byte[] Hash(string secret) => SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret));

    /// <summary>The key an <c>Authorization</c> header (sent once) presents as a bearer token, when it's shaped as one.</summary>
    public static bool Bearer(IReadOnlyList<string?> authorization, CredentialLead? leads, out string lead, out string prefix, out string secret)
    {
        lead = prefix = secret = "";
        return authorization is [{ } header] && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            && TryRead(header["Bearer ".Length..].Trim(), leads, out lead, out prefix, out secret);
    }

    /// <summary>
    /// Whether <paramref name="text"/> is shaped as a key under one of <paramref name="leads"/>, current or retired (it may still be
    /// no one's), and its parts. A key is its row, found by its public id and the lead it was issued under, both.
    /// </summary>
    public static bool TryRead(string text, CredentialLead? leads, out string lead, out string prefix, out string secret)
    {
        lead = prefix = secret = "";
        if (leads?.Of(text) is not { } read || text.Length <= read.Length + PrefixLength + 1 || text[read.Length + PrefixLength] != '_')
        {
            return false;
        }
        lead = read;
        prefix = text.Substring(lead.Length, PrefixLength);
        secret = text[(lead.Length + PrefixLength + 1)..];
        return prefix.All(Alphabet.Contains) && secret.Length is > 0 and <= 128;
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// A registered client's id and secret, each under the app's lead for its kind: the id a public one, the secret 256 random bits, of
/// which only a SHA-256 hash is kept.
/// </summary>
internal static class ClientText
{
    /// <summary>The identity provider's application property, and its token's claim, naming the row a copy was made from.</summary>
    public const string CopyProperty = "levee_scope_client";

    /// <summary>A registered client's token's claim: the generation of its row's access it was issued at; a token issued before 0.29.0 has none, read as 0.</summary>
    public const string GenerationClaim = "levee_client_generation";

    /// <summary>The system subject whose platform unit alone reads and activates a registered client.</summary>
    public const string Resolver = "levee.clients";

    private static readonly System.Buffers.SearchValues<char> Letters = System.Buffers.SearchValues.Create(ApiKeyText.Alphabet);

    public static (string ClientId, string Secret, byte[] Hash) Make(string lead)
    {
        // The secret carries the lead too, so a secret scanner matching it finds the secret, not only the public id.
        var secret = lead + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return (lead + RandomNumberGenerator.GetString(ApiKeyText.Alphabet, ApiKeyText.PrefixLength), secret, ApiKeyText.Hash(secret));
    }

    /// <summary>
    /// What an advisory lock on <paramref name="clientId"/> is taken by, through commit, wherever a client id is claimed outside
    /// a write (the owner's adoption, the Tool's client), so two never both find it free.
    /// </summary>
    public static string Reservation(string clientId) => "levee.client:" + clientId;

    /// <summary>The longest client id an app's own adopted client may have.</summary>
    public const int LongestAdopted = 100;

    /// <summary>The registrar an adopted client's row names: the owner's Tool, not a caller.</summary>
    public const string Adopter = "levee.owner";

    /// <summary>
    /// Why <paramref name="clientId"/> can't be an adopted client's id, or null when it can: RFC 3986's unreserved characters, never
    /// starting with a lead the app lists (<paramref name="leads"/>, of any kind), so it's never read as a credential Levee made.
    /// </summary>
    public static string? Unadoptable(string? clientId, IEnumerable<string> leads) =>
        string.IsNullOrEmpty(clientId) ? "it's empty"
        : clientId.Length > LongestAdopted ? $"it's longer than {LongestAdopted} characters"
        : clientId.AsSpan().IndexOfAnyExcept(Unreserved) >= 0 ? "it has a character other than letters, digits, '-', '.', '_' and '~'"
        : leads.FirstOrDefault(l => clientId.StartsWith(l, StringComparison.Ordinal)) is { } lead ? $"it starts with '{lead}', a lead of the app's credentials"
        : null;

    /// <summary>The lead of an adopted client's subject, which no client of the Tool's takes.</summary>
    public const string AdoptedLead = "lvs/";

    private static readonly System.Buffers.SearchValues<char> Unreserved =
        System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~");

    /// <summary>
    /// Whether <paramref name="clientId"/> is shaped as one Levee registers under <paramref name="leads"/>, current or retired: such
    /// an id is read against the table at every endpoint. None is, where the app declares no lead for registered clients.
    /// </summary>
    public static bool Shaped(string? clientId, CredentialLead? leads) =>
        clientId is not null && leads?.Of(clientId) is { } lead && clientId.Length == lead.Length + ApiKeyText.PrefixLength
        && clientId.AsSpan(lead.Length).IndexOfAnyExcept(Letters) < 0;
}
