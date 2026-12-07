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
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// The Host's sign-in endpoints: Identity's pages, and OpenIddict's authorization, token and end-session endpoints, each
/// issuing Levee's claims (<see cref="LeveeClaims"/>) and nothing of the app's, so the generated mapping reads every token
/// the same way.
/// </summary>
public static class IdentityEndpoints
{
    internal const string Authorize = "connect/authorize";
    internal const string Token = "connect/token";
    internal const string EndSession = "connect/endsession";
    internal const string Revoke = "connect/revoke";
    internal const string Introspect = "connect/introspect";
    internal const string Device = "connect/device";

    /// <summary>Where a device's user approves it: a page of the Identity area, signed in by Identity's cookie.</summary>
    internal const string Verify = "Identity/Account/Device";

    /// <summary>A client's application property naming the scope key it was registered for.</summary>
    internal const string ScopeProperty = "levee_scope";

    /// <summary>A client's application property marking it the platform's own.</summary>
    internal const string PlatformProperty = "levee_platform";

    /// <summary>A client's application property naming the access words it was registered for.</summary>
    internal const string AccessProperty = "levee_access";

    /// <summary>A client's application property marking it a resource server, which introspects tokens and gets none.</summary>
    internal const string ResourceServerProperty = "levee_resource_server";

    /// <summary>Whether a request is for Identity's own pages (its area), or the endpoints that hand a browser to them: authenticated by Identity's cookie.</summary>
    internal static bool Pages(PathString path) =>
        path.StartsWithSegments("/Identity", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/" + Authorize, StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/" + EndSession, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Maps Identity's pages and the token endpoints' handlers, after <c>app.UseAuthentication()</c> and
    /// <c>app.UseAuthorization()</c>, so Identity's own pages read their cookie before they're authorized. An app restyles a page
    /// by adding its own at the same path under <c>Areas/Identity/Pages</c>, as Identity documents.
    /// </summary>
    public static IEndpointRouteBuilder MapLeveeIdentity(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapRazorPages();
        endpoints.MapMethods("/" + Authorize, ["GET", "POST"], (Delegate)AuthorizeAsync);
        endpoints.MapPost("/" + Token, (Delegate)TokenAsync);
        endpoints.MapMethods("/" + EndSession, ["GET", "POST"], (Delegate)EndSessionAsync);
        endpoints.MapGet(SignInPages.GuestReturn + ".js", (SignInMethods methods) => methods.Guest is null
            ? Results.NotFound()
            : Results.Text(GuestReturnScript, "text/javascript", System.Text.Encoding.UTF8)).AllowAnonymous();
        return endpoints;
    }

    // A file of its own, never inline: the key moves from the address's fragment into the form, out of history, and is posted.
    private const string GuestReturnScript = """
        (() => {
          const key = decodeURIComponent(location.hash.slice(1));
          history.replaceState(null, '', location.pathname + location.search);
          const form = document.getElementById('levee-guest-return');
          if (!key || !form) { return; }
          form.elements.Key.value = key;
          form.submit();
        })();
        """;

    /// <summary>
    /// The authorization request's parameter a web sets to start a guest (<c>levee_guest=1</c>), with no page; or to take the
    /// guest this browser just came back to by its link (<c>levee_guest=resume</c>), which never starts one.
    /// </summary>
    internal const string GuestParameter = "levee_guest";

    // Who Identity's cookie says signed in, as recently as the client asks and as the account still is, becomes the caller's
    // token; a web asking for a guest, with no one signed in, starts one; anyone else signs in first, unless the client asked
    // that no one be asked.
    private static async Task<IResult> AuthorizeAsync(HttpContext http, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn,
        SignInMethods methods, GuestStore guests, Accounts accounts, SignInDecisions decisions, LeveeIdentityOptions options, IOptions<IdentityOptions> identity,
        TimeProvider time)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("Not an OpenID Connect request.");
        var ct = http.RequestAborted;
        var asked = (string?)request[GuestParameter];
        var wantsGuest = methods.Guest is not null && asked is "1" or "resume";
        var cookie = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        var proved = Accounts.Proved(cookie);
        var recent = !request.HasPromptValue(PromptValues.Login)
            && (request.MaxAge is not { } maxAge || proved is { At: var at } && time.GetUtcNow() - at <= TimeSpan.FromSeconds(maxAge));
        // The stamp as it is now: a cookie an account change ended (a guest promoted elsewhere, a password reset) is no one's.
        if (cookie.Principal is { } signedIn && await signIn.ValidateSecurityStampAsync(signedIn) is { } user)
        {
            var row = await guests.FindAsync(user.Id, ct);
            var guest = row is { Live: true, Member: null };
            // A guest whose promotion is decided and not finished is no one's yet: neither a guest's token nor a member's.
            var promoting = row is { Live: true, Member: not null };
            if (!promoting && (guest && wantsGuest || !guest && recent && await signIn.CanSignInAsync(user)))
            {
                var proof = Proof.Of(cookie, guest);
                var decided = await decisions.DecideAsync(proof.Attempt(user.Id, request.ClientId ?? ""), ct);
                return Refusal(decided) ?? await CallerAsync(users, identity.Value, options, user, decided.Kind!.Value, proof, request.GetScopes());
            }
        }
        else if (wantsGuest && asked == "1" && !request.HasPromptValue(PromptValues.Login))
        {
            return await GuestAsync(http, users, guests, accounts, decisions, options, identity.Value, request);
        }
        if (request.HasPromptValue(PromptValues.None) || !methods.Any)
        {
            return Refused(Errors.LoginRequired, "No one is signed in, and the client asked that no one be asked.");
        }
        // Back here once signed in, with every parameter it came with (a form's too) but the prompt to sign in again, now answered.
        var parameters = (http.Request.HasFormContentType ? http.Request.Form.AsEnumerable() : http.Request.Query.AsEnumerable())
            .Where(p => p.Key is not (Parameters.Prompt or GuestParameter));
        return Results.Challenge(new() { RedirectUri = http.Request.PathBase + http.Request.Path + QueryString.Create(parameters) },
            [IdentityConstants.ApplicationScheme]);
    }

    // A guest, started for a web that asked for one and admits guests: an account of nothing, a few an hour per client address,
    // signed in on this browser (so verifying later promotes it) for as long as a guest lasts unused.
    private static async Task<IResult> GuestAsync(HttpContext http, UserManager<IdentityUser> users, GuestStore guests, Accounts accounts,
        SignInDecisions decisions, LeveeIdentityOptions options, IdentityOptions identity, OpenIddictRequest request)
    {
        var methods = options.SignIn;
        var ct = http.RequestAborted;
        var user = new IdentityUser();
        user.UserName = user.Id;
        if (Refusal(await decisions.DecideAsync(new SignInAttempt(user.Id, request.ClientId ?? "", Accounts.GuestMethod, null), ct)) is { } refused)
        {
            return refused;
        }
        if (!await guests.StartAsync(user.Id, http.Connection.RemoteIpAddress?.ToString(), methods.GuestsPerAddressPerHour, ct))
        {
            return Refused(Errors.TemporarilyUnavailable, "Too many guests started from this address; try again later.");
        }
        if (!(await users.CreateAsync(user)).Succeeded)
        {
            return Refused(Errors.ServerError, "The guest couldn't be started.");
        }
        var session = await accounts.GuestCookieAsync(http, user, methods.GuestLifetime);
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
        ClientAdmissions admissions)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("Not an OpenID Connect request.");
        if (request.IsClientCredentialsGrantType())
        {
            return await ClientAsync(applications, registered, admissions, request, http.RequestAborted);
        }
        if (request.IsAuthorizationCodeGrantType() || request.IsRefreshTokenGrantType() || request.IsDeviceCodeGrantType())
        {
            // The code or refresh token's own claims, as they were issued: whoever they name must still be able to sign in, and
            // still be who they were (a password changed, a sign-out everywhere or a guest's promotion since moves the stamp).
            var issued = (await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)).Principal;
            if (issued?.GetClaim(Claims.Subject) is not { } subject
                || await users.FindByIdAsync(subject) is not { } user
                || (users.SupportsUserLockout && await users.IsLockedOutAsync(user))
                || (users.SupportsUserSecurityStamp && issued.GetClaim(identity.Value.ClaimsIdentity.SecurityStampClaimType) != await users.GetSecurityStampAsync(user)))
            {
                return Refused(Errors.InvalidGrant, "The sign-in this token carries no longer holds.");
            }
            // A guest is no confirmed account, and is one only while it's a guest; one being promoted is neither, until it's done.
            var row = await guests.FindAsync(subject, http.RequestAborted);
            var guest = row is { Live: true, Member: null };
            var kind = LeveeClaims.Parse(issued.GetClaim(LeveeClaims.Caller));
            if (row is { Live: true, Member: not null } || kind is not (Caller.Person or Caller.Staff or Caller.Guest) || guest != (kind == Caller.Guest)
                || !guest && !await signIn.CanSignInAsync(user))
            {
                return Refused(Errors.InvalidGrant, "The sign-in this token carries no longer holds.");
            }
            // Asked again for every token: the grant is the kind it was issued as, for its client, or it ends.
            var proof = Proof.Of(issued, guest);
            var client = request.ClientId ?? issued.GetPresenters().FirstOrDefault() ?? "";
            var decided = await decisions.DecideAsync(proof.Attempt(subject, client), http.RequestAborted);
            if (decided.Unanswered)
            {
                return Refused(Errors.TemporarilyUnavailable, "Whether this sign-in still holds couldn't be decided just now; try again.");
            }
            if (decided.Kind != kind)
            {
                // Ended for good: a refresh token kept and presented once the app answers otherwise again is no one's.
                if (issued.GetAuthorizationId() is { } id)
                {
                    if (await authorizations.FindByIdAsync(id, http.RequestAborted) is { } authorization)
                    {
                        await authorizations.TryRevokeAsync(authorization, http.RequestAborted);
                    }
                    await tokens.RevokeByAuthorizationIdAsync(id, http.RequestAborted);
                }
                return Refused(Errors.InvalidGrant, "The sign-in this token carries no longer holds.");
            }
            return await CallerAsync(users, identity.Value, options, user, kind.Value, proof, issued.GetScopes());
        }
        return Refused(Errors.UnsupportedGrantType, "The grant type isn't one this server issues tokens for.");
    }

    private static async Task<IResult> CallerAsync(UserManager<IdentityUser> users, IdentityOptions identity, LeveeIdentityOptions options, IdentityUser user,
        Caller kind, Proof proof, IEnumerable<string> scopes) =>
        Results.SignIn(await PrincipalAsync(users, identity, user, scopes, kind, proof, kind == Caller.Guest ? options.SignIn.GuestLifetime : null),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);

    /// <summary>
    /// A person's, staff's or guest's token's claims: who they are, which kind the app decided, the provider's sign-in they came
    /// from; where a person belongs is their memberships. A guest's, given how long it lasts unused, is held to its own
    /// partition, its subject.
    /// </summary>
    internal static async Task<ClaimsPrincipal> PrincipalAsync(UserManager<IdentityUser> users, IdentityOptions identity, IdentityUser user,
        IEnumerable<string> scopes, Caller kind, Proof proof, TimeSpan? guestLifetime)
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
            // Which kind of caller, and which sign-in, in the identity token too, so a web tells them apart from its own cookie.
            Claims.Subject or LeveeClaims.Caller or LeveeClaims.SessionId => [Destinations.AccessToken, Destinations.IdentityToken],
            LeveeClaims.Scope => [Destinations.AccessToken],
            // How the sign-in was proved stays in the code and the refresh token, for the app's decision at every issuance.
            _ => [],
        });
        return new ClaimsPrincipal(claims);
    }

    // A server's client: OpenIddict verified its secret; what it was registered as (a scope's, the platform's) is its token. A
    // client a scope registered is its row's: read, admitted, then activated, and only what the activation answers is its token.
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
            if (await registered.ResolveAsync(id, ct) is not { } live || live.Id != row)
            {
                return Refused(Errors.InvalidClient, "The client isn't registered.");
            }
            // Admitted before it's activated, so a client refused stays pending.
            if (Refusal(await admissions.AdmitAsync(new(id, live.ScopeKey, live.Access.ToHashSet(StringComparer.Ordinal)), ct)) is { } refusal)
            {
                return refusal;
            }
            return await registered.ActivateAsync(id, ct) is { } bound && bound.Id == row
                ? ClientToken(id, Caller.Client, bound.ScopeKey, bound.Access, bound.Id, request)
                : Refused(Errors.InvalidClient, "The client isn't registered.");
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
        if (!platform && Refusal(await admissions.AdmitAsync(new(id, scope!, access.ToHashSet(StringComparer.Ordinal)), ct)) is { } refused)
        {
            return refused;
        }
        return ClientToken(id, platform ? Caller.Platform : Caller.Client, platform ? null : scope, access, null, request);
    }

    private static IResult? Refusal(ClientAdmissions.Admitted admitted) => admitted switch
    {
        ClientAdmissions.Admitted.No => Refused(Errors.UnauthorizedClient, "The client isn't issued a token here just now."),
        ClientAdmissions.Admitted.Unanswered => Refused(Errors.TemporarilyUnavailable, "Whether the client is issued a token couldn't be decided just now; try again."),
        _ => null,
    };

    private static IResult ClientToken(string id, Caller kind, string? scope, IEnumerable<string> access, Guid? row, OpenIddictRequest request)
    {
        var claims = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role)
            .SetClaim(Claims.Subject, id)
            .SetClaim(LeveeClaims.Caller, LeveeClaims.Of(kind));
        if (scope is not null)
        {
            claims.SetClaim(LeveeClaims.Scope, scope);
        }
        foreach (var word in access)
        {
            claims.AddClaim(LeveeClaims.Access, word);
        }
        if (row is { } registered)
        {
            // What the Host and introspection read the row by as the token is used.
            claims.SetClaim(RegisteredClientUnit.RegisteredProperty, registered.ToString());
        }
        claims.SetScopes(request.GetScopes()).SetResources(LeveeIdentityServiceCollectionExtensions.Audience);
        claims.SetDestinations(c => c.Type is Claims.Subject or LeveeClaims.Caller or LeveeClaims.Scope or LeveeClaims.Access or RegisteredClientUnit.RegisteredProperty
            ? [Destinations.AccessToken] : []);
        return Results.SignIn(new ClaimsPrincipal(claims), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    // Signs out at once only for a client that names who it's signing out (the ID token it was given) and names who's signed in
    // here; anything else (a link another site sent) asks first, on a form of the provider's own.
    private static async Task<IResult> EndSessionAsync(HttpContext http, SignInMethods methods, IOpenIddictApplicationManager applications)
    {
        var cookie = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (cookie.Principal is { } signedIn)
        {
            var hint = (await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)).Principal;
            var who = signedIn.FindFirstValue(http.RequestServices.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.UserIdClaimType);
            var session = cookie.Properties?.Items.TryGetValue(Accounts.SignInId, out var id) == true ? id : null;
            // A hint OpenIddict refused only for its entry (the web revoked the session first) still names its subject, held to its client.
            var named = hint?.GetClaim(Claims.Subject) is { } subject ? (subject, hint.GetClaim(LeveeClaims.SessionId)) : await EndSessionHint.BoundAsync(http, applications);
            // A hint naming another sign-in of the same account (an earlier one, ended) signs this one out only once asked.
            if (named is not var (hinted, hintedSession) || hinted != who || hintedSession is not null && hintedSession != session)
            {
                if (!methods.Any)
                {
                    return Refused(Errors.InvalidRequest, "Signing out here names who's signing out.");
                }
                var back = http.Request.PathBase + http.Request.Path + (http.Request.HasFormContentType
                    ? QueryString.Create(http.Request.Form.AsEnumerable()) : http.Request.QueryString);
                return Results.Redirect(SignInPages.Logout + QueryString.Create("returnUrl", back.ToString()));
            }
            await http.SignOutAsync(IdentityConstants.ApplicationScheme);
            PendingLogin.End(http);
        }
        return Results.SignOut(new() { RedirectUri = "/" }, [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
    }

    private static IResult Refused(string error, string description) =>
        Results.Forbid(new(new Dictionary<string, string?>
        {
            [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
            [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
        }), [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
}

/// <summary>
/// The provider's sign-in a token comes from: its session id (the cookie's sign-in, or a device's approval), how it was proved,
/// and the external login that proved it, kept in the code and the refresh token so every issuance asks the app with them.
/// </summary>
internal sealed record Proof(string Session, string Method, string? Login)
{
    public SignInAttempt Attempt(string subject, string client) => new(subject, client, Method, SignInEvidence.Read(Login));

    /// <summary>The cookie's sign-in, as authorizing or approving a device reads it.</summary>
    public static Proof Of(AuthenticateResult cookie, bool guest)
    {
        var items = cookie.Properties?.Items;
        return new(items?.TryGetValue(Accounts.SignInId, out var id) == true && !string.IsNullOrEmpty(id) ? id : Guid.NewGuid().ToString("N"),
            guest ? Accounts.GuestMethod : Accounts.Proved(cookie)?.Method ?? "",
            items?.TryGetValue(SignInEvidence.Login, out var login) == true ? login : null);
    }

    /// <summary>
    /// A code's or a refresh token's, as it was issued; one issued before Levee kept a session id takes its authorization's,
    /// so two replicas refreshing it at once agree.
    /// </summary>
    public static Proof Of(ClaimsPrincipal issued, bool guest) =>
        new(issued.GetClaim(LeveeClaims.SessionId) is { Length: > 0 } session ? session : issued.GetAuthorizationId() ?? Guid.NewGuid().ToString("N"),
            guest ? Accounts.GuestMethod : issued.GetClaim(SignInEvidence.Method) ?? "",
            issued.GetClaim(SignInEvidence.Login));
}
