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
/// which holds neither credential. The web proves both, the guest's access token (or, retrying a merge already decided, the
/// transfer it named) and the person's, issued to it for a sign-in made after its challenge began; the provider decides and
/// finishes it with the machinery every guest's sign-in uses.
/// </summary>
internal static class GuestMerges
{
    public const string Path = "connect/guest/merge";

    /// <summary>Where a web ends its guest's session before it writes another's over it (<see cref="EndAsync"/>).</summary>
    public const string EndPath = "connect/guest/end";

    /// <summary>How long before the merge the web's challenge may have begun: a sign-in left longer is started again.</summary>
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(30);

    /// <summary>The difference between the web's clock and the provider's tolerated, both in whole seconds.</summary>
    public static readonly TimeSpan ClockTolerance = TimeSpan.FromSeconds(5);

    public static async Task<IResult> MergeAsync(HttpContext http, SignInMethods methods, IOpenIddictApplicationManager applications, GuestStore guests,
        Accounts accounts, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, LeveeIdentityOptions options,
        IHostEnvironment environment, TimeProvider time)
    {
        var ct = http.RequestAborted;
        var web = await WebAsync(http, methods, applications, environment);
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
        // Signed in for this sign-in, not before it: a session the provider already had (someone else's, on a shared computer)
        // never takes a visitor's work.
        if (!long.TryParse(form["since"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sinceSeconds)
            || sinceSeconds < DateTimeOffset.MinValue.ToUnixTimeSeconds() || sinceSeconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            || DateTimeOffset.FromUnixTimeSeconds(sinceSeconds) is var since && (since > now + ClockTolerance || since < now - ChallengeLifetime)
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
        var proof = $"web:{client}:{transfer}";
        var row = await guests.FindAsync(subject, ct);
        if (row is null || row.Web is { } started && started != client)
        {
            return Gone("The guest isn't one this web holds.");
        }
        // A guest the web started is its to merge while it's registered for guests; a provider's guest it took through the
        // browser, by the guest's own token issued to it, or a decision this web's transfer made.
        if (row.Web is not null && (await applications.FindByClientIdAsync(client, ct) is not { } application
            || !await applications.HasPermissionAsync(application, Permissions.Prefixes.GrantType + IdentityEndpoints.GuestGrant, ct)))
        {
            return Answer(StatusCodes.Status401Unauthorized, Errors.InvalidClient, "The client isn't a web registered for guests.");
        }
        if (row.Web is null && guestSubject is null && !(row.Member == member && row.Proof == proof))
        {
            return row.Live
                ? Answer(StatusCodes.Status409Conflict, "guest_unproved", "The guest is still a guest, and its credential didn't hold just now; try again.")
                : Gone("The guest is gone, or its work went to another sign-in.");
        }
        if (row.Member is null && guestSubject is not null && row.Live && await users.FindByIdAsync(subject) is { } account)
        {
            // A decision is only ever made with the guest's own credential: a reference retries one, never makes one.
            var (merged, decided) = await accounts.MergeAsync(account, member, proof, guestToken!.GetClaim(LeveeClaims.SessionId), ct);
            if (merged == Finished.Ended)
            {
                return Answer(StatusCodes.Status409Conflict, "guest_ended",
                    "The guest's session ended before its merge was decided (another guest replaced it, or it signed out): nothing was.");
            }
            if (decided is not null && decided.Member == member && decided.Proof == proof)
            {
                return merged switch
                {
                    Finished.Done => Merged(),
                    Finished.Refused => Refused(),
                    Finished.Gone => Gone("The guest is gone, or its work went to another sign-in."),
                    Finished.Stranded => Stranded(),
                    _ => Unfinished(),
                };
            }
            row = decided ?? row;
        }
        var ours = row.Member == member && row.Proof == proof;
        if (!ours)
        {
            // Read again before answering: another request for this same transfer may have decided, or finished, it meanwhile.
            row = await guests.FindAsync(subject, ct);
            if (row is { Member: null, Live: true })
            {
                // Still a guest, its credential just not at hand (the provider couldn't refresh it): kept for the sign-in's next try.
                // With it at hand, no decision for this transfer holds (the app refused it to another try, or the transfer is another's): kept too.
                return guestSubject is null
                    ? Answer(StatusCodes.Status409Conflict, "guest_unproved", "The guest is still a guest, and its credential didn't hold just now; try again.")
                    : Refused();
            }
            ours = row is not null && row.Member == member && row.Proof == proof;
            if (row is null || !row.Live && !ours)
            {
                return Gone("The guest is gone, or its work went to another sign-in.");
            }
        }
        if (row.PromotedAt is not null)
        {
            return Merged();
        }
        // Another transfer's decision, still live, is answered by how it ends, as the guest's turn finds it: its first send
        // refused gives the guest back, which a web told it was gone would have dropped.
        var resumed = await users.FindByIdAsync(subject) is { } guest ? await accounts.ResumeAsync(row, guest, ct) : Finished.Unfinished;
        // Read again, whatever the turn found: another request may have finished it meanwhile, its account gone with it.
        var latest = await guests.FindAsync(subject, ct);
        if (ours && resumed == Finished.Done || latest is { PromotedAt: not null } && latest.Member == member && latest.Proof == proof)
        {
            return Merged();
        }
        if (latest is not { Live: true })
        {
            return Gone("The guest is gone, or its work went to another sign-in.");
        }
        return resumed switch
        {
            Finished.Refused when ours => Refused(),
            Finished.Done or Finished.Gone => Gone("The guest is gone, or its work went to another sign-in."),
            Finished.Stranded => Stranded(),
            _ => Unfinished(),
        };
    }

    /// <summary>
    /// A web's guest session ended, asked by the web before it writes another guest's over it, or signs it out: in the guest's
    /// turn, so a merge the session carries is decided before it or never, and refused (<c>guest_pending</c>) while one is
    /// decided and unresolved, since the app refusing it gives the guest back to this session. The web proves the session by
    /// the identity token it was issued for it, whose lifetime isn't asked: the session, not the token, is what ends.
    /// </summary>
    public static async Task<IResult> EndAsync(HttpContext http, SignInMethods methods, IOpenIddictApplicationManager applications, Accounts accounts,
        LeveeIdentityOptions options, IHostEnvironment environment, IOptionsMonitor<OpenIddictServerOptions> server)
    {
        var ct = http.RequestAborted;
        // Any web's: one that took a provider's guest through its browser holds no grant of guests of its own.
        var web = await WebAsync(http, methods, applications, environment);
        if (web.Refused is { } refused)
        {
            return refused;
        }
        var (form, client) = (web.Form!, web.Client!);
        if (await SessionAsync(server.CurrentValue, form[Parameters.IdToken].ToString(), Issuer(http, options), client) is not var (subject, session))
        {
            return Answer(StatusCodes.Status400BadRequest, Errors.InvalidGrant, "The identity token doesn't name a guest's session of this web's.");
        }
        var replacement = form["replacement"].ToString();
        return await accounts.EndSessionAsync(subject, session, ct, replacement.Length > 0 ? replacement : null) switch
        {
            SessionEnd.Ended => Results.Json(new Dictionary<string, object> { ["ended"] = true }),
            SessionEnd.Pending => Answer(StatusCodes.Status409Conflict, "guest_pending", "The guest's merge is decided and not finished; try again."),
            _ => Answer(StatusCodes.Status409Conflict, "guest_ended", "The guest's session ended before this replacement, outright or by another: the browser may hold another's since."),
        };
    }

    // Signed by this provider for the client, a guest's, naming its session: its lifetime unread.
    private static async Task<(string Subject, string Session)?> SessionAsync(OpenIddictServerOptions server, string token, string issuer, string client)
    {
        if (token.Length == 0)
        {
            return null;
        }
        var validated = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuers = [issuer, issuer.TrimEnd('/')],
            ValidAudience = client,
            IssuerSigningKeys = server.SigningCredentials.Select(c => c.Key),
            ValidateLifetime = false,
            ValidateIssuerSigningKey = true,
        });
        return validated.IsValid && validated.ClaimsIdentity is { } identity
            && identity.FindFirst(LeveeClaims.Caller)?.Value == LeveeClaims.Of(Caller.Guest)
            && identity.FindFirst(Claims.Subject)?.Value is { Length: > 0 } subject && identity.FindFirst(LeveeClaims.SessionId)?.Value is { Length: > 0 } session
                ? (subject, session)
                : null;
    }

    /// <summary>A web's form, its secret holding, or what refuses it.</summary>
    private sealed record Web(IFormCollection? Form, string? Client, IResult? Refused);

    private static async Task<Web> WebAsync(HttpContext http, SignInMethods methods, IOpenIddictApplicationManager applications, IHostEnvironment environment)
    {
        var ct = http.RequestAborted;
        if (methods.Guest is null)
        {
            return new(null, null, Results.NotFound());
        }
        http.Response.Headers.CacheControl = "no-store";
        // Credentials in the body: refused unread over a connection anyone between could read, as OpenIddict's own endpoints are.
        if (!http.Request.IsHttps && !environment.IsDevelopment())
        {
            return new(null, null, Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest, "This endpoint is reached over https."));
        }
        if (!http.Request.HasFormContentType)
        {
            return new(null, null, Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest, "The request is a form post."));
        }
        var form = await http.Request.ReadFormAsync(ct);
        var (client, secret) = (form[Parameters.ClientId].ToString(), form[Parameters.ClientSecret].ToString());
        if (client.Length == 0 || secret.Length == 0 || await applications.FindByClientIdAsync(client, ct) is not { } application
            || !await applications.HasClientTypeAsync(application, ClientTypes.Confidential, ct)
            || !await applications.ValidateClientSecretAsync(application, secret, ct))
        {
            return new(null, null, Answer(StatusCodes.Status401Unauthorized, Errors.InvalidClient, "The client isn't a confidential web, or its secret is wrong."));
        }
        return new(form, client, null);
    }

    // As OpenIddict makes it from the request: its host's case and default port normalized.
    private static string Issuer(HttpContext http, LeveeIdentityOptions options) =>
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

    private static IResult Unfinished() =>
        Answer(StatusCodes.Status503ServiceUnavailable, Errors.TemporarilyUnavailable, "The guest's merge is decided and not finished; try again.");

    private static IResult Stranded() =>
        Answer(StatusCodes.Status409Conflict, "guest_stranded", "The guest's merge can't be finished here (decided too long ago, or in place by 0.14); an operator settles it.");

    private static IResult Refused() =>
        Answer(StatusCodes.Status409Conflict, "guest_refused", "The app refused to move the guest's work to the person; the guest is kept as it was.");

    private static IResult Answer(int status, string error, string description) =>
        Results.Json(new Dictionary<string, string> { [Parameters.Error] = error, [Parameters.ErrorDescription] = description }, statusCode: status);
}
