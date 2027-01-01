using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Levee.Web;

/// <summary>A code sent to an address for a first-party sign-in: the address as sign-in keeps it, until when the code works, and the flow it belongs to.</summary>
/// <param name="PerHour">How many codes an address is sent an hour, to tell everyone alike (never whether this one had its hour's).</param>
/// <param name="Flow">The browser's flow the code belongs to: a page with codes for several addresses open names it as it verifies.</param>
public sealed record SignInCodeSent(string Address, AddressKind Kind, DateTimeOffset Expires, int PerHour, string Flow);

/// <summary>
/// An address the code sent to it proved, for this web and this browser: no account made, no one signed in. Redeemed at most
/// once, by <c>SignInWithProofAsync</c> in the browser that verified it, until <see cref="Expires"/>. A plain record the web may
/// keep server-side between its pages (an onboarding that verifies a phone, then signs in later): what signs in is the
/// provider's challenge <see cref="Token"/> names, never <see cref="Address"/>, so a copy made with another address signs in
/// the address proved, and a web reading <see cref="Address"/> reads what it was handed.
/// </summary>
/// <param name="Token">The provider's signed verification, the web's alone: never sent to a browser or logged.</param>
public sealed record AddressProof(string Address, AddressKind Kind, DateTimeOffset VerifiedAt, DateTimeOffset Expires, string Flow, string Token)
{
    public override string ToString() => $"{nameof(AddressProof)} {{ Kind = {Kind}, VerifiedAt = {VerifiedAt:o}, Expires = {Expires:o} }}";
}

public static partial class LeveeSignIn
{
    /// <summary>The token endpoint's grant redeeming a verification for a sign-in, as Levee.Identity names it.</summary>
    private const string VerificationGrant = "urn:levee:params:oauth:grant-type:verification";

    /// <summary>
    /// Sends a sign-in code to <paramref name="address"/> (an email, or a phone number in international form), which the web's own
    /// page collected, server-to-server: no redirect, no page of the provider's. The first of a first-party sign-in's three steps,
    /// each callable alone; the web's client is registered first-party (<c>LeveeIdentitySetup.WebClientAsync(..., firstParty: true, ct)</c>).
    /// The answer is the same whether the address has an account, has had its hour's codes, or the send failed. The flow is this
    /// browser's: kept in a cookie of the web's, with the session the browser had as it was sent, so only this browser verifies it
    /// and a sign-in from it holds only while that session does. Posted from a page of the web's (its antiforgery token held).
    /// </summary>
    /// <returns>
    /// The code sent; or <see cref="LeveeErrors.SignInAddressInvalid"/>, <see cref="LeveeErrors.SignInElsewhere"/> (the address
    /// signs in at the provider: send the browser to the web's sign-in), <see cref="LeveeErrors.SignInTooMany"/> (the visitor's
    /// address asked for its hour's, with <see cref="Error.RetryAfter"/>), <see cref="LeveeErrors.SignInRefused"/> (the web isn't a
    /// first-party client), <see cref="LeveeErrors.SignInUnavailable"/>, or <see cref="LeveeErrors.AntiforgeryInvalid"/>; never an exception.
    /// </returns>
    public static async Task<Result<SignInCodeSent>> SendSignInCodeAsync(this HttpContext http, string address, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        Required(http, nameof(SendSignInCodeAsync));
        if (await UnprovedAsync(http) is { } unproved)
        {
            return unproved;
        }
        var log = Log(http);
        var sessions = WebSessions.Of(http);
        var browser = WebSessions.BrowserOf(http);
        BrowserMark? mark;
        try
        {
            // A guest the browser holds by its claim alone (its first form's answer lost) given back now, as a sign-in's challenge
            // gives it back: the flow is bound to its session, which the browser then holds through a sign-in whose answer is lost.
            if (await GuestMerge.GiveBackHeldAsync(http) is var (resumed, resumption))
            {
                await GivenBackAsync(http, resumed, resumption);
            }
            mark = await MarkAsync(http, sessions, browser, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogStoreUnavailable(log, e);
            mark = null;
        }
        if (mark is null)
        {
            return Error.Unavailable(LeveeErrors.SignInUnavailable, "A code couldn't be sent just now: try again.");
        }
        List<(string, string)> fields = [("login_hint", address ?? "")];
        if (Canonical(http.Connection.RemoteIpAddress) is { } visitor)
        {
            fields.Add(("levee_address", visitor.ToString()));
        }
        var now = Now(http);
        var asked = await Provider(http).AskAsync(ChallengeEndpoint, ct, [.. fields]);
        switch (asked)
        {
            case { Status: StatusCodes.Status200OK, Body: { ValueKind: JsonValueKind.Object } body }
                when Text(body, "auth_session") is { Length: > 0 } session && Text(body, "levee_address") is { Length: > 0 } kept
                    && Kind(Text(body, "levee_channel")) is { } kind && After(now, Number(body, "expires_in")) is { } expires
                    && Number(body, "levee_codes_per_hour") is { } perHour and >= 0 and <= int.MaxValue:
                var flow = new FirstPartyFlow(WebSessions.NewId(), session, kept, kind, now.ToUnixTimeSeconds(), now.ToUnixTimeMilliseconds(), browser,
                    mark.Credential, mark.Epoch, mark.Transfer, expires.ToUnixTimeSeconds());
                if (!flow.Keep(http, now, log))
                {
                    return Error.Unavailable(LeveeErrors.SignInUnavailable, "Signing in isn't possible just now: try again.");
                }
                return new SignInCodeSent(kept, kind, expires, (int)perHour, flow.Id);
            // A 200 with no answer this web can hold: never read as one of the refusals below.
            case { Status: StatusCodes.Status200OK }:
                LogFirstPartyUnavailable(log, asked.Status, "an answer the web couldn't read");
                return Error.Unavailable(LeveeErrors.SignInUnavailable, "A code couldn't be sent just now: try again.");
            case { Status: StatusCodes.Status400BadRequest, Error: "invalid_request" }:
                return Error.Validation(LeveeErrors.SignInAddressInvalid, "That isn't an email address or a phone number we can send a code to.");
            case { Status: StatusCodes.Status403Forbidden, Error: "redirect_to_web" }:
                return Error.Forbidden(LeveeErrors.SignInElsewhere, "This address signs in at its own provider.");
            // The provider's own answer of the visitor's rate: any other 429 (a proxy's, a limiter in front) says nothing of it.
            case { Status: StatusCodes.Status429TooManyRequests, Error: "slow_down" }:
                return Error.Unavailable(LeveeErrors.SignInTooMany, "Too many codes asked for from here this hour: try again later.", asked.RetryAfter ?? TimeSpan.FromMinutes(1));
            case { Status: StatusCodes.Status429TooManyRequests }:
                LogFirstPartyUnavailable(log, asked.Status, asked.Error);
                return Error.Unavailable(LeveeErrors.SignInUnavailable, "A code couldn't be sent just now: try again.");
            case { Error: "unauthorized_client" or "invalid_client" } or { Status: StatusCodes.Status404NotFound }:
                LogFirstPartyRefused(log, asked.Status, asked.Error);
                return Error.Forbidden(LeveeErrors.SignInRefused, "Signing in here isn't possible.");
            default:
                LogFirstPartyUnavailable(log, asked.Status, asked.Error);
                return Error.Unavailable(LeveeErrors.SignInUnavailable, "A code couldn't be sent just now: try again.");
        }
    }

    /// <summary>
    /// Checks the <paramref name="code"/> the person typed into the web's own page against the code sent in this browser's flow
    /// (<paramref name="flow"/>, else its newest), server-to-server: a success proves the address, and only that. It makes no
    /// account and signs no one in (a wrong guess at a live code counts towards the lockout of the account holding the address,
    /// which the provider reads for it), so a web may verify an address with no account ever existing (a phone checked in
    /// onboarding, before a credit pull) and anyone signed in may verify one. The second of a first-party sign-in's three steps.
    /// </summary>
    /// <returns>
    /// The address proved, for <see cref="SignInWithProofAsync"/> within its lifetime; or <see cref="LeveeErrors.SignInCodeWrong"/>,
    /// <see cref="LeveeErrors.SignInCodeExpired"/> (none live in this browser, or its tries spent: send a new one), <see cref="LeveeErrors.SignInElsewhere"/>, <see cref="LeveeErrors.SignInRefused"/>,
    /// <see cref="LeveeErrors.SignInUnavailable"/>, or <see cref="LeveeErrors.AntiforgeryInvalid"/>; never an exception.
    /// </returns>
    public static async Task<Result<AddressProof>> VerifySignInCodeAsync(this HttpContext http, string code, string? flow = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        Required(http, nameof(VerifySignInCodeAsync));
        if (await UnprovedAsync(http) is { } unproved)
        {
            return unproved;
        }
        if (FirstPartyFlow.Read(http, flow) is not { } kept || kept.Browser != WebSessions.BrowserOf(http))
        {
            return Error.Validation(LeveeErrors.SignInCodeExpired, "No code is waiting in this browser: send a new one.");
        }
        var log = Log(http);
        var asked = await Provider(http).AskAsync(ChallengeEndpoint, ct, ("auth_session", kept.Session), ("code", code ?? ""));
        switch (asked)
        {
            case { Status: StatusCodes.Status200OK, Body: { ValueKind: JsonValueKind.Object } body }
                when Text(body, "verification") is { Length: > 0 } token && Instant(Number(body, "levee_verified_at")) is { } verifiedAt
                    && After(verifiedAt, Number(body, "expires_in")) is { } until:
                return new AddressProof(kept.Address, kept.Kind, verifiedAt, until, kept.Id, token);
            case { Status: StatusCodes.Status200OK }:
                LogFirstPartyUnavailable(log, asked.Status, "an answer the web couldn't read");
                return Error.Unavailable(LeveeErrors.SignInUnavailable, "The code couldn't be checked just now: try again.");
            case { Error: "invalid_code" }:
                return Error.Validation(LeveeErrors.SignInCodeWrong, "That code wasn't confirmed: check it, or send a new one.");
            // Spent for good: no wait makes this challenge's code work again, only a new one.
            case { Error: "too_many_attempts" }:
                return Error.Validation(LeveeErrors.SignInCodeExpired, "That code's tries are spent: send a new one.");
            case { Error: "expired_code" or "invalid_session" }:
                return Error.Validation(LeveeErrors.SignInCodeExpired, "That code has expired: send a new one.");
            case { Status: StatusCodes.Status403Forbidden, Error: "redirect_to_web" }:
                return Error.Forbidden(LeveeErrors.SignInElsewhere, "This address signs in at its own provider.");
            case { Error: "unauthorized_client" or "invalid_client" } or { Status: StatusCodes.Status404NotFound }:
                LogFirstPartyRefused(log, asked.Status, asked.Error);
                return Error.Forbidden(LeveeErrors.SignInRefused, "Signing in here isn't possible.");
            default:
                LogFirstPartyUnavailable(log, asked.Status, asked.Error);
                return Error.Unavailable(LeveeErrors.SignInUnavailable, "The code couldn't be checked just now: try again.");
        }
    }

    /// <summary>
    /// Signs this browser in as the person <paramref name="proof"/> proved the address of, server-to-server: the provider finds the
    /// account holding the address or makes it, asks the app's sign-in decision (<c>Decides</c>), and issues the person's tokens; the
    /// browser's guest, if it has one, is merged into them (the provider's merge: one move, its receipt the app's claim, never
    /// promoted in place); and the web's session is written, so this same request's platform calls are the person's. The third of a
    /// first-party sign-in's steps, and the only one that signs anyone in. The proof is redeemed once, in the browser that verified it,
    /// only while the browser's session is still the one the code was sent from. Someone signed in already is answered, not replaced.
    /// </summary>
    /// <returns>
    /// The caller the request is now (<see cref="Caller.Person"/> or <see cref="Caller.Staff"/>); or <see cref="LeveeErrors.SignInVerificationInvalid"/>
    /// (spent, expired, another browser's: verify again), <see cref="LeveeErrors.SignInRefused"/> (the decision, or the account can't
    /// sign in), <see cref="LeveeErrors.SignInElsewhere"/>, <see cref="LeveeErrors.SignInSignedIn"/>, <see cref="LeveeErrors.SignInSessionChanged"/>
    /// (send a new code from where the browser is now), <see cref="LeveeErrors.SignInGuestMoved"/>, <see cref="LeveeErrors.SignInGuestRefused"/>,
    /// <see cref="LeveeErrors.SignInUnavailable"/> (a fresh code then: the proof may be spent; a guest's move it began settles on that
    /// sign-in), or <see cref="LeveeErrors.AntiforgeryInvalid"/>; never an exception.
    /// </returns>
    public static async Task<Result<Caller>> SignInWithProofAsync(this HttpContext http, AddressProof proof, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(proof);
        var options = Required(http, nameof(SignInWithProofAsync));
        if (await UnprovedAsync(http) is { } unproved)
        {
            return unproved;
        }
        if (http.User.SignedIn() && http.User.LeveeCaller() != Caller.Guest)
        {
            return Error.Conflict(LeveeErrors.SignInSignedIn, "Someone is signed in here already: sign out first.");
        }
        var browser = WebSessions.BrowserOf(http);
        if (FirstPartyFlow.Read(http, proof.Flow) is not { } flow || flow.Browser != browser)
        {
            return Error.Validation(LeveeErrors.SignInVerificationInvalid, "That verification isn't this browser's: verify the address again.");
        }
        var log = Log(http);
        var sessions = WebSessions.Of(http);
        // Only from the session the code was sent from: anything since (signed out, another guest, a sign-in) redeems nothing.
        string checkedEpoch;
        try
        {
            var now = await MarkAsync(http, sessions, browser, ct);
            if (now is null)
            {
                return Error.Unavailable(LeveeErrors.SignInUnavailable, "Signing in isn't possible just now: try again.");
            }
            if (now.Credential != flow.Credential || now.Epoch != flow.Epoch
                || flow.Transfer is { } carried && (await sessions.ReferenceAsync(http))?.Transfer != carried)
            {
                // That flow can never be this browser's sign-in again: its code is for the session the browser had.
                flow.End(http);
                return Changed(log);
            }
            checkedEpoch = now.Epoch;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogStoreUnavailable(log, e);
            return Error.Unavailable(LeveeErrors.SignInUnavailable, "Signing in isn't possible just now: try again.");
        }

        var asked = await Provider(http).AskAsync(c => c.TokenEndpoint, ct, ("grant_type", VerificationGrant), ("scope", "openid offline_access"),
            ("levee_verification_token", proof.Token), ("levee_session_token", flow.Session));
        if (asked is { Status: StatusCodes.Status400BadRequest, Error: "invalid_grant" } && asked.Body is { } refusal && Text(refusal, "levee_reason") == "redirect_to_web")
        {
            return Error.Forbidden(LeveeErrors.SignInElsewhere, "This address signs in at its own provider.");
        }
        if (asked is { Error: "access_denied" } && asked.Body is { } uninvited && Text(uninvited, "levee_reason") == "uninvited")
        {
            return Error.Forbidden(LeveeErrors.SignInUninvited, "No invitation names this address, so no account was made: sign in with the address the invitation was sent to.");
        }
        switch (asked)
        {
            case { Status: StatusCodes.Status400BadRequest, Error: "invalid_grant" }:
                return Error.Validation(LeveeErrors.SignInVerificationInvalid, "That verification is spent or expired: verify the address again.");
            case { Error: "access_denied" }:
                LogFirstPartyRefused(log, asked.Status, asked.Error);
                return Error.Forbidden(LeveeErrors.SignInRefused, "This account can't sign in here.");
            case { Error: "unauthorized_client" or "invalid_client" or "unsupported_grant_type" }:
                LogFirstPartyRefused(log, asked.Status, asked.Error);
                return Error.Forbidden(LeveeErrors.SignInRefused, "Signing in here isn't possible.");
        }
        if (asked.Status != StatusCodes.Status200OK || asked.Body is not { } answer)
        {
            LogFirstPartyUnavailable(log, asked.Status, asked.Error);
            return Error.Unavailable(LeveeErrors.SignInUnavailable, "Signing in isn't possible just now: try again.");
        }

        // The person's tokens are issued: from here, what doesn't sign the browser in revokes them, unless the session may hold them.
        try
        {
            return await InstallAsync(http, flow, answer, checkedEpoch, options, log, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await OrphanedAsync(http, Text(answer, "refresh_token"));
            throw;
        }
        catch (Exception e)
        {
            LogStoreUnavailable(log, e);
            await OrphanedAsync(http, Text(answer, "refresh_token"));
            return Error.Unavailable(LeveeErrors.SignInUnavailable, "Signing in isn't possible just now: send a new code to try again.");
        }
    }

    /// <summary>
    /// The person the provider answered, installed over the session the code was sent from, as a sign-in's callback installs one:
    /// the browser's guest carried and merged first, then the session written, conditional on the epoch this request checked.
    /// </summary>
    private static async Task<Result<Caller>> InstallAsync(HttpContext http, FirstPartyFlow flow, JsonElement answer, string checkedEpoch,
        LeveeSignInOptions options, ILogger log, CancellationToken ct)
    {
        var sessions = WebSessions.Of(http);
        var refresh = Text(answer, "refresh_token");
        var oidc = http.RequestServices.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme);
        if (await TicketAsync(oidc, answer, Now(http), options, identity => LeveeClaims.Parse(identity.FindFirst(LeveeClaims.Caller)?.Value) is Caller.Person or Caller.Staff
                && identity.FindFirst(LeveeClaims.FirstParty)?.Value == oidc.ClientId, ct) is not var (principal, properties))
        {
            LogFirstPartyUnavailable(log, StatusCodes.Status200OK, "the identity token didn't hold");
            await OrphanedAsync(http, refresh);
            return Error.Unavailable(LeveeErrors.SignInUnavailable, "Signing in isn't possible just now: try again.");
        }
        // The guest is carried only once the person is: a sign-in refused before it leaves the browser's guest as it was.
        var reference = await GuestMerge.CarriedAsync(http);
        if (reference is null && GuestMerge.IsGuest((await GuestMerge.HeldAsync(http))?.Principal))
        {
            await OrphanedAsync(http, refresh);
            return Changed(log);
        }
        var bound = checkedEpoch;
        if (reference is not null)
        {
            if (await sessions.MarkAsync(http, checkedEpoch, reference.Transfer) is not { } marked)
            {
                await OrphanedAsync(http, refresh);
                return Changed(log);
            }
            bound = marked;
            var held = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            var same = held is { Succeeded: true, Principal: { } guest } && guest.FindFirst(LeveeClaims.Subject)?.Value == reference.Guest
                && guest.FindFirst(LeveeClaims.SessionId)?.Value == reference.Session;
            var merged = await GuestMerge.AskAsync(http, properties.GetTokenValue("access_token") ?? "", reference.Guest, reference.Transfer,
                flow.Since.ToString(CultureInfo.InvariantCulture), same ? held.Properties!.GetTokenValue("access_token") : null, log);
            switch (merged)
            {
                case MergeAnswer.Merged or MergeAnswer.Gone:
                    break;
                case MergeAnswer.MovedToAnother:
                    await OrphanedAsync(http, refresh);
                    return Error.Conflict(LeveeErrors.SignInGuestMoved, "What you made here went to the person who signed in on this browser before: sign in as them, or sign out.");
                case MergeAnswer.Refused:
                    await OrphanedAsync(http, refresh);
                    return Error.Forbidden(LeveeErrors.SignInGuestRefused, "What you made here couldn't be moved to this account; it's kept as it was.");
                case MergeAnswer.PersonRefused:
                    await OrphanedAsync(http, refresh);
                    return Error.Forbidden(LeveeErrors.SignInRefused, "This account can't sign in here.");
                case MergeAnswer.Ended:
                    await sessions.ForgetReferenceAsync(http, reference.Transfer, marked);
                    await OrphanedAsync(http, refresh);
                    return Changed(log);
                default:
                    await OrphanedAsync(http, refresh);
                    return Error.Unavailable(LeveeErrors.SignInUnavailable, "Signing in isn't possible just now: send a new code to try again.");
            }
        }
        // Written over the session the code was sent from and nothing since, as a sign-in's callback writes it.
        var none = (await sessions.LoadAsync(http)).Selected is null;
        if (none)
        {
            var credential = WebSessions.NewId();
            if (!await sessions.ClaimForPersonAsync(WebSessions.BrowserOf(http), checkedEpoch, credential, ct))
            {
                await OrphanedAsync(http, refresh);
                return Changed(log);
            }
            http.Items[WebSessions.BeginsUnder] = credential;
        }
        if (!await sessions.BeginAsync(http, principal, properties, await sessions.LoadAsync(http), none ? null : bound))
        {
            await OrphanedAsync(http, refresh);
            return http.Items.ContainsKey(WebSessions.Uncertain)
                ? Error.Unavailable(LeveeErrors.SignInUnavailable, "Signing in isn't possible just now: try again.")
                : Changed(log);
        }
        http.Items[Installed] = true;
        await SessionCookies.AdoptAsync(http, new AuthenticationTicket(principal, properties, CookieAuthenticationDefaults.AuthenticationScheme));
        flow.End(http);
        Become(http, principal);
        return http.User.LeveeCaller() ?? Caller.Person;
    }

    /// <summary>
    /// <see cref="VerifySignInCodeAsync"/> then <see cref="SignInWithProofAsync"/>, for a page that signs in as soon as the code is
    /// right: either step's answer, as each gives it.
    /// </summary>
    public static async Task<Result<Caller>> SignInWithCodeAsync(this HttpContext http, string code, string? flow = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        var verified = await http.VerifySignInCodeAsync(code, flow, ct);
        return verified.IsSuccess ? await http.SignInWithProofAsync(verified.Value, ct) : verified.Error!;
    }

    private static LeveeSignInOptions Required(HttpContext http, string helper) => http.RequestServices.GetService<LeveeSignInOptions>()
        ?? throw new InvalidOperationException($"{helper} asks the web's identity provider to sign someone in, and the web registers no sign-in. "
            + "Fix: builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration), its client registered with firstParty: true.");

    /// <summary>A post of the web's own page, its antiforgery token held: a first-party flow is bound to the browser that asked.</summary>
    private static async Task<Error?> UnprovedAsync(HttpContext http) => WebSessions.BrowserOf(http) is { Length: > 0 } && await FormHeldAsync(http)
        ? null
        : Error.Validation(LeveeErrors.AntiforgeryInvalid, "The form carries no antiforgery token its browser's cookie holds. "
            + "Fix: post it from a page of the web, the form carrying <AntiforgeryToken />, never to an endpoint with DisableAntiforgery().");

    private static Error Changed(ILogger log)
    {
        LogFirstPartyChanged(log);
        return Error.Conflict(LeveeErrors.SignInSessionChanged, "This browser's session changed since the code was sent: send a new one.");
    }

    /// <summary>Set once a first-party sign-in's session is written: its tokens are the browser's from then.</summary>
    private static readonly object Installed = new();

    /// <summary>
    /// A sign-in's tokens no session holds, revoked under a bound of their own: never where the session may hold them after all
    /// (<see cref="WebSessions.Uncertain"/>). A revocation that fails is logged: they were never kept or sent anywhere.
    /// </summary>
    private static async Task OrphanedAsync(HttpContext http, string? refresh)
    {
        if (http.Items.ContainsKey(WebSessions.Uncertain) || http.Items.ContainsKey(Installed) || refresh is null)
        {
            return;
        }
        using var bounded = new CancellationTokenSource(RevokeFor);
        await Provider(http).RevokeAsync(refresh, bounded.Token);
    }

    /// <summary>The browser's session as a first-party flow binds to it: its credential and epoch, or, presenting none, its guest claim's version.</summary>
    private sealed record BrowserMark(string Credential, string Epoch, string? Transfer);

    private static async Task<BrowserMark?> MarkAsync(HttpContext http, WebSessions sessions, string browser, CancellationToken ct)
    {
        var session = await sessions.LoadAsync(http);
        if (session.Status == SessionStatus.Unavailable)
        {
            return null;
        }
        return session.Selected is { } credential
            ? new(credential.Id, session.State?.Epoch ?? WebSessions.Absent, (await sessions.ReferenceAsync(http))?.Transfer)
            : new("-", await sessions.SlotAsync(http, browser, ct), null);
    }

    private static string? ChallengeEndpoint(OpenIdConnectConfiguration configuration) => Web.Provider.Named(configuration, "levee_challenge_endpoint");

    private static string? Text(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Number(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var n) ? n : null;

    // A provider's number out of the clock's range is no answer: read as one, it would throw out of a helper that answers a Result.
    private static DateTimeOffset? Instant(long? seconds) =>
        seconds is { } s && s >= DateTimeOffset.MinValue.ToUnixTimeSeconds() && s <= DateTimeOffset.MaxValue.ToUnixTimeSeconds() ? DateTimeOffset.FromUnixTimeSeconds(s) : null;

    private static DateTimeOffset? After(DateTimeOffset from, long? seconds) =>
        seconds is { } s && s > 0 && s <= DateTimeOffset.MaxValue.ToUnixTimeSeconds() - from.ToUnixTimeSeconds() ? from.AddSeconds(s) : null;

    private static AddressKind? Kind(string? channel) => channel switch
    {
        "email" => AddressKind.Email,
        "sms" => AddressKind.Phone,
        _ => null,
    };

    [LoggerMessage(LogLevel.Warning, "The identity provider refused the web's first-party sign-in ({Status}, {Error}): the app's sign-in decision, the account, or the web's client isn't registered first-party (WebClientAsync(..., firstParty: true)).")]
    private static partial void LogFirstPartyRefused(ILogger logger, int status, string? error);

    [LoggerMessage(LogLevel.Warning, "The identity provider couldn't answer the web's first-party sign-in (status {Status}, {Error}).")]
    private static partial void LogFirstPartyUnavailable(ILogger logger, int status, string? error);

    [LoggerMessage(LogLevel.Information, "A first-party sign-in found the browser's session changed since its code was sent: nothing was written.")]
    private static partial void LogFirstPartyChanged(ILogger logger);

    [LoggerMessage(LogLevel.Error, "A first-party sign-in's flow couldn't be sealed into its cookie: the browser can't verify the code its challenge sent. Check the web's Data Protection key ring.")]
    internal static partial void LogFlowUnprotected(ILogger logger, Exception exception);
}

/// <summary>
/// A first-party sign-in's flow in this browser: the provider's challenge (<c>auth_session</c>), the address it was sent to, when,
/// and the session the browser had then, kept in a protected cookie of the web's own per flow, so another tab's flow never
/// replaces it and no other browser verifies or redeems it.
/// </summary>
/// <param name="Made">When it was kept, to the millisecond: a page naming no flow goes on with the newest.</param>
internal sealed record FirstPartyFlow(string Id, string Session, string Address, AddressKind Kind, long Since, long Made, string Browser, string Credential,
    string Epoch, string? Transfer, long Expires)
{
    /// <summary>A verification lives past its code: the cookie lasts for both.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(25);

    private const string Purpose = "Levee.Web.FirstPartyFlow";

    private static string Prefix(HttpContext http) => LeveeCookies.Name(LeveeCookies.SignInFlow, http.RequestServices.GetRequiredService<IHostEnvironment>()) + ".";

    private static IDataProtector Protector(HttpContext http) => http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector(Purpose);

    /// <summary>How many flows a browser holds at once: a send past them ends the oldest, so its cookies stay a few.</summary>
    private const int Most = 3;

    /// <summary>Kept in its cookie, or false where it couldn't be sealed (the key ring failing): then no cookie is touched.</summary>
    public bool Keep(HttpContext http, DateTimeOffset now, ILogger log)
    {
        string sealedFlow;
        try
        {
            sealedFlow = Protector(http).ToTimeLimitedDataProtector().Protect(JsonSerializer.Serialize(this), now + Lifetime);
        }
        catch (Exception e)
        {
            LeveeSignIn.LogFlowUnprotected(log, e);
            return false;
        }
        var prefix = Prefix(http);
        foreach (var older in http.Request.Cookies.Where(c => c.Key.StartsWith(prefix, StringComparison.Ordinal))
            .Select(c => (c.Key, Flow: Open(http, c.Value))).OrderByDescending(f => f.Flow?.Made ?? 0).Skip(Most - 1))
        {
            http.Response.Cookies.Delete(older.Key, Options(http));
        }
        var options = Options(http);
        options.MaxAge = Lifetime;
        http.Response.Cookies.Append(prefix + Id, sealedFlow, options);
        return true;
    }

    public void End(HttpContext http) => http.Response.Cookies.Delete(Prefix(http) + Id, Options(http));

    /// <summary>Every flow this browser holds ended (a sign-out).</summary>
    public static void EndAll(HttpContext http)
    {
        var prefix = Prefix(http);
        foreach (var name in http.Request.Cookies.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)))
        {
            http.Response.Cookies.Delete(name, Options(http));
        }
    }

    /// <summary>The flow <paramref name="named"/>, else the newest this browser holds; null for none that opens.</summary>
    public static FirstPartyFlow? Read(HttpContext http, string? named)
    {
        var prefix = Prefix(http);
        return http.Request.Cookies.Where(c => named is null ? c.Key.StartsWith(prefix, StringComparison.Ordinal) : c.Key == prefix + named)
            .Select(c => Open(http, c.Value)).OfType<FirstPartyFlow>().Where(f => named is null || f.Id == named).MaxBy(f => f.Made);
    }

    private static FirstPartyFlow? Open(HttpContext http, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<FirstPartyFlow>(Protector(http).ToTimeLimitedDataProtector().Unprotect(value));
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or JsonException)
        {
            return null;
        }
    }

    private static CookieOptions Options(HttpContext http) => new()
    {
        HttpOnly = true,
        Secure = http.Request.IsHttps,
        SameSite = SameSiteMode.Strict,
        Path = http.Request.PathBase.HasValue ? http.Request.PathBase.Value : "/",
        IsEssential = true,
    };

    public override string ToString() => $"{nameof(FirstPartyFlow)} {{ Id = {Id}, Kind = {Kind} }}";
}
