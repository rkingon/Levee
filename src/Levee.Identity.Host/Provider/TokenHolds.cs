using System.Security.Claims;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Validation;
using OpenIddict.Validation.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// What a token Levee issued is held to beyond its signature and lifetime, read once of its claims as they're validated and
/// never of them again: whatever the Host changes of a request's claims since changes nothing of what its token is held to.
/// </summary>
internal sealed record HeldToken(string? Subject, bool Guest, string? Registered, string? Session, bool Staff, Guid? Grant, bool Delegate,
    StaffConsent? Connection, DateTimeOffset? Issued, DateTimeOffset? Expires)
{
    /// <summary>
    /// The generation of a registered client's access its token was issued at: 0 where it names none, as one issued before any was;
    /// null where it names one that isn't a generation, which holds to nothing.
    /// </summary>
    public int? Generation { get; init; } = 0;

    /// <summary>Whether it's an account's (a person's, staff's, a guest's, a delegate's): every token but a client's own.</summary>
    public bool Account { get; init; }

    /// <summary>The partition its scope is in, where it's bound to one (a scope's client, a member's delegate, a guest).</summary>
    public string? Partition { get; init; }

    public static HeldToken Of(ClaimsPrincipal token) => new(
        token.GetClaim(Claims.Subject),
        token.GetClaim(LeveeClaims.Caller) == LeveeClaims.Of(Caller.Guest),
        token.GetClaim(RegisteredClientUnit.RegisteredProperty),
        token.GetClaim(LeveeClaims.SessionId) is { Length: > 0 } session ? session : null,
        token.GetClaim(StaffUnit.Claim) is not null,
        StaffUnit.HeldBy(token),
        ThirdParty.Staff(token),
        Connected(token),
        // An access token's issue, which the connection's duration counts from; a code or a refresh token lasts to its deadline.
        token.HasTokenType(TokenTypeIdentifiers.AccessToken) ? token.GetCreationDate() ?? DateTimeOffset.MinValue : null,
        token.GetExpirationDate())
    {
        Generation = token.GetClaim(ClientText.GenerationClaim) is not { } generation ? 0
            : int.TryParse(generation, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var at) ? at : null,
        Account = token.GetClaim(Claims.Subject) is { Length: > 0 }
            && LeveeClaims.Parse(token.GetClaim(LeveeClaims.Caller)) is not (Caller.Client or Caller.Platform or Caller.ParentClient),
        Partition = token.GetClaim(LeveeClaims.Scope) is { Length: > 0 } scope ? new WorkScope(scope, ReadOnly: true).Partition : null,
    };

    /// <summary>Whether anything holds it beyond its signature, so a long-lived response asks again.</summary>
    public bool Held => Guest || Delegate || Registered is not null || Staff || Session is not null || Account || Partition is not null;

    // A staff delegate's connection as any of its tokens names it: an access token's resource is its audience, a code's or a
    // refresh token's the resource it was issued for.
    private static StaffConsent? Connected(ClaimsPrincipal token) =>
        token.GetAuthorizationId() is { } consent && StaffUnit.HeldBy(token) is { } grant && token.GetClaim(LeveeClaims.Client) is { } client
        && (token.GetResources() is [var resource] ? resource : token.GetAudiences() is [var audience] ? audience : null) is { } named
            ? new StaffConsent(consent, grant, named, client)
            : null;
}

/// <summary>
/// What a token Levee issued is held to: an account's, that the account hasn't ended; one bound to a partition, that the
/// partition hasn't; a guest's, that it's still a guest; a registered client's, that its row is live; one of a provider sign-in
/// (<c>sid</c>), that it hasn't ended; a staff token under the platform's grant, that the grant is live; a staff delegate's, its
/// grant and its connection. One answer for every place a token is used (a request, a stream's recheck, introspection, a code's
/// or refresh token's redemption), so no place holds a token to less than another.
/// </summary>
internal sealed class TokenHolds(GuestStore guests, RegisteredClientUnit registered, StaffUnit staff, SessionEnds sessions, AccountEndings accounts,
    IEndedPartitions partitions, IServiceProvider services)
{
    /// <summary>What <see cref="PartitionRefusedAsync"/> answers where the partition's tombstone couldn't be read: refused, for now.</summary>
    public const string PartitionUnread = "Whether the partition this token is bound to has ended couldn't be read just now; try again.";

    /// <summary>
    /// Why <paramref name="token"/> no longer holds for the partition it's bound to, or null while it does: a refusal of what the
    /// token may reach, never of the consent or sign-in it came from, which goes on as a record. A tombstone that couldn't be
    /// read refuses it too (<see cref="PartitionUnread"/>), never lets it pass.
    /// </summary>
    public async Task<string?> PartitionRefusedAsync(HeldToken token, CancellationToken ct)
    {
        if (token.Partition is not { } partition)
        {
            return null;
        }
        try
        {
            return await partitions.EndedAsync(partition, ct) ? "The partition this token is bound to has ended." : null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return PartitionUnread;
        }
    }

    /// <summary>
    /// Why <paramref name="token"/> no longer holds, or null while it does. A guest's while a move of it is under way doesn't,
    /// so nothing it sends lands between its work moving and its tokens ending; with <paramref name="movingHolds"/> it does here,
    /// for a caller that answers it as not yet, never as gone.
    /// </summary>
    /// <remarks>
    /// With <paramref name="partition"/> false, a partition ended isn't asked: the token endpoint asks it first, apart, since a
    /// refusal here ends the grant and a partition's ending leaves the consent as it was.
    /// </remarks>
    public async Task<string?> RefusedAsync(HeldToken token, CancellationToken ct, bool movingHolds = false, bool partition = true)
    {
        if (token.Account && await accounts.EndedAsync(token.Subject!, ct))
        {
            return "The account this token was issued to has ended.";
        }
        if (partition && await PartitionRefusedAsync(token, ct) is { } partitionEnded)
        {
            return partitionEnded;
        }
        if (token.Guest && (token.Subject is null || await guests.FindAsync(token.Subject, ct) is not { Live: true } guest || guest.Moving && !movingHolds))
        {
            return "The guest this token was issued to isn't a guest any more.";
        }
        // A word removed from the client since this token was issued stops it, as a revoke does: its next token carries what's left.
        if (token.Registered is { } client && (!Guid.TryParse(client, out var row) || token.Generation is not { } generation
            || !await registered.LiveAsync(row, generation, ct)))
        {
            return "The client this token was issued to is revoked, or a word was taken from it since: take a fresh token.";
        }
        if (token.Session is { } session && await sessions.EndedAsync(session, ct))
        {
            return "The sign-in this token was issued under has ended.";
        }
        // A staff delegate's grant is read with its connection, below.
        if (token.Staff && !token.Delegate && (token.Subject is null || token.Grant is not { } grant || !await staff.LiveAsync(grant, token.Subject, ct)))
        {
            return "The staff grant this token was issued under is revoked.";
        }
        // A staff delegate is held to its grant and its connection whatever else it carries: without either it holds nothing.
        if (token.Delegate && (token.Subject is null || token.Connection is not { } connection
            || services.GetService<StaffStanding>() is not { } standing
            || !await standing.StandsAsync(token.Subject, connection, token.Issued, ct)))
        {
            return "The connection this token was issued under was revoked, or has ended.";
        }
        return null;
    }
}

/// <summary>
/// Every token the Host is presented, and every one a resource server introspects, held to <see cref="TokenHolds"/>: refused
/// once what it's held to is gone. A request's token is held as it was validated: what it's held to, the one credential its
/// long-lived response (a stream) asks after again; and a staff member's or a staff delegate's, the credential the request's
/// mapping makes them of, kept with the request under this scheme, before any claims transformation of the Host's.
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
        var held = HeldToken.Of(principal);
        if (await holds.RefusedAsync(held, context.CancellationToken) is { } why)
        {
            context.Reject(Errors.InvalidToken, why);
            return;
        }
        if (context.Transaction.GetHttpRequest()?.HttpContext is not { } http)
        {
            return;
        }
        // A member delegate's stream asks after its consent too, which its token's hold doesn't carry.
        var consent = LeveeClaims.Parse(principal.GetClaim(LeveeClaims.Caller)) is Caller.Delegate or Caller.ParentDelegate ? principal.GetAuthorizationId() : null;
        var recheck = held.Held || consent is not null ? new Rechecked(scopes, held, time, consent) : null;
        // Taken up by the scheme's answer that carries this very token, as the handler returns it, before any transformation.
        if (context.AccessToken is { Length: > 0 } token && Credential(principal, held, recheck) is { } validated)
        {
            LeveeEvidence.Of(http).Pend(token, validated);
        }
    }

    /// <summary>A token as it was just validated: staff and a staff delegate of what holds them alone, anyone else of its claims.</summary>
    private static ValidatedCredential? Credential(ClaimsPrincipal token, HeldToken held, IRecheckedCredential? recheck) =>
        held.Subject is not { Length: > 0 } subject ? null
        : LeveeClaims.Parse(token.GetClaim(LeveeClaims.Caller)) switch
        {
            Caller.Staff => new(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme, Caller.Staff, subject, held.Session, null,
                System.Collections.Frozen.FrozenSet<string>.Empty, recheck),
            Caller.StaffDelegate when held.Connection is { } connection => new(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme,
                Caller.StaffDelegate, subject, held.Session, connection,
                System.Collections.Frozen.FrozenSet.ToFrozenSet(token.GetClaims(LeveeClaims.Access), StringComparer.Ordinal), recheck),
            Caller.StaffDelegate => null,
            _ => ValidatedCredential.Of(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme, token, recheck: recheck),
        };

    public async ValueTask HandleAsync(OpenIddictServerEvents.ValidateIntrospectionRequestContext context)
    {
        if (!context.IsRejected && context.GenericTokenPrincipal is { } principal && await holds.RefusedAsync(HeldToken.Of(principal), context.CancellationToken) is { } why)
        {
            context.Reject(Errors.InvalidToken, why);
        }
    }

    /// <summary>Each recheck in a scope of its own: the request's may be gone, or busy, by the time a stream asks.</summary>
    private sealed class Rechecked(IServiceScopeFactory scopes, HeldToken token, TimeProvider time, string? consent) : IRecheckedCredential
    {
        public async Task<CredentialHold> HoldsAsync(CancellationToken ct)
        {
            // Read before what holds it is asked, which reads the clock after: a token capped at its connection's deadline is
            // never expired here with that deadline still ahead there.
            var expired = token.Expires is { } at && at <= time.GetUtcNow();
            await using var scope = scopes.CreateAsyncScope();
            var holds = scope.ServiceProvider.GetRequiredService<TokenHolds>();
            if (await holds.RefusedAsync(token, ct) is not null)
            {
                // A staff delegate's is refused past its access token's duration too, though its connection stands to refresh it.
                if (!token.Delegate || await holds.RefusedAsync(token with { Issued = null }, ct) is not null)
                {
                    return CredentialHold.Gone;
                }
                expired = true;
            }
            if (consent is not null && !await scope.ServiceProvider.GetRequiredService<ThirdPartyStore>().ValidAsync(consent, ct))
            {
                return CredentialHold.Gone;
            }
            return expired ? CredentialHold.Expired : CredentialHold.Holds;
        }
    }
}

/// <summary>A guest writes while it's still a guest and no move of its work has begun: read as its write holds its turn against the move.</summary>
internal sealed class GuestWrites(GuestStore guests) : IGuestWrites
{
    public async Task<bool> HoldsAsync(string guest, CancellationToken ct) => await guests.FindAsync(guest, ct) is { Live: true, Moving: false };
}
