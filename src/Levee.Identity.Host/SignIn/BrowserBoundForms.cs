using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Levee.Identity;

/// <summary>
/// Every antiforgery token the provider's own pages and consent answers issue or check, bound to the browser's sign-in as its
/// cookie presented it (who, and which sign-in), not to the request's user, which the Host's transformation may make anyone's:
/// a form rendered for one sign-in is refused once the browser has signed in again. A Host's consent read by
/// <c>Levee.Identity.Session</c> binds its form to that session's sign-in the same way. Elsewhere the app's own binding alone.
/// </summary>
internal sealed class BrowserBoundForms(LeveeIdentityOptions options, IAntiforgeryAdditionalDataProvider? app) : IAntiforgeryAdditionalDataProvider
{
    private const string Version = "levee1.";

    public string GetAdditionalData(HttpContext context)
    {
        var own = app?.GetAdditionalData(context) ?? "";
        return Bound(context) is { } signedIn ? signedIn + "|" + own : own;
    }

    public bool ValidateAdditionalData(HttpContext context, string additionalData)
    {
        if (Bound(context) is not { } signedIn)
        {
            return app?.ValidateAdditionalData(context, additionalData) ?? string.IsNullOrEmpty(additionalData);
        }
        var at = additionalData.IndexOf('|', StringComparison.Ordinal);
        return at >= 0 && string.Equals(additionalData[..at], signedIn, StringComparison.Ordinal)
            && (app?.ValidateAdditionalData(context, additionalData[(at + 1)..]) ?? at + 1 == additionalData.Length);
    }

    /// <summary>The sign-in a provider route's or a Host consent's form is bound to; null on any other route.</summary>
    private string? Bound(HttpContext context)
    {
        if (!IdentityEndpoints.Pages(context.Request.Path, options))
        {
            // A consent's session, as its route read it or, for a token minted before the route ran (after its form's policy
            // authenticated it), as that policy did.
            var evidence = LeveeEvidence.Existing(context);
            return context.GetEndpoint()?.Metadata.GetMetadata<ConsentRouteMetadata>() is not null
                && (evidence?.NamedSession() ?? evidence?.Captures().LastOrDefault(c => c.Kind == EvidenceKind.Session)) is { } named && named.Claims() is var claims
                && claims.FindFirst(LeveeClaims.Subject)?.Value is { Length: > 0 } person
                ? Of(person, claims.FindFirst(LeveeClaims.SessionId)?.Value)
                : null;
        }
        var userId = context.RequestServices.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.UserIdClaimType;
        return LeveeEvidence.Existing(context)?.Captures().LastOrDefault(c => c.Kind == EvidenceKind.Browser) is { } cookie
            && cookie.Claims().FindFirst(userId)?.Value is { Length: > 0 } subject
            ? Of(subject, cookie.Item(Accounts.SignInId))
            : Version + "anon";
    }

    private static string Of(string subject, string? session) =>
        Version + Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(subject)) + "." + (session is { Length: > 0 } ? Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(session)) : "-");
}
