using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using System.Text.Json;
using Levee.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.AspNetCore;

/// <summary>Maps a user's consent at a vendor in a Host part: the form's page, its begin and the vendor's callback, by one call.</summary>
public static class LeveeConsentEndpointRouteBuilderExtensions
{
    /// <summary>
    /// A user's consent, each step sent as the caller the browser's session makes: that session read by <paramref name="scheme"/>
    /// (a Host whose people sign in on Levee's pages: <c>LeveeIdentitySession.Scheme</c>), made the app's person by
    /// <paramref name="caller"/> (its generated <c>LeveeSignIn.Principal</c>), never a bearer token a browser doesn't send.
    /// <list type="bullet">
    /// <item><c>GET</c> <paramref name="path"/>: the form's page, <typeparamref name="TPage"/>, the app's own component given the
    /// form, its antiforgery token for that session; no one signed in is sent to the session's sign-in.</item>
    /// <item><c>POST</c> <paramref name="path"/>: the begin, its token checked for that session before anything is bound, then
    /// the operation <paramref name="begin"/> returns (from the route's values, its query, its form) sent, and the browser sent to
    /// the vendor, bound to the attempt by a cookie the callback reads; afterwards it comes back to the request's
    /// <c>returnUrl</c>, else the form's page, beneath the Host's mount.</item>
    /// <item><c>GET</c> <paramref name="callback"/>, the redirect URI's literal path: its state checked against this browser's
    /// cookie in constant time before anything is sent, then <paramref name="finish"/>'s operation sent, and the browser sent
    /// back to where it began, a local address alone.</item>
    /// </list>
    /// A refusal a person reads is the page <c>AddLeveeHostPages(o =&gt; o.ConsentRefused&lt;T&gt;())</c> names, else plain text.
    /// Another form beginning the same consent: <see cref="LeveeConsentBuilder.Form{TPage}"/>.
    /// </summary>
    public static LeveeConsentBuilder MapLeveeConsent<TPage>(this IEndpointRouteBuilder endpoints, [StringSyntax("Route")] string path, Delegate begin,
        [StringSyntax("Route")] string callback, Func<OAuthConsentCallback, IOperation<Unit>> finish, string scheme, Func<ClaimsPrincipal, Principal?> caller)
        where TPage : LeveePage<ConsentFormState>
    {
        var consent = Map(endpoints, callback, finish, scheme, caller);
        return consent.Form<TPage>(path, begin);
    }

    /// <summary>As the other overload, its form Levee's plain page: a button that begins it.</summary>
    public static LeveeConsentBuilder MapLeveeConsent(this IEndpointRouteBuilder endpoints, [StringSyntax("Route")] string path, Delegate begin,
        [StringSyntax("Route")] string callback, Func<OAuthConsentCallback, IOperation<Unit>> finish, string scheme, Func<ClaimsPrincipal, Principal?> caller) =>
        Map(endpoints, callback, finish, scheme, caller).Form(path, begin);

    private static LeveeConsentBuilder Map(IEndpointRouteBuilder endpoints, string callback, Func<OAuthConsentCallback, IOperation<Unit>> finish,
        string scheme, Func<ClaimsPrincipal, Principal?> caller)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(callback);
        ArgumentNullException.ThrowIfNull(finish);
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);
        ArgumentNullException.ThrowIfNull(caller);
        return new LeveeConsentBuilder(endpoints, new ConsentMapping(endpoints, callback, finish, new HostSide(scheme, caller)));
    }

    /// <summary>A Host's browser session, read by its scheme alone, and sent as through the dispatcher as an app's own route sends.</summary>
    private sealed class HostSide(string scheme, Func<ClaimsPrincipal, Principal?> caller) : IConsentSide
    {
        public ConsentMappingChecks Checks { get; } = new((path, returned) => HostConsentChecks.BeginNotAConsent.Format(path, returned),
            callback => HostConsentChecks.NoAntiforgery.Format(callback), callback => HostConsentChecks.CallbackNotLiteral.Format(callback),
            callback => HostConsentChecks.CallbackTwice.Format(callback));

        public async Task<ClaimsPrincipal?> SessionAsync(HttpContext http)
        {
            if (!CredentialMappings.Observed(http))
            {
                return (await http.AuthenticateAsync(scheme)) is { Succeeded: true, Principal: { } own } ? own : null;
            }
            // The session as its scheme answered it, once for the request: the form's antiforgery and the begin's dispatch read
            // copies of the same one.
            return await CredentialMappings.SessionAsync(http, scheme) is { Outcome: SelectionOutcome.Proven or SelectionOutcome.App } session ? session.User() : null;
        }

        public Task ChallengeAsync(HttpContext http) => http.ChallengeAsync(scheme);

        public void RequireSession(IEndpointConventionBuilder form) => form.RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = scheme });

        public object[] Metadata { get; } = [new ConsentRouteMetadata(scheme)];

        public Task<Result<OAuthConsentRequest>> BeginAsync(HttpContext http, IOperation<OAuthConsentRequest> begin) => SendAsync<OAuthConsentRequest>(http, begin);

        public Task<Result<Unit>> FinishAsync(HttpContext http, IOperation<Unit> finish) => SendAsync<Unit>(http, finish);

        private async Task<Result<T>> SendAsync<T>(HttpContext http, IOperation operation)
        {
            // The session, as its own scheme answered it, mapped with that answer alone, whatever else the request carries.
            Principal? principal;
            if (!CredentialMappings.Observed(http))
            {
                principal = await http.AuthenticateAsync(scheme) is { Succeeded: true, Principal: { } own } ? caller(own) : null;
            }
            else
            {
                var session = await CredentialMappings.SessionAsync(http, scheme);
                var user = session.User();
                principal = session.Outcome is SelectionOutcome.Proven or SelectionOutcome.App
                    ? await new CredentialMapping(session, user).RunAsync(() => ValueTask.FromResult(caller(user)))
                    : null;
            }
            if (principal is null)
            {
                return Error.Unauthenticated(ConsentRoutes.SignIn);
            }
            var sent = await http.RequestServices.GetRequiredService<Dispatcher>().SendBoundAsync(operation, principal, LeveeEndpointRouteBuilderExtensions.IdempotencyKey(http),
                LeveeEndpointRouteBuilderExtensions.Arrival(http), http.RequestAborted);
            return sent.IsSuccess ? sent.Value.Deserialize<T>(LeveeJson.Answers)! : sent.Error;
        }
    }
}

/// <summary>
/// A consent <see cref="LeveeConsentEndpointRouteBuilderExtensions.MapLeveeConsent{TPage}"/> mapped: a convention added to it
/// holds for each of its endpoints, its forms' included.
/// </summary>
public sealed class LeveeConsentBuilder : IEndpointConventionBuilder
{
    private readonly IEndpointRouteBuilder _endpoints;
    private readonly ConsentMapping _mapping;

    internal LeveeConsentBuilder(IEndpointRouteBuilder endpoints, ConsentMapping mapping) => (_endpoints, _mapping) = (endpoints, mapping);

    /// <summary>
    /// Another form that begins the same consent, finished at the same callback as the same caller: its page,
    /// <typeparamref name="TPage"/>, at <paramref name="path"/>, and its begin, a POST there answered by the operation
    /// <paramref name="begin"/> returns.
    /// </summary>
    public LeveeConsentBuilder Form<TPage>([StringSyntax("Route")] string path, Delegate begin) where TPage : LeveePage<ConsentFormState>
    {
        // An app's own page is a component, rendered as an endpoint's result is.
        if (_endpoints.ServiceProvider.GetService<IServiceProviderIsService>()?.IsService(typeof(IRazorComponentEndpointInvoker)) != true)
        {
            throw new InvalidOperationException(HostConsentChecks.NoComponents.Format(path, typeof(TPage).Name));
        }
        _mapping.Form(path, begin, typeof(TPage));
        return this;
    }

    /// <summary>As the other overload, its form Levee's plain page: a button that begins it.</summary>
    public LeveeConsentBuilder Form([StringSyntax("Route")] string path, Delegate begin)
    {
        _mapping.Form(path, begin, page: null);
        return this;
    }

    void IEndpointConventionBuilder.Add(Action<EndpointBuilder> convention) => _mapping.Add(convention);

    void IEndpointConventionBuilder.Finally(Action<EndpointBuilder> finallyConvention) => _mapping.Finally(finallyConvention);
}

/// <summary>What a Host part's consent refuses as it's mapped or built.</summary>
internal static class HostConsentChecks
{
    private const string Area = "Consents";

    public static readonly StartupCheck BeginNotAConsent = new(Area,
        "The consent's begin at {0} returns {1}, and a begin answers the operation that begins the consent, which Levee sends as the browser's session. "
        + "Fix: return the connect operation from what the route binds, your page's type in place of YourFormPage: app.MapLeveeConsent<YourFormPage>(\"{0}\", (string <yourKey>) => new <YourConnect>(<yourKey>), "
        + "\"<your-callback>\", callback => new <YourFinish>(callback), LeveeIdentitySession.Scheme, LeveeSignIn.Principal), its operation answering OAuthConsentRequest.");

    public static readonly StartupCheck NoAntiforgery = new(Area,
        "A consent's callback is mapped at {0}, and its begin is a form's POST checked by antiforgery, which isn't registered here. "
        + "Fix: register it where the Host composes, services.AddAntiforgery(), or name its pages, your page's type in place of YourConsentRefusedPage: services.AddLeveeHostPages(o => o.ConsentRefused<YourConsentRefusedPage>()), which composes it.");

    public static readonly StartupCheck NoComponents = new(Area,
        "The consent's form at {0} is the app's page, {1}, a component, and this Host renders no Razor components. "
        + "Fix: name its pages where the Host composes, your page's type in place of YourConsentRefusedPage: services.AddLeveeHostPages(o => o.ConsentRefused<YourConsentRefusedPage>()), which composes them.");

    public static readonly StartupCheck CallbackNotLiteral = new(Area,
        "A consent's callback is mapped at {0}, which isn't a literal path, and the begin holds the vendor's redirect URI to the very path its callback answers. "
        + "Fix: one literal path for each provider's callback, under a literal prefix, the path its redirect URI names, your page's type in place of YourFormPage: app.MapLeveeConsent<YourFormPage>(\"<your-form-path>\", "
        + "(string <yourKey>) => new <YourConnect>(<yourKey>), \"/<your-provider>/callback\", callback => new <YourFinish>(callback), LeveeIdentitySession.Scheme, LeveeSignIn.Principal).");

    public static readonly StartupCheck CallbackTwice = new(Area,
        "Two consents map their callback at {0}, so the vendor's return would reach one of them, or neither. "
        + "Fix: one MapLeveeConsent for each callback, every other form that begins it added to it, your page's type in place of YourFormPage and the other's in place of YourOtherFormPage: app.MapLeveeConsent<YourFormPage>(\"<your-form-path>\", (string <yourKey>) => new <YourConnect>(<yourKey>), \"{0}\", callback => new <YourFinish>(callback), LeveeIdentitySession.Scheme, LeveeSignIn.Principal)"
        + ".Form<YourOtherFormPage>(\"<your-other-form-path>\", (string <yourKey>) => new <YourConnect>(<yourKey>)).");
}
