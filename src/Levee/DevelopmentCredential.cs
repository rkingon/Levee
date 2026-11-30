using System.Buffers.Text;
using System.Text.Json;

namespace Levee;

/// <summary>
/// The token a web's Development sign-in holds for its user and forwards as <c>Authorization: Bearer</c>, and a Host's
/// Development authentication reads: who the caller says they are, unsigned, so it's honored only in Development, and each
/// side refuses to start anywhere else (<see cref="OutsideDevelopment"/>). Outside Development the same two places hold
/// the app's own: a web's sign-in saving its identity provider's access token, and a Host validating it.
/// </summary>
internal static class DevelopmentCredential
{
    /// <summary>Where a Development token starts: never a JWT's (three dotted parts), so a Host's own bearer handler and this one tell them apart.</summary>
    public const string Prefix = "levee-dev.";

    public const string SubjectClaim = "sub";

    public const string TenantClaim = "tenant";

    private const int MaxLength = 1024;

    public static readonly StartupCheck OutsideDevelopment = new("Security",
        "{0} is registered in {1}, outside Development: it signs in whoever a request says it is, with no password. Fix: register it "
        + "only where builder.Environment.IsDevelopment(), as the scaffold does, and the app's own sign-in everywhere else: a web's "
        + "cookie with OpenID Connect saving its tokens (SaveTokens, so ForwardCredentials forwards the access token either one "
        + "holds), and a Host's JwtBearer validating them.");

    public static string Make(string subject, string? tenant)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        var json = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string?> { [SubjectClaim] = subject, [TenantClaim] = tenant });
        return Prefix + Base64Url.EncodeToString(json);
    }

    /// <summary>The subject and tenant a Development token names; null for one that isn't (a JWT, or anything malformed).</summary>
    public static (string Subject, string? Tenant)? Read(string? token)
    {
        if (token is null || token.Length > MaxLength || !token.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }
        try
        {
            using var json = JsonDocument.Parse(Base64Url.DecodeFromChars(token.AsSpan(Prefix.Length)));
            var subject = json.RootElement.TryGetProperty(SubjectClaim, out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            var tenant = json.RootElement.TryGetProperty(TenantClaim, out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            return string.IsNullOrWhiteSpace(subject) ? null : (subject, string.IsNullOrWhiteSpace(tenant) ? null : tenant);
        }
        catch (Exception e) when (e is FormatException or JsonException)
        {
            return null;
        }
    }
}
