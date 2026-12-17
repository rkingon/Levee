using System.Collections.Immutable;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// A third-party client the platform's staff connect: asked on the consent page for words the resource offers staff, each a
/// mutation's never selected for them; kept as a permanent authorization bound to the grant they signed in under, the deadline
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
    /// <paramref name="proof"/>'s sign-in at <paramref name="authenticated"/>), under the platform's <paramref name="grant"/>:
    /// asks their consent, or, answering it, grants it.
    /// </summary>
    public async Task<IResult> AuthorizeStaffAsync(HttpContext http, OpenIddictRequest request, object application, IdentityUser user, Proof proof,
        DateTimeOffset? authenticated, Guid grant)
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
        var id = await store.AskAsync(subject, clientId, original, [], ct);
        return Results.Redirect(http.Request.PathBase + SignInPages.Of(http).Consent + QueryString.Create("id", id.ToString()));
    }

    /// <summary>Whether any operation declaring <paramref name="word"/> writes: such a word is never offered or selected for staff by default.</summary>
    public bool Mutates(string word) => catalog.All.Any(o => o.Access == word && !o.ReadOnly);

    private async Task<IResult> AnswerStaffAsync(HttpContext http, OpenIddictRequest request, object application, string subject, string clientId, Resource resource,
        IReadOnlyDictionary<string, string> original, Proof proof, DateTimeOffset authenticated, Guid grant, CancellationToken ct)
    {
        if (!await antiforgery.IsRequestValidAsync(http) || !Guid.TryParse((string?)http.Request.Form[ThirdParty.ConsentField], out var id)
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
        var connections = Connections;
        var deadline = connections.Deadline(authenticated);
        if (deadline <= time.GetUtcNow())
        {
            return IdentityEndpoints.Refused(Errors.AccessDenied, "Your sign-in is older than a connection lasts; sign in again.");
        }
        var authorization = await GrantStaffAsync(application, subject, clientId, resource, selected, new StaffTerms(grant, resource.Id, authenticated, deadline, connections.Lasting is not null), ct);
        await store.UsedAsync(clientId, ct);
        return Results.SignIn(await StaffPrincipalAsync(subject, clientId, resource.Id, selected, Asked(request.GetScopes()), authorization, grant, proof with { Here = true },
                authenticated, deadline, connections.Lasting is not null),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// The connection kept: a permanent authorization of the staff member's for the client and the resource, bound to the grant,
    /// the deadline and whether it refreshes, replacing the one before it and everything issued under that.
    /// </summary>
    private async Task<string> GrantStaffAsync(object application, string subject, string clientId, Resource resource, IReadOnlyList<string> words,
        StaffTerms terms, CancellationToken ct)
    {
        var applicationId = await applications.GetIdAsync(application, ct);
        await using var turn = await store.TurnAsync($"{subject}\n{clientId}\nstaff\n{resource.Id}", ct);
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
        descriptor.Properties[ThirdParty.GrantProperty] = JsonSerializer.SerializeToElement(terms.Grant.ToString());
        descriptor.Properties[ThirdParty.ResourceProperty] = JsonSerializer.SerializeToElement(terms.Resource);
        descriptor.Properties[ThirdParty.SignedInProperty] = JsonSerializer.SerializeToElement(terms.SignedIn.ToUnixTimeSeconds());
        descriptor.Properties[ThirdParty.DeadlineProperty] = JsonSerializer.SerializeToElement(terms.Deadline.ToUnixTimeSeconds());
        descriptor.Properties[ThirdParty.RefreshProperty] = JsonSerializer.SerializeToElement(terms.Refreshes);
        var made = await authorizations.CreateAsync(descriptor, ct);
        return (await authorizations.GetIdAsync(made, ct))!;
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
        var terms = StaffTerms.Of(await authorizations.GetPropertiesAsync(authorization, ct));
        var standing = terms?.Now(options.ThirdParty?.StaffConnections);
        if (terms is null || standing is not var (deadline, refreshes) || deadline <= now || terms.Grant != grant || terms.Resource != resource
            || terms.SignedIn.ToUnixTimeSeconds() != signedIn || refreshing && !refreshes || !refreshing && issued.GetClaim(LoginProofs.Claim) != "1")
        {
            await RevokeAsync(authorization, ct);
            return IdentityEndpoints.Refused(Errors.InvalidGrant, "The connection this token carries no longer holds; sign in again to connect.");
        }
        if (request.GetResources() is var named && (named.Length > 1 || named.Length == 1 && named[0] != resource))
        {
            return IdentityEndpoints.Refused(Errors.InvalidTarget, "The token is for the resource it was connected for.");
        }
        var words = issued.GetClaims(LeveeClaims.Access);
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
        return Results.SignIn(await StaffPrincipalAsync(user.Id, clientId, resource, words, protocol, id, grant, Proof.Of(issued, guest: false) with { Here = !refreshing },
                terms.SignedIn, deadline, refreshes),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;

    /// <summary>
    /// A staff delegate's token's claims: the staff member, the client, the words, the grant, for the one resource; when they
    /// signed in, which bounds the connection. Each token lasts the connection's <see cref="LeveeStaffConnections.Duration"/> at
    /// most and never past its deadline; a refresh token only where it refreshes, lasting to the deadline.
    /// </summary>
    private async Task<ClaimsPrincipal> StaffPrincipalAsync(string subject, string clientId, string resource, IEnumerable<string> words, ImmutableArray<string> protocol,
        string authorization, Guid grant, Proof proof, DateTimeOffset authenticated, DateTimeOffset deadline, bool refreshes)
    {
        var claims = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role)
            .SetClaim(Claims.Subject, subject)
            .SetClaim(LeveeClaims.Caller, LeveeClaims.Of(Caller.StaffDelegate))
            .SetClaim(LeveeClaims.Client, clientId)
            .SetClaim(StaffUnit.Claim, grant.ToString())
            .SetClaim(SignInEvidence.Method, proof.Method)
            .SetClaim(LeveeClaims.SessionId, authorization)
            .SetClaim(Claims.AuthenticationTime, authenticated.ToUnixTimeSeconds());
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
        var left = deadline - time.GetUtcNow();
        var connections = Connections;
        claims.SetAccessTokenLifetime(connections.Duration < left ? connections.Duration : left);
        if (refreshes)
        {
            claims.SetRefreshTokenLifetime(left);
        }
        claims.SetScopes([.. words.Distinct(StringComparer.Ordinal), .. protocol, .. refreshes ? [Scopes.OfflineAccess] : Array.Empty<string>()])
            .SetResources(resource).SetAuthorizationId(authorization);
        claims.SetDestinations(c => c.Type switch
        {
            Claims.Subject or LeveeClaims.Caller or LeveeClaims.Client or LeveeClaims.Access or StaffUnit.Claim => [Destinations.AccessToken],
            LeveeClaims.SessionId or Claims.AuthenticationTime => [Destinations.IdentityToken],
            _ => [],
        });
        return new ClaimsPrincipal(claims);
    }
}
