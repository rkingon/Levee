using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Validation;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// A guest a web holds (one it started server-to-server, or the provider's it took through the browser), merged into the
/// person who just signed in on that web, asked by the web itself before it writes their cookie: never through the browser,
/// which holds neither credential. The one way a guest's work moves: the web's sign-in's last step, after its authorization
/// and code exchange admitted the person. The web proves both, the guest's access token and the person's, issued to it for a
/// sign-in made after its challenge began, and names the transfer its challenge made, which keys the move: asked again (its
/// answer lost), it's the same move, settled as it was.
/// </summary>
internal static class GuestMerges
{
    /// <summary>How long before the merge the web's challenge may have begun: a sign-in left longer is started again.</summary>
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(30);

    /// <summary>The difference between the web's clock and the provider's tolerated, both in whole seconds.</summary>
    public static readonly TimeSpan ClockTolerance = TimeSpan.FromSeconds(5);

    public static async Task<IResult> MergeAsync(HttpContext http, SignInMethods methods, GuestStore guests,
        UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, LeveeIdentityOptions options,
        IHostEnvironment environment, TimeProvider time)
    {
        var ct = http.RequestAborted;
        var web = await WebAsync(http, methods, environment);
        if (web.Refused is { } refused)
        {
            return refused;
        }
        var (form, client) = (web.Form!, web.Client!);
        if (form["transfer"].ToString() is not { Length: >= 16 and <= 64 } transfer || !transfer.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            return Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest, "The merge names its transfer: 16 to 64 characters of base64url, the challenge's own.");
        }
        var issuer = Issuer(http, options);
        var validation = http.RequestServices.GetRequiredService<OpenIddictValidationService>();
        var authorizations = http.RequestServices.GetRequiredService<IOpenIddictAuthorizationManager>();
        var now = time.GetUtcNow();

        // The person: theirs is the sign-in, so anything wrong with it stops it.
        var person = await HeldAsync(validation, authorizations, form["person_token"].ToString(), issuer, client, ct);
        if (person?.GetClaim(Claims.Subject) is not { } member
            || LeveeClaims.Parse(person.GetClaim(LeveeClaims.Caller)) is not (Caller.Person or Caller.Staff)
            || await users.FindByIdAsync(member) is not { } signingIn
            || (users.SupportsUserLockout && await users.IsLockedOutAsync(signingIn)) || !await signIn.CanSignInAsync(signingIn))
        {
            return Answer(StatusCodes.Status400BadRequest, Errors.InvalidGrant, "The person's token doesn't hold for this web.");
        }
        // Signed in for this sign-in, on the provider's pages for the very authorization its code came from, not before it nor in
        // another tab: a session the provider already had (someone else's, on a shared computer) never takes a visitor's work.
        if (!long.TryParse(form["since"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sinceSeconds)
            || sinceSeconds < DateTimeOffset.MinValue.ToUnixTimeSeconds() || sinceSeconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            || DateTimeOffset.FromUnixTimeSeconds(sinceSeconds) is var since && (since > now + ClockTolerance || since < now - ChallengeLifetime)
            || person.GetClaim(LoginProofs.Claim) != "1"
            || !long.TryParse(person.GetClaim(Claims.AuthenticationTime), NumberStyles.Integer, CultureInfo.InvariantCulture, out var authenticated)
            || DateTimeOffset.FromUnixTimeSeconds(authenticated) < since - ClockTolerance)
        {
            return Answer(StatusCodes.Status400BadRequest, Errors.InvalidGrant, "The person didn't sign in for this sign-in: start it again.");
        }

        // The guest: its side gone lets the person's sign-in go on without it.
        var guestToken = await HeldAsync(validation, authorizations, form["guest_token"].ToString(), issuer, client, ct);
        var guestSubject = guestToken is not null && guestToken.GetClaim(LeveeClaims.Caller) == LeveeClaims.Of(Caller.Guest)
            ? guestToken.GetClaim(Claims.Subject)
            : null;
        var subject = form["guest"].ToString();
        if (subject.Length == 0 || subject == member || guestSubject is not null && guestSubject != subject)
        {
            return Gone("The guest named isn't the one its credential is.");
        }
        var moves = http.RequestServices.GetRequiredService<GuestMoveStore>();
        // What this web's sign-in moved the guest to, read before anything a finished move's cleanup forgets, and again before any
        // answer that the guest is gone (a try committing meanwhile retires it): its member alone recovers it, so no try of any
        // transfer of the browser's, its answer lost or begun before, signs another person in over the work.
        async Task<IResult?> WonAsync()
        {
            if (await moves.DoneForAsync(client, subject, ct) is not { } won)
            {
                return null;
            }
            if (won.Member != member)
            {
                return MovedElsewhere();
            }
            await http.RequestServices.GetRequiredService<GuestMoves>().CompleteAsync(won, ct);
            return Merged();
        }
        if (await WonAsync() is { } recovered)
        {
            return recovered;
        }
        if (await guests.FindAsync(subject, ct) is not { } row || row.Web is { } started && started != client)
        {
            return await WonAsync() ?? Gone("The guest isn't one this web holds.");
        }
        // One move per transfer and person: the same sign-in asked again finds its own, another person's try (after a refusal whose
        // answer was lost) one of its own.
        var id = GuestMoveStore.Keyed("web", client + "\n" + transfer + "\n" + member);
        // A move is only ever recorded with the guest's own credential: a transfer asked again settles the one it recorded.
        var move = await moves.FindAsync(id, ct);
        if (move is null)
        {
            if (guestToken?.GetClaim(LeveeClaims.SessionId) is not { Length: > 0 } guestSession)
            {
                return row.Live
                    ? Answer(StatusCodes.Status409Conflict, "guest_unproved", "The guest is still a guest, and its credential didn't hold just now; try again.")
                    : await WonAsync() ?? Gone("The guest is gone, or its work went to another sign-in.");
            }
            move = await moves.RecordAsync(new GuestMove(id, subject, guestSession, member, client, null, GuestMove.Pending, now + ChallengeLifetime), ct);
        }
        if (move.Guest != subject)
        {
            return Gone("The transfer is another sign-in's.");
        }
        return await http.RequestServices.GetRequiredService<GuestMoves>().MoveAsync(id, ct) switch
        {
            Moved.Done => Merged(),
            Moved.Abandoned => Refused(),
            Moved.Gone => await WonAsync() ?? Gone("The guest is gone, or its work went to another sign-in."),
            // A guest the web started is its to merge while it's registered for guests; a provider's guest it took through the
            // browser, by the guest's own token issued to it; a third party's client merges none.
            Moved.Unregistered => Answer(StatusCodes.Status401Unauthorized, Errors.InvalidClient, "The client isn't a web registered for guests."),
            Moved.Ended or Moved.Over => Answer(StatusCodes.Status409Conflict, "guest_ended",
                "The guest's session ended before its move began (another guest replaced it, or it signed out): nothing moved."),
            _ => Unfinished(),
        };
    }

    /// <summary>
    /// A session a web made with no browser at the provider ended, asked by the web as it signs it out: its guest's, under the
    /// guest's row, so a move the session carries begins before it or never; or a person's its first-party sign-in made, recorded
    /// as signed out, the app's <c>SignsOut</c> told. The web proves the session by the identity token it was issued for it, whose
    /// lifetime isn't asked: the session, not the token, is what ends. Answered wherever the Host signs people in, whatever it
    /// declares now, so a session made before a change of what it declares still ends.
    /// </summary>
    public static async Task<IResult> EndAsync(HttpContext http, Accounts accounts, SessionEnds ends, WebClients webs,
        LeveeIdentityOptions options, IHostEnvironment environment, IOptionsMonitor<OpenIddictServerOptions> server)
    {
        var ct = http.RequestAborted;
        var (asked, unread) = await WebClients.ReceiveAsync(http, environment);
        if (asked is null)
        {
            return unread!;
        }
        var (web, refused) = await webs.AuthenticateAsync(http, asked);
        if (web is null)
        {
            return refused!;
        }
        var (form, client) = (web.Form, web.Client);
        switch (await SignInAsync(server.CurrentValue, form[Parameters.IdToken].ToString(), Issuer(http, options), client))
        {
            case { Kind: Caller.Guest } guest:
                await accounts.EndSessionAsync(guest.Subject, guest.Session, ct);
                break;
            case { Kind: Caller.Person or Caller.Staff } person when person.FirstParty == client:
                // Ended and recorded as signed out in one write, so the sweep tells the app whatever stops after it.
                await ends.SignedOutAsync(person.Subject, person.Session, ct);
                break;
            default:
                return Answer(StatusCodes.Status400BadRequest, Errors.InvalidGrant, "The identity token doesn't name a session this web made with no browser at the provider.");
        }
        return Results.Json(new Dictionary<string, object> { ["ended"] = true });
    }

    /// <summary>A sign-in an identity token names: who, which session, which kind, and the first-party client that made it, if one did.</summary>
    internal sealed record NamedSignIn(string Subject, string Session, Caller? Kind, string? FirstParty);

    /// <summary>
    /// The sign-in an identity token names: signed by this provider for <paramref name="client"/>, its lifetime unread (the sign-in,
    /// not the token, is what ends).
    /// </summary>
    internal static async Task<NamedSignIn?> SignInAsync(OpenIddictServerOptions server, string token, string issuer, string client)
    {
        if (token.Length == 0)
        {
            return null;
        }
        var validated = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuers = [issuer, issuer.TrimEnd('/')],
            ValidAudience = client,
            // An identity token as OpenIddict types one: no other token this provider signs for the client is read as one.
            ValidTypes = [JwtConstants.HeaderType],
            IssuerSigningKeys = server.SigningCredentials.Select(c => c.Key),
            ValidateLifetime = false,
            ValidateIssuerSigningKey = true,
        });
        return validated.IsValid && validated.ClaimsIdentity is { } identity
            && identity.FindFirst(Claims.Subject)?.Value is { Length: > 0 } subject && identity.FindFirst(LeveeClaims.SessionId)?.Value is { Length: > 0 } session
                ? new NamedSignIn(subject, session, LeveeClaims.Parse(identity.FindFirst(LeveeClaims.Caller)?.Value), identity.FindFirst(LeveeClaims.FirstParty)?.Value)
                : null;
    }

    /// <summary>A web's form, its secret holding, or what refuses it.</summary>
    private sealed record Web(IFormCollection? Form, string? Client, IResult? Refused);

    // Its registration read as it is now, never OpenIddict's cache, which a removal by another replica or the Tool doesn't reach.
    private static async Task<Web> WebAsync(HttpContext http, SignInMethods methods, IHostEnvironment environment)
    {
        if (methods.Guest is null)
        {
            return new(null, null, Results.NotFound());
        }
        var (asked, unread) = await WebClients.ReceiveAsync(http, environment);
        if (asked is null)
        {
            return new(null, null, unread);
        }
        var (web, refused) = await http.RequestServices.GetRequiredService<WebClients>().AuthenticateAsync(http, asked);
        return web is null ? new(null, null, refused) : new(web.Form, web.Client, null);
    }

    // As OpenIddict makes it from the request: its host's case and default port normalized.
    internal static string Issuer(HttpContext http, LeveeIdentityOptions options) =>
        (options.Issuer ?? new Uri($"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}/", UriKind.Absolute)).AbsoluteUri;

    /// <summary>
    /// An access token this provider issued to <paramref name="client"/>, as every use holds one (its signature, lifetime and
    /// audience, and what <see cref="TokenHolds"/> holds it to), here by its issuer and the authorization and sign-in it was
    /// issued under too; null when it doesn't hold.
    /// </summary>
    private static async Task<ClaimsPrincipal?> HeldAsync(OpenIddictValidationService validation, IOpenIddictAuthorizationManager authorizations, string token,
        string issuer, string client, CancellationToken ct)
    {
        if (token.Length == 0)
        {
            return null;
        }
        ClaimsPrincipal principal;
        try
        {
            principal = await validation.ValidateAccessTokenAsync(token, ct);
        }
        catch (Exception e) when (e is OpenIddictExceptions.ValidationException or OpenIddictExceptions.ProtocolException)
        {
            return null;
        }
        // Compared as OpenIddict writes it, with or without the slash a path base leaves off.
        return string.Equals(principal.GetClaim(Claims.Issuer)?.TrimEnd('/'), issuer.TrimEnd('/'), StringComparison.Ordinal) && principal.GetClaim(Claims.ClientId) == client
            && principal.GetClaim(LeveeClaims.SessionId) is { Length: > 0 }
            && principal.GetAuthorizationId() is { } authorization && await IdentityEndpoints.HoldsAsync(authorizations, authorization, ct)
                ? principal
                : null;
    }

    private static IResult Merged() => Results.Json(new Dictionary<string, object> { ["merged"] = true });

    private static IResult Gone(string description) => Answer(StatusCodes.Status409Conflict, "guest_gone", description);

    private static IResult MovedElsewhere() =>
        Answer(StatusCodes.Status409Conflict, "guest_moved", "The guest's work went to the person an earlier sign-in of this web's proved: sign in as them to go on.");

    private static IResult Unfinished() =>
        Answer(StatusCodes.Status503ServiceUnavailable, Errors.TemporarilyUnavailable, "The guest's move couldn't be settled just now; try again.");

    private static IResult Refused() =>
        Answer(StatusCodes.Status409Conflict, "guest_refused", "The app refused to move the guest's work to the person; the guest is kept as it was.");

    private static IResult Answer(int status, string error, string description) =>
        Results.Json(new Dictionary<string, string> { [Parameters.Error] = error, [Parameters.ErrorDescription] = description }, statusCode: status);
}
