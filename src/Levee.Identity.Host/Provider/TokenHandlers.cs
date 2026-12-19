using System.Threading.RateLimiting;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// Revoking a refresh token ends the provider's sign-in it came from (<c>sid</c>) for every client it reached, before the
/// token itself is revoked: a revocation that stops between them is asked again with a token still live, never answered
/// as done with the sign-in going on.
/// </summary>
internal sealed class EndSignInWithRefreshToken(Accounts accounts) : IOpenIddictServerHandler<OpenIddictServerEvents.HandleRevocationRequestContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor
        .CreateBuilder<OpenIddictServerEvents.HandleRevocationRequestContext>()
        .UseScopedHandler<EndSignInWithRefreshToken>()
        .SetOrder(OpenIddictServerHandlers.Revocation.RevokeToken.Descriptor.Order - 1)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public async ValueTask HandleAsync(OpenIddictServerEvents.HandleRevocationRequestContext context)
    {
        if (!context.IsRejected && context.GenericTokenPrincipal is { } principal && principal.HasTokenType(TokenTypeIdentifiers.RefreshToken)
            && principal.GetClaim(LeveeClaims.SessionId) is { Length: > 0 } session && principal.GetClaim(Claims.Subject) is { Length: > 0 } subject)
        {
            await accounts.EndSessionAsync(subject, session, context.CancellationToken);
        }
    }
}

/// <summary>
/// Revoking a staff connection's refresh token ends the connection's row first, before the token is revoked: a row left live by
/// a revocation that failed after it is ended by the client's retry, which a revoked token would no longer reach.
/// </summary>
internal sealed class EndStaffConnectionWithRefreshToken(IOpenIddictAuthorizationManager authorizations, StaffConnectionEnds ends)
    : IOpenIddictServerHandler<OpenIddictServerEvents.HandleRevocationRequestContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor
        .CreateBuilder<OpenIddictServerEvents.HandleRevocationRequestContext>()
        .UseScopedHandler<EndStaffConnectionWithRefreshToken>()
        .SetOrder(OpenIddictServerHandlers.Revocation.RevokeToken.Descriptor.Order - 500)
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
        await ends.EndAsync(authorization, wait: null, context.CancellationToken);
    }
}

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
/// A guest grant past its hour's count is told so as HTTP says it: 429, as a quota is. Its refusal alone: an unanswered
/// decision, also <c>temporarily_unavailable</c>, isn't the visitor's rate, and a web tells the two apart by the status.
/// </summary>
internal sealed class GuestsTooMany : IOpenIddictServerHandler<OpenIddictServerEvents.ApplyTokenResponseContext>
{
    /// <summary>The refusal's item marking it the count's.</summary>
    public const string Item = "levee.guests_too_many";

    public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor
        .CreateBuilder<OpenIddictServerEvents.ApplyTokenResponseContext>()
        .UseSingletonHandler<GuestsTooMany>()
        .SetOrder(OpenIddictServerAspNetCoreHandlers.AttachHttpResponseCode<OpenIddictServerEvents.ApplyTokenResponseContext>.Descriptor.Order + 500)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public ValueTask HandleAsync(OpenIddictServerEvents.ApplyTokenResponseContext context)
    {
        if (context.Error is Errors.TemporarilyUnavailable && context.Request?.GrantType == IdentityEndpoints.GuestGrant
            && context.Transaction.GetProperty<AuthenticationProperties>(typeof(AuthenticationProperties).FullName!)?.Items.ContainsKey(Item) == true
            && context.Transaction.GetHttpRequest()?.HttpContext.Response is { } response)
        {
            response.StatusCode = StatusCodes.Status429TooManyRequests;
            response.Headers.RetryAfter = "60";
        }
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// An end-session request's <c>id_token_hint</c>, once its signature and issuer hold, kept before OpenIddict checks its stored
/// entry: a web revokes its session's refresh token before it ends the provider's session, which revokes the identity token's
/// entry too, and the hint still names who's signing out and for which client (OpenID Connect's RP-initiated logout lets an
/// expired one). The end-session endpoint signs out at once only when it names who's signed in here, for the client the
/// request returns to.
/// </summary>
internal sealed class EndSessionHint : IOpenIddictServerHandler<OpenIddictServerEvents.ValidateTokenContext>
{
    private static readonly object Named = new();

    public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor
        .CreateBuilder<OpenIddictServerEvents.ValidateTokenContext>()
        .UseSingletonHandler<EndSessionHint>()
        .SetOrder(OpenIddictServerHandlers.Protection.ValidateTokenEntry.Descriptor.Order - 1)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public ValueTask HandleAsync(OpenIddictServerEvents.ValidateTokenContext context)
    {
        if (!context.IsRejected && context.EndpointType == OpenIddictServerEndpointType.EndSession
            && context.Principal is { } principal && principal.HasTokenType(TokenTypeIdentifiers.IdentityToken)
            && principal.GetClaim(Claims.Subject) is { Length: > 0 } subject
            && context.Transaction.GetHttpRequest()?.HttpContext is { } http)
        {
            http.Items[Named] = new Hint(subject, principal.GetClaim(LeveeClaims.SessionId), [.. principal.GetAudiences()]);
        }
        return ValueTask.CompletedTask;
    }

    private static Hint? Of(HttpContext http) => http.Items.TryGetValue(Named, out var hint) ? hint as Hint : null;

    /// <summary>
    /// The hint's subject and session, when the request is bound to a client the hint was issued to: its <c>client_id</c>, else
    /// the client whose signed-out address it returns to.
    /// </summary>
    public static async Task<(string Subject, string? Session)?> BoundAsync(HttpContext http, IOpenIddictApplicationManager applications)
    {
        if (Of(http) is not { } hint || http.GetOpenIddictServerRequest() is not { } request)
        {
            return null;
        }
        if (request.ClientId is { Length: > 0 } client)
        {
            return hint.Audiences.Contains(client, StringComparer.Ordinal) ? (hint.Subject, hint.Session) : null;
        }
        if (request.PostLogoutRedirectUri is not { Length: > 0 } back)
        {
            return null;
        }
        await foreach (var application in applications.FindByPostLogoutRedirectUriAsync(back, http.RequestAborted))
        {
            if (await applications.GetClientIdAsync(application, http.RequestAborted) is { } id && hint.Audiences.Contains(id, StringComparer.Ordinal))
            {
                return (hint.Subject, hint.Session);
            }
        }
        return null;
    }

    private sealed record Hint(string Subject, string? Session, IReadOnlyList<string> Audiences);
}

/// <summary>
/// A device's code is guessed at a few tries a minute per person (per address, signed in or not), counted before OpenIddict
/// looks the code up: past it the code is set aside unread, and the page says to wait.
/// </summary>
internal sealed class DeviceCodeTries : IOpenIddictServerHandler<OpenIddictServerEvents.ValidateEndUserVerificationRequestContext>
{
    private static readonly object Spent = new();

    private static readonly PartitionedRateLimiter<string> Tries =
        PartitionedRateLimiter.Create<string, string>(who =>
            RateLimitPartition.GetTokenBucketLimiter(who, _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = 10, TokensPerPeriod = 5, ReplenishmentPeriod = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true,
            }));

    public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor
        .CreateBuilder<OpenIddictServerEvents.ValidateEndUserVerificationRequestContext>()
        .UseSingletonHandler<DeviceCodeTries>()
        .SetOrder(OpenIddictServerHandlers.Device.ValidateVerificationAuthentication.Descriptor.Order - 1_000)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public async ValueTask HandleAsync(OpenIddictServerEvents.ValidateEndUserVerificationRequestContext context)
    {
        if (string.IsNullOrEmpty(context.Request.UserCode) || context.Transaction.GetHttpRequest()?.HttpContext is not { } http)
        {
            return;
        }
        var signedIn = await PresentedCookie.ReadAsync(http);
        var userId = http.RequestServices.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.UserIdClaimType;
        var who = signedIn?.Principal.FindFirst(userId)?.Value is { } person
            ? "person:" + person : "address:" + IdentityEndpoints.Visitor(http);
        using var lease = Tries.AttemptAcquire(who);
        if (!lease.IsAcquired)
        {
            context.Request.UserCode = null;
            http.Items[Spent] = true;
        }
    }

    /// <summary>Whether this request's tries were spent, so its code wasn't read.</summary>
    public static bool TooMany(HttpContext http) => http.Items.ContainsKey(Spent);
}

/// <summary>
/// An end-session request's <c>id_token_hint</c> as OpenIddict's server validated and accepted it (its signature, its entry,
/// the client it was issued to), kept in the request's own transaction before anything of the Host's reads it: who the end
/// session names, never the server principal as the Host's transformation made it.
/// </summary>
internal sealed class AcceptedHint : IOpenIddictServerHandler<OpenIddictServerEvents.HandleEndSessionRequestContext>
{
    private const string Property = ".levee_accepted_hint";

    public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor
        .CreateBuilder<OpenIddictServerEvents.HandleEndSessionRequestContext>()
        .UseSingletonHandler<AcceptedHint>()
        .SetOrder(OpenIddictServerHandlers.Session.AttachPrincipal.Descriptor.Order + 1_000)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public ValueTask HandleAsync(OpenIddictServerEvents.HandleEndSessionRequestContext context)
    {
        if (!context.IsRejected && context.IdentityTokenHintPrincipal is { } hint && hint.GetClaim(Claims.Subject) is { Length: > 0 } subject)
        {
            context.Transaction.Properties[Property] = new Named(subject, hint.GetClaim(LeveeClaims.SessionId));
        }
        return default;
    }

    /// <summary>The accepted hint's subject and sign-in; null where the request's hint wasn't accepted, or it named none.</summary>
    public static (string Subject, string? Session)? Of(HttpContext http) =>
        http.Features.Get<OpenIddictServerAspNetCoreFeature>()?.Transaction?.Properties.TryGetValue(Property, out var named) == true && named is Named(var subject, var session)
            ? (subject, session)
            : null;

    private sealed record Named(string Subject, string? Session);
}
