using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;

namespace Levee.Identity;

/// <summary>
/// An external provider's answer as Identity's external cookie handler read it, before the Host's transformation saw it:
/// Identity's own <c>GetExternalLoginInfoAsync</c>, made of that one ticket's claims and properties together, so the provider,
/// its key, the challenge's binding, its authority and what it said are all the ticket's.
/// </summary>
internal static class ExternalTickets
{
    // SignInManager's own items on the external ticket.
    private const string LoginProvider = "LoginProvider";
    private const string Xsrf = "XsrfId";

    /// <summary>
    /// The login the external ticket proves; null where none was answered, it names no provider or key, or (adding a login to
    /// an account) <paramref name="expectedXsrf"/> isn't the account its challenge was made for.
    /// </summary>
    public static async Task<ExternalLoginInfo?> InfoAsync(HttpContext http, SignInManager<IdentityUser> signIn, string? expectedXsrf = null)
    {
        var answer = await http.AuthenticateAsync(IdentityConstants.ExternalScheme);
        if (!answer.Succeeded || answer.Ticket?.AuthenticationScheme != IdentityConstants.ExternalScheme
            || LeveeEvidence.Existing(http)?.CaptureOf(answer.Properties) is not { Kind: EvidenceKind.External } ticket
            || ticket.Item(LoginProvider) is not { } provider)
        {
            return null;
        }
        if (expectedXsrf is not null && ticket.Item(Xsrf) != expectedXsrf)
        {
            return null;
        }
        var principal = ticket.Claims();
        if ((principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub")) is not { } key)
        {
            return null;
        }
        var display = (await signIn.GetExternalAuthenticationSchemesAsync()).FirstOrDefault(s => s.Name == provider)?.DisplayName ?? provider;
        var properties = new AuthenticationProperties(ticket.Items());
        return new ExternalLoginInfo(principal, provider, key, display) { AuthenticationTokens = properties.GetTokens(), AuthenticationProperties = properties };
    }
}
