using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.AspNetCore;

/// <summary>
/// A user's consent at a vendor, the browser's side, in a Host with no web: begun by a form's POST and finished at the callback
/// <see cref="LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent(IEndpointRouteBuilder, string, Func{OAuthConsentCallback, IOperation{Unit}}, Func{HttpContext, ValueTask{Principal?}})"/>
/// maps, each sent as the caller the Host makes from the browser's own session, never a bearer token a browser doesn't send.
/// </summary>
public static class LeveeConsent
{
    /// <summary>
    /// The answer to a form's POST that begins a consent: its antiforgery token checked, <paramref name="begin"/> sent as
    /// <paramref name="caller"/> makes the browser's session, and the browser sent to the vendor, bound to the attempt by a cookie
    /// the callback reads; afterwards it comes back to <paramref name="returnUrl"/>, a path beneath the Host's mount as the browser reads it, else the mount's root.
    /// </summary>
    public static IResult Begin(IOperation<OAuthConsentRequest> begin, string? returnUrl, Func<HttpContext, ValueTask<Principal?>> caller)
    {
        ArgumentNullException.ThrowIfNull(begin);
        ArgumentNullException.ThrowIfNull(caller);
        return new Begun(begin, returnUrl, caller);
    }

    /// <summary>As the other overload, for a host whose authentication needs no I/O.</summary>
    public static IResult Begin(IOperation<OAuthConsentRequest> begin, string? returnUrl, Func<HttpContext, Principal?> caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return Begin(begin, returnUrl, http => ValueTask.FromResult(caller(http)));
    }

    /// <summary>
    /// As the other overloads, the browser's session read by <paramref name="scheme"/> (a Host whose people sign in on Levee's
    /// pages: <c>LeveeIdentitySession.Scheme</c>) and made the caller by <paramref name="caller"/> (its generated
    /// <c>LeveeSignIn.Principal</c>): the form's antiforgery token is checked for that session, never the default scheme's user,
    /// and no one signed in there is answered 401 with nothing begun.
    /// </summary>
    public static IResult Begin(IOperation<OAuthConsentRequest> begin, string? returnUrl, string scheme, Func<ClaimsPrincipal, Principal?> caller)
    {
        ArgumentNullException.ThrowIfNull(begin);
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);
        ArgumentNullException.ThrowIfNull(caller);
        return new BegunInSession(begin, returnUrl, scheme, caller);
    }

    /// <summary>The caller <paramref name="scheme"/>'s session makes, null where no one is signed in there.</summary>
    internal static Func<HttpContext, ValueTask<Principal?>> Session(string scheme, Func<ClaimsPrincipal, Principal?> caller) =>
        async http => (await http.AuthenticateAsync(scheme)).Principal is { } session ? caller(session) : null;

    /// <summary>The operation sent as the Host's caller, through the dispatcher as an app's own route sends it; no caller is unauthenticated.</summary>
    internal static async Task<Result<T>> SendAsync<T>(HttpContext http, IOperation operation, Func<HttpContext, ValueTask<Principal?>> caller)
    {
        if (await caller(http) is not { } principal)
        {
            return Error.Unauthenticated(ConsentRoutes.SignIn);
        }
        var sent = await http.RequestServices.GetRequiredService<Dispatcher>().SendBoundAsync(operation, principal, LeveeEndpointRouteBuilderExtensions.IdempotencyKey(http),
            LeveeEndpointRouteBuilderExtensions.Arrival(http), http.RequestAborted);
        return sent.IsSuccess ? sent.Value.Deserialize<T>(LeveeJson.Answers)! : sent.Error;
    }

    private sealed class Begun(IOperation<OAuthConsentRequest> begin, string? returnUrl, Func<HttpContext, ValueTask<Principal?>> caller) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var answer = await ConsentRoutes.BeginAsync(httpContext, returnUrl, () => SendAsync<OAuthConsentRequest>(httpContext, begin, caller));
            await answer.ExecuteAsync(httpContext);
        }
    }

    private sealed class BegunInSession(IOperation<OAuthConsentRequest> begin, string? returnUrl, string scheme, Func<ClaimsPrincipal, Principal?> caller) : IResult
    {
        // BeginAsync has made the request's user the session's before it checks the token, and sends only once it holds.
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var answer = await ConsentRoutes.BeginAsync(httpContext, returnUrl,
                () => SendAsync<OAuthConsentRequest>(httpContext, begin, http => ValueTask.FromResult(caller(http.User))), scheme);
            await answer.ExecuteAsync(httpContext);
        }
    }
}

/// <summary>Maps a consent's callback in a Host part.</summary>
public static class LeveeConsentEndpointRouteBuilderExtensions
{
    /// <summary>
    /// The vendor's return to <paramref name="callback"/>, the redirect URI's path: its state checked against this browser's
    /// cookie in constant time before anything is sent, then <paramref name="finish"/>'s operation sent as <paramref name="caller"/>
    /// makes the browser's session, and the browser sent back to where it began, a local address alone. One per provider.
    /// </summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The overloads differ by the caller's delegate.")]
    public static IEndpointConventionBuilder MapLeveeConsent(this IEndpointRouteBuilder endpoints, [StringSyntax("Route")] string callback,
        Func<OAuthConsentCallback, IOperation<Unit>> finish, Func<HttpContext, ValueTask<Principal?>> caller)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(callback);
        ArgumentNullException.ThrowIfNull(finish);
        ArgumentNullException.ThrowIfNull(caller);
        // Its begin is a form's POST, checked by antiforgery: a Host without it would refuse every begin, so it doesn't map.
        if (endpoints.ServiceProvider.GetService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>() is null)
        {
            throw new InvalidOperationException($"A consent's callback is mapped at {callback}, and its begin is a form's POST checked by antiforgery, which isn't registered here. "
                + "Fix: register it where the Host composes, services.AddAntiforgery(), and render its token in the form that begins.");
        }
        return endpoints.MapGet(callback, (HttpContext http, CancellationToken ct) =>
            ConsentRoutes.CallbackAsync(http, received => LeveeConsent.SendAsync<Unit>(http, finish(received), caller)));
    }

    /// <summary>
    /// As the other overloads, the finish sent as <paramref name="caller"/> makes the browser's session <paramref name="scheme"/>
    /// reads (<c>LeveeIdentitySession.Scheme</c>, and the app's generated <c>LeveeSignIn.Principal</c>), after the callback's checks.
    /// </summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The overloads differ by how the caller is read.")]
    public static IEndpointConventionBuilder MapLeveeConsent(this IEndpointRouteBuilder endpoints, [StringSyntax("Route")] string callback,
        Func<OAuthConsentCallback, IOperation<Unit>> finish, string scheme, Func<ClaimsPrincipal, Principal?> caller)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);
        ArgumentNullException.ThrowIfNull(caller);
        return endpoints.MapLeveeConsent(callback, finish, LeveeConsent.Session(scheme, caller));
    }

    /// <summary>As the other overload, for a host whose authentication needs no I/O.</summary>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The overloads differ by the caller's delegate.")]
    public static IEndpointConventionBuilder MapLeveeConsent(this IEndpointRouteBuilder endpoints, [StringSyntax("Route")] string callback,
        Func<OAuthConsentCallback, IOperation<Unit>> finish, Func<HttpContext, Principal?> caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return endpoints.MapLeveeConsent(callback, finish, http => ValueTask.FromResult(caller(http)));
    }
}
