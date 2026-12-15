using System.Diagnostics.CodeAnalysis;
using Levee.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web;

/// <summary>
/// A user's consent at a vendor, the browser's side: begun by a form's POST that sends the app's begin operation, and finished
/// at the callback <see cref="LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent"/> maps. The authorization request,
/// the attempt and its PKCE verifier are the platform's; this web only binds the browser to the attempt.
/// </summary>
public static class LeveeConsent
{
    /// <summary>
    /// The answer to a form's POST that begins a consent (its route marked <c>.DisableAntiforgery()</c>, so a form that no longer
    /// holds reaches the app's page rather than the web's own refusal): its antiforgery token checked, <paramref name="begin"/> sent as the
    /// signed-in caller, and the browser sent to the vendor, bound to the attempt by a cookie the callback reads; afterwards it
    /// comes back to <paramref name="returnUrl"/>, a path beneath the web's mount as the browser reads it, else the mount's root.
    /// </summary>
    public static IResult Begin(IOperation<OAuthConsentRequest> begin, string? returnUrl = null)
    {
        ArgumentNullException.ThrowIfNull(begin);
        return new Begun(begin, returnUrl);
    }

    private sealed class Begun(IOperation<OAuthConsentRequest> begin, string? returnUrl) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var client = httpContext.RequestServices.GetRequiredService<LeveeClient>();
            var answer = await ConsentRoutes.BeginAsync(httpContext, returnUrl, () => client.SendAsync(begin, httpContext.RequestAborted));
            await answer.ExecuteAsync(httpContext);
        }
    }
}

/// <summary>Maps a consent's callback in a web, refused as it starts unless the web names its refusal's page.</summary>
public static class LeveeConsentEndpointRouteBuilderExtensions
{
    /// <summary>
    /// The vendor's return to <paramref name="callback"/>, the redirect URI's path: its state checked against this browser's
    /// cookie in constant time before anything is sent, then <paramref name="finish"/>'s operation sent as the signed-in caller
    /// with the callback, and the browser sent back to where it began, a local address alone. One per provider.
    /// </summary>
    public static IEndpointConventionBuilder MapLeveeConsent(this IEndpointRouteBuilder endpoints, [StringSyntax("Route")] string callback,
        Func<OAuthConsentCallback, IOperation<Unit>> finish)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(callback);
        ArgumentNullException.ThrowIfNull(finish);
        LeveeWebPages.Require(endpoints.ServiceProvider, nameof(MapLeveeConsent),
            (nameof(LeveeWebPages.ConsentRefused), p => p.ConsentRefusedPage, nameof(ConsentRefusedState)));
        return endpoints.MapGet(callback, (HttpContext http, LeveeClient client) =>
            ConsentRoutes.CallbackAsync(http, received => client.SendAsync(finish(received), http.RequestAborted)));
    }
}
