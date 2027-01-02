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
internal sealed partial class Delegates(ThirdPartyStore store, ThirdPartyResources resources, Dispatcher dispatcher, IOpenIddictApplicationManager applications,
    IOpenIddictAuthorizationManager authorizations, IOpenIddictTokenManager tokens, UserManager<IdentityUser> users, IAntiforgery antiforgery,
    Microsoft.Extensions.Options.IOptions<IdentityOptions> identity, LeveeIdentityOptions options, OperationCatalog catalog, TimeProvider time, StaffConnectionEnds ends,
    ConsentChoices choices, IEndedPartitions ended)
{
    /// <summary>
    /// An authorization request of a third-party client, from a member signed in here (<paramref name="user"/>, by
    /// <paramref name="proof"/>'s sign-in): asks their consent, or, answering it, grants it.
    /// </summary>
    public async Task<IResult> AuthorizeAsync(HttpContext http, OpenIddictRequest request, object application, IdentityUser user, Proof proof, DateTimeOffset? authenticated)
    {
        var ct = http.RequestAborted;
        if (request.GetResources() is not [var named] || resources.Find(named) is not { } resource)
        {
            return IdentityEndpoints.Refused(Errors.InvalidTarget, "Name the one resource the token is for (resource), as its metadata gives it.");
        }
        // What the resource offers staff alone is no member's to ask: a client asking every word its metadata lists asks the rest.
        var listed = Words(request.GetScopes());
        ImmutableArray<string> asked = [.. listed.Where(w => resource.Mark.Access.Contains(w, StringComparer.Ordinal) || !resource.Staff.Contains(w, StringComparer.Ordinal))];
        if (asked.IsEmpty && !listed.IsEmpty)
        {
            return IdentityEndpoints.Refused(Errors.InvalidScope, $"Every word asked is one {resource.Mark.Name} offers staff alone.");
        }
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
            return await AnswerAsync(http, request, application, subject, clientId, resource, original, answered.ToString(), proof, authenticated, ct);
        }
        original[ThirdParty.WordsField] = string.Join(' ', words);
        ConsentReach reach;
        try
        {
            reach = await choices.ReadAsync(subject, await ConnectedAsync(subject, application, resource.Id, Offer, ct), after: null, Offer, ct, Parents);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return IdentityEndpoints.Refused(Errors.TemporarilyUnavailable, "Your memberships couldn't be read; try again.");
        }
        if (!reach.Choices.Any())
        {
            return IdentityEndpoints.Refused(Errors.AccessDenied, "You're a member of no partition a client could act in.");
        }
        original[ThirdParty.ReachField] = "1";
        // A parent's choice is never kept with the request: it's offered as each page is shown, its key never in a page an earlier
        // Host would render from this row.
        var id = await store.AskAsync(subject, clientId, original, [.. reach.Choices.Where(c => c.Level == ScopeLevel.Partition).Select(c => c.Key)], ct);
        return Results.Redirect(http.Request.PathBase + SignInPages.Of(http).Consent + QueryString.Create("id", id.ToString()));
    }

    private SubscopeOffer Offer => options.ThirdParty?.Offer ?? SubscopeOffer.PartitionAlone;

    /// <summary>Whether a member may connect a client to a whole parent of theirs (<c>t.ParentConnections()</c>).</summary>
    private bool Parents => options.ThirdParty?.Parents == true;

    /// <summary>
    /// The keys of a partition <paramref name="consent"/> offers: those offered as it was asked, as its first page of keys holds them,
    /// so one the app takes out later is offered by no request made from then on. One asked with no key to hold (a member of an
    /// organization that had no project) offers what the app does now.
    /// </summary>
    internal SubscopeOffer Offered(ConsentRequest consent)
    {
        var subscopes = consent.Partitions.Where(k => ThirdParty.ChosenParent(k) is null).Select(k => new WorkScope(k, ReadOnly: true).Subscope).Distinct(StringComparer.Ordinal).ToList();
        return subscopes.Count == 0 ? Offer : new([.. subscopes.OfType<string>()], Partition: subscopes.Contains(null));
    }

    /// <summary>
    /// The keys <paramref name="subject"/>'s consents for the client and resource act at, the latest first: what a page offers
    /// wherever it falls among the member's partitions, the latest chosen first, of those <paramref name="offer"/> holds. Past what a page pins, only partitions they still reach.
    /// </summary>
    internal async Task<IReadOnlyList<string>> ConnectedAsync(string subject, object application, string resource, SubscopeOffer offer, CancellationToken ct)
    {
        var applicationId = await applications.GetIdAsync(application, ct);
        List<(string Key, DateTimeOffset At)> connected = [];
        await foreach (var authorization in authorizations.FindAsync(subject, applicationId, Statuses.Valid, AuthorizationTypes.Permanent, scopes: null, ct))
        {
            var properties = await authorizations.GetPropertiesAsync(authorization, ct);
            if (properties.ContainsKey(ThirdParty.GrantProperty) || Text(properties, ThirdParty.ResourceProperty) != resource)
            {
                continue;
            }
            if (Granted(properties) is { } key && (ThirdParty.ChosenParent(key) is null ? offer.Holds(new WorkScope(key, ReadOnly: true)) : Parents))
            {
                connected.Add((key, await authorizations.GetCreationDateAsync(authorization, ct) ?? default));
            }
        }
        var latest = connected.OrderByDescending(c => c.At).Select(c => c.Key).Distinct(StringComparer.Ordinal).ToList();
        if (latest.Count > ConsentChoices.Pinned)
        {
            // Those the member no longer reaches never crowd out one they do.
            var partitions = await choices.ReachedAsync(subject, [.. latest.Where(k => ThirdParty.ChosenParent(k) is null).Select(k => new WorkScope(k, ReadOnly: true).Partition!).Distinct(StringComparer.Ordinal)], ct);
            latest = [.. latest.Where(k => ThirdParty.ChosenParent(k) is not null || partitions.Contains(new WorkScope(k, ReadOnly: true).Partition!))];
        }
        return latest;
    }

    /// <summary>
    /// The key a member's consent acts at, as its choice posts it: a partition's own, or a parent's (<see cref="ThirdParty.ParentChoice"/>).
    /// One naming both, or neither, is none.
    /// </summary>
    internal static string? Granted(ImmutableDictionary<string, JsonElement> properties) =>
        (Text(properties, ThirdParty.ScopeProperty), Text(properties, ThirdParty.ParentProperty)) switch
        {
            ({ Length: > 0 } partition, null) when !properties.ContainsKey(ThirdParty.ParentProperty) => partition,
            (null, { Length: > 0 } parent) when !properties.ContainsKey(ThirdParty.ScopeProperty) => ThirdParty.ParentChoice(parent),
            _ => null,
        };

    /// <summary>
    /// A consent's answer whose form doesn't verify. Its token is bound to the browser's sign-in as the page was shown; one this
    /// account still has waiting (another tab signed in again since) is its page again, its token fresh, nothing answered, as
    /// every provider page's form is (<see cref="ExpiredForms"/>). Where the request's user isn't the account the cookie
    /// presents, the Host's pipeline put another in its place (a default scheme of its own, a middleware setting it), which no
    /// person can fix by trying again.
    /// </summary>
    private async Task<IResult> UnverifiedAsync(HttpContext http, string subject, string clientId, IReadOnlyDictionary<string, string> original, CancellationToken ct)
    {
        if (users.GetUserId(http.User) != subject)
        {
            return IdentityEndpoints.Refused(Errors.AccessDenied, UserReplaced);
        }
        return Guid.TryParse((string?)http.Request.Form[ThirdParty.ConsentField], out var id)
            && await store.AskedAsync(id, subject, ct) is { } asked && asked.ClientId == clientId && Same(asked.Request, original)
            ? ExpiredForms.Again(http.Request.PathBase + SignInPages.Of(http).Consent + QueryString.Create("id", id.ToString()).Add(ExpiredForms.Marker, "1"))
            : IdentityEndpoints.Refused(Errors.AccessDenied, "That consent isn't one waiting for your answer.");
    }

    internal const string UserReplaced = "That consent's answer can't be verified: this request's user (http.User) isn't the account its sign-in "
        + "cookie presented, and the consent's form is bound to the user its page was shown to. Fix: leave the provider's paths to Levee's "
        + "default scheme (AddLeveeHost's), and http.User as authentication set it; what the app adds to a person goes in its claims "
        + "transformation (IClaimsTransformation), which keeps who they are.";

    private async Task<IResult> AnswerAsync(HttpContext http, OpenIddictRequest request, object application, string subject, string clientId, Resource resource,
        IReadOnlyDictionary<string, string> original, string answered, Proof proof, DateTimeOffset? authenticated, CancellationToken ct)
    {
        if (!await antiforgery.IsRequestValidAsync(http))
        {
            return await UnverifiedAsync(http, subject, clientId, original, ct);
        }
        // Read, not answered: an answer that comes back to the page leaves the consent waiting.
        if (!Guid.TryParse(answered, out var id)
            || await store.AskedAsync(id, subject, ct) is not { } consent
            || consent.ClientId != clientId || !Same(consent.Request, original))
        {
            return IdentityEndpoints.Refused(Errors.AccessDenied, "That consent isn't one waiting for your answer.");
        }
        // The words asked, as they were resolved when it was asked, and still the resource's own.
        ImmutableArray<string> words = [.. (consent.Request.GetValueOrDefault(ThirdParty.WordsField) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        if (words.IsEmpty || words.Any(w => !resource.Mark.Access.Contains(w, StringComparer.Ordinal)))
        {
            return await EndedAsync(id, subject, Errors.InvalidScope, $"{resource.Mark.Name} no longer takes what was asked; start again.", ct);
        }
        if ((string?)http.Request.Form[ThirdParty.DecisionField] != ConsentState.Allow)
        {
            return await EndedAsync(id, subject, Errors.AccessDenied, "The member didn't allow it.", ct);
        }
        var shown = ConsentShown.Grant(http, id, (await applications.GetIdAsync(application, ct))!);
        var posted = (string?)http.Request.Form[ThirdParty.PartitionField];
        if (ThirdParty.ChosenParent(posted) is not null)
        {
            return ConsentShown.Kept(http, id, posted) is { } kept && ThirdParty.ChosenParent(kept) is { } parent
                ? await AnswerParentAsync(http, request, application, subject, clientId, resource, id, words, parent, shown, proof, authenticated, ct)
                : await EndedAsync(id, subject, Errors.AccessDenied, "The organization chosen wasn't one offered.", ct);
        }
        // A page with nothing chosen showed no words to allow: it's shown again, at what was posted, if anything.
        if (shown is { Chosen: null } && string.IsNullOrEmpty(posted))
        {
            return Again(http, id, partition: null, changed: false);
        }
        var key = posted;
        var scope = string.IsNullOrEmpty(key) ? null : new WorkScope(key, ReadOnly: true);
        if (scope is null || scope.Partition is not { Length: > 0 } || !Offered(consent).Holds(scope))
        {
            return await EndedAsync(id, subject, Errors.AccessDenied, "The partition chosen wasn't one offered.", ct);
        }
        // Listed by the page that posted it (its seal), or offered as the consent was asked: one a member was shown.
        var listed = shown?.Listed.Contains(key, StringComparer.Ordinal) == true;
        var offered = listed || consent.Partitions.Contains(key, StringComparer.Ordinal);
        IReadOnlySet<string>? held;
        try
        {
            held = await dispatcher.MemberGrantsAsync(subject, key!, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return IdentityEndpoints.Refused(Errors.TemporarilyUnavailable, "Your membership couldn't be read; try again.");
        }
        if (held is null)
        {
            // One the page listed that the member no longer reaches is the page again, without it.
            return offered ? Again(http, id, partition: null, changed: shown is not { Chosen: null }) : await EndedAsync(id, subject, Errors.AccessDenied, "The partition chosen wasn't one offered.", ct);
        }
        // Exactly what the page that listed it showed, or the page again with what it would grant now: never a word it didn't show,
        // nor a write it showed as a read. Another partition's radio of the same page grants what it showed too; one that showed a
        // parent chosen grants that parent alone.
        ImmutableArray<string> granted = [.. words.Where(held.Contains)];
        var writes = granted.Where(Mutates).ToList();
        if (!listed || shown?.Chosen is null || ThirdParty.ChosenParent(shown.Chosen) is not null || !shown.Shows(granted, writes))
        {
            return Again(http, id, key, changed: shown is not { Chosen: null });
        }
        if (granted.IsEmpty)
        {
            return await EndedAsync(id, subject, Errors.InvalidScope,
                $"{LeveeErrors.AccessBeyondIssuer}: no role you hold there grants {string.Join(", ", words)}, so you can't let a client do any of it.", ct);
        }
        if (await store.AnswerAsync(id, subject, ct) is null)
        {
            return IdentityEndpoints.Refused(Errors.AccessDenied, "That consent isn't one waiting for your answer.");
        }
        var authorization = await GrantAsync(application, subject, clientId, key!, parent: null, resource, granted, ct);
        await store.UsedAsync(clientId, ct);
        // The request is the one the consent was asked for (Same, above), so the protocol scopes it names are those it asked with.
        return Results.SignIn(await PrincipalAsync(subject, new ConsentTarget(key!, null), clientId, resource.Id, granted, Asked(request.GetScopes()), authorization, proof, authenticated),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// A member's answer choosing a whole parent of theirs: granted only from the page that showed that very parent chosen, and
    /// exactly the words it showed, which their roles there grant now; otherwise the page again with that parent chosen.
    /// </summary>
    private async Task<IResult> AnswerParentAsync(HttpContext http, OpenIddictRequest request, object application, string subject, string clientId, Resource resource,
        Guid id, ImmutableArray<string> words, string parent, MemberShown? shown, Proof proof, DateTimeOffset? authenticated, CancellationToken ct)
    {
        var choice = ThirdParty.ParentChoice(parent);
        if (!Parents)
        {
            return await EndedAsync(id, subject, Errors.AccessDenied, "The organization chosen wasn't one offered.", ct);
        }
        IReadOnlySet<string>? held;
        try
        {
            held = await dispatcher.ParentMemberGrantsAsync(subject, parent, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return IdentityEndpoints.Refused(Errors.TemporarilyUnavailable, "Your membership couldn't be read; try again.");
        }
        var listed = shown?.Listed.Contains(choice, StringComparer.Ordinal) == true;
        if (held is null)
        {
            return listed ? Again(http, id, partition: null, changed: shown is not { Chosen: null }) : await EndedAsync(id, subject, Errors.AccessDenied, "The organization chosen wasn't one offered.", ct);
        }
        ImmutableArray<string> granted = [.. words.Where(held.Contains)];
        var writes = granted.Where(Mutates).ToList();
        if (!listed || shown is null || shown.Chosen != choice || !shown.Shows(granted, writes))
        {
            return Again(http, id, ConsentShown.Wire(http, id, choice), changed: shown is not { Chosen: null });
        }
        if (granted.IsEmpty)
        {
            return await EndedAsync(id, subject, Errors.InvalidScope,
                $"{LeveeErrors.AccessBeyondIssuer}: no role you hold there grants {string.Join(", ", words)}, so you can't let a client do any of it.", ct);
        }
        if (await store.AnswerAsync(id, subject, ct) is null)
        {
            return IdentityEndpoints.Refused(Errors.AccessDenied, "That consent isn't one waiting for your answer.");
        }
        var authorization = await GrantAsync(application, subject, clientId, partition: null, parent, resource, granted, ct);
        await store.UsedAsync(clientId, ct);
        return Results.SignIn(await PrincipalAsync(subject, new ConsentTarget(null, parent), clientId, resource.Id, granted, Asked(request.GetScopes()), authorization, proof, authenticated),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    // The consent answered, and the client told why it's granted nothing.
    private async Task<IResult> EndedAsync(Guid id, string subject, string error, string description, CancellationToken ct)
    {
        await store.AnswerAsync(id, subject, ct);
        return IdentityEndpoints.Refused(error, description);
    }

    // The consent's page again, still waiting, with what it would grant at partition now; changed where a page had shown that before.
    private static IResult Again(HttpContext http, Guid id, string? partition, bool changed = true) =>
        ExpiredForms.Again(http.Request.PathBase + SignInPages.Of(http).Consent
            + QueryString.Create([KeyValuePair.Create("id", (string?)id.ToString()), .. partition is null ? Array.Empty<KeyValuePair<string, string?>>() : [KeyValuePair.Create(ThirdParty.PartitionField, (string?)partition)],
                .. changed ? [KeyValuePair.Create(ThirdParty.ChangedMarker, (string?)"1")] : Array.Empty<KeyValuePair<string, string?>>()]));

    /// <summary>
    /// The consent kept: a permanent authorization of the member's for the client, the partition and the resource, replacing
    /// the one before it and everything issued under that, one at a time on every replica.
    /// </summary>
    private async Task<string> GrantAsync(object application, string subject, string clientId, string? partition, string? parent, Resource resource,
        ImmutableArray<string> words, CancellationToken ct)
    {
        var applicationId = await applications.GetIdAsync(application, ct);
        var target = partition ?? ThirdParty.ParentChoice(parent!);
        // A parent's turn in a namespace of its own; a partition's as it always was, so a Host of an earlier release takes the same.
        await using var turn = await store.TurnAsync(parent is null ? $"{subject}\n{clientId}\n{partition}\n{resource.Id}" : $"{subject}\n{clientId}\nparent\n{parent}\n{resource.Id}", ct);
        List<object> replaced = [];
        await foreach (var earlier in authorizations.FindAsync(subject, applicationId, Statuses.Valid, AuthorizationTypes.Permanent, scopes: null, ct))
        {
            var properties = await authorizations.GetPropertiesAsync(earlier, ct);
            // A partition's consent replaces only that partition's, a parent's only that parent's: never one of the other kind under the same key.
            if (!properties.ContainsKey(ThirdParty.GrantProperty) && Granted(properties) == target && Text(properties, ThirdParty.ResourceProperty) == resource.Id)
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
        descriptor.Properties[parent is null ? ThirdParty.ScopeProperty : ThirdParty.ParentProperty] = JsonSerializer.SerializeToElement(partition ?? parent);
        descriptor.Properties[ThirdParty.ResourceProperty] = JsonSerializer.SerializeToElement(resource.Id);
        var made = await authorizations.CreateAsync(descriptor, ct);
        return (await authorizations.GetIdAsync(made, ct))!;
    }

    /// <summary>
    /// A consent revoked: its authorization, and every token issued under it. Throws when the authorization's row doesn't say
    /// so afterwards, so nothing reports a consent revoked that still holds.
    /// </summary>
    public async Task RevokeAsync(object authorization, CancellationToken ct) => await RevokeAsync(authorization, call: null, ct);

    /// <summary>
    /// As the other, from inside <paramref name="call"/> where it isn't null. A staff connection's consent ends its row
    /// (<see cref="PostgresStaffConnections"/>) first, committed in Levee's staff unit, so a call spending under it commits
    /// before or after, never between: waiting for such calls as long as they run from outside a call, at most 5 seconds from
    /// inside one, and not at all from a call another call's handler sent, since what it waits on may be waiting on it. False,
    /// nothing revoked, where that wait ran out.
    /// </summary>
    public async Task<bool> RevokeAsync(object authorization, OperationContext? call, CancellationToken ct)
    {
        var id = await authorizations.GetIdAsync(authorization, ct) ?? throw new InvalidOperationException("An authorization has no id.");
        TimeSpan? wait = call is null ? null : call.SentBy is null ? TimeSpan.FromSeconds(5) : TimeSpan.Zero;
        if (!await ends.EndAsync(authorization, wait, ct))
        {
            return false;
        }
        if (!await authorizations.TryRevokeAsync(authorization, ct) && await store.ValidAsync(id, ct))
        {
            throw new InvalidOperationException($"The consent {id} couldn't be revoked; it still holds.");
        }
        await tokens.RevokeByAuthorizationIdAsync(id, ct);
        return true;
    }

    /// <summary>
    /// A delegate's code or refresh token, redeemed: honored while its consent is, its member still a member of its partition,
    /// and the token asked for its own resource; a refresh asking for fewer words is issued only those.
    /// </summary>
    public async Task<IResult> RedeemAsync(OpenIddictRequest request, ClaimsPrincipal issued, IdentityUser user, CancellationToken ct)
    {
        // One target, of the token's own kind: a partition's claim alone, or a parent's alone.
        var target = ThirdParty.AtParent(issued)
            ? issued.GetClaim(LeveeClaims.Parent) is { Length: > 0 } parent && !issued.HasClaim(c => c.Type == LeveeClaims.Scope) ? new ConsentTarget(null, parent) : null
            : issued.GetClaim(LeveeClaims.Scope) is { Length: > 0 } scope && !issued.HasClaim(c => c.Type == LeveeClaims.Parent) ? new ConsentTarget(scope, null) : null;
        if (issued.GetAuthorizationId() is not { } id || !await store.ValidAsync(id, ct)
            || target is null || issued.GetClaim(LeveeClaims.Client) is not { } clientId
            || issued.GetResources() is not [var resource] || clientId != request.ClientId)
        {
            return IdentityEndpoints.Refused(Errors.InvalidGrant, "The consent this token carries no longer holds.");
        }
        if (request.GetResources() is var named && (named.Length > 1 || named.Length == 1 && named[0] != resource))
        {
            return IdentityEndpoints.Refused(Errors.InvalidTarget, "The token is for the resource it was consented for.");
        }
        // The consent as it's kept: for this target, of this kind, for this resource; and a parent's only where this Host takes them.
        if (await authorizations.FindByIdAsync(id, ct) is not { } consented
            || Granted(await authorizations.GetPropertiesAsync(consented, ct)) != target.Key
            || Text(await authorizations.GetPropertiesAsync(consented, ct), ThirdParty.ResourceProperty) != resource
            || target.Parent is not null && !Parents)
        {
            return IdentityEndpoints.Refused(Errors.InvalidGrant, "The consent this token carries no longer holds.");
        }
        IReadOnlySet<string>? held;
        try
        {
            held = target.Parent is { } at
                ? await dispatcher.ParentMemberGrantsAsync(issued.GetClaim(Claims.Subject)!, at, ct)
                : await dispatcher.MemberGrantsAsync(issued.GetClaim(Claims.Subject)!, target.Partition!, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return IdentityEndpoints.Refused(Errors.TemporarilyUnavailable, "The membership couldn't be read; try again.");
        }
        if (held is null)
        {
            // A partition that ended keeps its members' consents as records: refused, never revoked; nor revoked where whether it
            // ended couldn't be read.
            if (target.Partition is { } partition)
            {
                bool partitionEnded;
                try
                {
                    partitionEnded = await ended.EndedAsync(new WorkScope(partition, ReadOnly: true).Partition!, ct);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    return IdentityEndpoints.Refused(Errors.TemporarilyUnavailable, TokenHolds.PartitionUnread);
                }
                if (partitionEnded)
                {
                    return IdentityEndpoints.Refused(Errors.InvalidGrant, "The partition this token is bound to has ended.");
                }
            }
            // No longer a member there: the consent goes, and every token issued under it.
            await RevokeAsync(consented, ct);
            return IdentityEndpoints.Refused(Errors.InvalidGrant, "The member who consented is no longer a member there.");
        }
        // Never more than the member consented to, as the consent keeps it, whatever the token being redeemed carries.
        var words = Consented(issued.GetClaims(LeveeClaims.Access), await authorizations.GetScopesAsync(consented, ct));
        if (words.IsEmpty)
        {
            return IdentityEndpoints.Refused(Errors.InvalidGrant, "The consent this token carries no longer holds.");
        }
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
        var authenticated = long.TryParse(issued.GetClaim(Claims.AuthenticationTime), out var signedIn) ? DateTimeOffset.FromUnixTimeSeconds(signedIn) : (DateTimeOffset?)null;
        return Results.SignIn(await PrincipalAsync(user.Id, target, clientId, resource, words, protocol, id, Proof.Of(issued, guest: false), authenticated),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>The words a token being redeemed carries that its consent, as stored, granted: a word no consent named is never issued.</summary>
    internal static ImmutableArray<string> Consented(ImmutableArray<string> carried, ImmutableArray<string> stored) =>
        [.. carried.Where(word => stored.Contains(word, StringComparer.Ordinal))];

    /// <summary>
    /// A delegate's token's claims: the member, the partition, the client, the words; for the one resource. How the member's
    /// sign-in was proved rides in the code and the refresh token, for the app's decision at every issuance. With <c>openid</c>
    /// granted, an identity token too, naming the member by <c>sub</c> alone, when they signed in, and as its session the
    /// consent, never the browser's sign-in, which is what the delegate's session is; <c>profile</c> adds nothing.
    /// </summary>
    private async Task<ClaimsPrincipal> PrincipalAsync(string subject, ConsentTarget target, string clientId,
        string resource, IEnumerable<string> words, ImmutableArray<string> protocol, string authorization, Proof proof, DateTimeOffset? authenticated)
    {
        var claims = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role)
            .SetClaim(Claims.Subject, subject)
            .SetClaim(LeveeClaims.Caller, LeveeClaims.Of(target.Parent is null ? Caller.Delegate : Caller.ParentDelegate))
            .SetClaim(target.Parent is null ? LeveeClaims.Scope : LeveeClaims.Parent, target.Partition ?? target.Parent)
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
            Claims.Subject or LeveeClaims.Caller or LeveeClaims.Scope or LeveeClaims.Parent or LeveeClaims.Client or LeveeClaims.Access => [Destinations.AccessToken],
            LeveeClaims.SessionId or Claims.AuthenticationTime => [Destinations.IdentityToken],
            _ => [],
        });
        return new ClaimsPrincipal(claims);
    }

    // The authorization request as the client sent it, without the consent's own fields or a prompt the sign-in answered.
    private static Dictionary<string, string> Original(HttpContext http) =>
        ThirdParty.ClientParameters(http, proof: true).Where(p => p.Key != Parameters.Prompt)
            .ToDictionary(p => p.Key, p => p.Value.ToString(), StringComparer.Ordinal);

    // The access words a request names, the protocol's scopes beside them taken out.
    private static ImmutableArray<string> Words(ImmutableArray<string> scopes) => [.. scopes.Where(s => !ThirdParty.Protocol.Contains(s, StringComparer.Ordinal))];

    // The OpenID Connect scopes a request names, which the client is granted as it asked; offline_access is every delegate's.
    private static ImmutableArray<string> Asked(ImmutableArray<string> scopes) => [.. scopes.Where(s => s is Scopes.OpenId or Scopes.Profile).Distinct(StringComparer.Ordinal)];

    // The client's request as it was kept, against the one posted back: what the provider added to it is read from the row alone.
    private static bool Same(IReadOnlyDictionary<string, string> kept, IReadOnlyDictionary<string, string> posted)
    {
        var client = kept.Where(p => !ThirdParty.Added(p.Key)).ToList();
        return client.Count == posted.Count && client.All(p => posted.TryGetValue(p.Key, out var value) && value == p.Value);
    }

    private static string? Text(ImmutableDictionary<string, JsonElement> properties, string name) =>
        properties.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>Where a member's consent acts: a partition (or one of its sub-scopes), or a whole parent; one of the two.</summary>
internal sealed record ConsentTarget(string? Partition, string? Parent)
{
    /// <summary>As its choice posts it, and its authorization's property reads (<see cref="Delegates.Granted"/>).</summary>
    public string Key => Partition ?? ThirdParty.ParentChoice(Parent!);
}
