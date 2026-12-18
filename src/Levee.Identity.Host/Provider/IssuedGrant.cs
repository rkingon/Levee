using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;

namespace Levee.Identity;

/// <summary>
/// The code, refresh or device token a token request redeems, or the user code a device's sign-in answers, as the server
/// validated it, copied before the request reaches the app's endpoint or page. They issue from this alone: authenticating the
/// server's scheme runs the app's claims transformation, which may add a word the person never selected or a claim the token
/// never carried.
/// </summary>
internal sealed class IssuedGrant : IOpenIddictServerHandler<OpenIddictServerEvents.HandleTokenRequestContext>,
    IOpenIddictServerHandler<OpenIddictServerEvents.HandleEndUserVerificationRequestContext>
{
    private const string Property = "levee.issued_grant";

    public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor
        .CreateBuilder<OpenIddictServerEvents.HandleTokenRequestContext>()
        .UseSingletonHandler<IssuedGrant>()
        .SetOrder(OpenIddictServerHandlers.Exchange.AttachPrincipal.Descriptor.Order + 1_000)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public static OpenIddictServerHandlerDescriptor Verification { get; } = OpenIddictServerHandlerDescriptor
        .CreateBuilder<OpenIddictServerEvents.HandleEndUserVerificationRequestContext>()
        .UseSingletonHandler<IssuedGrant>()
        .SetOrder(OpenIddictServerHandlers.Device.AttachUserCodePrincipal.Descriptor.Order + 1_000)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public ValueTask HandleAsync(OpenIddictServerEvents.HandleEndUserVerificationRequestContext context)
    {
        if (!context.IsRejected && context.UserCodePrincipal is { } validated)
        {
            context.Transaction.Properties[Property] = new Taken(Copy(validated));
        }
        return default;
    }

    public ValueTask HandleAsync(OpenIddictServerEvents.HandleTokenRequestContext context)
    {
        if (!context.IsRejected && (context.AuthorizationCodePrincipal ?? context.RefreshTokenPrincipal ?? context.DeviceCodePrincipal) is { } validated)
        {
            context.Transaction.Properties[Property] = new Taken(Copy(validated));
        }
        return default;
    }

    /// <summary>A copy of the token or user code <paramref name="http"/>'s request carries, as validated; null where it carries none.</summary>
    public static ClaimsPrincipal? Of(HttpContext http) =>
        http.Features.Get<OpenIddictServerAspNetCoreFeature>()?.Transaction?.Properties.TryGetValue(Property, out var taken) == true && taken is Taken { Principal: var principal }
            ? Copy(principal)
            : null;

    // Each identity and claim its own: ClaimsPrincipal's own copy shares its identities.
    private static ClaimsPrincipal Copy(ClaimsPrincipal principal) => new(principal.Identities.Select(identity => identity.Clone()));

    private sealed record Taken(ClaimsPrincipal Principal);
}
