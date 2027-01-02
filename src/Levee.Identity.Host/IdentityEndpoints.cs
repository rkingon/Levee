using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// The Host's sign-in endpoints: Identity's pages, and OpenIddict's authorization, token and end-session endpoints, each
/// issuing Levee's claims (<see cref="LeveeClaims"/>) and nothing of the app's, so the generated mapping reads every token
/// the same way.
/// </summary>
public static partial class IdentityEndpoints
{
    /// <summary>The token endpoint's grant that starts a native app's guest, with no browser (an extension grant, RFC 6749 §4.5).</summary>
    internal const string GuestGrant = "urn:levee:params:oauth:grant-type:guest";

    /// <summary>The guest grant's parameter carrying the app's attestation, as the app's <see cref="IGuestAttestation"/> reads it.</summary>
    internal const string AttestationParameter = "levee_attestation";

    /// <summary>The guest grant's parameter by which a web registered for guests names its visitor's address, which it counts by.</summary>
    internal const string AddressParameter = "levee_address";

    /// <summary>A client's application property naming the scope key it was registered for.</summary>
    internal const string ScopeProperty = "levee_scope";

    /// <summary>A client's application property marking it the platform's own.</summary>
    internal const string PlatformProperty = "levee_platform";

    /// <summary>A client's application property naming the access words it was registered for.</summary>
    internal const string AccessProperty = "levee_access";

    /// <summary>A client's application property marking it a resource server, which introspects tokens and gets none.</summary>
    internal const string ResourceServerProperty = "levee_resource_server";

    /// <summary>Whether a request is for Identity's own pages, or the endpoints that hand a browser to them: authenticated by Identity's cookie.</summary>
    internal static bool Pages(PathString path, LeveeIdentityOptions options) =>
        new SignInPages(options.Paths).Holds(path, options.SignIn, options.ThirdParty is not null)
        || SignInPages.Route(path).Equals(options.Paths.Authorize, StringComparison.OrdinalIgnoreCase)
        || SignInPages.Route(path).Equals(options.Paths.EndSession, StringComparison.OrdinalIgnoreCase);

    /// <summary>Where the Host composing this request put the provider's endpoints and pages.</summary>
    internal static LeveeIdentityPaths Paths(HttpContext http) => http.RequestServices.GetRequiredService<LeveeIdentityOptions>().Paths;

    /// <summary>
    /// Maps Identity's pages and the token endpoints' handlers, after <c>app.UseAuthentication()</c> and
    /// <c>app.UseAuthorization()</c>, so Identity's own pages read their cookie before they're authorized. An app restyles a page
    /// by adding its own at the same path under <c>Areas/Identity/Pages</c>, as Identity documents.
    /// </summary>
    public static IEndpointRouteBuilder MapLeveeIdentity(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var options = endpoints.ServiceProvider.GetRequiredService<LeveeIdentityOptions>();
        var paths = options.Paths;
        if (endpoints.ServiceProvider.GetService<LeveeOptions>()?.Paths is { } host)
        {
            IdentityPathChecks.Beside(options, host);
        }
        endpoints.MapRazorPages();
        endpoints.MapMethods(paths.Authorize, ["GET", "POST"], (Delegate)AuthorizeAsync).WithMetadata(IdentityPathChecks.Endpoint(nameof(paths.Authorize)));
        endpoints.MapPost(paths.Token, (Delegate)TokenAsync).WithMetadata(IdentityPathChecks.Endpoint(nameof(paths.Token)));
        endpoints.MapPost(paths.GuestMerge, (Delegate)GuestMerges.MergeAsync).WithMetadata(IdentityPathChecks.Endpoint(nameof(paths.GuestMerge)));
        endpoints.MapPost(paths.GuestEnd, (Delegate)GuestMerges.EndAsync).WithMetadata(IdentityPathChecks.Endpoint(nameof(paths.GuestEnd)));
        endpoints.MapPost(paths.Challenge, (Delegate)FirstPartyEndpoints.ChallengeAsync).WithMetadata(IdentityPathChecks.Endpoint(nameof(paths.Challenge)));
        endpoints.MapPost(paths.WebSession, (Delegate)WebSessions.ReadAsync).WithMetadata(IdentityPathChecks.Endpoint(nameof(paths.WebSession)));
        endpoints.MapPost(paths.WebSessionWrite, (Delegate)WebSessions.WriteAsync).WithMetadata(IdentityPathChecks.Endpoint(nameof(paths.WebSessionWrite)));
        endpoints.MapMethods(paths.EndSession, ["GET", "POST"], (Delegate)EndSessionAsync).WithMetadata(IdentityPathChecks.Endpoint(nameof(paths.EndSession)));
        if (options.ThirdParty is { } thirdParty)
        {
            ResourceMetadata.Map(endpoints);
            if (thirdParty.Registers)
            {
                endpoints.MapPost(paths.Register, (Delegate)ClientRegistration.RegisterAsync).AllowAnonymous().WithMetadata(IdentityPathChecks.Endpoint(nameof(paths.Register)));
            }
        }
        // Only where dotnet levee dev handed the Host its collector, in Development: never a route of a Host deployed as it always is.
        if (endpoints.ServiceProvider.GetService<DevSignIn>() is not null)
        {
            IdentityPathChecks.Picker(options);
            DevSignInPages.Map(endpoints, paths.DevSignIn);
        }
        RouteClashes.CheckOnceStarted(endpoints, nameof(MapLeveeIdentity), _ => IdentityPathChecks.Answered(options));
        return endpoints;
    }

    /// <summary>
    /// The authorization request's parameter a web sets to start a guest (<c>levee_guest=1</c>), with no page, or to take the
    /// guest this browser holds here already.
    /// </summary>
    internal const string GuestParameter = "levee_guest";

    // Who Identity's cookie says signed in, as recently as the client asks and as the account still is, becomes the caller's
    // token; a web asking for a guest, with no one signed in, starts one; anyone else signs in first, unless the client asked
    // that no one be asked.
    private static async Task<IResult> AuthorizeAsync(HttpContext http, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
        SignInMethods methods, GuestStore guests, Accounts accounts, SignInDecisions decisions, LeveeIdentityOptions options, IOptions<IdentityOptions> identity,
        TimeProvider time, IOpenIddictApplicationManager applications)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("Not an OpenID Connect request.");
        var ct = http.RequestAborted;
        // A third-party client never reaches a person's or a guest's token: only a member's consent, and only while the app takes them.
        if (await applications.FindByClientIdAsync(request.ClientId!, ct) is { } application
            && ThirdParty.Kind(await applications.GetPropertiesAsync(application, ct)) is not null)
        {
            return await ThirdPartyAsync(http, request, application, users, signIn, guests, methods, decisions, time);
        }
        var asked = (string?)request[GuestParameter];
        // A web's alone: a public client (a native app) starts its guest by the guest grant, where its attestation is asked.
        var wantsGuest = methods.Guest is not null && asked == "1"
            && await applications.FindByClientIdAsync(request.ClientId!, ct) is { } client && await applications.HasClientTypeAsync(client, ClientTypes.Confidential, ct);
        var cookie = await PresentedCookie.ReadAsync(http);
        var proved = Accounts.Proved(cookie?.Properties);
        // The stamp as it is now: a cookie an account change ended (a guest promoted elsewhere, a password reset) is no one's; and a
        // web's server-made guest, which no browser holds here, is no one's either: neither a guest's token nor a person's.
        var user = cookie is null ? null : await signIn.ValidateSecurityStampAsync(cookie.Principal);
        // Signed in on the provider's pages for this very request, as its way back says: whichever cookie the browser presents now
        // (another tab's sign-in since) is the one it's held to.
        var here = user is not null && cookie!.Properties.Items.TryGetValue(Accounts.SignInId, out var session) && session is { Length: > 0 }
            && LoginProofs.Holds(http, user.Id, session, RequestParameters(http));
        // A fresh login asked for, or a way back that brings a proof: either goes on only for the sign-in it names.
        var demanded = request.HasPromptValue(PromptValues.Login) || (string?)request[LoginProofs.Demanded] == "1" || request[LoginProofs.Parameter] is not null;
        var recent = (here || !demanded)
            && (request.MaxAge is not { } maxAge || proved is { At: var at } && time.GetUtcNow() - at <= TimeSpan.FromSeconds(maxAge));
        var row = user is null ? null : await guests.FindAsync(user.Id, ct);
        if (user is not null && row is not { Web: not null })
        {
            var guest = row is { Live: true };
            if (guest && wantsGuest || !guest && recent && await signIn.CanSignInAsync(user))
            {
                var proof = Proof.Of(cookie!.Properties, guest) with { Here = here && !guest };
                var decided = await decisions.DecideAsync(proof.Attempt(user.Id, request.ClientId ?? ""), ct);
                return Refusal(decided) ?? await CallerAsync(users, identity.Value, options, user, decided.Kind!.Value, proof, request.GetScopes(), decided.StaffGrant);
            }
        }
        else if (user is null && wantsGuest && !request.HasPromptValue(PromptValues.Login))
        {
            return await GuestAsync(http, users, guests, decisions, options, identity.Value, request);
        }
        if (request.HasPromptValue(PromptValues.None) || !methods.Any)
        {
            return Refused(Errors.LoginRequired, "No one is signed in, and the client asked that no one be asked.");
        }
        // Back here once signed in, with every parameter it came with (a form's too) but the prompt to sign in again, now answered,
        // and a proof of an earlier try's sign-in; a fresh login asked for is asked of the way back until one is proved for it.
        var parameters = RequestParameters(http).Where(p => p.Key is not (Parameters.Prompt or GuestParameter or LoginProofs.Parameter or LoginProofs.Demanded));
        if (demanded)
        {
            parameters = parameters.Append(KeyValuePair.Create(LoginProofs.Demanded, new StringValues("1")));
        }
        return Results.Challenge(new() { RedirectUri = http.Request.PathBase + http.Request.Path + QueryString.Create(parameters) },
            [IdentityConstants.ApplicationScheme]);
    }

    private static IEnumerable<KeyValuePair<string, StringValues>> RequestParameters(HttpContext http) =>
        http.Request.HasFormContentType ? http.Request.Form.AsEnumerable() : http.Request.Query.AsEnumerable();

    // A member's consent to a third-party client: the app decides whether they sign into it, as it does for its own clients,
    // as a person, since a delegate holds no more than its member's memberships; or, where the app takes staff's connections,
    // as staff under the platform's grant, signed in on these pages for this very request whatever the client asked.
    private static async Task<IResult> ThirdPartyAsync(HttpContext http, OpenIddictRequest request, object application, UserManager<IdentityUser> users,
        SignInManager<IdentityUser> signIn, GuestStore guests, SignInMethods methods, SignInDecisions decisions, TimeProvider time)
    {
        if (http.RequestServices.GetService<Delegates>() is not { } delegates)
        {
            return Refused(Errors.UnauthorizedClient, "This server takes no third-party clients.");
        }
        if (request.HasPromptValue(PromptValues.None))
        {
            return Refused(Errors.ConsentRequired, "A member consents to a third-party client on the provider's page.");
        }
        // What the provider adds to a request it keeps is its own; only the consent's answer carries them back.
        if (!ThirdParty.Answering(http) && RequestParameters(http).Any(p => ThirdParty.Added(p.Key)))
        {
            return Refused(Errors.InvalidRequest, $"The request names {string.Join(" or ", ThirdParty.ServerAdded)}, which are the provider's own.");
        }
        var cookie = await PresentedCookie.ReadAsync(http);
        var proved = Accounts.Proved(cookie?.Properties);
        // Signed in on these pages for this very request, as staff connect.
        var session = cookie?.Properties.Items.TryGetValue(Accounts.SignInId, out var id) == true ? id : null;
        var attempt = cookie is not null && signIn.UserManager.GetUserId(cookie.Principal) is { } who && session is { Length: > 0 }
            ? LoginProofs.Attempt(http, who, session, ThirdParty.ClientParameters(http, proof: true)) : null;
        var here = attempt is not null;
        // A max_age of 0 asks for a sign-in now, which one made for this very request is, whatever second it finished in.
        var recent = here && request.MaxAge == 0 || !request.HasPromptValue(PromptValues.Login)
            && (request.MaxAge is not { } maxAge || proved is { At: var at } && time.GetUtcNow() - at <= TimeSpan.FromSeconds(maxAge));
        var demanded = false;
        if (recent && cookie is { Principal: var signedIn } && await signIn.ValidateSecurityStampAsync(signedIn) is { } user
            && await guests.FindAsync(user.Id, http.RequestAborted) is not { Live: true } && await signIn.CanSignInAsync(user))
        {
            var proof = Proof.Of(cookie.Properties, guest: false);
            var decided = await decisions.DecideAsync(proof.Attempt(user.Id, request.ClientId!) with { ThirdParty = true, Session = null }, http.RequestAborted);
            if (decided is { Kind: Caller.Staff, StaffGrant: { } grant } && delegates.TakesStaff)
            {
                // Staff connect only from a sign-in made for this request: a cookie of before, another tab's, or another request's, asks again.
                // Its sign-in spent on a consent answered already asks again too.
                if (attempt is { } made && user.Id == signIn.UserManager.GetUserId(signedIn)
                    && await delegates.AuthorizeStaffAsync(http, request, application, user, proof, made, proved?.At, grant) is { } answered)
                {
                    return answered;
                }
                demanded = true;
            }
            else
            {
                return Refusal(decided with { Kind = decided.Kind == Caller.Person ? Caller.Person : null })
                    ?? await delegates.AuthorizeAsync(http, request, application, user, proof, proved?.At);
            }
        }
        if (!methods.Any)
        {
            return Refused(Errors.LoginRequired, "No one is signed in, and no one signs in here.");
        }
        // Back here once signed in, with the client's parameters; a fresh sign-in demanded is asked of the way back until one is proved for it.
        var parameters = ThirdParty.ClientParameters(http, proof: false).Where(p => p.Key != Parameters.Prompt);
        if (demanded)
        {
            parameters = parameters.Where(p => p.Key != LoginProofs.Demanded).Append(KeyValuePair.Create(LoginProofs.Demanded, new StringValues("1")));
        }
        return Results.Challenge(new() { RedirectUri = http.Request.PathBase + http.Request.Path + QueryString.Create(parameters) },
            [IdentityConstants.ApplicationScheme]);
    }

    // A guest, started for a web that asked for one and admits guests: an account of nothing, a few an hour per client address,
    // held by that web's session alone, never by a cookie here, so no answer of its start is written over a person's sign-in.
    private static async Task<IResult> GuestAsync(HttpContext http, UserManager<IdentityUser> users, GuestStore guests, SignInDecisions decisions,
        LeveeIdentityOptions options, IdentityOptions identity, OpenIddictRequest request)
    {
        var methods = options.SignIn;
        var ct = http.RequestAborted;
        var user = new IdentityUser();
        user.UserName = user.Id;
        var session = Guid.NewGuid().ToString("N");
        if (Refusal(await decisions.DecideAsync(new SignInAttempt(user.Id, request.ClientId ?? "", Accounts.GuestMethod, null) { Session = session }, ct)) is { } refused)
        {
            return refused;
        }
        if (!await guests.StartAsync(user.Id, Visitor(http), methods.GuestsPerAddressPerHour, ct))
        {
            return Refused(Errors.TemporarilyUnavailable, "Too many guests started from this address; try again later.");
        }
        if (!(await users.CreateAsync(user)).Succeeded)
        {
            return Refused(Errors.ServerError, "The guest couldn't be started.");
        }
        return await CallerAsync(users, identity, options, user, Caller.Guest, new Proof(session, Accounts.GuestMethod, null), request.GetScopes());
    }

    // The app's say on who signs into this client, as the browser asks: a refusal the client is told at once; null admits.
    private static IResult? Refusal(SignInDecisions.Decided decided) => decided switch
    {
        { Unanswered: true } => Refused(Errors.TemporarilyUnavailable, "Whether you may sign in here couldn't be decided just now; try again."),
        { Kind: null } => Refused(Errors.AccessDenied, "This account doesn't sign in here."),
        _ => null,
    };

    private static async Task<IResult> TokenAsync(HttpContext http, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
        IOpenIddictApplicationManager applications, IOptions<IdentityOptions> identity, GuestStore guests, SignInDecisions decisions,
        IOpenIddictAuthorizationManager authorizations, IOpenIddictTokenManager tokens, LeveeIdentityOptions options, RegisteredClientUnit registered,
        ClientAdmissions admissions, TokenHolds holds, Accounts accounts)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("Not an OpenID Connect request.");
        if (request.IsClientCredentialsGrantType())
        {
            return await ClientAsync(applications, registered, admissions, request, http.RequestAborted);
        }
        if (request.GrantType == GuestGrant && options.SignIn.Guest is not null)
        {
            // OpenIddict authenticated the client and held it to the grant's permission: a confidential one is a web's.
            var web = request.ClientId is { } guestClient && await applications.FindByClientIdAsync(guestClient, http.RequestAborted) is { } guestApplication
                && await applications.HasClientTypeAsync(guestApplication, ClientTypes.Confidential, http.RequestAborted);
            return await GuestGrantAsync(http, users, guests, decisions, options, identity.Value, request, web);
        }
        if (request.GrantType == FirstPartyClients.Grant && options.SignIn.Codes)
        {
            return await VerifiedGrantAsync(http, users, signIn, decisions, options, identity.Value, request);
        }
        if (request.IsAuthorizationCodeGrantType() || request.IsRefreshTokenGrantType() || request.IsDeviceCodeGrantType())
        {
            // The code or refresh token's own claims, as the server validated them, never as the app's claims transformation makes
            // them: whoever they name must still be able to sign in, and still be who they were (a password changed, a sign-out
            // everywhere or a guest's promotion since moves the stamp).
            var issued = IssuedGrant.Of(http);
            if (issued?.GetClaim(Claims.Subject) is not { } subject
                || await users.FindByIdAsync(subject) is not { } user
                || (users.SupportsUserLockout && await users.IsLockedOutAsync(user))
                || (users.SupportsUserSecurityStamp && issued.GetClaim(identity.Value.ClaimsIdentity.SecurityStampClaimType) != await users.GetSecurityStampAsync(user)))
            {
                return Refused(Errors.InvalidGrant, "The sign-in this token carries no longer holds.");
            }
            // A partition ended refuses what the token reaches, and leaves its consent as the member's record.
            if (await holds.PartitionRefusedAsync(HeldToken.Of(issued), http.RequestAborted) is { } partitionEnded)
            {
                return Refused(partitionEnded == TokenHolds.PartitionUnread ? Errors.TemporarilyUnavailable : Errors.InvalidGrant, partitionEnded);
            }
            // Held to what it was issued under, as every access token is as it's used: ended for good when that's gone. A guest whose
            // move is under way may yet stay the guest: answered below, never ended.
            if (await holds.RefusedAsync(HeldToken.Of(issued), http.RequestAborted, movingHolds: true, partition: false) is not null)
            {
                return await EndedAsync(accounts, guests, authorizations, tokens, http.RequestServices.GetRequiredService<StaffConnectionEnds>(), issued, http.RequestAborted);
            }
            // A delegate's token and a third-party client go together, or neither is honored.
            var application = request.ClientId is { } clientId ? await applications.FindByClientIdAsync(clientId, http.RequestAborted) : null;
            var thirdParty = application is not null && ThirdParty.Kind(await applications.GetPropertiesAsync(application, http.RequestAborted)) is not null;
            if (thirdParty || ThirdParty.Delegated(issued))
            {
                if (!(thirdParty && ThirdParty.Delegated(issued)
                    && http.RequestServices.GetService<Delegates>() is { } delegates && await signIn.CanSignInAsync(user)))
                {
                    return Refused(Errors.InvalidGrant, "The sign-in this token carries no longer holds.");
                }
                // The say on this client, asked again for every token: any answer but the kind it was issued as (a person's for a
                // member's delegate, staff's under a grant for a staff delegate) ends the consent for good.
                var asked = await decisions.DecideAsync(Proof.Of(issued, guest: false).Attempt(subject, request.ClientId!) with { ThirdParty = true, Session = null },
                    http.RequestAborted);
                if (asked.Unanswered)
                {
                    return Refused(Errors.TemporarilyUnavailable, "Whether this sign-in still holds couldn't be decided just now; try again.");
                }
                var staff = ThirdParty.Staff(issued);
                if (staff && asked is { Kind: Caller.Staff, StaffGrant: not null })
                {
                    return await delegates.RedeemStaffAsync(request, issued, user, http.RequestAborted);
                }
                if (staff || asked.Kind != Caller.Person)
                {
                    if (issued.GetAuthorizationId() is { } consent && await authorizations.FindByIdAsync(consent, http.RequestAborted) is { } authorization)
                    {
                        await delegates.RevokeAsync(authorization, http.RequestAborted);
                    }
                    return Refused(Errors.InvalidGrant, "The sign-in this token carries no longer holds.");
                }
                return await delegates.RedeemAsync(request, issued, user, http.RequestAborted);
            }
            // A guest is no confirmed account, and is one only while it's a guest; one whose move is under way waits for it, its
            // grant kept: done, it ends; abandoned, it goes on.
            var row = await guests.FindAsync(subject, http.RequestAborted);
            if (row is { Live: true, Moving: true })
            {
                return Refused(Errors.TemporarilyUnavailable, "The guest's work is being moved; try again.");
            }
            var guest = row is { Live: true };
            var kind = LeveeClaims.Parse(issued.GetClaim(LeveeClaims.Caller));
            if (kind is not (Caller.Person or Caller.Staff or Caller.Guest) || guest != (kind == Caller.Guest)
                || !guest && !await signIn.CanSignInAsync(user))
            {
                return Refused(Errors.InvalidGrant, "The sign-in this token carries no longer holds.");
            }
            // Asked again for every token: the grant is the kind it was issued as, for its client, or it ends.
            // Signed in for its authorization request is its code's alone: a refresh token is no new sign-in.
            var proof = Proof.Of(issued, guest) with { Here = request.IsAuthorizationCodeGrantType() && issued.GetClaim(LoginProofs.Claim) == "1" };
            var client = request.ClientId ?? issued.GetPresenters().FirstOrDefault() ?? "";
            // A first-party sign-in stays one, its client's, through every refresh: what the web ends server-to-server.
            var firstParty = issued.GetClaim(LeveeClaims.FirstParty) is { Length: > 0 } madeBy && madeBy == client ? madeBy : null;
            var decided = await decisions.DecideAsync(proof.Attempt(subject, client) with { FirstParty = firstParty is not null }, http.RequestAborted);
            if (decided.Unanswered)
            {
                return Refused(Errors.TemporarilyUnavailable, "Whether this sign-in still holds couldn't be decided just now; try again.");
            }
            if (decided.Kind != kind)
            {
                // Ended for good: a refresh token kept and presented once the app answers otherwise again is no one's.
                return await EndedAsync(accounts, guests, authorizations, tokens, http.RequestServices.GetRequiredService<StaffConnectionEnds>(), issued, http.RequestAborted);
            }
            // The grant it was admitted by, held above: one a fresh match would pick now isn't the one a revocation of its own ends.
            return await CallerAsync(users, identity.Value, options, user, kind.Value, proof, issued.GetScopes(), StaffUnit.HeldBy(issued), firstParty: firstParty);
        }
        return Refused(Errors.UnsupportedGrantType, "The grant type isn't one this server issues tokens for.");
    }

    /// <summary>
    /// The grant refused for good, its session revoked. A web's guest's session is the web's alone, so it's ended as a web ending
    /// it does; any other guest's sign-in is its browser's and its other clients' too, so only this grant ends.
    /// </summary>
    private static async Task<IResult> EndedAsync(Accounts accounts, GuestStore guests, IOpenIddictAuthorizationManager authorizations,
        IOpenIddictTokenManager tokens, StaffConnectionEnds ends, ClaimsPrincipal issued, CancellationToken ct)
    {
        if (issued.GetClaim(Claims.Subject) is { } subject && issued.GetClaim(LeveeClaims.Caller) == LeveeClaims.Of(Caller.Guest)
            && await guests.FindAsync(subject, ct) is { Web: not null })
        {
            await accounts.EndSessionAsync(subject, Proof.Of(issued, guest: true).Session, ct);
        }
        await EndAsync(authorizations, tokens, ends, issued, ct);
        return Refused(Errors.InvalidGrant, "The sign-in this token carries no longer holds.");
    }

    /// <summary>The session <paramref name="issued"/> keeps going revoked, and every token under it.</summary>
    private static async Task EndAsync(IOpenIddictAuthorizationManager authorizations, IOpenIddictTokenManager tokens, StaffConnectionEnds ends, ClaimsPrincipal issued,
        CancellationToken ct)
    {
        if (issued.GetAuthorizationId() is { } id)
        {
            if (await authorizations.FindByIdAsync(id, ct) is { } authorization)
            {
                await ends.EndAsync(authorization, wait: null, ct);
                await authorizations.TryRevokeAsync(authorization, ct);
            }
            await tokens.RevokeByAuthorizationIdAsync(id, ct);
        }
    }

    // A guest started at the token endpoint with no browser, by a native app or a web's server: asked of the app's attestation
    // when it registered one, counted per attested device, or else per address (the web's visitor's, which it alone may name);
    // no cookie, the client keeps its tokens.
    private static async Task<IResult> GuestGrantAsync(HttpContext http, UserManager<IdentityUser> users, GuestStore guests, SignInDecisions decisions,
        LeveeIdentityOptions options, IdentityOptions identity, OpenIddictRequest request, bool web)
    {
        var methods = options.SignIn;
        var ct = http.RequestAborted;
        var address = Canonical(http.Connection.RemoteIpAddress);
        if ((string?)request[AddressParameter] is { } asserted)
        {
            if (!web)
            {
                return Refused(Errors.InvalidRequest, "Only a web's server names its visitor's address.");
            }
            if (!System.Net.IPAddress.TryParse(asserted, out var visitor) || asserted.Contains('/', StringComparison.Ordinal))
            {
                return Refused(Errors.InvalidRequest, "The visitor's address isn't one IP address.");
            }
            address = Canonical(visitor);
        }
        // A web's visitor brings no evidence of its own: the web checks what it asks for (a captcha) before it asks.
        var attested = http.RequestServices.GetService<IGuestAttestation>() is { } attestation
            ? await attestation.AttestAsync(new GuestAttempt(request.ClientId!, web ? null : (string?)request[AttestationParameter], address), ct)
            : GuestAttestation.Unattested;
        if (attested.IsRefused)
        {
            return Refused(Errors.InvalidGrant, "The app's attestation doesn't hold.");
        }
        var user = new IdentityUser();
        user.UserName = user.Id;
        // A session of its own, kept across the grant's refreshes, as a web's guest's cookie is.
        var session = Guid.NewGuid().ToString("N");
        if (Refusal(await decisions.DecideAsync(new SignInAttempt(user.Id, request.ClientId!, Accounts.GuestMethod, null) { Session = session }, ct)) is { } refused)
        {
            return refused;
        }
        bool started;
        if (attested.Device is { } device)
        {
            if (await guests.DeviceAsync(device, ct) is not { } kept)
            {
                return Refused(Errors.ServerError, "The device's count can't be read: the Host's key ring doesn't open its key.");
            }
            started = await guests.StartOnDeviceAsync(user.Id, kept, methods.GuestsPerDevicePerHour, ct, web ? request.ClientId : null);
        }
        else
        {
            // An address the Host can't see is still counted: every such grant shares one.
            started = await guests.StartAsync(user.Id, address?.ToString() ?? "unknown", methods.GuestsPerAddressPerHour, ct, web ? request.ClientId : null);
        }
        if (!started)
        {
            return Refused(Errors.TemporarilyUnavailable, "Too many guests started from this address or device; try again later.", GuestsTooMany.Item);
        }
        if (!(await users.CreateAsync(user)).Succeeded)
        {
            return Refused(Errors.ServerError, "The guest couldn't be started.");
        }
        return await CallerAsync(users, identity, options, user, Caller.Guest, new Proof(session, Accounts.GuestMethod, null), request.GetScopes(),
            web: web ? request.ClientId : null);
    }

    /// <summary>
    /// Whether <paramref name="clientId"/> is a native app registered, as it is now, to start guests: a public client. A web
    /// registered for them is confidential, and its guest never reaches a browser.
    /// </summary>
    internal static async Task<bool> GuestClientAsync(IOpenIddictApplicationManager applications, string? clientId, CancellationToken ct) =>
        clientId is { Length: > 0 } && await applications.FindByClientIdAsync(clientId, ct) is { } application
        && await applications.HasClientTypeAsync(application, ClientTypes.Public, ct)
        && await applications.HasPermissionAsync(application, Permissions.Prefixes.GrantType + GuestGrant, ct);

    /// <summary>Whether the session a token or a proof is bound to still holds; one bound to none holds by its token alone.</summary>
    internal static async Task<bool> HoldsAsync(IOpenIddictAuthorizationManager authorizations, string? authorization, CancellationToken ct) =>
        authorization is null
        || await authorizations.FindByIdAsync(authorization, ct) is { } found && await authorizations.HasStatusAsync(found, Statuses.Valid, ct);

    private static async Task<IResult> CallerAsync(UserManager<IdentityUser> users, IdentityOptions identity, LeveeIdentityOptions options, IdentityUser user,
        Caller kind, Proof proof, IEnumerable<string> scopes, Guid? staff = null, string? web = null, string? firstParty = null) =>
        Results.SignIn(await PrincipalAsync(users, identity, user, scopes, kind, proof, kind == Caller.Guest ? options.SignIn.GuestLifetime : null, staff, web, firstParty),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);

    /// <summary>
    /// A person's, staff's or guest's token's claims: who they are, which kind the app decided, the provider's sign-in they came
    /// from; where a person belongs is their memberships. A guest's, given how long it lasts unused, is held to its own
    /// partition, its subject.
    /// </summary>
    internal static async Task<ClaimsPrincipal> PrincipalAsync(UserManager<IdentityUser> users, IdentityOptions identity, IdentityUser user,
        IEnumerable<string> scopes, Caller kind, Proof proof, TimeSpan? guestLifetime, Guid? staff = null, string? web = null, string? firstParty = null)
    {
        var subject = await users.GetUserIdAsync(user);
        var claims = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role)
            .SetClaim(Claims.Subject, subject)
            .SetClaim(LeveeClaims.Caller, LeveeClaims.Of(kind))
            .SetClaim(LeveeClaims.SessionId, proof.Session)
            .SetClaim(SignInEvidence.Method, proof.Method);
        if (proof.Login is { } login)
        {
            claims.SetClaim(SignInEvidence.Login, login);
        }
        if (proof.Here)
        {
            claims.SetClaim(LoginProofs.Claim, "1");
        }
        if (kind != Caller.Guest && proof.At is { } at)
        {
            claims.SetClaim(Claims.AuthenticationTime, at.ToUnixTimeSeconds());
        }
        if (staff is { } grant)
        {
            claims.SetClaim(StaffUnit.Claim, grant.ToString());
        }
        if (web is not null)
        {
            claims.SetClaim(LeveeClaims.WebGuest, web);
        }
        if (firstParty is not null)
        {
            claims.SetClaim(LeveeClaims.FirstParty, firstParty);
        }
        if (guestLifetime is { } lifetime)
        {
            // Its own partition, its subject: the generated mapping honors no other.
            claims.SetClaim(LeveeClaims.Scope, subject);
            claims.SetRefreshTokenLifetime(lifetime);
        }
        if (users.SupportsUserSecurityStamp)
        {
            // Kept in the code and refresh token alone, never an access token: what a refresh is checked against.
            claims.SetClaim(identity.ClaimsIdentity.SecurityStampClaimType, await users.GetSecurityStampAsync(user));
        }
        claims.SetScopes(scopes).SetResources(LeveeIdentityServiceCollectionExtensions.Audience);
        claims.SetDestinations(c => c.Type switch
        {
            // Which kind of caller, which sign-in and when, in the identity token too, so a web tells them apart from its own cookie
            // and a guest's merge knows the person's sign-in is the one just asked for.
            Claims.Subject or LeveeClaims.Caller or LeveeClaims.SessionId or Claims.AuthenticationTime => [Destinations.AccessToken, Destinations.IdentityToken],
            // A guest's merge asks it of the person's token: signed in for the authorization it came from.
            LoginProofs.Claim => [Destinations.AccessToken],
            // The web reads it as it keeps its guest, and nothing else does; and, for a first-party sign-in, as it ends its session.
            LeveeClaims.WebGuest or LeveeClaims.FirstParty => [Destinations.IdentityToken],
            // Read by the Host as each staff token is used; never told at introspection.
            LeveeClaims.Scope or StaffUnit.Claim => [Destinations.AccessToken],
            // How the sign-in was proved stays in the code and the refresh token, for the app's decision at every issuance.
            _ => [],
        });
        return new ClaimsPrincipal(claims);
    }

    // How many times a registered client's token request reads, admits and activates its row before it's asked to try again: a
    // change of its access committed between the admission and the activation is asked about afresh, never taken unasked.
    private const int ClientAdmissionTries = 3;

    // A server's client: OpenIddict verified its secret; what it was registered as (a scope's, a parent's, the platform's) is its
    // token, narrowed to the access words its request's scope= names. A client a scope or a parent registered is its row's: read,
    // admitted, then activated only while it holds the words and the generation it was admitted against, and only what the
    // activation answers is its token.
    private static async Task<IResult> ClientAsync(IOpenIddictApplicationManager applications, RegisteredClientUnit registered, ClientAdmissions admissions,
        OpenIddictRequest request, CancellationToken ct)
    {
        if (request.ClientId is not { } id || await applications.FindByClientIdAsync(id, ct) is not { } application)
        {
            return Refused(Errors.InvalidClient, "The client isn't registered.");
        }
        var properties = await applications.GetPropertiesAsync(application, ct);
        if (RegisteredClientUnit.CopyOf(properties) is { } row)
        {
            for (var tried = 0; tried < ClientAdmissionTries; tried++)
            {
                if (await registered.ResolveAsync(id, ct) is not { Live: true } live || live.Id != row)
                {
                    return Refused(Errors.InvalidClient, "The client isn't registered.");
                }
                if (Narrowed(live.Access, request) is not { } asked)
                {
                    return Refused(Errors.InvalidScope, "The client asked for an access word it wasn't registered for.");
                }
                // Admitted before it's activated, so a client refused stays pending.
                if (Refusal(await admissions.AdmitAsync(live, id, asked, ct)) is { } refusal)
                {
                    return refusal;
                }
                if (await registered.ActivateAsync(id, live.Access, live.Generation, ct) is { } bound)
                {
                    return bound.Id == row
                        ? ClientToken(StoredClient.Subject(id, bound.Adopted), ClientCaller.Bound(bound.Binding), asked, bound.Id, request, bound.Generation)
                        : Refused(Errors.InvalidClient, "The client isn't registered.");
                }
            }
            return Refused(Errors.TemporarilyUnavailable, "The client's access was changing as its token was asked for; try again.");
        }
        var scope = properties.TryGetValue(ScopeProperty, out var key) && key.ValueKind == JsonValueKind.String ? key.GetString() : null;
        var platform = properties.TryGetValue(PlatformProperty, out var flag) && flag.ValueKind == JsonValueKind.True;
        string[] access = properties.TryGetValue(AccessProperty, out var words) && words.ValueKind == JsonValueKind.Array
            ? [.. words.EnumerateArray().Where(w => w.ValueKind == JsonValueKind.String).Select(w => w.GetString()!).Where(w => !string.IsNullOrWhiteSpace(w))]
            : [];
        if (string.IsNullOrWhiteSpace(scope) == !platform || access.Length == 0)
        {
            return Refused(Errors.UnauthorizedClient, "The client is registered for neither one scope nor the platform, or for no access.");
        }
        if (Narrowed(access, request) is not { } narrowed)
        {
            return Refused(Errors.InvalidScope, "The client asked for an access word it wasn't registered for.");
        }
        if (!platform && Refusal(await admissions.AdmitAsync(new(id, scope!, narrowed.ToHashSet(StringComparer.Ordinal)), ct)) is { } refused)
        {
            return refused;
        }
        return ClientToken(id, platform ? ClientCaller.Platform : ClientCaller.Bound(new ClientBinding.AtScope(scope!)), narrowed, null, request);
    }

    // What a client-credentials token carries: every word the client was registered for when its request names no scope, or the
    // ones it names, each its own and an OAuth scope token (never openid or offline_access, which would mint another token); null
    // when it names one that isn't.
    private static string[]? Narrowed(IReadOnlyCollection<string> access, OpenIddictRequest request)
    {
        var asked = request.GetScopes();
        if (asked.IsDefaultOrEmpty)
        {
            return [.. access];
        }
        return asked.All(w => ThirdParty.ScopeToken(w) && access.Contains(w)) ? [.. asked.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)] : null;
    }

    private static IResult? Refusal(ClientAdmissions.Admitted admitted) => admitted switch
    {
        ClientAdmissions.Admitted.No => Refused(Errors.UnauthorizedClient, "The client isn't issued a token here just now."),
        ClientAdmissions.Admitted.Unanswered => Refused(Errors.TemporarilyUnavailable, "Whether the client is issued a token couldn't be decided just now; try again."),
        _ => null,
    };

    private static IResult ClientToken(string subject, ClientCaller caller, IReadOnlyCollection<string> access, Guid? row, OpenIddictRequest request, int generation = 0)
    {
        var claims = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role)
            .SetClaim(Claims.Subject, subject);
        foreach (var (type, value) in caller.Claims)
        {
            claims.SetClaim(type, value);
        }
        foreach (var word in access)
        {
            claims.AddClaim(LeveeClaims.Access, word);
        }
        if (row is { } registered)
        {
            // What the Host and introspection read the row by as the token is used, and the generation of its access they hold it to.
            claims.SetClaim(RegisteredClientUnit.RegisteredProperty, registered.ToString());
            claims.SetClaim(ClientText.GenerationClaim, generation.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        // The scopes granted are the words the token carries, so a resource server reading `scope` sees what the dispatcher holds it to.
        claims.SetScopes(request.GetScopes().IsDefaultOrEmpty ? [] : access).SetResources(LeveeIdentityServiceCollectionExtensions.Audience);
        claims.SetDestinations(c => c.Type is Claims.Subject or LeveeClaims.Caller or LeveeClaims.Scope or LeveeClaims.Parent or LeveeClaims.Access
            or RegisteredClientUnit.RegisteredProperty or ClientText.GenerationClaim ? [Destinations.AccessToken] : []);
        return Results.SignIn(new ClaimsPrincipal(claims), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    // Signs out at once only for a client that names who it's signing out (the ID token it was given) and names who's signed in
    // here; anything else (a link another site sent) asks first, on a form of the provider's own. A cookie whose sign-in already
    // ended (its web revoked it first) still names who's signing out, and is asked about by no one: nothing's left to sign out.
    private static async Task<IResult> EndSessionAsync(HttpContext http, SignInMethods methods, IOpenIddictApplicationManager applications, SessionEnds sessions)
    {
        var cookie = await PresentedCookie.ReadAsync(http);
        var userId = http.RequestServices.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.UserIdClaimType;
        (string Subject, string? Session)? signedIn = cookie?.Principal.FindFirstValue(userId) is { } live
            ? (live, cookie.Properties.Items.TryGetValue(Accounts.SignInId, out var id) ? id : null)
            : EndedCookie.Of(http);
        if (signedIn is var (who, session))
        {
            // The hint as OpenIddict's server accepted it; else one it refused only for its entry (the web revoked the session
            // first), which still names its subject, held to its client.
            var named = AcceptedHint.Of(http) ?? await EndSessionHint.BoundAsync(http, applications);
            // A hint naming another sign-in of the same account (an earlier one, ended) signs this one out only once asked.
            var matched = named is var (hinted, hintedSession) && hinted == who && (hintedSession is null || hintedSession == session);
            if (!matched && cookie is not null)
            {
                if (!methods.Any)
                {
                    return Refused(Errors.InvalidRequest, "Signing out here names who's signing out.");
                }
                var back = http.Request.PathBase + http.Request.Path + (http.Request.HasFormContentType
                    ? QueryString.Create(http.Request.Form.AsEnumerable()) : http.Request.QueryString);
                return Results.Redirect(http.Request.PathBase + SignInPages.Of(http).Logout + QueryString.Create("returnUrl", back.ToString()));
            }
            if (matched && session is { Length: > 0 })
            {
                await http.RequestServices.GetRequiredService<Accounts>().EndSessionAsync(who, session, http.RequestAborted);
                await sessions.SignedOutAsync(who, session, http.RequestAborted);
            }
            if (matched && cookie is not null)
            {
                // A guest's cookie (an earlier release's) is left: deleted by an answer that arrives after a person signed in on this
                // browser, it would sign them out.
                if (!Accounts.IsGuest(cookie.Properties))
                {
                    await http.SignOutAsync(IdentityConstants.ApplicationScheme);
                }
                PendingLogin.End(http);
            }
        }
        // Used only when the client named no post_logout_redirect_uri: a Host has no page at its root.
        return Results.SignOut(new() { RedirectUri = http.Request.PathBase + SignInPages.Of(http).SignedOut }, [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
    }

    /// <param name="marked">An item of the refusal's own a handler of the response reads (<see cref="GuestsTooMany.Item"/>).</param>
    internal static IResult Refused(string error, string description, string? marked = null)
    {
        var items = new Dictionary<string, string?>
        {
            [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
            [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
            [LeveesOwnRefusal.Item] = "",
        };
        if (marked is not null)
        {
            items[marked] = "";
        }
        return Results.Forbid(new(items), [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
    }

    /// <summary>The visitor's address as every count of sign-in's keys it: one form per address, however the connection wrote it.</summary>
    internal static string? Visitor(HttpContext http) => Canonical(http.Connection.RemoteIpAddress)?.ToString();

    /// <summary>One address however it's written: an IPv4 address mapped into IPv6 as IPv4, an IPv6 one without its zone.</summary>
    internal static System.Net.IPAddress? Canonical(System.Net.IPAddress? address) => address switch
    {
        null => null,
        { IsIPv4MappedToIPv6: true } => address.MapToIPv4(),
        { AddressFamily: System.Net.Sockets.AddressFamily.InterNetworkV6, ScopeId: not 0 } => new System.Net.IPAddress(address.GetAddressBytes()),
        _ => address,
    };
}

/// <summary>
/// A refusal of Levee's own carries its error and description and no <c>error_uri</c>: OpenIddict gives any challenge without one
/// its endpoint's generic page (ID2024 at the token endpoint, ID2015 at authorization), which isn't about Levee's refusal.
/// </summary>
internal sealed class LeveesOwnRefusal : IOpenIddictServerHandler<OpenIddictServerEvents.ProcessChallengeContext>
{
    public const string Item = "levee.refused";

    public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor
        .CreateBuilder<OpenIddictServerEvents.ProcessChallengeContext>()
        .UseSingletonHandler<LeveesOwnRefusal>()
        .SetOrder(OpenIddictServerHandlers.AttachDefaultChallengeError.Descriptor.Order + 500)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public ValueTask HandleAsync(OpenIddictServerEvents.ProcessChallengeContext context)
    {
        if (context.Transaction.GetProperty<AuthenticationProperties>(typeof(AuthenticationProperties).FullName!)?.Items.ContainsKey(Item) == true)
        {
            context.Response.ErrorUri = null;
        }
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// The provider's sign-in a token comes from: its session id (the cookie's sign-in, or a device's approval), how it was proved,
/// and the external login that proved it, kept in the code and the refresh token so every issuance asks the app with them; and
/// when it was proved (<c>auth_time</c>), which a refresh keeps, so a token is never fresher than the login it came from.
/// </summary>
/// <param name="Here">Proved on the provider's pages for the authorization request this token answers (<see cref="LoginProofs"/>).</param>
internal sealed record Proof(string Session, string Method, string? Login, DateTimeOffset? At = null, bool Here = false)
{
    public SignInAttempt Attempt(string subject, string client) => new(subject, client, Method, SignInEvidence.Read(Login)) { Session = Session };

    /// <summary>The cookie's sign-in, as authorizing or approving a device reads it.</summary>
    public static Proof Of(AuthenticationProperties cookie, bool guest)
    {
        var items = cookie.Items;
        return new(items?.TryGetValue(Accounts.SignInId, out var id) == true && !string.IsNullOrEmpty(id) ? id : Guid.NewGuid().ToString("N"),
            guest ? Accounts.GuestMethod : Accounts.Proved(cookie)?.Method ?? "",
            items?.TryGetValue(SignInEvidence.Login, out var login) == true ? login : null,
            guest ? null : Accounts.Proved(cookie)?.At);
    }

    /// <summary>
    /// A code's or a refresh token's, as it was issued; one issued before Levee kept a session id takes its authorization's,
    /// so two replicas refreshing it at once agree.
    /// </summary>
    public static Proof Of(ClaimsPrincipal issued, bool guest) =>
        new(issued.GetClaim(LeveeClaims.SessionId) is { Length: > 0 } session ? session : issued.GetAuthorizationId() ?? Guid.NewGuid().ToString("N"),
            guest ? Accounts.GuestMethod : issued.GetClaim(SignInEvidence.Method) ?? "",
            issued.GetClaim(SignInEvidence.Login),
            !guest && long.TryParse(issued.GetClaim(Claims.AuthenticationTime), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var at)
                ? DateTimeOffset.FromUnixTimeSeconds(at) : null);
}
