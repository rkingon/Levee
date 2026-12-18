using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Levee.Client;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web;

/// <summary>
/// Maps a user's consent at a vendor in a web, by one call: the form's page, its begin and the vendor's callback. The
/// authorization request, the attempt and its PKCE verifier are the platform's; this web only binds the browser to the attempt.
/// </summary>
public static class LeveeConsentEndpointRouteBuilderExtensions
{
    /// <summary>
    /// A user's consent, each step sent as the signed-in caller:
    /// <list type="bullet">
    /// <item><c>GET</c> <paramref name="path"/>: the form's page, <typeparamref name="TPage"/>, the app's own component given the
    /// form, its antiforgery token for the signed-in session; no one signed in is sent to sign in.</item>
    /// <item><c>POST</c> <paramref name="path"/>: the begin, its token checked before anything is bound, then the operation
    /// <paramref name="begin"/> returns (from the route's values, its query, its form) sent, and the browser sent to the
    /// vendor, bound to the attempt by a cookie the callback reads; afterwards it comes back to the request's
    /// <c>returnUrl</c>, else the form's page, beneath the web's mount.</item>
    /// <item><c>GET</c> <paramref name="callback"/>, the redirect URI's literal path: its state checked against this browser's
    /// cookie in constant time before anything is sent, then <paramref name="finish"/>'s operation sent, and the browser sent
    /// back to where it began, a local address alone.</item>
    /// </list>
    /// Refused as it starts unless the web names the page a refusal answers with, <c>o.Pages.ConsentRefused&lt;T&gt;()</c>.
    /// Another form beginning the same consent: <see cref="LeveeConsentBuilder.Form{TPage}"/>.
    /// </summary>
    public static LeveeConsentBuilder MapLeveeConsent<TPage>(this IEndpointRouteBuilder endpoints, [StringSyntax("Route")] string path, Delegate begin,
        [StringSyntax("Route")] string callback, Func<OAuthConsentCallback, IOperation<Unit>> finish) where TPage : LeveePage<ConsentFormState>
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(callback);
        ArgumentNullException.ThrowIfNull(finish);
        LeveeWebPages.Require(endpoints.ServiceProvider, nameof(MapLeveeConsent),
            (nameof(LeveeWebPages.ConsentRefused), p => p.ConsentRefusedPage, nameof(ConsentRefusedState)));
        return new LeveeConsentBuilder(new ConsentMapping(endpoints, callback, finish, new WebSide())).Form<TPage>(path, begin);
    }

    /// <summary>A web's signed-in session, sent as by its client with the session's own token.</summary>
    private sealed class WebSide : IConsentSide
    {
        public ConsentMappingChecks Checks { get; } = new((path, returned) => WebChecks.ConsentBeginNotAConsent.Format(path, returned),
            callback => WebChecks.ConsentNoAntiforgery.Format(callback), callback => WebChecks.ConsentCallbackNotLiteral.Format(callback),
            callback => WebChecks.ConsentCallbackTwice.Format(callback));

        public Task<ClaimsPrincipal?> SessionAsync(HttpContext http) => Task.FromResult(http.User.SignedIn() ? http.User : null);

        public Task ChallengeAsync(HttpContext http) => http.ChallengeAsync();

        public void RequireSession(IEndpointConventionBuilder form) => form.RequireAuthorization();

        public object[] Metadata => [];

        public Task<Result<OAuthConsentRequest>> BeginAsync(HttpContext http, IOperation<OAuthConsentRequest> begin) =>
            http.RequestServices.GetRequiredService<LeveeClient>().SendAsync(begin, http.RequestAborted);

        public Task<Result<Unit>> FinishAsync(HttpContext http, IOperation<Unit> finish) =>
            http.RequestServices.GetRequiredService<LeveeClient>().SendAsync(finish, http.RequestAborted);
    }
}

/// <summary>
/// A consent <see cref="LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent{TPage}"/> mapped: a convention added to it
/// holds for each of its endpoints, its forms' included.
/// </summary>
public sealed class LeveeConsentBuilder : IEndpointConventionBuilder
{
    private readonly ConsentMapping _mapping;

    internal LeveeConsentBuilder(ConsentMapping mapping) => _mapping = mapping;

    /// <summary>
    /// Another form that begins the same consent, finished at the same callback: its page, <typeparamref name="TPage"/>, at
    /// <paramref name="path"/>, and its begin, a POST there answered by the operation <paramref name="begin"/> returns.
    /// </summary>
    public LeveeConsentBuilder Form<TPage>([StringSyntax("Route")] string path, Delegate begin) where TPage : LeveePage<ConsentFormState>
    {
        _mapping.Form(path, begin, typeof(TPage));
        return this;
    }

    void IEndpointConventionBuilder.Add(Action<EndpointBuilder> convention) => _mapping.Add(convention);

    void IEndpointConventionBuilder.Finally(Action<EndpointBuilder> finallyConvention) => _mapping.Finally(finallyConvention);
}
