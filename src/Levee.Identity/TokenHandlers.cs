using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Validation;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// Revoking a refresh token ends its session: its authorization and every token under it, a successor a refresh issued at
/// the same moment included, so a web's sign-out is one revocation.
/// </summary>
internal sealed class RevokeSessionWithRefreshToken(IOpenIddictAuthorizationManager authorizations, IOpenIddictTokenManager tokens)
    : IOpenIddictServerHandler<OpenIddictServerEvents.HandleRevocationRequestContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor
        .CreateBuilder<OpenIddictServerEvents.HandleRevocationRequestContext>()
        .UseScopedHandler<RevokeSessionWithRefreshToken>()
        .SetOrder(OpenIddictServerHandlers.Revocation.RevokeToken.Descriptor.Order + 1_000)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public async ValueTask HandleAsync(OpenIddictServerEvents.HandleRevocationRequestContext context)
    {
        if (context.IsRejected
            || context.GenericTokenPrincipal is not { } principal
            || !principal.HasTokenType(TokenTypeIdentifiers.RefreshToken)
            || principal.GetAuthorizationId() is not { } id
            || await authorizations.FindByIdAsync(id, context.CancellationToken) is not { } authorization)
        {
            return;
        }
        await authorizations.TryRevokeAsync(authorization, context.CancellationToken);
        await tokens.RevokeByAuthorizationIdAsync(id, context.CancellationToken);
    }
}

/// <summary>
/// A guest's token is honored while it's still a guest: once it's promoted (its subject a person's now) or merged and gone,
/// any token still claiming it's a guest is refused, one minted as it went included.
/// </summary>
internal sealed class GuestTokens(GuestStore guests) : IOpenIddictValidationHandler<OpenIddictValidationEvents.ProcessAuthenticationContext>
{
    public static OpenIddictValidationHandlerDescriptor Descriptor { get; } = OpenIddictValidationHandlerDescriptor
        .CreateBuilder<OpenIddictValidationEvents.ProcessAuthenticationContext>()
        .UseScopedHandler<GuestTokens>()
        .SetOrder(int.MaxValue - 100_000)
        .SetType(OpenIddictValidationHandlerType.Custom)
        .Build();

    public async ValueTask HandleAsync(OpenIddictValidationEvents.ProcessAuthenticationContext context)
    {
        if (context.IsRejected || context.AccessTokenPrincipal is not { } principal || principal.GetClaim(LeveeClaims.Caller) != LeveeClaims.Of(Caller.Guest))
        {
            return;
        }
        if (principal.GetClaim(Claims.Subject) is not { } subject || await guests.FindAsync(subject, context.CancellationToken) is not { Live: true, Member: null })
        {
            context.Reject(Errors.InvalidToken, "The guest this token was issued to isn't a guest any more.");
        }
    }
}
