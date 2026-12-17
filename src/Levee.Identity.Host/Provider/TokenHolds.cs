using System.Security.Claims;
using Microsoft.AspNetCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Validation;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// What a token Levee issued is held to beyond its signature and lifetime, read as it's used: a guest's, that it's still a
/// guest; a registered client's, that its row is live; one of a provider sign-in (<c>sid</c>), that it hasn't ended; a staff
/// token under the platform's grant, that the grant is live; a staff delegate's, its grant and its connection. One
/// answer for every place a token is used (a request, a stream's recheck, introspection, a code's or refresh token's
/// redemption), so no place holds a token to less than another.
/// </summary>
internal sealed partial class TokenHolds(GuestStore guests, RegisteredClientUnit registered, StaffUnit staff, SessionEnds sessions, IServiceProvider services)
{
    /// <summary>Whether anything holds <paramref name="token"/> beyond its signature, so a long-lived response asks again.</summary>
    public static bool Held(ClaimsPrincipal token) =>
        token.GetClaim(LeveeClaims.Caller) == LeveeClaims.Of(Caller.Guest)
        || ThirdParty.Staff(token)
        || token.GetClaim(RegisteredClientUnit.RegisteredProperty) is not null
        || token.GetClaim(StaffUnit.Claim) is not null
        || token.GetClaim(LeveeClaims.SessionId) is not null;

    /// <summary>
    /// Why <paramref name="token"/> no longer holds, or null while it does. A guest's while a move of it is under way doesn't,
    /// so nothing it sends lands between its work moving and its tokens ending; with <paramref name="movingHolds"/> it does here,
    /// for a caller that answers it as not yet, never as gone.
    /// </summary>
    public async Task<string?> RefusedAsync(ClaimsPrincipal token, CancellationToken ct, bool movingHolds = false)
    {
        var subject = token.GetClaim(Claims.Subject);
        if (token.GetClaim(LeveeClaims.Caller) == LeveeClaims.Of(Caller.Guest)
            && (subject is null || await guests.FindAsync(subject, ct) is not { Live: true } guest || guest.Moving && !movingHolds))
        {
            return "The guest this token was issued to isn't a guest any more.";
        }
        if (token.GetClaim(RegisteredClientUnit.RegisteredProperty) is { } client
            && (!Guid.TryParse(client, out var row) || !await registered.LiveAsync(row, ct)))
        {
            return "The client this token was issued to is revoked.";
        }
        if (token.GetClaim(LeveeClaims.SessionId) is { Length: > 0 } session && await sessions.EndedAsync(session, ct))
        {
            return "The sign-in this token was issued under has ended.";
        }
        // A staff delegate's grant is read with its connection, below.
        if (token.GetClaim(StaffUnit.Claim) is not null && !ThirdParty.Staff(token)
            && (subject is null || StaffUnit.HeldBy(token) is not { } grant || !await staff.LiveAsync(grant, subject, ct)))
        {
            return "The staff grant this token was issued under is revoked.";
        }
        // A staff delegate is held to its grant and its connection whatever else it carries: without either it holds nothing.
        if (ThirdParty.Staff(token) && (subject is null || Connection(token) is not { } connection
            || services.GetService<StaffStanding>() is not { } standing
            || !await standing.HoldsAsync(subject, connection, grant: true, Issued(token), ct)))
        {
            return "The connection this token was issued under was revoked, or has ended.";
        }
        return null;
    }
}

internal sealed partial class TokenHolds
{
    // An access token's issue, which the connection's duration counts from; a code or a refresh token lasts to its deadline.
    private static DateTimeOffset? Issued(ClaimsPrincipal token) =>
        token.HasTokenType(TokenTypeIdentifiers.AccessToken) ? token.GetCreationDate() ?? DateTimeOffset.MinValue : null;

    // A staff delegate's connection as any of its tokens names it: an access token's resource is its audience, a code's or a
    // refresh token's the resource it was issued for.
    private static StaffConsent? Connection(ClaimsPrincipal token) =>
        token.GetAuthorizationId() is { } consent && StaffUnit.HeldBy(token) is { } grant && token.GetClaim(LeveeClaims.Client) is { } client
        && (token.GetResources() is [var resource] ? resource : token.GetAudiences() is [var audience] ? audience : null) is { } named
            ? new StaffConsent(consent, grant, named, client)
            : null;
}

/// <summary>
/// Every token the Host is presented, and every one a resource server introspects, held to <see cref="TokenHolds"/>: refused
/// once what it's held to is gone. A request's token is set as the one credential its long-lived response (a stream) asks
/// after again, so nothing it's held to is left out of the recheck.
/// </summary>
internal sealed class HeldTokens(TokenHolds holds, IServiceScopeFactory scopes, TimeProvider time)
    : IOpenIddictValidationHandler<OpenIddictValidationEvents.ProcessAuthenticationContext>,
      IOpenIddictServerHandler<OpenIddictServerEvents.ValidateIntrospectionRequestContext>
{
    public static OpenIddictValidationHandlerDescriptor Validated { get; } = OpenIddictValidationHandlerDescriptor
        .CreateBuilder<OpenIddictValidationEvents.ProcessAuthenticationContext>()
        .UseScopedHandler<HeldTokens>()
        .SetOrder(int.MaxValue - 100_000)
        .SetType(OpenIddictValidationHandlerType.Custom)
        .Build();

    public static OpenIddictServerHandlerDescriptor Introspected { get; } = OpenIddictServerHandlerDescriptor
        .CreateBuilder<OpenIddictServerEvents.ValidateIntrospectionRequestContext>()
        .UseScopedHandler<HeldTokens>()
        .SetOrder(OpenIddictServerHandlers.Introspection.ValidateAuthorizedParty.Descriptor.Order + 500)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public async ValueTask HandleAsync(OpenIddictValidationEvents.ProcessAuthenticationContext context)
    {
        if (context.IsRejected || context.AccessTokenPrincipal is not { } principal)
        {
            return;
        }
        if (await holds.RefusedAsync(principal, context.CancellationToken) is { } why)
        {
            context.Reject(Errors.InvalidToken, why);
            return;
        }
        // The request's principal is these very claims: what the generated mapping binds a staff delegate's record to.
        StaffDelegation.Validate(principal);
        if (TokenHolds.Held(principal) && context.Transaction.GetHttpRequest()?.HttpContext is { } http)
        {
            // A copy as it was validated: whatever the Host changes of the request's claims since is no part of what's rechecked.
            http.Features.Set<IRecheckedCredential>(new Rechecked(scopes, principal.Clone(), principal.GetExpirationDate(), time));
        }
    }

    public async ValueTask HandleAsync(OpenIddictServerEvents.ValidateIntrospectionRequestContext context)
    {
        if (!context.IsRejected && context.GenericTokenPrincipal is { } principal && await holds.RefusedAsync(principal, context.CancellationToken) is { } why)
        {
            context.Reject(Errors.InvalidToken, why);
        }
    }

    /// <summary>Each recheck in a scope of its own: the request's may be gone, or busy, by the time a stream asks.</summary>
    private sealed class Rechecked(IServiceScopeFactory scopes, ClaimsPrincipal token, DateTimeOffset? expires, TimeProvider time) : IRecheckedCredential
    {
        public async Task<bool> HoldsAsync(CancellationToken ct)
        {
            if (expires is { } at && at <= time.GetUtcNow())
            {
                return false;
            }
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<TokenHolds>().RefusedAsync(token, ct) is null;
        }
    }
}

/// <summary>A guest writes while it's still a guest and no move of its work has begun: read as its write holds its turn against the move.</summary>
internal sealed class GuestWrites(GuestStore guests) : IGuestWrites
{
    public async Task<bool> HoldsAsync(string guest, CancellationToken ct) => await guests.FindAsync(guest, ct) is { Live: true, Moving: false };
}
