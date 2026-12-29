using System.Collections.Immutable;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// A third-party client the platform's staff connect: asked on the consent page for words the resource offers staff, a write
/// never selected for them on a first connection; kept as a permanent authorization bound to the grant they signed in under, the deadline
/// their fresh sign-in set and whether it refreshes; issued as a staff delegate's token for one resource.
/// </summary>
internal sealed partial class Delegates
{
    /// <summary>Whether the app takes connections of its staff's.</summary>
    public bool TakesStaff => options.ThirdParty?.StaffConnections is not null;

    private LeveeStaffConnections Connections => options.ThirdParty?.StaffConnections
        ?? throw new InvalidOperationException("The app takes no connections of its staff's.");

    /// <summary>
    /// An authorization request of a third-party client, from staff signed in here for it (<paramref name="user"/>, by
    /// <paramref name="proof"/>'s sign-in at <paramref name="authenticated"/>, made for <paramref name="attempt"/>), under the
    /// platform's <paramref name="grant"/>: asks their consent, one per attempt, or, answering it, grants it. Null where that
    /// sign-in was spent on a consent answered or let lapse: a fresh one is asked for.
    /// </summary>
    public async Task<IResult?> AuthorizeStaffAsync(HttpContext http, OpenIddictRequest request, object application, IdentityUser user, Proof proof,
        Guid attempt, DateTimeOffset? authenticated, Guid grant)
    {
        var ct = http.RequestAborted;
        if (request.GetResources() is not [var named] || resources.Find(named) is not { } resource)
        {
            return IdentityEndpoints.Refused(Errors.InvalidTarget, "Name the one resource the token is for (resource), as its metadata gives it.");
        }
        if (resource.Staff.Length == 0)
        {
            return IdentityEndpoints.Refused(Errors.AccessDenied, $"{resource.Mark.Name} offers staff nothing a client could be connected for.");
        }
        if (authenticated is not { } at)
        {
            return IdentityEndpoints.Refused(Errors.AccessDenied, "Sign in again to connect a client.");
        }
        // What the resource offers members alone is no staff connection's: a client asking every word its metadata lists asks the rest.
        var listed = Words(request.GetScopes());
        ImmutableArray<string> asked = [.. listed.Where(w => resource.Staff.Contains(w, StringComparer.Ordinal) || !resource.Mark.Access.Contains(w, StringComparer.Ordinal))];
        if (asked.IsEmpty && !listed.IsEmpty)
        {
            return IdentityEndpoints.Refused(Errors.InvalidScope, $"Every word asked is one {resource.Mark.Name} offers members alone.");
        }
        if (asked.FirstOrDefault(w => !resource.Staff.Contains(w, StringComparer.Ordinal)) is { } unknown)
        {
            return IdentityEndpoints.Refused(Errors.InvalidScope, $"'{unknown}' isn't an access word {resource.Mark.Name} offers staff.");
        }
        // Asked nothing, a client is offered what staff only read: a mutation is offered only when it's asked for, and selected only by hand.
        ImmutableArray<string> offered = asked.IsEmpty ? [.. resource.Staff.Where(w => !Mutates(w))] : asked;
        if (offered.IsEmpty)
        {
            return IdentityEndpoints.Refused(Errors.InvalidScope, $"Name the access words the client asks for: {resource.Mark.Name} offers staff no read alone.");
        }
        var subject = await users.GetUserIdAsync(user);
        var clientId = request.ClientId!;
        var original = Original(http);
        if (ThirdParty.Answering(http))
        {
            return await AnswerStaffAsync(http, request, application, subject, clientId, resource, original, proof, at, grant, ct);
        }
        original[ThirdParty.WordsField] = string.Join(' ', offered);
        original[ThirdParty.StaffField] = grant.ToString();
        // One consent per sign-in made for it: asked again, the same one, still waiting; once answered, its sign-in is spent.
        if (!await store.AskOnceAsync(ConsentOf(attempt), subject, clientId, original, ct))
        {
            return null;
        }
        return Results.Redirect(http.Request.PathBase + SignInPages.Of(http).Consent + QueryString.Create("id", ConsentOf(attempt).ToString()));
    }

    // The consent a sign-in's proof asks for: the attempt its protected proof carries, so no other sign-in's request, and no other
    // spelling of the same proof, names another.
    private static Guid ConsentOf(Guid attempt) =>
        new(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("levee_staff_consent:" + attempt.ToString("N"))).AsSpan(0, 16));

    /// <summary>Whether any operation declaring <paramref name="word"/> writes: such a word is never offered or selected for staff by default.</summary>
    public bool Mutates(string word) => catalog.All.Any(o => o.Access == word && !o.ReadOnly);

    private async Task<IResult> AnswerStaffAsync(HttpContext http, OpenIddictRequest request, object application, string subject, string clientId, Resource resource,
        IReadOnlyDictionary<string, string> original, Proof proof, DateTimeOffset authenticated, Guid grant, CancellationToken ct)
    {
        if (!await antiforgery.IsRequestValidAsync(http))
        {
            return await UnverifiedAsync(http, subject, clientId, original, ct);
        }
        if (!Guid.TryParse((string?)http.Request.Form[ThirdParty.ConsentField], out var id)
            || await store.AnswerAsync(id, subject, ct) is not { } consent
            || consent.ClientId != clientId || !Same(consent.Request, original))
        {
            return IdentityEndpoints.Refused(Errors.AccessDenied, "That consent isn't one waiting for your answer.");
        }
        // The grant and the words are the row's, as they were when it was asked; the grant still the one the sign-in holds now.
        if (consent.Request.GetValueOrDefault(ThirdParty.StaffField) != grant.ToString())
        {
            return IdentityEndpoints.Refused(Errors.AccessDenied, "Your staff grant changed since you were asked; start again.");
        }
        ImmutableArray<string> offered = [.. (consent.Request.GetValueOrDefault(ThirdParty.WordsField) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        if (offered.IsEmpty || offered.Any(w => !resource.Staff.Contains(w, StringComparer.Ordinal)))
        {
            return IdentityEndpoints.Refused(Errors.InvalidScope, $"{resource.Mark.Name} no longer offers staff what was asked; start again.");
        }
        if ((string?)http.Request.Form[ThirdParty.DecisionField] != ConsentState.Allow)
        {
            return IdentityEndpoints.Refused(Errors.AccessDenied, "The staff member didn't allow it.");
        }
        var selected = http.Request.Form[ThirdParty.WordField].OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (selected.Count == 0)
        {
            return IdentityEndpoints.Refused(Errors.InvalidScope, "Select at least one thing the client may do.");
        }
        if (selected.FirstOrDefault(w => !offered.Contains(w, StringComparer.Ordinal)) is { } beyond)
        {
            return IdentityEndpoints.Refused(Errors.InvalidScope, $"'{beyond}' wasn't offered.");
        }
        // A write is granted only from a page that showed it as one: ticked while it read, it's selected again.
        var shown = ConsentShown.Of(http, id, (await applications.GetIdAsync(application, ct))!);
        if (selected.FirstOrDefault(w => Mutates(w) && !shown.Contains(w)) is { } unshown)
        {
            return IdentityEndpoints.Refused(Errors.InvalidScope, $"'{unshown}' changes data, which the page you answered didn't show; start again.");
        }
        var terms = StaffTerms.Granted(grant, resource.Id, authenticated, Connections);
        if (terms.Deadline <= time.GetUtcNow())
        {
            return IdentityEndpoints.Refused(Errors.AccessDenied, "Your sign-in is older than a connection lasts; sign in again.");
        }
        var authorization = await GrantStaffAsync(application, subject, clientId, resource, selected, [.. selected.Where(shown.Contains)], terms, ct);
        return Results.SignIn(await StaffPrincipalAsync(subject, clientId, selected, Asked(request.GetScopes()), authorization, proof with { Here = true }, terms),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// The connection kept: a permanent authorization of the staff member's for the client and the resource, bound to the grant,
    /// the deadline and whether it refreshes, replacing the one before it and everything issued under that.
    /// </summary>
    private async Task<string> GrantStaffAsync(object application, string subject, string clientId, Resource resource, IReadOnlyList<string> words,
        ImmutableArray<string> writes, StaffTerms terms, CancellationToken ct)
    {
        var applicationId = await applications.GetIdAsync(application, ct);
        // One change at a time to the client's staff connections, the sweep forgetting it included: it's used from here, so the
        // sweep, under the same turn, finds it used, or forgot it before, and this finds no client.
        await using var turn = await store.TurnAsync(ThirdPartyStore.StaffTurn(clientId), ct);
        await store.UsedAsync(clientId, ct);
        List<object> replaced = [];
        await foreach (var earlier in authorizations.FindAsync(subject, applicationId, Statuses.Valid, AuthorizationTypes.Permanent, scopes: null, ct))
        {
            var properties = await authorizations.GetPropertiesAsync(earlier, ct);
            if (properties.ContainsKey(ThirdParty.GrantProperty) && Text(properties, ThirdParty.ResourceProperty) == resource.Id)
            {
                replaced.Add(earlier);
            }
        }
        foreach (var earlier in replaced)
        {
            await RevokeAsync(earlier, ct);
        }
        var descriptor = new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = applicationId, Subject = subject, Status = Statuses.Valid, Type = AuthorizationTypes.Permanent,
            CreationDate = time.GetUtcNow(),
        };
        descriptor.Scopes.UnionWith(words);
        foreach (var (name, value) in terms.Properties())
        {
            descriptor.Properties[name] = value;
        }
        var made = await authorizations.CreateAsync(descriptor, ct);
        var id = (await authorizations.GetIdAsync(made, ct))!;
        // Where its calls hold it: a consent without its row stands for nothing there, so one lost between the two is refused, not
        // let through. Its terms as the consent keeps them, to the second, so both read the same deadline.
        var kept = StaffTerms.Of(terms.Properties().ToImmutableDictionary(StringComparer.Ordinal))!;
        await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), new SystemPrincipal(StaffText.Matcher), "a staff connection's keeping", async (unit, token) =>
        {
            await unit.GetRequiredService<PostgresStaffConnections>().KeepAsync(id, subject, clientId, kept.Grant, kept.Resource, kept.SignedIn, kept.Deadline,
                kept.Duration, kept.Refreshes, token);
            return true;
        }, ct);
        await store.RememberAsync(new StaffChoice(subject, terms.Grant, applicationId!, resource.Id, id, [.. words], writes), ct);
        return id;
    }

    /// <summary>
    /// A staff delegate's code or refresh token, redeemed: honored while its connection is, under the grant it was issued
    /// with, before its deadline (the one bound as it was granted, or a shorter one the app sets since), for its own resource;
    /// a code only from the sign-in made for it, a refresh only while both the connection and the app still refresh it. The
    /// grant it was issued under is the one it's held to (<see cref="TokenHolds"/>), whichever matches the staff member now.
    /// </summary>
    public async Task<IResult> RedeemStaffAsync(OpenIddictRequest request, ClaimsPrincipal issued, IdentityUser user, CancellationToken ct)
    {
        if (issued.GetAuthorizationId() is not { } id || !await store.ValidAsync(id, ct) || await authorizations.FindByIdAsync(id, ct) is not { } authorization
            || issued.GetClaim(LeveeClaims.Client) is not { } clientId || clientId != request.ClientId
            || issued.GetResources() is not [var resource] || StaffUnit.HeldBy(issued) is not { } grant
            || !long.TryParse(issued.GetClaim(Claims.AuthenticationTime), NumberStyles.Integer, CultureInfo.InvariantCulture, out var signedIn))
        {
            return IdentityEndpoints.Refused(Errors.InvalidGrant, "The connection this token carries no longer holds.");
        }
        var now = time.GetUtcNow();
        var refreshing = request.IsRefreshTokenGrantType();
        // Ended for good, the connection and everything issued under it: the app no longer takes it, its token names another grant
        // or resource than it was granted under, its deadline passed, or it's refreshed where it isn't refreshed now.
        var terms = StaffTerms.Of(await authorizations.GetPropertiesAsync(authorization, ct))?.Now(options.ThirdParty?.StaffConnections);
        if (terms is null || terms.Deadline <= now || terms.Grant != grant || terms.Resource != resource
            || terms.SignedIn.ToUnixTimeSeconds() != signedIn || refreshing && !terms.Refreshes || !refreshing && issued.GetClaim(LoginProofs.Claim) != "1")
        {
            await RevokeAsync(authorization, ct);
            return IdentityEndpoints.Refused(Errors.InvalidGrant, "The connection this token carries no longer holds; sign in again to connect.");
        }
        if (request.GetResources() is var named && (named.Length > 1 || named.Length == 1 && named[0] != resource))
        {
            return IdentityEndpoints.Refused(Errors.InvalidTarget, "The token is for the resource it was connected for.");
        }
        // Never more than the staff member selected, as the connection keeps it, whatever the token being redeemed carries.
        var words = Consented(issued.GetClaims(LeveeClaims.Access), await authorizations.GetScopesAsync(authorization, ct));
        if (words.IsEmpty)
        {
            await RevokeAsync(authorization, ct);
            return IdentityEndpoints.Refused(Errors.InvalidGrant, "The connection this token carries no longer holds; sign in again to connect.");
        }
        var protocol = Asked(issued.GetScopes());
        if (refreshing && request.Scope is not null)
        {
            words = [.. words.Intersect(request.GetScopes(), StringComparer.Ordinal)];
            protocol = [.. protocol.Intersect(request.GetScopes(), StringComparer.Ordinal)];
            if (words.IsEmpty)
            {
                return IdentityEndpoints.Refused(Errors.InvalidScope, "Ask for at least one of the access words the connection granted.");
            }
        }
        await store.UsedAsync(clientId, ct);
        return Results.SignIn(await StaffPrincipalAsync(user.Id, clientId, words, protocol, id, Proof.Of(issued, guest: false) with { Here = !refreshing }, terms),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// A staff delegate's token's claims: the staff member, the client, the words, the grant, for the one resource; when they
    /// signed in, which bounds the connection. Each token lasts the duration the connection's <paramref name="terms"/> hold at
    /// most and never past their deadline; a refresh token only where they refresh, lasting to the deadline.
    /// </summary>
    private async Task<ClaimsPrincipal> StaffPrincipalAsync(string subject, string clientId, IEnumerable<string> words, ImmutableArray<string> protocol,
        string authorization, Proof proof, StaffTerms terms)
    {
        var claims = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role)
            .SetClaim(Claims.Subject, subject)
            .SetClaim(LeveeClaims.Caller, LeveeClaims.Of(Caller.StaffDelegate))
            .SetClaim(LeveeClaims.Client, clientId)
            .SetClaim(StaffUnit.Claim, terms.Grant.ToString())
            .SetClaim(SignInEvidence.Method, proof.Method)
            .SetClaim(LeveeClaims.SessionId, authorization)
            .SetClaim(Claims.AuthenticationTime, terms.SignedIn.ToUnixTimeSeconds());
        if (proof.Login is { } login)
        {
            claims.SetClaim(SignInEvidence.Login, login);
        }
        if (proof.Here)
        {
            claims.SetClaim(LoginProofs.Claim, "1");
        }
        foreach (var word in words.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            claims.AddClaim(LeveeClaims.Access, word);
        }
        if (users.SupportsUserSecurityStamp && await users.FindByIdAsync(subject) is { } user)
        {
            claims.SetClaim(identity.Value.ClaimsIdentity.SecurityStampClaimType, await users.GetSecurityStampAsync(user));
        }
        var left = terms.Deadline - time.GetUtcNow();
        claims.SetAccessTokenLifetime(terms.Duration < left ? terms.Duration : left);
        if (terms.Refreshes)
        {
            claims.SetRefreshTokenLifetime(left);
        }
        claims.SetScopes([.. words.Distinct(StringComparer.Ordinal), .. protocol, .. terms.Refreshes ? [Scopes.OfflineAccess] : Array.Empty<string>()])
            .SetResources(terms.Resource).SetAuthorizationId(authorization);
        claims.SetDestinations(c => c.Type switch
        {
            Claims.Subject or LeveeClaims.Caller or LeveeClaims.Client or LeveeClaims.Access or StaffUnit.Claim => [Destinations.AccessToken],
            LeveeClaims.SessionId or Claims.AuthenticationTime => [Destinations.IdentityToken],
            _ => [],
        });
        return new ClaimsPrincipal(claims);
    }
}
