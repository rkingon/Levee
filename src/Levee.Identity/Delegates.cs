using System.Collections.Immutable;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// A third-party client acting for a member who consented to it: asked on the consent page, the member's choice of partition
/// and the words they hold there, kept as a permanent authorization, and issued as a delegate's token for one resource.
/// </summary>
internal sealed class Delegates(ThirdPartyStore store, ThirdPartyResources resources, Dispatcher dispatcher, IOpenIddictApplicationManager applications,
    IOpenIddictAuthorizationManager authorizations, IOpenIddictTokenManager tokens, UserManager<IdentityUser> users, IAntiforgery antiforgery,
    Microsoft.Extensions.Options.IOptions<IdentityOptions> identity)
{
    // The fields the consent page adds to the request it posts back; the words, the server's own, kept with it and posted back.
    /// <summary>The consent ask a grant answered, so the same answer asked again finds its grant.</summary>
    private const string AskProperty = "levee_consent_ask";

    private static readonly string[] Answer = [ThirdParty.ConsentField, ThirdParty.DecisionField, ThirdParty.PartitionField, "__RequestVerificationToken"];

    /// <summary>
    /// An authorization request of a third-party client, from a member signed in here (<paramref name="user"/>, by
    /// <paramref name="proof"/>'s sign-in): asks their consent, or, answering it, grants it.
    /// </summary>
    /// <param name="move">
    /// The guest's move the member's sign-in carries, if it does: their consent is its last step, so the move is made once they
    /// allow it and everything else that could refuse has answered (<paramref name="moving"/>), before the grant.
    /// </param>
    public async Task<IResult> AuthorizeAsync(HttpContext http, OpenIddictRequest request, object application, IdentityUser user, Proof proof, DateTimeOffset? authenticated,
        string? move = null, Func<Guid, CancellationToken, Task<IResult?>>? moving = null)
    {
        var ct = http.RequestAborted;
        if (request.GetResources() is not [var named] || resources.Find(named) is not { } resource)
        {
            return IdentityEndpoints.Refused(Errors.InvalidTarget, "Name the one resource the token is for (resource), as its metadata gives it.");
        }
        var asked = Words(request.GetScopes());
        var words = asked.IsEmpty ? [.. resource.Mark.Access] : asked;
        if (words.FirstOrDefault(w => !resource.Mark.Access.Contains(w, StringComparer.Ordinal)) is { } unknown)
        {
            return IdentityEndpoints.Refused(Errors.InvalidScope, $"'{unknown}' isn't an access word {resource.Mark.Name} takes.");
        }
        var subject = await users.GetUserIdAsync(user);
        var clientId = request.ClientId!;
        var original = Original(http);
        if (http.Request.HasFormContentType && http.Request.Form.TryGetValue(ThirdParty.ConsentField, out var answered))
        {
            return await AnswerAsync(http, request, application, subject, clientId, resource, original, answered.ToString(), proof, authenticated, move, moving, ct);
        }
        original[ThirdParty.WordsField] = string.Join(' ', words);
        IReadOnlyList<Membership> partitions;
        try
        {
            partitions = await dispatcher.MemberPartitionsAsync(subject, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return IdentityEndpoints.Refused(Errors.TemporarilyUnavailable, "Your memberships couldn't be read; try again.");
        }
        if (partitions.Count == 0)
        {
            return IdentityEndpoints.Refused(Errors.AccessDenied, "You're a member of no partition a client could act in.");
        }
        var id = await store.AskAsync(subject, clientId, original, [.. partitions.Select(p => p.Partition)], ct);
        var page = QueryString.Create("id", id.ToString());
        return Results.Redirect(http.Request.PathBase + ThirdParty.ConsentPage + (move is null ? page : page.Add(GuestMoveFlow.Parameter, move)));
    }

    private async Task<IResult> AnswerAsync(HttpContext http, OpenIddictRequest request, object application, string subject, string clientId, Resource resource,
        IReadOnlyDictionary<string, string> original, string answered, Proof proof, DateTimeOffset? authenticated, string? move,
        Func<Guid, CancellationToken, Task<IResult?>>? moving, CancellationToken ct)
    {
        // Answered once: Allow and Deny meet on the ask, and an Allow asked again for the same move (a reload past a move not
        // settled, or a stop after it) is that Allow.
        var allowed = (string?)http.Request.Form[ThirdParty.DecisionField] == "allow";
        if (!await antiforgery.IsRequestValidAsync(http) || !Guid.TryParse(answered, out var id)
            || await store.AnswerAsync(id, subject, allowed, allowed ? (string?)http.Request.Form[ThirdParty.PartitionField] : null, move, ct) is not { } consent
            || consent.ClientId != clientId || !Same(consent.Request, original))
        {
            return IdentityEndpoints.Refused(Errors.AccessDenied, "That consent isn't one waiting for your answer.");
        }
        // Exactly the words the page showed, as they were resolved when it was asked, and still the resource's own.
        ImmutableArray<string> words = [.. (consent.Request.GetValueOrDefault(ThirdParty.WordsField) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        if (words.IsEmpty || words.Any(w => !resource.Mark.Access.Contains(w, StringComparer.Ordinal)))
        {
            return IdentityEndpoints.Refused(Errors.InvalidScope, $"{resource.Mark.Name} no longer takes what was asked; start again.");
        }
        if (!allowed)
        {
            // Refused before it moved: the guest the sign-in carried stays as it was.
            if (move is not null)
            {
                await http.RequestServices.GetRequiredService<GuestMoveStore>().CancelAsync(move, ct);
                GuestMoveFlow.End(http, move);
            }
            return IdentityEndpoints.Refused(Errors.AccessDenied, "The member didn't allow it.");
        }
        var partition = (string?)http.Request.Form[ThirdParty.PartitionField];
        if (partition is null || !consent.Partitions.Contains(partition, StringComparer.Ordinal))
        {
            return IdentityEndpoints.Refused(Errors.AccessDenied, "The partition chosen wasn't one offered.");
        }
        IReadOnlySet<string>? held;
        try
        {
            held = await dispatcher.MemberGrantsAsync(subject, partition, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return IdentityEndpoints.Refused(Errors.TemporarilyUnavailable, "Your membership couldn't be read; try again.");
        }
        if (held is null)
        {
            return IdentityEndpoints.Refused(Errors.AccessDenied, "You're no longer a member there.");
        }
        if (words.Where(w => !held.Contains(w)).ToList() is { Count: > 0 } beyond)
        {
            return IdentityEndpoints.Refused(Errors.InvalidScope,
                $"{LeveeErrors.AccessBeyondIssuer}: no role you hold there grants {string.Join(", ", beyond)}, so you can't let a client do it.");
        }
        if (moving is not null && await moving(consent.Id, ct) is { } unmoved)
        {
            return unmoved;
        }
        if (await GrantAsync(application, subject, clientId, partition, resource, words, consent.Id, ct) is not { } authorization)
        {
            return IdentityEndpoints.Refused(Errors.AccessDenied, "That consent was revoked since it was given.");
        }
        await store.UsedAsync(clientId, ct);
        // The request is the one the consent was asked for (Same, above), so the protocol scopes it names are those it asked with.
        return Results.SignIn(await PrincipalAsync(subject, partition, clientId, resource.Id, words, Asked(request.GetScopes()), authorization, proof, authenticated),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// The consent kept: a permanent authorization of the member's for the client, the partition and the resource, replacing
    /// the one before it and everything issued under that, one at a time on every replica.
    /// </summary>
    private async Task<string?> GrantAsync(object application, string subject, string clientId, string partition, Resource resource,
        ImmutableArray<string> words, Guid asked, CancellationToken ct)
    {
        var applicationId = await applications.GetIdAsync(application, ct);
        await using var turn = await store.TurnAsync($"{subject}\n{clientId}\n{partition}\n{resource.Id}", ct);
        List<object> replaced = [];
        // The grant this same answer made already (asked again after a stop): that one, never replaced by its own retry, nor made
        // again once it's revoked.
        await foreach (var answered in authorizations.FindAsync(subject, applicationId, status: null, AuthorizationTypes.Permanent, scopes: null, ct))
        {
            if (Text(await authorizations.GetPropertiesAsync(answered, ct), AskProperty) == asked.ToString())
            {
                return await authorizations.HasStatusAsync(answered, Statuses.Valid, ct) ? (await authorizations.GetIdAsync(answered, ct))! : null;
            }
        }
        await foreach (var earlier in authorizations.FindAsync(subject, applicationId, Statuses.Valid, AuthorizationTypes.Permanent, scopes: null, ct))
        {
            var properties = await authorizations.GetPropertiesAsync(earlier, ct);
            if (Text(properties, ThirdParty.ScopeProperty) == partition && Text(properties, ThirdParty.ResourceProperty) == resource.Id)
            {
                replaced.Add(earlier);
            }
        }
        // Revoked once the read is done: an update while its rows are still being read never saves.
        foreach (var earlier in replaced)
        {
            await RevokeAsync(earlier, ct);
        }
        var descriptor = new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = applicationId, Subject = subject, Status = Statuses.Valid, Type = AuthorizationTypes.Permanent,
            CreationDate = DateTimeOffset.UtcNow,
        };
        descriptor.Scopes.UnionWith(words);
        descriptor.Properties[ThirdParty.ScopeProperty] = JsonSerializer.SerializeToElement(partition);
        descriptor.Properties[ThirdParty.ResourceProperty] = JsonSerializer.SerializeToElement(resource.Id);
        descriptor.Properties[AskProperty] = JsonSerializer.SerializeToElement(asked.ToString());
        var made = await authorizations.CreateAsync(descriptor, ct);
        return (await authorizations.GetIdAsync(made, ct))!;
    }

    /// <summary>
    /// A consent revoked: its authorization, and every token issued under it. Throws when the authorization's row doesn't say
    /// so afterwards, so nothing reports a consent revoked that still holds.
    /// </summary>
    public async Task RevokeAsync(object authorization, CancellationToken ct)
    {
        var id = await authorizations.GetIdAsync(authorization, ct) ?? throw new InvalidOperationException("An authorization has no id.");
        if (!await authorizations.TryRevokeAsync(authorization, ct) && await store.ValidAsync(id, ct))
        {
            throw new InvalidOperationException($"The consent {id} couldn't be revoked; it still holds.");
        }
        await tokens.RevokeByAuthorizationIdAsync(id, ct);
    }

    /// <summary>
    /// A delegate's code or refresh token, redeemed: honored while its consent is, its member still a member of its partition,
    /// and the token asked for its own resource; a refresh asking for fewer words is issued only those.
    /// </summary>
    public async Task<IResult> RedeemAsync(OpenIddictRequest request, ClaimsPrincipal issued, IdentityUser user, CancellationToken ct)
    {
        if (issued.GetAuthorizationId() is not { } id || !await store.ValidAsync(id, ct)
            || issued.GetClaim(LeveeClaims.Scope) is not { } partition || issued.GetClaim(LeveeClaims.Client) is not { } clientId
            || issued.GetResources() is not [var resource] || clientId != request.ClientId)
        {
            return IdentityEndpoints.Refused(Errors.InvalidGrant, "The consent this token carries no longer holds.");
        }
        if (request.GetResources() is var named && (named.Length > 1 || named.Length == 1 && named[0] != resource))
        {
            return IdentityEndpoints.Refused(Errors.InvalidTarget, "The token is for the resource it was consented for.");
        }
        IReadOnlySet<string>? held;
        try
        {
            held = await dispatcher.MemberGrantsAsync(issued.GetClaim(Claims.Subject)!, partition, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return IdentityEndpoints.Refused(Errors.TemporarilyUnavailable, "The membership couldn't be read; try again.");
        }
        if (held is null)
        {
            // No longer a member there: the consent goes, and every token issued under it.
            if (await authorizations.FindByIdAsync(id, ct) is { } authorization)
            {
                await RevokeAsync(authorization, ct);
            }
            return IdentityEndpoints.Refused(Errors.InvalidGrant, "The member who consented is no longer a member there.");
        }
        var words = issued.GetClaims(LeveeClaims.Access);
        var protocol = Asked(issued.GetScopes());
        // A refresh that names its scope is issued only what it names, as OpenIddict narrows the access token's scope to it; naming
        // none of the words leaves nothing to issue.
        if (request.IsRefreshTokenGrantType() && request.Scope is not null)
        {
            words = [.. words.Intersect(request.GetScopes(), StringComparer.Ordinal)];
            protocol = [.. protocol.Intersect(request.GetScopes(), StringComparer.Ordinal)];
            if (words.IsEmpty)
            {
                return IdentityEndpoints.Refused(Errors.InvalidScope, "Ask for at least one of the access words the consent granted.");
            }
        }
        await store.UsedAsync(clientId, ct);
        var authenticated = long.TryParse(issued.GetClaim(Claims.AuthenticationTime), out var at) ? DateTimeOffset.FromUnixTimeSeconds(at) : (DateTimeOffset?)null;
        return Results.SignIn(await PrincipalAsync(user.Id, partition, clientId, resource, words, protocol, id, Proof.Of(issued, guest: false), authenticated),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// A delegate's token's claims: the member, the partition, the client, the words; for the one resource. How the member's
    /// sign-in was proved rides in the code and the refresh token, for the app's decision at every issuance. With <c>openid</c>
    /// granted, an identity token too, naming the member by <c>sub</c> alone, when they signed in, and as its session the
    /// consent, never the browser's sign-in, which is what the delegate's session is; <c>profile</c> adds nothing.
    /// </summary>
    private async Task<ClaimsPrincipal> PrincipalAsync(string subject, string partition, string clientId,
        string resource, IEnumerable<string> words, ImmutableArray<string> protocol, string authorization, Proof proof, DateTimeOffset? authenticated)
    {
        var claims = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role)
            .SetClaim(Claims.Subject, subject)
            .SetClaim(LeveeClaims.Caller, LeveeClaims.Of(Caller.Delegate))
            .SetClaim(LeveeClaims.Scope, partition)
            .SetClaim(LeveeClaims.Client, clientId)
            .SetClaim(SignInEvidence.Method, proof.Method);
        if (proof.Login is { } login)
        {
            claims.SetClaim(SignInEvidence.Login, login);
        }
        // A sid that's no browser sign-in's, so its identity token, as a sign-out's hint, matches none on any provider's version.
        claims.SetClaim(LeveeClaims.SessionId, authorization);
        if (authenticated is { } at)
        {
            claims.SetClaim(Claims.AuthenticationTime, at.ToUnixTimeSeconds());
        }
        var granted = words.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        foreach (var word in granted)
        {
            claims.AddClaim(LeveeClaims.Access, word);
        }
        if (users.SupportsUserSecurityStamp && await users.FindByIdAsync(subject) is { } user)
        {
            claims.SetClaim(identity.Value.ClaimsIdentity.SecurityStampClaimType, await users.GetSecurityStampAsync(user));
        }
        // Kept going by refresh tokens whether or not the client asked for offline_access: a connector reconnects for weeks.
        claims.SetScopes([.. granted, .. protocol, Scopes.OfflineAccess]).SetResources(resource).SetAuthorizationId(authorization);
        claims.SetDestinations(c => c.Type switch
        {
            Claims.Subject or LeveeClaims.Caller or LeveeClaims.Scope or LeveeClaims.Client or LeveeClaims.Access => [Destinations.AccessToken],
            LeveeClaims.SessionId or Claims.AuthenticationTime => [Destinations.IdentityToken],
            _ => [],
        });
        return new ClaimsPrincipal(claims);
    }

    // The authorization request as the client sent it, without the consent's own fields or a prompt the sign-in answered.
    private static Dictionary<string, string> Original(HttpContext http) =>
        (http.Request.HasFormContentType ? http.Request.Form.AsEnumerable() : http.Request.Query.AsEnumerable())
            .Where(p => !Answer.Contains(p.Key, StringComparer.Ordinal) && p.Key != Parameters.Prompt)
            .ToDictionary(p => p.Key, p => p.Value.ToString(), StringComparer.Ordinal);

    // The access words a request names, the protocol's scopes beside them taken out.
    private static ImmutableArray<string> Words(ImmutableArray<string> scopes) => [.. scopes.Where(s => !ThirdParty.Protocol.Contains(s, StringComparer.Ordinal))];

    // The OpenID Connect scopes a request names, which the client is granted as it asked; offline_access is every delegate's.
    private static ImmutableArray<string> Asked(ImmutableArray<string> scopes) => [.. scopes.Where(s => s is Scopes.OpenId or Scopes.Profile).Distinct(StringComparer.Ordinal)];

    private static bool Same(IReadOnlyDictionary<string, string> kept, IReadOnlyDictionary<string, string> posted) =>
        kept.Count == posted.Count && kept.All(p => posted.TryGetValue(p.Key, out var value) && value == p.Value);

    private static string? Text(ImmutableDictionary<string, JsonElement> properties, string name) =>
        properties.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
