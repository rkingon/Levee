using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using OpenIddict.Validation;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// A guest a web started server-to-server, merged into the person who just signed in on that web, asked by the web itself
/// before it writes their cookie: never through the browser, which holds neither credential. The web proves both, the guest's
/// access token (or, retrying a merge already decided, the transfer it named) and the person's, issued to it for a sign-in
/// made after its challenge began; the provider decides and finishes it with the machinery every guest's sign-in uses.
/// </summary>
internal static partial class GuestMerges
{
    public const string Path = "connect/guest/merge";

    /// <summary>How long before the merge the web's challenge may have begun: a sign-in left longer is started again.</summary>
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(30);

    /// <summary>The difference between the web's clock and the provider's tolerated, both in whole seconds.</summary>
    public static readonly TimeSpan ClockTolerance = TimeSpan.FromSeconds(5);

    public static async Task<IResult> MergeAsync(HttpContext http, SignInMethods methods, IOpenIddictApplicationManager applications, GuestStore guests,
        Accounts accounts, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, LeveeIdentityOptions options, LeveeOptions levee,
        IHostEnvironment environment, TimeProvider time, ILoggerFactory logs)
    {
        var ct = http.RequestAborted;
        if (methods.Guest is null)
        {
            return Results.NotFound();
        }
        http.Response.Headers.CacheControl = "no-store";
        // Credentials in the body: refused unread over a connection anyone between could read, as OpenIddict's own endpoints are.
        if (!http.Request.IsHttps && !environment.IsDevelopment())
        {
            return Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest, "This endpoint is reached over https.");
        }
        if (!http.Request.HasFormContentType)
        {
            return Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest, "The merge is a form post.");
        }
        var form = await http.Request.ReadFormAsync(ct);
        var (client, secret) = (form[Parameters.ClientId].ToString(), form[Parameters.ClientSecret].ToString());
        if (client.Length == 0 || secret.Length == 0 || await applications.FindByClientIdAsync(client, ct) is not { } application
            || !await applications.HasClientTypeAsync(application, ClientTypes.Confidential, ct)
            || !await applications.ValidateClientSecretAsync(application, secret, ct)
            || !await applications.HasPermissionAsync(application, Permissions.Prefixes.GrantType + IdentityEndpoints.GuestGrant, ct))
        {
            return Answer(StatusCodes.Status401Unauthorized, Errors.InvalidClient, "The client isn't a web registered for guests, or its secret is wrong.");
        }
        if (form["transfer"].ToString() is not { Length: >= 16 and <= 64 } transfer || !transfer.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            return Answer(StatusCodes.Status400BadRequest, Errors.InvalidRequest, "The merge names its transfer: 16 to 64 characters of base64url, the challenge's own.");
        }
        // As OpenIddict makes it from the request: its host's case and default port normalized.
        var issuer = (options.Issuer ?? new Uri($"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}/", UriKind.Absolute)).AbsoluteUri;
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
        if (row is null || row.Web != client)
        {
            return Gone("The guest isn't one this web started.");
        }
        if (row.Member is null && guestSubject is not null && row.Live && await users.FindByIdAsync(subject) is { } account)
        {
            // A decision is only ever made with the guest's own credential: a reference retries one, never makes one.
            var (merged, decided) = await accounts.MergeAsync(account, member, proof, ct);
            if (decided is not null && decided.Member == member && decided.Proof == proof)
            {
                return merged switch
                {
                    Finished.Done => Merged(),
                    Finished.Refused => Refused(),
                    Finished.Gone => Gone("The guest is gone, or its work went to another sign-in."),
                    _ => Unfinished(),
                };
            }
            row = decided ?? row;
        }
        if (row.Member != member || row.Proof != proof)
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
            if (row is null || row.Member != member || row.Proof != proof)
            {
                return Gone("The guest is gone, or its work went to another sign-in.");
            }
        }
        if (row.PromotedAt is not null)
        {
            return Merged();
        }
        if (row.DecidedAt is { } at && now - at > SignInCaller.ReplayWindow(levee))
        {
            LogStranded(logs.CreateLogger(typeof(GuestMerges)), subject, member);
            return Answer(StatusCodes.Status409Conflict, "guest_stranded", "The guest's merge was decided too long ago to finish here; an operator finishes it.");
        }
        var resumed = await users.FindByIdAsync(subject) is { } guest ? await accounts.ResumeAsync(row, guest, ct) : Finished.Unfinished;
        if (resumed == Finished.Done
            // Another request for this transfer may have finished it meanwhile, its account gone with it.
            || await guests.FindAsync(subject, ct) is { PromotedAt: not null } finished && finished.Member == member && finished.Proof == proof)
        {
            return Merged();
        }
        if (resumed == Finished.Refused)
        {
            return Refused();
        }
        if (resumed == Finished.Gone)
        {
            return Gone("The guest is gone, or its work went to another sign-in.");
        }
        return Unfinished();
    }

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

    private static IResult Refused() =>
        Answer(StatusCodes.Status409Conflict, "guest_refused", "The app refused to move the guest's work to the person; the guest is kept as it was.");

    private static IResult Answer(int status, string error, string description) =>
        Results.Json(new Dictionary<string, string> { [Parameters.Error] = error, [Parameters.ErrorDescription] = description }, statusCode: status);

    [LoggerMessage(LogLevel.Error, "Guest {Guest}'s merge into {Member} was decided longer ago than the dispatcher keeps its answer, so it isn't sent again: "
        + "whether it committed is for an operator to see (the guest's partition's members).")]
    private static partial void LogStranded(ILogger logger, string guest, string member);
}
