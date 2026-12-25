using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

public static partial class IdentityEndpoints
{
    /// <summary>The verification grant's parameter carrying the verification: named <c>_token</c>, which OpenIddict's log redacts.</summary>
    internal const string VerificationParameter = "levee_verification_token";

    /// <summary>The verification grant's parameter carrying the challenge's <c>auth_session</c> it was verified under.</summary>
    internal const string SessionParameter = "levee_session_token";

    /// <summary>The verification grant's parameter carrying a public client's attestation.</summary>
    internal const string AttestationTokenParameter = "levee_attestation_token";

    // A verification redeemed, once, by the first-party client it was signed for, under the challenge it was verified in: the only
    // step of a first-party sign-in that finds or makes the account, asks the app's decision and issues tokens. Signed in for this
    // very challenge (levee_login_here), as a sign-in on the provider's pages is for its authorization request, when it was proved.
    private static async Task<IResult> VerifiedGrantAsync(HttpContext http, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
        SignInDecisions decisions, LeveeIdentityOptions options, IdentityOptions identity, OpenIddictRequest request)
    {
        var ct = http.RequestAborted;
        var services = http.RequestServices;
        var issuer = GuestMerges.Issuer(http, options);
        var (verification, session) = ((string?)request[VerificationParameter] ?? "", (string?)request[SessionParameter] ?? "");
        // OpenIddict authenticated the client against its cache: held again to its row as it is now, and its instance attested, the
        // scope it asks for among what the evidence signed, since the tokens are issued for it.
        var (asking, refused) = await services.GetRequiredService<FirstPartyClients>().AuthenticateAsync(http, issuer, request.ClientId, request.ClientSecret,
            (string?)request[AttestationTokenParameter], FirstPartyStep.SignIn, FirstPartyClients.Digest(session), FirstPartyClients.Digest(verification),
            request.Scope ?? "");
        if (asking is null)
        {
            return Refused(refused!.Error, refused.Description);
        }
        var server = services.GetRequiredService<IOptionsMonitor<OpenIddictServerOptions>>().CurrentValue;
        var challenges = services.GetRequiredService<SignInChallengeStore>();
        if (!SignInChallengeStore.WellFormed(session) || await Verifications.ReadAsync(server, issuer, asking.Client, verification) is not { } challenge
            || await challenges.RedeemableAsync(challenge, asking, session, ct) is not var (channel, address)
            || (channel == CodeChannel.Email ? options.SignIn.Email : options.SignIn.Sms) is null)
        {
            return Refused(Errors.InvalidGrant, "The verification is spent, expired, or not this client's.");
        }
        // An address routed to its provider since it was verified signs in there: nothing is spent.
        switch (await services.GetRequiredService<AddressRoutes>().AskAsync(channel, address, ct))
        {
            case AddressRoute.To:
                return Refused(Errors.InvalidGrant, "This address signs in at the provider: send the browser there.", RoutedElsewhere.Item);
            case AddressRoute.Unavailable:
                return Refused(Errors.TemporarilyUnavailable, "Whether this address signs in here couldn't be read just now; try again.");
        }
        if (await challenges.RedeemAsync(challenge, asking, session, ct) is not { } redeemed)
        {
            return Refused(Errors.InvalidGrant, "The verification is spent, expired, or not this client's.");
        }
        var accounts = services.GetRequiredService<Accounts>();
        var user = await accounts.HolderAsync(redeemed.Channel, redeemed.Address, ct);
        if (user is null)
        {
            var claimed = await accounts.ClaimAsync(redeemed.Channel, redeemed.Address, registering: null, ct);
            if (claimed.Outcome == ClaimOutcome.Uninvited)
            {
                return Refused(Errors.AccessDenied, "No invitation names this address, so no account was made.", Uninvited.Item);
            }
            if (claimed is not { Outcome: ClaimOutcome.Made or ClaimOutcome.Held, User: { } made })
            {
                return Refused(Errors.ServerError, "The account couldn't be made.");
            }
            user = made;
        }
        // The account the address names in the end (one another sign-in confirmed it for meanwhile included): never a guest's, held
        // as the address was written, and able to sign in.
        if (!Accounts.HeldAs(user, redeemed.Channel, redeemed.Address) || await accounts.GuestAccountAsync(user.Id, ct)
            || users.SupportsUserLockout && await users.IsLockedOutAsync(user) || !await signIn.CanSignInAsync(user))
        {
            return Refused(Errors.AccessDenied, "This account doesn't sign in here.");
        }
        var proof = new Proof(Guid.NewGuid().ToString("N"), "otp", null, redeemed.VerifiedAt, Here: true);
        var decided = await decisions.DecideAsync(proof.Attempt(user.Id, asking.Client) with { FirstParty = true }, ct);
        if (Refusal(decided) is { } undecided)
        {
            return undecided;
        }
        // The count of wrong tries ends only with the sign-in they were tries at, once the app's decision admits it.
        if (!await accounts.EndTriesAsync(user, redeemed.Channel, ct))
        {
            return Refused(Errors.AccessDenied, "This account doesn't sign in here.");
        }
        return await CallerAsync(users, identity, options, user, decided.Kind!.Value, proof, request.GetScopes(), decided.StaffGrant,
            firstParty: asking.Client);
    }
}

/// <summary>
/// The verification grant's refusal of an address no invitation names, under <c>o.SignIn.InviteOnly()</c>, told the client beside
/// its <c>access_denied</c> as <c>levee_reason=uninvited</c>, so the web answers <c>sign_in.uninvited</c> rather than a refusal it can't explain.
/// </summary>
internal sealed class Uninvited : IOpenIddictServerHandler<OpenIddictServerEvents.ProcessChallengeContext>
{
    public const string Item = "levee.uninvited";

    public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor
        .CreateBuilder<OpenIddictServerEvents.ProcessChallengeContext>()
        .UseSingletonHandler<Uninvited>()
        .SetOrder(OpenIddictServerHandlers.AttachDefaultChallengeError.Descriptor.Order + 600)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public ValueTask HandleAsync(OpenIddictServerEvents.ProcessChallengeContext context)
    {
        if (context.Transaction.GetProperty<Microsoft.AspNetCore.Authentication.AuthenticationProperties>(
                typeof(Microsoft.AspNetCore.Authentication.AuthenticationProperties).FullName!)?.Items.ContainsKey(Item) == true)
        {
            context.Response[RoutedElsewhere.Reason] = "uninvited";
        }
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// The verification grant's refusal of an address routed to its provider, told the client beside its <c>invalid_grant</c> as
/// <c>levee_reason=redirect_to_web</c>, the draft's own word for a sign-in only the provider's pages finish.
/// </summary>
internal sealed class RoutedElsewhere : IOpenIddictServerHandler<OpenIddictServerEvents.ProcessChallengeContext>
{
    public const string Item = "levee.routed_elsewhere";

    public const string Reason = "levee_reason";

    public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor
        .CreateBuilder<OpenIddictServerEvents.ProcessChallengeContext>()
        .UseSingletonHandler<RoutedElsewhere>()
        .SetOrder(OpenIddictServerHandlers.AttachDefaultChallengeError.Descriptor.Order + 600)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public ValueTask HandleAsync(OpenIddictServerEvents.ProcessChallengeContext context)
    {
        if (context.Transaction.GetProperty<Microsoft.AspNetCore.Authentication.AuthenticationProperties>(
                typeof(Microsoft.AspNetCore.Authentication.AuthenticationProperties).FullName!)?.Items.ContainsKey(Item) == true)
        {
            context.Response[Reason] = "redirect_to_web";
        }
        return ValueTask.CompletedTask;
    }
}
