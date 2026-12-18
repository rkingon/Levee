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
/// a form rendered for one sign-in is refused once the browser has signed in as another. Elsewhere the app's own binding alone.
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

    /// <summary>The sign-in a provider route's form is bound to; null on any other route.</summary>
    private string? Bound(HttpContext context)
    {
        if (!IdentityEndpoints.Pages(context.Request.Path, options))
        {
            return null;
        }
        var userId = context.RequestServices.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.UserIdClaimType;
        return LeveeEvidence.Existing(context)?.Captures().LastOrDefault(c => c.Kind == EvidenceKind.Browser) is { } cookie
            && cookie.Claims().FindFirst(userId)?.Value is { Length: > 0 } subject
            ? Version + Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(subject)) + "." + (cookie.Item(Accounts.SignInId) is { Length: > 0 } session
                ? Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(session)) : "-")
            : Version + "anon";
    }
}
