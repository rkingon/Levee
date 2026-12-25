using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using OpenIddict.Abstractions;

namespace Levee.Identity;

/// <summary>What the app's route answered for an address (<see cref="AddressRoutes.AskAsync"/>).</summary>
internal abstract record AddressRoute
{
    /// <summary>No external login: the address signs in by its code, as any other.</summary>
    public sealed record None : AddressRoute;

    /// <summary>The scheme the address signs in by, offered now.</summary>
    public sealed record To(OfferedScheme Scheme) : AddressRoute;

    /// <summary>Not known: the read failed, or named a scheme that isn't offered. No code goes, and it's no way in.</summary>
    public sealed record Unavailable : AddressRoute;

    public static AddressRoute Open { get; } = new None();

    public static AddressRoute Unknown { get; } = new Unavailable();
}

/// <summary>
/// The app's route (<see cref="SignInMethods.RoutesAddresses{TRoute}"/>), asked wherever a code would be issued or redeemed
/// and where a way in is counted: only an answer of none lets a code be, so a page of the app's posting to the Code page, or
/// a code sent before the route, signs no one in by an address its provider holds.
/// </summary>
internal sealed partial class AddressRoutes(SignInMethods methods, Dispatcher dispatcher, ExternalSchemes schemes, ILogger<AddressRoutes> log)
{
    public async Task<AddressRoute> AskAsync(CodeChannel channel, string? address, CancellationToken ct)
    {
        if (methods.Router is not { } router)
        {
            return AddressRoute.Open;
        }
        // Asked in the one form sign-in keeps, wherever the address came from: a route keyed by one spelling holds for every other.
        if (Addresses.Normalize(channel, address) is not { } normalized)
        {
            return AddressRoute.Unknown;
        }
        try
        {
            return await RouteAsync(router, normalized, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogUnread(log, e, router.Operation.Name);
            return AddressRoute.Unknown;
        }
    }

    private async Task<AddressRoute> RouteAsync(SignInMethods.AddressRouter router, string address, CancellationToken ct)
    {
        var read = router.Make(address);
        if (read.GetType() != router.Operation)
        {
            LogUnrouted(log, router.Operation.Name, $"is made as {read.GetType().Name}");
            return AddressRoute.Unknown;
        }
        var answered = await dispatcher.SendAsync(read, SignInCaller.Principal, ct);
        if (!answered.IsSuccess)
        {
            LogUnrouted(log, router.Operation.Name, $"answered {answered.Error.Code}: {answered.Error.Message}");
            return AddressRoute.Unknown;
        }
        if (answered.Value is not { } name)
        {
            return AddressRoute.Open;
        }
        if (await schemes.FindAsync(name, ct) is not { } scheme)
        {
            LogUnoffered(log, router.Operation.Name, name);
            return AddressRoute.Unknown;
        }
        return new AddressRoute.To(scheme);
    }

    /// <summary>
    /// Off to <paramref name="scheme"/>'s provider from a form's post, back to the ExternalLogin page's callback, the challenge
    /// named in both its properties and its way back: the browser's one external cookie may hold another tab's answer by then,
    /// for the same return or another.
    /// </summary>
    /// <remarks>
    /// The provider is told who's expected (<c>login_hint</c>, which Google's, Microsoft's and OpenID Connect's handlers send):
    /// <paramref name="hint"/>, an email the person typed, or else the one the authorization request it returns to hints.
    /// It only preselects an account at the provider; whoever signs in there is who comes back. <paramref name="another"/>
    /// asks the provider to offer every account it holds (<c>prompt=select_account</c>), for a person who came back as the wrong one.
    /// </remarks>
    public static ChallengeResult Challenge(SignInManager<IdentityUser> signIn, IUrlHelper url, OfferedScheme scheme, string? returnUrl, string? hint = null,
        bool another = false)
    {
        var http = url.ActionContext.HttpContext;
        var challenge = Guid.NewGuid().ToString("N");
        var back = Addresses.Local(http, returnUrl);
        var properties = signIn.ConfigureExternalAuthenticationProperties(scheme.Name,
            url.Page("/Account/ExternalLogin", "Callback", new { area = "Identity", returnUrl = back, challenge }));
        properties.Items[ChallengeItem] = challenge;
        if (back is not null)
        {
            properties.Items[ReturnItem] = back;
        }
        if ((hint ?? (Hinted(http, back) is (CodeChannel.Email, var hinted) ? hinted : null)) is { } email)
        {
            properties.Parameters[OpenIddictConstants.Parameters.LoginHint] = email;
        }
        if (another)
        {
            properties.Parameters[OpenIddictConstants.Parameters.Prompt] = "select_account";
        }
        return new ChallengeResult(scheme.Name, properties);
    }

    /// <summary>
    /// The one address the authorization request <paramref name="returnUrl"/> leads back to hints (<c>login_hint</c>): null for
    /// another return, a second hint, or one of neither form.
    /// </summary>
    public static (CodeChannel Channel, string Address)? Hinted(HttpContext http, string? returnUrl)
    {
        var query = returnUrl?.IndexOf('?', StringComparison.Ordinal) ?? -1;
        if (query < 0 || !SignInPages.Is(returnUrl![..query], http.Request.PathBase.Add(IdentityEndpoints.Paths(http).Authorize)))
        {
            return null;
        }
        return QueryHelpers.ParseQuery(returnUrl[query..]).TryGetValue(OpenIddictConstants.Parameters.LoginHint, out var hints) && hints.Count == 1
            ? Addresses.Classify(hints[0]) : null;
    }

    /// <summary>
    /// An OpenID Connect handler's authorization request told the challenge's <c>login_hint</c>, which Google's and Microsoft's
    /// handlers send of themselves and OpenID Connect's doesn't: before the app's own event, so the app may still change it.
    /// </summary>
    internal sealed class OpenIdConnectHint : IPostConfigureOptions<OpenIdConnectOptions>
    {
        public void PostConfigure(string? name, OpenIdConnectOptions options)
        {
            var app = options.Events.OnRedirectToIdentityProvider;
            options.Events.OnRedirectToIdentityProvider = context =>
            {
                if (string.IsNullOrEmpty(context.ProtocolMessage.LoginHint)
                    && context.Properties.GetParameter<string>(OpenIdConnectParameterNames.LoginHint) is { Length: > 0 } hint)
                {
                    context.ProtocolMessage.LoginHint = hint;
                }
                return app(context);
            };
        }
    }

    /// <summary>The external sign-in's own challenge, which its callback signs in for alone.</summary>
    public const string ChallengeItem = "levee.challenge";

    /// <summary>Where the challenge was sent from to go on to, kept protected with it: the callback goes on there, whatever its address says.</summary>
    public const string ReturnItem = "levee.return";

    [LoggerMessage(LogLevel.Error, "An address's sign-in route wasn't read, so no code was issued or honored for it, and it counted as no way in: {Operation} {Why}. "
        + "Fix: answer the scheme's name, or null for none, from the declared read, o.SignIn.RoutesAddresses(address => new <YourRouteAddress>(address)), granted to the system principal \"levee.identity\".")]
    private static partial void LogUnrouted(ILogger logger, string operation, string why);

    [LoggerMessage(LogLevel.Error, "An address's sign-in route wasn't read, so no code was issued or honored for it, and it counted as no way in: {Operation}, or resolving the scheme it answered, threw. "
        + "Fix: answer the scheme's name, or null for none, from the declared read, o.SignIn.RoutesAddresses(address => new <YourRouteAddress>(address)), and let it answer an error rather than throw.")]
    private static partial void LogUnread(ILogger logger, Exception e, string operation);

    [LoggerMessage(LogLevel.Error, "{Operation} routed an address to the external login {Scheme}, which isn't offered now, so no code was issued or honored for the address and the person wasn't sent on. "
        + "Fix: restore the provider, a scheme added at start or one o.SignIn.ExternalLogins(...) resolves, keeping the route while it's away; answer null only once the address signs in by its code again.")]
    private static partial void LogUnoffered(ILogger logger, string operation, string scheme);
}
