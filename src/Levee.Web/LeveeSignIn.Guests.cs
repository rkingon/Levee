using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Levee.Web;

public static partial class LeveeSignIn
{
    /// <summary>The token endpoint's grant that starts a guest with no browser, as Levee.Identity names it.</summary>
    private const string GuestGrant = "urn:levee:params:oauth:grant-type:guest";

    /// <summary>
    /// Makes this request's visitor a guest, the first time it needs a caller (its first write, the funnel's first answer):
    /// the web asks the provider for one server-to-server, the browser sent to no page of the provider's, and signs this browser
    /// in with the web's own cookie, as a sign-in would, so this same request's platform calls already carry the guest's token. Someone signed in
    /// already (a person, staff, a guest) stays who they are, and nothing is asked. Browsing creates nothing: call it from the
    /// one action that needs a caller, never from several at once, since two calls from a browser with no cookie yet are two
    /// visitors. Signing in later carries what the guest made to the person who signs in, merged server-to-server; the guest has
    /// no link back, held by this browser's cookie alone. The web's client is registered for guests
    /// (<c>LeveeIdentitySetup.WebClientAsync(..., guests: true, ct)</c>), and the visitor's address the provider counts by is
    /// <c>Connection.RemoteIpAddress</c>, so behind a proxy the web runs <c>UseForwardedHeaders</c> first.
    /// </summary>
    /// <returns>
    /// The caller the request is now (<see cref="Caller.Guest"/>, or who was signed in already); or what the app shows instead:
    /// <see cref="LeveeErrors.GuestsTooMany"/> (429, its <see cref="Error.RetryAfter"/>), <see cref="LeveeErrors.GuestRefused"/>,
    /// <see cref="LeveeErrors.GuestUnavailable"/> (try again: the form sent again starts the guest, or is the guest it started;
    /// answered through <see cref="LeveeResults.Failure(Error)"/> or a fragment's failure where the browser held a session that
    /// isn't live, it's a 307 the browser follows, sending the form again itself),
    /// <see cref="LeveeErrors.GuestKeyMissing"/> for a form without its key, or <see cref="LeveeErrors.Unauthenticated"/> while a
    /// sign-in carrying the browser's guest is still to be answered (the browser signs in), never an exception.
    /// </returns>
    public static async Task<Result<Caller>> SignInAsGuestAsync(this HttpContext http, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        // A form sent again by the browser itself after someone signed in meanwhile (another tab) goes on only under a token
        // that names them: the form was its visitor's, never theirs.
        if (http.User.SignedIn() && SentAgainHere(http) && !await FormsOwnAsync(http))
        {
            return Error.Validation(LeveeErrors.AntiforgeryInvalid, "The page's antiforgery token is missing or no longer valid: reload the page and try again.");
        }
        if (http.User.SignedIn())
        {
            return http.User.LeveeCaller() ?? Caller.Person;
        }
        var options = http.RequestServices.GetService<LeveeSignInOptions>() ?? throw new InvalidOperationException(
            "SignInAsGuestAsync asks the web's identity provider for a guest, and the web registers no sign-in. "
            + "Fix: builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration), its client registered with guests: true.");
        var log = Log(http);
        if (WebSessions.BrowserOf(http) is not { Length: > 0 })
        {
            LogGuestKeyMissing(log);
            return Error.Validation(LeveeErrors.GuestKeyMissing, "The form that starts a guest carries no antiforgery cookie to tie its key to its "
                + "browser. Fix: post it from a page of the web, the form carrying <AntiforgeryToken /> and <GuestKey />, never to an endpoint "
                + "with DisableAntiforgery().");
        }
        // Held to its form's own proof: a guest given back to a browser by its antiforgery cookie is given only to a form of its own.
        if (!await FormHeldAsync(http))
        {
            LogGuestKeyMissing(log);
            return Error.Validation(LeveeErrors.GuestKeyMissing, "The form that starts a guest carries no antiforgery token its browser's cookie holds. "
                + "Fix: post it from a page of the web, the form carrying <AntiforgeryToken /> and <GuestKey />, never to an endpoint with DisableAntiforgery().");
        }
        // Read only once the check above held: a form the antiforgery middleware refused throws as it's read.
        if (await GuestKeyAsync(http) is not { } key)
        {
            LogGuestKeyMissing(log);
            return Error.Validation(LeveeErrors.GuestKeyMissing, "The form that starts a guest carries no key. "
                + "Fix: render <GuestKey /> inside it, beside <AntiforgeryToken /> (an HxForm carries one already).");
        }
        var sessions = WebSessions.Of(http);
        var session = await sessions.LoadAsync(http);
        if (session.Status == SessionStatus.Unavailable)
        {
            return Error.Unavailable(LeveeErrors.GuestUnavailable, "A guest couldn't be started just now: try again.");
        }
        bool outstanding;
        try
        {
            outstanding = await sessions.OutstandingAsync(http);
        }
        catch (Exception e) when (e is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            LogStoreUnavailable(log, e);
            return Error.Unavailable(LeveeErrors.GuestUnavailable, "A guest couldn't be started just now: try again.");
        }
        if (outstanding)
        {
            // The browser's guest is being carried into a sign-in whose answer it hasn't had: that's answered first.
            return Error.Unauthenticated("A sign-in carrying this browser's guest is still to be answered: sign in to go on.");
        }
        if (session is { Reservation: null, Selected: null } && SentAgainHere(http))
        {
            // Sent again for the reservation it was given, presenting neither it nor the session it was reserved from: never a
            // guest begun afresh in its place.
            return Error.Unavailable(LeveeErrors.GuestUnavailable, "A guest couldn't be started just now: try again.");
        }
        if (session is { Reservation: null, Selected: not null })
        {
            // The browser holds a session that isn't live: its guest goes into a credential it holds first, so no answer lost or
            // late on the way can leave its first write where the browser can't reach it.
            var unavailable = Error.Unavailable(LeveeErrors.GuestUnavailable, "A guest couldn't be started just now: try again.");
            // Sent again by the browser itself, once: never a try already sent again, nor one sent before a sign-out that retired
            // the reservation it carried, which the browser asked to be no one after.
            if (await sessions.ReserveAsync(http) && !SentAgainHere(http) && !await PresentsRetiredAsync(sessions, http, session, log))
            {
                http.Items[SendAgainItem] = unavailable;
            }
            return unavailable;
        }
        var reserved = session.Reservation?.Credential.Id;
        var (claimed, credential, made) = await KeyedAsync(sessions, http, reserved, reserved ?? WebSessions.NewId(), Rendered(key), log);
        if (made)
        {
            // The form sent again after its answer was lost: the guest it made, given back, never a second one, and this request
            // that guest once its session holds as any does (refreshed if due); otherwise its next try, presenting it, may be. One
            // gone for good is ended as it's found, and the form sent again after that starts a guest of its own.
            if (await ResumedAsync(sessions, http, credential!, log) is not { } resumed)
            {
                return Error.Unavailable(LeveeErrors.GuestUnavailable, "A guest couldn't be started just now: try again.");
            }
            Resumption resumption;
            try
            {
                resumption = await SessionCookies.ResumeAsync(http, resumed);
            }
            catch (Exception e) when (e is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
            {
                LogStoreUnavailable(log, e);
                return Error.Unavailable(LeveeErrors.GuestUnavailable, "A guest couldn't be started just now: try again.");
            }
            return await GivenBackAsync(http, resumed, resumption) switch
            {
                Resumption.Holds => Caller.Guest,
                Resumption.Unrefreshed => Error.Unavailable(LeveeErrors.GuestUnavailable, "Your guest is back: try again."),
                _ => Error.Unavailable(LeveeErrors.GuestUnavailable, "A guest couldn't be started just now: try again."),
            };
        }
        // A reservation is used under its own credential, which a key claimed for another can't be.
        if (!claimed || reserved is not null && credential != reserved)
        {
            return Error.Unavailable(LeveeErrors.GuestUnavailable, "A guest couldn't be started just now: try again.");
        }
        http.Items[WebSessions.BeginsUnder] = credential;
        var started = await StartGuestAsync(http, options, log, ct);
        if (started.IsSuccess || http.Items.ContainsKey(WebSessions.Uncertain))
        {
            // One the store may have kept stays claimed: the form sent again finds the guest, or the claim lapses.
            return started;
        }
        await sessions.ReleaseKeyAsync(http, reserved, credential!);
        return started;
    }

    /// <summary>
    /// A post of the web's own form, its antiforgery token held by the browser's cookie, checked here where nothing checked it before:
    /// never an endpoint exempt from the check, nor one the check refused.
    /// </summary>
    private static async Task<bool> FormHeldAsync(HttpContext http) =>
        HttpMethods.IsPost(http.Request.Method)
        && http.GetEndpoint()?.Metadata.GetMetadata<IAntiforgeryMetadata>() is not { RequiresValidation: false }
        && await FormsOwnAsync(http);

    /// <summary>
    /// The query parameter marking a guest start the browser sent again with the credential just reserved for its guest: that
    /// try is never sent round again: one that still presents no reservation is answered <see cref="LeveeErrors.GuestUnavailable"/>.
    /// </summary>
    internal const string SentAgain = "levee_reserved";

    /// <summary>The failure of a guest start that just reserved its guest's credential, answered by sending the form again.</summary>
    internal static readonly object SendAgainItem = new();

    /// <summary>The query the browser sent, as it sent it, whatever the pipeline rewrote since: the address it's sent again to.</summary>
    internal static string SentQuery(HttpContext http)
    {
        var target = http.Features.Get<IHttpRequestFeature>()?.RawTarget is { Length: > 0 } raw
            ? raw
            : http.Request.QueryString.Value ?? "";
        return target.IndexOf('?', StringComparison.Ordinal) is var at and >= 0 ? target[(at + 1)..] : "";
    }

    private static bool SentAgainHere(HttpContext http) => QueryHelpers.ParseQuery(SentQuery(http)).ContainsKey(SentAgain);

    /// <summary>As <see cref="WebSessions.PresentsRetiredAsync"/>, a store that can't answer read as yes: the form isn't sent again on a guess.</summary>
    private static async Task<bool> PresentsRetiredAsync(WebSessions sessions, HttpContext http, BrowserSession session, ILogger log)
    {
        try
        {
            return await sessions.PresentsRetiredAsync(http, session);
        }
        catch (Exception e) when (e is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            LogStoreUnavailable(log, e);
            return true;
        }
    }

    /// <summary>Whether the request carries a token its browser's antiforgery cookie holds for its caller: as checked already, else checked now.</summary>
    private static async Task<bool> FormsOwnAsync(HttpContext http) => http.Features.Get<IAntiforgeryValidationFeature>() is { } validated
        ? validated.IsValid
        : http.RequestServices.GetService<IAntiforgery>() is { } antiforgery && await antiforgery.IsRequestValidAsync(http);

    /// <summary>The form key the request carries, as posted (<c>idempotency-key</c>), else its <c>Idempotency-Key</c> header.</summary>
    private static async Task<string?> GuestKeyAsync(HttpContext http)
    {
        string? key = null;
        if (http.Request.HasFormContentType && (await http.Request.ReadFormAsync(http.RequestAborted)).TryGetValue(PostedKey.Field, out var posted))
        {
            key = posted is [{ } one] ? one : null;
        }
        key ??= http.Request.Headers["Idempotency-Key"] is [{ } header] ? header : null;
        // A key of its form's own, as GuestKey and HxForm write one: never a value another browser's form would carry too, nor one
        // whose time no clock reads.
        return Guid.TryParse(key, out var parsed) && parsed != Guid.Empty && (parsed.Version != 7 || Rendered(parsed.ToString()) is not null) ? parsed.ToString() : null;
    }

    /// <summary>
    /// When the form a key came with was rendered: its key's own time, as <c>GuestKey</c> and <c>HxForm</c> make one; null for a key
    /// of another version, or one whose time no clock reads.
    /// </summary>
    private static DateTimeOffset? Rendered(string key) =>
        Guid.TryParse(key, out var parsed) && parsed.Version == 7 && Convert.ToInt64(parsed.ToString("N")[..12], 16) is var milliseconds
        && milliseconds <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()
            ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds)
            : null;

    private static async Task<(bool Claimed, string? Credential, bool Made)> KeyedAsync(WebSessions sessions, HttpContext http, string? reservation, string proposed,
        DateTimeOffset? rendered, ILogger log)
    {
        try
        {
            return await sessions.ClaimKeyAsync(http, reservation, proposed, rendered);
        }
        catch (Exception e) when (e is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            LogStoreUnavailable(log, e);
            return (false, null, false);
        }
    }

    private static async Task<AuthenticationTicket?> ResumedAsync(WebSessions sessions, HttpContext http, string made, ILogger log)
    {
        try
        {
            return await sessions.ResumeAsync(http, made);
        }
        catch (Exception e) when (e is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            LogStoreUnavailable(log, e);
            return null;
        }
    }

    /// <summary>The guest asked of the provider and signed in under the credential this request claimed for it.</summary>
    private static async Task<Result<Caller>> StartGuestAsync(HttpContext http, LeveeSignInOptions options, ILogger log, CancellationToken ct)
    {
        var oidc = http.RequestServices.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme);
        List<(string, string)> fields = [("grant_type", GuestGrant), ("scope", "openid offline_access")];
        if (Canonical(http.Connection.RemoteIpAddress) is { } visitor)
        {
            fields.Add(("levee_address", visitor.ToString()));
        }
        var asked = await Provider(http).AskAsync(c => c.TokenEndpoint, ct, [.. fields]);
        if (asked.Status == StatusCodes.Status429TooManyRequests)
        {
            return Error.Unavailable(LeveeErrors.GuestsTooMany, "Too many guests started from this address just now: try again later.",
                asked.RetryAfter ?? TimeSpan.FromMinutes(1));
        }
        if (asked.Status is >= 400 and < 500 && asked.Error is "invalid_grant" or "access_denied" or "unauthorized_client" or "invalid_client"
            or "unsupported_grant_type")
        {
            LogGuestRefused(log, asked.Error);
            return Error.Forbidden(LeveeErrors.GuestRefused, "A guest can't be started here.");
        }
        if (asked.Status != StatusCodes.Status200OK || asked.Body is not { } answer
            || await GuestTicketAsync(oidc, answer, Now(http), options, ct) is not var (principal, properties))
        {
            LogGuestUnavailable(log, asked.Status, asked.Error);
            return Error.Unavailable(LeveeErrors.GuestUnavailable, "A guest couldn't be started just now: try again.");
        }
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, properties);
        if (http.Items.ContainsKey(SessionCookies.Unbegun))
        {
            // The browser's session changed while the guest was made (another tab's sign-in): it stays, and this guest, which
            // nothing holds, ends; unless the store may have kept it after all, which its form sent again finds.
            if (!http.Items.ContainsKey(WebSessions.Uncertain) && properties.GetTokenValue("refresh_token") is { } orphan)
            {
                await Provider(http).RevokeAsync(orphan, ct);
            }
            LogGuestUnavailable(log, StatusCodes.Status409Conflict, "the browser's session changed");
            return Error.Unavailable(LeveeErrors.GuestUnavailable, "A guest couldn't be started just now: try again.");
        }
        Become(http, principal);
        return Caller.Guest;
    }

    /// <summary>
    /// A guest whose cookie this response gives the browser, whatever it answers: the request goes on as that guest where its
    /// session holds now; where its refresh went unanswered, it stays who it was, yet the page is handed the guest's token all the
    /// same, since the browser's next post presents the guest's cookie. One gone for good was taken back as it was validated
    /// (<see cref="SessionCookies.ResumeAsync"/>): the page keeps the visitor's token.
    /// </summary>
    internal static async Task<Resumption> GivenBackAsync(HttpContext http, AuthenticationTicket resumed, Resumption resumption)
    {
        if (resumption == Resumption.Holds)
        {
            Become(http, (await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme)).Principal!);
            return resumption;
        }
        if (resumption == Resumption.Gone)
        {
            return resumption;
        }
        var caller = http.User;
        try
        {
            Become(http, resumed.Principal);
        }
        finally
        {
            http.User = caller;
        }
        return resumption;
    }

    /// <summary>This request goes on as <paramref name="principal"/>: the page's next post carries the antiforgery token of who it is now.</summary>
    private static void Become(HttpContext http, ClaimsPrincipal principal)
    {
        if (http.RequestServices.GetService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>() is not null)
        {
            http.RotateAntiforgery(principal);
        }
        else
        {
            http.User = principal;
        }
    }

    /// <summary>
    /// Signs this browser's caller out, as an endpoint's result, and sends it to <paramref name="returnUrl"/>: the session's refresh
    /// token revoked at the provider, the web's cookie cleared, and the provider's own session ended, so the next sign-in doesn't
    /// come straight back as the same person (a guest, which has none there, goes straight back, as does a browser with no one
    /// signed in). It's the app's decision on its own check, after the sign-in callback's landing
    /// page finds someone it doesn't sign in (a verified person with no household, say); it checks no antiforgery token, so the
    /// endpoint that returns it is the app's to protect: a GET a link reaches signs anyone out who follows the link. htmx is
    /// answered with <c>HX-Redirect</c>. A <paramref name="returnUrl"/> that isn't a path of this web's is its root.
    /// Under Development's sign-in, its cookie is cleared and the browser goes straight back. Recorded as the web's own sign-out
    /// is, the person's (a first-party session's end tells the app's <c>SignsOut</c>): an app that needs its own rule's sign-outs
    /// told apart records them itself.
    /// </summary>
    public static IResult SignOut(string? returnUrl = null) => new SignOutResult(returnUrl);

    private sealed class SignOutResult(string? returnUrl) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var back = Local(returnUrl, httpContext.Request);
            IResult ended;
            if (httpContext.RequestServices.GetService<LeveeSignInOptions>() is not null)
            {
                ended = await EndSessionAsync(httpContext, back, noOneAtProvider: false);
            }
            else
            {
                if (await httpContext.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>().GetSchemeAsync(LeveeDevelopmentSignIn.Scheme) is not null)
                {
                    await httpContext.SignOutAsync(LeveeDevelopmentSignIn.Scheme);
                }
                ended = Results.LocalRedirect(back);
            }
            await ended.ExecuteAsync(httpContext);
            // htmx would follow a redirect in place, swapping the provider's page into the target: the whole page goes instead.
            if (httpContext.Request.IsHtmx() && httpContext.Response.StatusCode == StatusCodes.Status302Found
                && httpContext.Response.Headers.Location.ToString() is { Length: > 0 } location)
            {
                httpContext.Response.Headers.Remove("Location");
                httpContext.Response.StatusCode = StatusCodes.Status200OK;
                httpContext.Response.HxRedirect(location);
            }
        }
    }

    /// <summary>
    /// The guest's session as the provider's answer to the grant makes it, or null when the answer doesn't hold: its identity
    /// token validated as the sign-in's handler validates one (issuer, signing keys, audience, lifetime), naming a guest and
    /// its sign-in, its <c>at_hash</c> the access token's; and the tokens saved as a sign-in saves them.
    /// </summary>
    private static async Task<(ClaimsPrincipal, AuthenticationProperties)?> GuestTicketAsync(OpenIdConnectOptions oidc, JsonElement answer, DateTimeOffset now,
        LeveeSignInOptions options, CancellationToken ct)
    {
        if (await TicketAsync(oidc, answer, now, options, identity => identity.FindFirst(LeveeClaims.WebGuest)?.Value == oidc.ClientId
                && LeveeClaims.Parse(identity.FindFirst(LeveeClaims.Caller)?.Value) == Caller.Guest, ct) is not var (principal, properties))
        {
            return null;
        }
        properties.Items[GuestMerge.MadeHere] = "1";
        return (principal, properties);
    }

    /// <summary>
    /// A session as the provider's answer at its token endpoint makes it, or null when the answer doesn't hold: its identity token
    /// validated as the sign-in's handler validates one (issuer, signing keys, audience, lifetime), naming a subject and its sign-in,
    /// its <c>at_hash</c> the access token's, and what <paramref name="names"/> asks of it; the tokens saved as a sign-in saves them.
    /// </summary>
    private static async Task<(ClaimsPrincipal, AuthenticationProperties)?> TicketAsync(OpenIdConnectOptions oidc, JsonElement answer, DateTimeOffset now,
        LeveeSignInOptions options, Func<ClaimsIdentity, bool> names, CancellationToken ct)
    {
        string? Text(string name) => answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
        if (Text("access_token") is not { Length: > 0 } access || Text("refresh_token") is not { Length: > 0 } refresh || Text("id_token") is not { Length: > 0 } id)
        {
            return null;
        }
        var validated = await ValidateAsync(oidc, id, ct);
        if (validated.Exception is SecurityTokenSignatureKeyNotFoundException)
        {
            // Its keys rolled since the web last read them: read again, once, as the sign-in's handler does.
            oidc.ConfigurationManager!.RequestRefresh();
            validated = await ValidateAsync(oidc, id, ct);
        }
        if (!validated.IsValid || validated.ClaimsIdentity is not { } identity || validated.SecurityToken is not JsonWebToken token
            || !names(identity)
            || identity.FindFirst(LeveeClaims.Subject)?.Value is not { Length: > 0 }
            || identity.FindFirst(LeveeClaims.SessionId)?.Value is not { Length: > 0 }
            || identity.FindFirst("at_hash")?.Value is not { } atHash || !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(atHash), Encoding.ASCII.GetBytes(TokenHash(token.Alg, access) ?? "")))
        {
            return null;
        }
        var properties = new AuthenticationProperties();
        List<AuthenticationToken> tokens =
        [
            new() { Name = "access_token", Value = access },
            new() { Name = "refresh_token", Value = refresh },
            new() { Name = "id_token", Value = id },
            new() { Name = "token_type", Value = Text("token_type") ?? "Bearer" },
        ];
        if (answer.TryGetProperty("expires_in", out var lifetime) && lifetime.ValueKind == JsonValueKind.Number && lifetime.TryGetInt32(out var seconds))
        {
            tokens.Add(new() { Name = "expires_at", Value = now.AddSeconds(seconds).ToString("o", CultureInfo.InvariantCulture) });
        }
        properties.StoreTokens(tokens);
        Begin(properties, now, options);
        return (new ClaimsPrincipal(identity), properties);
    }

    private static async Task<TokenValidationResult> ValidateAsync(OpenIdConnectOptions oidc, string id, CancellationToken ct)
    {
        var configuration = await oidc.ConfigurationManager!.GetConfigurationAsync(ct);
        var parameters = oidc.TokenValidationParameters.Clone();
        parameters.ValidIssuers = [.. parameters.ValidIssuers ?? [], configuration.Issuer];
        parameters.IssuerSigningKeys = [.. parameters.IssuerSigningKeys ?? [], .. configuration.SigningKeys];
        return await oidc.TokenHandler.ValidateTokenAsync(id, parameters);
    }

    /// <summary>An access token's hash as an identity token carries it (<c>at_hash</c>): the left half of its digest under the token's own algorithm.</summary>
    private static string? TokenHash(string algorithm, string token)
    {
        var bytes = Encoding.ASCII.GetBytes(token);
        byte[]? digest = algorithm[^3..] switch
        {
            "256" => SHA256.HashData(bytes),
            "384" => SHA384.HashData(bytes),
            "512" => SHA512.HashData(bytes),
            _ => null,
        };
        return digest is null ? null : Base64UrlEncoder.Encode(digest[..(digest.Length / 2)]);
    }

    /// <summary>One address however it's written: an IPv4 address mapped into IPv6 as IPv4, an IPv6 one without its zone.</summary>
    internal static IPAddress? Canonical(IPAddress? address) => address switch
    {
        null => null,
        { IsIPv4MappedToIPv6: true } => address.MapToIPv4(),
        { AddressFamily: AddressFamily.InterNetworkV6, ScopeId: not 0 } => new IPAddress(address.GetAddressBytes()),
        _ => address,
    };

    private static ILogger Log(HttpContext http) => http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(LeveeSignIn));

    internal static void StoreUnavailable(HttpContext http, Exception e) => LogStoreUnavailable(Log(http), e);

    [LoggerMessage(LogLevel.Warning, "The identity provider refused the web a guest ({Error}): its sign-in decision or attestation, or the web's client isn't registered for guests (WebClientAsync(..., guests: true)).")]
    private static partial void LogGuestRefused(ILogger logger, string? error);

    [LoggerMessage(LogLevel.Warning, "The identity provider couldn't start a guest for the web (status {Status}, {Error}).")]
    private static partial void LogGuestUnavailable(ILogger logger, int status, string? error);

    [LoggerMessage(LogLevel.Error, "A guest start carried no form key, so nothing was made. Fix: render <GuestKey /> inside the form that posts it, beside <AntiforgeryToken /> (an HxForm carries one already).")]
    private static partial void LogGuestKeyMissing(ILogger logger);
}

/// <summary>What the provider answered a guest's merge.</summary>
internal enum MergeAnswer
{
    /// <summary>The guest's work is the person's: their session may be written.</summary>
    Merged,

    /// <summary>The guest is gone (removed, or its credential isn't it): the person signs in without it.</summary>
    Gone,

    /// <summary>Its work went to the person an earlier try of this sign-in proved: no one else is signed in over it.</summary>
    MovedToAnother,

    /// <summary>The person's token isn't a fresh sign-in of this web's for this transfer.</summary>
    PersonRefused,

    /// <summary>The app's <c>Guests(...)</c> operation refused the move: the guest kept, the transfer too.</summary>
    Refused,

    /// <summary>The guest's session ended before its move began: nothing moved, the transfer to forget.</summary>
    Ended,

    /// <summary>Not settled now (the provider out of reach, or the move under way): tried again, it settles.</summary>
    Unsettled,
}

/// <summary>What a guest given back to its browser came to as this request validated its session.</summary>
internal enum Resumption
{
    /// <summary>Its session holds: the request is the guest.</summary>
    Holds,

    /// <summary>Its token's refresh went unanswered: the session is kept, since a later request's refresh may still hold it.</summary>
    Unrefreshed,

    /// <summary>Past its end, or its refresh refused: no request is that guest again.</summary>
    Gone,
}

/// <summary>
/// A guest the web's session holds (one it made server-to-server, or the provider's it took through the browser), carried
/// into the sign-in its session starts and merged into whoever signs in, by the web asking the provider before it writes
/// their cookie. The challenge asks for a fresh login (so a person the provider already had signed in never silently takes
/// a visitor's work) and writes, in its own redirect, a reference to the guest and this transfer, which every retry of the
/// sign-in carries until the provider answers it: so a move not settled, or settled with its answer lost, is settled or
/// reported on the next try, from any replica, never made twice.
/// </summary>
internal static partial class GuestMerge
{
    /// <summary>The session's item marking a guest the web made server-to-server, which has no session at the provider.</summary>
    public const string MadeHere = "levee.guest_made_here";

    private const string BoundGuest = "levee.merge_guest";
    private const string BoundSession = "levee.merge_sid";
    private const string BoundTransfer = "levee.merge_transfer";
    private const string BoundSince = "levee.merge_since";

    private const string BoundBrowser = "levee.bound_browser";

    /// <summary>How long a sign-in carrying the guest is kept to try again: as long as the provider keeps a finished merge's record.</summary>
    private static readonly TimeSpan Kept = TimeSpan.FromHours(1);

    /// <summary>
    /// Whether a sign-in carrying the browser's guest is still to be answered: its reference kept, which its next try carries,
    /// and the cookie as the browser sent it still that guest's session.
    /// </summary>
    public static async Task<bool> OutstandingAsync(HttpContext http) =>
        await WebSessions.Of(http).ReferenceAsync(http) is { } kept && await HeldAsync(http) is { } held && IsGuest(held.Principal)
        && held.Principal.FindFirst(LeveeClaims.Subject)?.Value == kept.Guest && held.Principal.FindFirst(LeveeClaims.SessionId)?.Value == kept.Session;

    public static bool MadeByTheWeb(AuthenticationProperties? session) => session?.Items.ContainsKey(MadeHere) == true;

    /// <summary>A guest's session, the web's own or the provider's it took through the browser: its work merged, never written over.</summary>
    public static bool IsGuest(ClaimsPrincipal? session) => LeveeClaims.Parse(session?.FindFirst(LeveeClaims.Caller)?.Value) == Caller.Guest;

    public static async Task<bool> MadeByTheWebAsync(HttpContext http) =>
        await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme) is { Succeeded: true, Properties: var session } && MadeByTheWeb(session);

    private const string ContinueUntil = "levee.continue_until";

    private static readonly TimeSpan ContinueFor = TimeSpan.FromMinutes(1);

    /// <summary>
    /// A sign-in begun by a browser presenting no session and no antiforgery cookie (a link from another site, which never
    /// carries the browser's Strict one), taken on one step of the web's own first: a page that goes on to
    /// <see cref="LeveeWebPaths.Continue"/> with the challenge it began, protected, so the app's handler isn't run again. Where the browser
    /// holds that cookie, the step carries it, and the guest claim it keys is read; where it still holds none, it's given its first
    /// now, and the sign-in is bound to the claim that cookie keys, so a first form another tab sends meanwhile claims under it and
    /// the callback finds the claim moved on. True where this request answered with the step.
    /// </summary>
    public static async Task<bool> BounceAsync(RedirectContext context)
    {
        var http = context.HttpContext;
        var request = http.Request;
        var items = context.Properties.Items;
        var (nonce, hops) = (items.Remove(BounceNonce, out var carriedNonce) ? carriedNonce : null,
            items.Remove(BounceHops, out var carriedHops) && int.TryParse(carriedHops, CultureInfo.InvariantCulture, out var counted) ? counted : 0);
        var environment = http.RequestServices.GetRequiredService<IHostEnvironment>();
        var cookie = LeveeCookies.Name(LeveeCookies.Bounce, environment);
        var path = request.PathBase.HasValue ? request.PathBase.Value : "/";
        var presents = WebSessions.BrowserOf(http).Length > 0 || (await WebSessions.Of(http).LoadAsync(http)).Selected is not null;
        if (nonce is not null)
        {
            // Its own step, taken by this browser: the nonce its continuation carries is the one its step's cookie holds, checked
            // before anything else. Another request the address rides along with (a link to it from elsewhere, a second tab's) is no
            // step taken: the step is taken again, by this browser, the same challenge under a fresh nonce.
            if (request.Cookies.TryGetValue(cookie, out var held) && held is not null
                && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(held), Encoding.UTF8.GetBytes(nonce)))
            {
                http.Response.Cookies.Delete(cookie, new CookieOptions { Path = path });
                if (!presents && http.RequestServices.GetService<IAntiforgery>()?.GetAndStoreTokens(http).CookieToken is { Length: > 0 } issued)
                {
                    WebSessions.Issued(http, issued);
                }
                return false;
            }
        }
        else if (presents || !(HttpMethods.IsGet(request.Method) || HttpMethods.IsPost(request.Method)))
        {
            return false;
        }
        // A browser that keeps no cookie never completes a step: past two, it's answered with the page to try again from (the
        // app's own entry), nothing asked of the provider, since no session it signed in could be told apart from another browser's.
        if (hops >= 2)
        {
            Unchallenged(context);
            await LeveeSignIn.SignInFailedAsync(http, context.Properties, context.Properties.RedirectUri, refused: true);
            return true;
        }
        Unchallenged(context);
        // The challenge as the app began it, what it asks the provider included: the handler's own items (its correlation, its
        // PKCE verifier) are made again.
        var carried = new AuthenticationProperties(items
            .Where(i => i.Key is not (".xsrf" or "code_verifier") && i.Key != OpenIdConnectDefaults.RedirectUriForCodePropertiesKey)
            .ToDictionary(i => i.Key, i => i.Value)) { RedirectUri = context.Properties.RedirectUri };
        if (context.Properties.GetParameter<string>(OpenIdConnectParameterNames.Prompt) is { } prompt)
        {
            carried.Items[CarriedPrompt] = prompt;
        }
        if (context.Properties.GetParameter<TimeSpan?>(OpenIdConnectParameterNames.MaxAge) is { } maxAge)
        {
            carried.Items[CarriedMaxAge] = ((long)maxAge.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        }
        if (context.Properties.GetParameter<ICollection<string>>(OpenIdConnectParameterNames.Scope) is { } scope)
        {
            carried.Items[CarriedScope] = string.Join(' ', scope);
        }
        var step = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(16));
        (carried.Items[BounceNonce], carried.Items[BounceHops]) = (step, (hops + 1).ToString(CultureInfo.InvariantCulture));
        carried.Items[ContinueUntil] = (http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow() + ContinueFor).ToUnixTimeSeconds()
            .ToString(CultureInfo.InvariantCulture);
        var again = HtmlEncoder.Default.Encode($"{request.PathBase}{LeveeWebPaths.Of(http.RequestServices).Continue}{QueryString.Create("state", Continuation(http).Protect(carried))}");
        http.Response.Cookies.Append(cookie, step, new CookieOptions
        {
            // Strict: the step's own refresh carries it; a link to its continuation from another site never does.
            HttpOnly = true, Secure = request.IsHttps, SameSite = SameSiteMode.Strict, Path = path, MaxAge = ContinueFor, IsEssential = true,
        });
        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.ContentType = "text/html; charset=utf-8";
        http.Response.Headers.CacheControl = "no-store";
        await http.Response.WriteAsync($"""
            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8" /><meta http-equiv="refresh" content="0;url={again}" /><title></title></head><body></body></html>
            """);
        return true;
    }

    private const string BounceNonce = "levee.bounce";
    private const string BounceHops = "levee.bounce_hops";
    private const string CarriedPrompt = "levee.bounce_prompt";
    private const string CarriedMaxAge = "levee.bounce_max_age";
    private const string CarriedScope = "levee.bounce_scope";

    /// <summary>
    /// The challenge a sign-in's same-site step carried, begun again; one past its minute started again as it began, where that
    /// can be told, and one unreadable a sign-in from the start.
    /// </summary>
    public static IResult Continue(string? state, HttpContext http)
    {
        var now = http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        if (state is null || Continuation(http).Unprotect(state) is not { } properties)
        {
            return Results.Redirect(LeveeSignIn.SignInAt(http.Request));
        }
        if (!properties.Items.Remove(ContinueUntil, out var until)
            || !long.TryParse(until, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) || DateTimeOffset.FromUnixTimeSeconds(seconds) < now)
        {
            // An app's start that can't be made again is a sign-in from the start: back to where it was going, it would skip
            // what the app asked on the way.
            return Results.Redirect(properties.Items.TryGetValue(LeveeSignIn.StartedAt, out var started) && LeveeSignIn.Beneath(started, http.Request) is null
                ? LeveeSignIn.SignInAt(http.Request)
                : LeveeSignIn.StartAgain(http, properties, properties.RedirectUri));
        }
        if (properties.Items.Remove(CarriedPrompt, out var prompt) && prompt is not null)
        {
            properties.SetParameter(OpenIdConnectParameterNames.Prompt, prompt);
        }
        if (properties.Items.Remove(CarriedMaxAge, out var maxAge) && long.TryParse(maxAge, NumberStyles.Integer, CultureInfo.InvariantCulture, out var age))
        {
            properties.SetParameter<TimeSpan?>(OpenIdConnectParameterNames.MaxAge, TimeSpan.FromSeconds(age));
        }
        if (properties.Items.Remove(CarriedScope, out var scope) && scope is not null)
        {
            properties.SetParameter<ICollection<string>>(OpenIdConnectParameterNames.Scope, scope.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
        return Results.Challenge(properties, [OpenIdConnectDefaults.AuthenticationScheme]);
    }

    private static PropertiesDataFormat Continuation(HttpContext http) =>
        new(http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector("Levee.Web.SignInContinue"));

    /// <summary>
    /// A browser presenting no session whose guest claim names a live guest (a first form's, its answer lost, or one another tab
    /// presented since this request was sent) given that guest back: the guest whose cookie the browser was given, and what its
    /// session came to; null where none was given back, or the one held is gone for good.
    /// </summary>
    public static async Task<(AuthenticationTicket Resumed, Resumption Resumption)?> GiveBackHeldAsync(HttpContext http)
    {
        var sessions = WebSessions.Of(http);
        return (await sessions.LoadAsync(http)).Selected is null && await sessions.HeldGuestAsync(http) is { } made
            && await sessions.ResumeAsync(http, made, held: true) is { } resumed
            && await SessionCookies.ResumeAsync(http, resumed) is not Resumption.Gone and var resumption
            ? (resumed, resumption)
            : null;
    }

    /// <summary>
    /// A person's sign-in begun from a browser whose guest its claim holds: that guest given back, so the sign-in carries it and
    /// its merge moves what it made. One whose refresh went unanswered can't be carried (its tokens aren't the request's), and a
    /// sign-in begun without it would come back to that guest and be refused: none is begun, and the browser is told to try
    /// again. True where it answered.
    /// </summary>
    public static async Task<bool> HeldUnboundAsync(RedirectContext context)
    {
        if (await GiveBackHeldAsync(context.HttpContext) is not ({ } resumed, Resumption.Unrefreshed))
        {
            return false;
        }
        Unchallenged(context);
        // The browser holds the guest's cookie from this answer on: the page posts as that guest next.
        await LeveeSignIn.GivenBackAsync(context.HttpContext, resumed, Resumption.Unrefreshed);
        await SessionGuard.UnavailableAsync(context.HttpContext);
        return true;
    }

    /// <summary>
    /// A guest's start answered here, nothing asked of the provider, where the browser has someone already: its session, or the
    /// guest its claim holds, given back. True where it was.
    /// </summary>
    public static async Task<bool> HeldAlreadyAsync(RedirectContext context)
    {
        var http = context.HttpContext;
        var back = LeveeSignIn.Local(context.Properties.RedirectUri, http.Request);
        // A guest held whose refresh went unanswered is the browser's still: its next request refreshes it, never a second made.
        if (http.User.SignedIn() || await GiveBackHeldAsync(http) is (_, Resumption.Holds or Resumption.Unrefreshed))
        {
            Unchallenged(context);
            http.Response.Redirect(back);
            return true;
        }
        // A sign-in carrying the browser's guest still to be answered is answered first: its transfer is the browser's work.
        if (await WebSessions.Of(http).ReferenceAsync(http) is not null)
        {
            Unchallenged(context);
            http.Response.Redirect(LeveeSignIn.SignInAt(http.Request) + QueryString.Create("returnUrl", back));
            return true;
        }
        return false;
    }

    /// <summary>
    /// A challenge answered here, never sent to the provider. OpenID Connect's handler set its correlation and nonce cookies
    /// before asking, and only its callback deletes them: this response's own are taken back, each sign-in leaving none behind,
    /// while another tab's challenge still on its way keeps its pair.
    /// </summary>
    private static void Unchallenged(RedirectContext context)
    {
        context.HandleResponse();
        var options = context.Options;
        var correlation = context.Properties.Items.TryGetValue(".xsrf", out var id) ? options.CorrelationCookie.Name + id : null;
        var nonce = context.ProtocolMessage.Nonce;
        // The nonce cookie's name seals the nonce afresh each time, so it's told by what it opens to.
        bool Ours(string name) => name == correlation
            || (nonce is not null && name.StartsWith(options.NonceCookie.Name!, StringComparison.Ordinal)
                && Opened(options.StringDataFormat, name[options.NonceCookie.Name!.Length..]) == nonce);
        var response = context.HttpContext.Response.Headers;
        response.SetCookie = new([.. response.SetCookie.Where(c => c is not null
            && !(Microsoft.Net.Http.Headers.SetCookieHeaderValue.TryParse(c, out var set) && set.Name.Value is { } name && Ours(name)))]);
    }

    private static string? Opened(ISecureDataFormat<string> format, string sealedNonce)
    {
        try
        {
            return format.Unprotect(sealedNonce);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    /// <summary>The challenge, when the session is a guest, or a sign-in carrying one is still to be answered: bound to it.</summary>
    public static async Task BindAsync(RedirectContext context)
    {
        var http = context.HttpContext;
        if (await CarriedAsync(http) is not { } reference)
        {
            return;
        }
        context.ProtocolMessage.Prompt = OpenIdConnectPrompt.Login;
        var items = context.Properties.Items;
        (items[BoundGuest], items[BoundSession], items[BoundTransfer]) = (reference.Guest, reference.Session, reference.Transfer);
        items[BoundSince] = http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The merge reference a sign-in begun now carries: the browser's guest's session's (the one kept for it, else a new transfer,
    /// kept), or, with no one signed in, the one a guest whose session ended still carries; null for none, or where another tab's
    /// challenge kept one for another guest's session meanwhile.
    /// </summary>
    public static async Task<MergeReference?> CarriedAsync(HttpContext http)
    {
        var session = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var kept = await WebSessions.Of(http).ReferenceAsync(http);
        MergeReference? reference;
        if (session is { Succeeded: true, Principal: { } principal } && IsGuest(principal))
        {
            var (guest, sid) = (principal.FindFirst(LeveeClaims.Subject)?.Value, principal.FindFirst(LeveeClaims.SessionId)?.Value);
            if (guest is null || sid is null)
            {
                return null;
            }
            reference = kept is { } same && same.Guest == guest && same.Session == sid
                ? same
                : new(guest, sid, Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(16)), http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow() + Kept);
        }
        else
        {
            // Someone else signed in has nothing to carry; with no one, a sign-in whose guest's own session ended still does.
            reference = session.Succeeded ? null : kept;
        }
        if (reference is null || reference == kept)
        {
            return reference;
        }
        // Another tab's challenge may have kept its own for the same guest's session at once: that one is the transfer.
        return await WebSessions.Of(http).KeepReferenceAsync(http, reference);
    }

    /// <summary>The binding's items, the challenge's alone: never carried into the session's cookie.</summary>
    public static void Unbind(AuthenticationProperties? properties)
    {
        foreach (var item in new[] { BoundGuest, BoundSession, BoundTransfer, BoundSince })
        {
            properties?.Items.Remove(item);
        }
    }

    /// <summary>
    /// Whether the sign-in goes on to write the person's cookie: with no guest bound, unless the browser holds one since
    /// (another tab's), or a sign-in carrying one is still to be answered; bound, once the provider merged the guest, or answered that
    /// it's gone. Otherwise the response is handled here, the failure page, the browser's session as it is.
    /// </summary>
    public static async Task<bool> MergeAsync(TicketReceivedContext context)
    {
        var http = context.HttpContext;
        var properties = context.Properties!;
        var kept = await WebSessions.Of(http).ReferenceAsync(http);
        var log = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(GuestMerge));
        if (!properties.Items.TryGetValue(BoundTransfer, out var transfer) || transfer is null)
        {
            return await UnboundAsync(context, kept, log);
        }
        var (guest, sid, since) = (properties.Items[BoundGuest]!, properties.Items[BoundSession]!, properties.Items[BoundSince]!);
        var session = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var same = session is { Succeeded: true, Principal: { } principal }
            && principal.FindFirst(LeveeClaims.Subject)?.Value == guest && principal.FindFirst(LeveeClaims.SessionId)?.Value == sid;
        // A session kept though it couldn't be refreshed just now is read as the browser sent it: another guest's is kept too.
        var other = !session.Succeeded && await HeldAsync(http) is { } held && IsGuest(held.Principal)
            && (held.Principal.FindFirst(LeveeClaims.Subject)?.Value != guest || held.Principal.FindFirst(LeveeClaims.SessionId)?.Value != sid);
        // The browser's session changed under the sign-in (another tab's guest, a sign-out): it stays, and this sign-in writes nothing.
        if (kept?.Transfer != transfer || session.Succeeded && !same || other)
        {
            LogChanged(log, guest);
            return await RefuseAsync(context, refused: true);
        }
        // Marked before the provider's asked, so of two callbacks begun from the same view, one goes on.
        if (http.Items[BoundEpoch] is not string viewed || await WebSessions.Of(http).MarkAsync(http, viewed, transfer) is not { } marked)
        {
            LogChanged(log, guest);
            return await RefuseAsync(context, refused: true);
        }
        http.Items[BoundEpoch] = marked;
        switch (await AskAsync(http, properties.GetTokenValue("access_token") ?? "", guest, transfer, since,
            same ? session.Properties!.GetTokenValue("access_token") : null, log))
        {
            case MergeAnswer.Merged or MergeAnswer.Gone:
                return true;
            case MergeAnswer.MovedToAnother:
                // Its work went to the person a try of this sign-in proved before: theirs to sign in as, the try kept for them.
                context.HandleResponse();
                await LeveeSignIn.SignInFailedAsync(http, properties, context.ReturnUri, refused: true, movedToAnother: true);
                return false;
            case MergeAnswer.PersonRefused or MergeAnswer.Refused:
                return await RefuseAsync(context, refused: true);
            case MergeAnswer.Ended:
                await WebSessions.Of(http).ForgetReferenceAsync(http, transfer, marked);
                return await RefuseAsync(context, refused: true);
            default:
                return await RefuseAsync(context, refused: false);
        }
    }

    /// <summary>
    /// The provider asked to merge <paramref name="guest"/> into the person <paramref name="personToken"/> signed in, by the
    /// transfer the sign-in carries: what it answered, logged. <see cref="MergeAnswer.Refused"/> keeps the transfer (another try of
    /// it may yet move the guest); <see cref="MergeAnswer.Ended"/> is the caller's to forget at the epoch it marked.
    /// </summary>
    public static async Task<MergeAnswer> AskAsync(HttpContext http, string personToken, string guest, string transfer, string since, string? guestToken, ILogger log)
    {
        List<(string, string)> fields = [("person_token", personToken), ("guest", guest), ("transfer", transfer), ("since", since)];
        if (guestToken is not null)
        {
            fields.Add(("guest_token", guestToken));
        }
        var answer = await LeveeSignIn.Provider(http).AskAsync(MergeEndpoint, http.RequestAborted, [.. fields]);
        switch (answer)
        {
            case { Status: StatusCodes.Status200OK, Body: { ValueKind: JsonValueKind.Object } merged }
                when merged.TryGetProperty("merged", out var done) && done.ValueKind == JsonValueKind.True:
                return MergeAnswer.Merged;
            case { Status: StatusCodes.Status409Conflict, Error: "guest_gone" }:
                LogWithout(log, guest, answer.Error);
                return MergeAnswer.Gone;
            case { Status: StatusCodes.Status409Conflict, Error: "guest_moved" }:
                LogMovedToAnother(log, guest);
                return MergeAnswer.MovedToAnother;
            case { Status: StatusCodes.Status400BadRequest, Error: "invalid_grant" }:
                LogPersonRefused(log, guest);
                return MergeAnswer.PersonRefused;
            case { Status: StatusCodes.Status409Conflict, Error: "guest_refused" }:
                LogMergeRefused(log, guest);
                return MergeAnswer.Refused;
            case { Status: StatusCodes.Status409Conflict, Error: "guest_ended" }:
                LogChanged(log, guest);
                return MergeAnswer.Ended;
            default:
                LogUnmerged(log, guest, answer.Status, answer.Error);
                return MergeAnswer.Unsettled;
        }
    }

    // A sign-in its challenge bound to no guest writes no cookie over a guest the browser holds since (another tab's), the web's
    // or the provider's, whose cookie may be its only credential and whose work only a bound sign-in merges, nor leaves one's
    // merge unanswered.
    private static async Task<bool> UnboundAsync(TicketReceivedContext context, MergeReference? kept, ILogger log)
    {
        // The session as the store holds it, unrefreshed: a guest's lapsed session is still its guest's here.
        var held = await HeldAsync(context.HttpContext);
        var over = held is { Principal: var here } ? IsGuest(here) : kept is not null;
        if (over)
        {
            LogGuestMeanwhile(log);
            return await RefuseMeanwhileAsync(context);
        }
        return true;
    }

    /// <summary>
    /// A session the web holds with no browser at the provider (its guest's, or its first-party sign-in's) ended there, as the web
    /// signs it out: false where the provider couldn't answer.
    /// </summary>
    public static async Task<bool> EndAsync(HttpContext http, AuthenticationTicket session, ILogger log)
    {
        var guest = session.Principal.FindFirst(LeveeClaims.Subject)?.Value ?? "";
        var answer = await LeveeSignIn.Provider(http).AskAsync(EndEndpoint, http.RequestAborted, [("id_token", session.Properties.GetTokenValue("id_token") ?? "")]);
        if (answer is { Status: StatusCodes.Status200OK, Body: { ValueKind: JsonValueKind.Object } ended }
            && ended.TryGetProperty("ended", out var done) && done.ValueKind == JsonValueKind.True)
        {
            return true;
        }
        LogUnended(log, guest, answer.Status, answer.Error);
        return false;
    }

    /// <summary>The provider's end of a guest's session, as its discovery names it.</summary>
    private static string? EndEndpoint(OpenIdConnectConfiguration configuration) => Provider.Named(configuration, "levee_guest_end_endpoint");

    /// <summary>
    /// A sign-in come back to a browser holding another session since: nothing written. Its try is one that binds: a page
    /// whose own GET asked for the sign-in answers a guest without asking again, so it starts as a sign-in to where it was
    /// going; an app's own start, a form's page, asks again as it's posted.
    /// </summary>
    private static Task<bool> RefuseMeanwhileAsync(TicketReceivedContext context)
    {
        var properties = context.Properties!;
        if (properties.Items.ContainsKey(LeveeSignIn.StartedByItsGet) && properties.Items.TryGetValue(LeveeSignIn.StartedAt, out var started)
            && started == LeveeSignIn.Local(context.ReturnUri, context.Request))
        {
            properties.Items.Remove(LeveeSignIn.StartedAt);
        }
        properties.Items.Remove(LeveeSignIn.GuestParameter);
        return RefuseAsync(context, refused: true);
    }

    /// <summary>The session's ticket as the store keeps it for the browser's credential, never refreshed: a guest's lapsed session is still its guest's.</summary>
    internal static async Task<AuthenticationTicket?> HeldAsync(HttpContext http) => (await WebSessions.Of(http).LoadAsync(http)).Ticket;

    private const string BoundId = "levee.bound_session";
    private const string BoundEpoch = "levee.bound_epoch";

    /// <summary>The browser's session a challenge began from, kept in its state: its callback writes only over that one.</summary>
    public static async Task NoteStartAsync(RedirectContext context)
    {
        var http = context.HttpContext;
        var browser = WebSessions.BrowserOf(http);
        var (id, epoch) = await StartedFromAsync(http, browser);
        (context.Properties.Items[BoundId], context.Properties.Items[BoundEpoch], context.Properties.Items[BoundBrowser]) = (id, epoch, browser);
    }

    // With no session, what it's bound to is the browser's guest claim, which a first form takes: its own callback can't read
    // the browser's antiforgery cookie, a site's own, so the challenge names the browser for it.
    private static async Task<(string Id, string Epoch)> StartedFromAsync(HttpContext http, string browser) =>
        await WebSessions.Of(http).LoadAsync(http) is { Selected: { } credential } session ? (credential.Id, session.State?.Epoch ?? WebSessions.Absent)
        : ("-", await WebSessions.Of(http).SlotAsync(http, browser, http.RequestAborted));

    /// <summary>
    /// Whether the browser's session is the one the challenge began from: renewed meanwhile, never begun, ended or moved anew
    /// (another tab's sign-in, a sign-out, another guest). Otherwise the callback writes nothing and nothing is merged or ended
    /// for it, its tokens not revoked (another session may share the provider's sign-in), and the page to try again from.
    /// </summary>
    public static async Task<bool> StillAsync(TicketReceivedContext context)
    {
        var properties = context.Properties!;
        if (await WebSessions.Of(context.HttpContext).LoadAsync(context.HttpContext) is { Status: SessionStatus.Unavailable })
        {
            context.HandleResponse();
            await LeveeSignIn.UnavailablePageAsync(context.HttpContext);
            return false;
        }
        if (properties.Items.TryGetValue(BoundId, out var id) && properties.Items.TryGetValue(BoundEpoch, out var epoch)
            && await StartedFromAsync(context.HttpContext, properties.Items.TryGetValue(BoundBrowser, out var browser) ? browser ?? "" : "") == (id, epoch))
        {
            // The epoch this was checked against is the one the sign-in moves on from, whatever this request reads after; with no
            // session, the browser's guest claim it read, which the callback takes before it writes.
            context.HttpContext.Items[BoundEpoch] = epoch;
            context.HttpContext.Items[BoundBrowser] = properties.Items.TryGetValue(BoundBrowser, out var bound) ? bound : null;
            return true;
        }
        LogGuestMeanwhile(context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(GuestMerge)));
        return await RefuseMeanwhileAsync(context);
    }

    /// <summary>
    /// The callback's sign-in, written over the session the challenge began from and nothing since, then back to where it was
    /// going; otherwise its page to try again from, its tokens not revoked (a merge already moved the guest's work to them).
    /// </summary>
    public static async Task SignInAsync(TicketReceivedContext context)
    {
        var http = context.HttpContext;
        context.HandleResponse();
        var sessions = WebSessions.Of(http);
        // A challenge begun with no credential at all binds its browser's guest claim, taken for the person's credential first; one
        // begun from a credential whose record was gone binds that.
        var none = await sessions.LoadAsync(http) is { Selected: null };
        if (none)
        {
            var credential = WebSessions.NewId();
            if (!await sessions.ClaimForPersonAsync(http.Items[BoundBrowser] as string ?? "",
                http.Items[BoundEpoch] as string ?? WebSessions.Absent, credential, http.RequestAborted))
            {
                LogGuestMeanwhile(http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(GuestMerge)));
                await LeveeSignIn.SignInFailedAsync(http, context.Properties, context.ReturnUri, refused: true);
                return;
            }
            http.Items[WebSessions.BeginsUnder] = credential;
        }
        var bound = !none && http.Items[BoundEpoch] is string checkedEpoch ? checkedEpoch : null;
        if (!await sessions.BeginAsync(http, context.Principal!, context.Properties!, await sessions.LoadAsync(http), bound))
        {
            LogGuestMeanwhile(http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(GuestMerge)));
            await LeveeSignIn.SignInFailedAsync(http, context.Properties, context.ReturnUri, refused: true);
            return;
        }
        http.Response.Redirect(LeveeSignIn.Local(context.ReturnUri, http.Request));
    }

    /// <summary>The binding's and the start's items, the challenge's alone: never carried into the session.</summary>
    public static void Unstart(AuthenticationProperties properties)
    {
        properties.Items.Remove(BoundId);
        properties.Items.Remove(BoundEpoch);
        properties.Items.Remove(BoundBrowser);
    }

    // A sign-in that writes no cookie, and the page to try again from. Its tokens aren't revoked: revoking ends the provider's
    // sign-in they came from, which the person's own cookie there holds, and another client may share.
    private static async Task<bool> RefuseAsync(TicketReceivedContext context, bool refused)
    {
        context.HandleResponse();
        await LeveeSignIn.SignInFailedAsync(context.HttpContext, context.Properties, context.ReturnUri, refused);
        return false;
    }

    /// <summary>The provider's merge, as its discovery names it.</summary>
    private static string? MergeEndpoint(OpenIdConnectConfiguration configuration) => Provider.Named(configuration, "levee_guest_merge_endpoint");

    [LoggerMessage(LogLevel.Warning, "A sign-in carrying guest {Guest} came back to a browser whose session had changed (a sign-out, another guest): nothing was written.")]
    private static partial void LogChanged(ILogger logger, string guest);

    [LoggerMessage(LogLevel.Warning, "A sign-in started with no guest came back to a browser holding one since, or one's merge still to answer: nothing was written, and its try carries the guest.")]
    private static partial void LogGuestMeanwhile(ILogger logger);

    [LoggerMessage(LogLevel.Information, "Guest {Guest} wasn't merged ({Error}): the person signed in without it.")]
    private static partial void LogWithout(ILogger logger, string guest, string? error);

    [LoggerMessage(LogLevel.Warning, "The identity provider refused the person's sign-in carrying guest {Guest}: it wasn't the fresh sign-in asked for, or no longer holds.")]
    private static partial void LogPersonRefused(ILogger logger, string guest);

    [LoggerMessage(LogLevel.Warning, "Guest {Guest}'s merge didn't finish (status {Status}, {Error}): the sign-in is tried again.")]
    private static partial void LogUnmerged(ILogger logger, string guest, int status, string? error);

    [LoggerMessage(LogLevel.Warning, "Guest {Guest}'s work went to the person an earlier try of this sign-in proved: another person isn't signed in over it.")]
    private static partial void LogMovedToAnother(ILogger logger, string guest);

    [LoggerMessage(LogLevel.Warning, "Guest {Guest}'s merge was refused by the app's Guests(...) operation: no one was signed in, and the guest is kept.")]
    private static partial void LogMergeRefused(ILogger logger, string guest);

    [LoggerMessage(LogLevel.Warning, "Guest {Guest}'s session wasn't ended at the identity provider (status {Status}, {Error}): the provider couldn't answer.")]
    private static partial void LogUnended(ILogger logger, string guest, int status, string? error);
}

/// <summary>
/// The web's cookie scheme over the session store (<see cref="WebSessions"/>): authenticating reads the browser's session
/// there, signing in begins one under a new credential, signing out ends it in the store, conditional on what this request
/// read, and neither ever writes over the browser's credential. A ticket signed in during this request (a guest made
/// server-to-server) is what the rest of the request authenticates as: ASP.NET's caches the request's first, anonymous answer,
/// so a platform call made after the sign-in (<c>GetTokenAsync("access_token")</c>) would carry no token.
/// </summary>
internal sealed class SessionCookies(IOptionsMonitor<CookieAuthenticationOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : CookieAuthenticationHandler(options, logger, encoder), IAuthenticationHandler
{
    /// <summary>Set on a request whose sign-in found the browser's session changed since it was read: nothing was written.</summary>
    internal static readonly object Unbegun = new();

    /// <summary>The sign-out's item by which the guard asks for its end: the session ended here, not signed out.</summary>
    internal const string EndedHereItem = "levee.ended_here";

    private AuthenticationTicket? _signedIn;

    /// <summary>
    /// A guest its form's key gave back, as this request's session: validated on its own as any session is as it's authenticated
    /// (its end, its token refreshed if due), then what the rest of the request authenticates as where it holds. One gone for
    /// good (past its end, its refresh refused) is ended where it's kept, so no claim or key gives it back again, and taken back
    /// (<see cref="WebSessions.Withdraw"/>): the request is as it was. Throws where the store couldn't end it, the guest not given back.
    /// </summary>
    internal static async Task<Resumption> ResumeAsync(HttpContext http, AuthenticationTicket ticket)
    {
        var sessions = WebSessions.Of(http);
        var given = (await sessions.LoadAsync(http)).State?.Generation;
        var aside = LeveeSignIn.SetAside(http);
        var kept = false;
        try
        {
            if (await http.RequestServices.GetRequiredService<IAuthenticationHandlerProvider>().GetHandlerAsync(http, CookieAuthenticationDefaults.AuthenticationScheme)
                is not SessionCookies cookies)
            {
                return Resumption.Gone;
            }
            var resumption = await cookies.ValidateResumedAsync(ticket);
            if (resumption != Resumption.Gone)
            {
                kept = true;
                return resumption;
            }
            // Conditional on the generation its refresh refused, else the one given back: a session refreshed since is kept.
            await sessions.EndAsync(http, WebSessions.EndedHere, http.Items[LeveeSignIn.EndOf] as long? ?? given);
            return resumption;
        }
        finally
        {
            // Not kept, whatever ended it (a store that couldn't be written included): the request is the browser's as it was.
            if (!kept)
            {
                WebSessions.Withdraw(http);
                LeveeSignIn.Restore(http, aside);
            }
        }
    }

    /// <summary>A session this request began itself (a first-party sign-in's), what the rest of the request authenticates as.</summary>
    internal static async Task AdoptAsync(HttpContext http, AuthenticationTicket ticket)
    {
        if (await http.RequestServices.GetRequiredService<IAuthenticationHandlerProvider>().GetHandlerAsync(http, CookieAuthenticationDefaults.AuthenticationScheme)
            is SessionCookies cookies)
        {
            cookies._signedIn = new AuthenticationTicket(ticket.Principal, ticket.Properties, cookies.Scheme.Name);
        }
    }

    private async Task<Resumption> ValidateResumedAsync(AuthenticationTicket ticket)
    {
        if (ticket.Properties.ExpiresUtc is { } expires && expires < TimeProvider.GetUtcNow())
        {
            return Resumption.Gone;
        }
        var validating = new CookieValidatePrincipalContext(Context, Scheme, Options, new AuthenticationTicket(ticket.Principal.Clone(), ticket.Properties.Clone(), Scheme.Name));
        await Events.ValidatePrincipal(validating);
        if (LeveeSignIn.UnrefreshedThisRequest(Context))
        {
            return Resumption.Unrefreshed;
        }
        if (validating.Principal is null || LeveeSignIn.EndedThisRequest(Context))
        {
            return Resumption.Gone;
        }
        _signedIn = new AuthenticationTicket(validating.Principal, validating.Properties, Scheme.Name);
        return Resumption.Holds;
    }

    async Task<AuthenticateResult> IAuthenticationHandler.AuthenticateAsync() =>
        _signedIn is { } ticket ? AuthenticateResult.Success(ticket) : await AuthenticateAsync();

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var session = await WebSessions.Of(Context).LoadAsync(Context);
        switch (session.Status)
        {
            case SessionStatus.None:
            case SessionStatus.NoOne:
                return AuthenticateResult.NoResult();
            case SessionStatus.Unavailable:
                LeveeSignIn.Unavailable(Context);
                return AuthenticateResult.Fail("The web's session store couldn't be asked.");
            case SessionStatus.Ended:
                LeveeSignIn.Ended(Context);
                return AuthenticateResult.Fail("The session is gone.");
        }
        var ticket = session.Ticket!;
        if (ticket.Properties.ExpiresUtc is { } expires && expires < TimeProvider.GetUtcNow())
        {
            LeveeSignIn.Ended(Context);
            return AuthenticateResult.Fail("The session expired.");
        }
        var validating = new CookieValidatePrincipalContext(Context, Scheme, Options, new AuthenticationTicket(ticket.Principal.Clone(), ticket.Properties.Clone(), Scheme.Name));
        await Events.ValidatePrincipal(validating);
        return validating.Principal is null
            ? AuthenticateResult.Fail("The session was refused as it was validated.")
            : AuthenticateResult.Success(new AuthenticationTicket(validating.Principal, validating.Properties, Scheme.Name));
    }

    protected override async Task HandleSignInAsync(ClaimsPrincipal user, AuthenticationProperties? properties)
    {
        properties ??= new AuthenticationProperties();
        var now = TimeProvider.GetUtcNow();
        properties.IssuedUtc ??= now;
        properties.ExpiresUtc ??= now + Options.ExpireTimeSpan;
        var sessions = WebSessions.Of(Context);
        if (!await sessions.BeginAsync(Context, user, properties, await sessions.LoadAsync(Context)))
        {
            Context.Items[Unbegun] = true;
            return;
        }
        _signedIn = new AuthenticationTicket(user, properties, Scheme.Name);
    }

    protected override async Task HandleSignOutAsync(AuthenticationProperties? properties)
    {
        _signedIn = null;
        try
        {
            // The guard's end is answered as ended for a moment; any other sign-out through the scheme (the provider's
            // front-channel logout) is the browser's, no one from now, never a challenge.
            var reason = properties?.Items.ContainsKey(EndedHereItem) == true ? WebSessions.EndedHere : WebSessions.SignedOut;
            await WebSessions.Of(Context).EndAsync(Context, reason, Context.Items[LeveeSignIn.EndOf] as long?);
            if (reason == WebSessions.SignedOut)
            {
                await LeveeSignIn.RevokeUnrevokedBesideAsync(Context);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !Context.RequestAborted.IsCancellationRequested)
        {
            // The store couldn't be asked: the session stays as it is, and the request is refused rather than sent to a sign-in
            // its callback couldn't match.
            LeveeSignIn.Unavailable(Context);
        }
    }

    // Nothing is renewed on the cookie: the session's renewals are the store's.
    protected override Task FinishResponseAsync() => Task.CompletedTask;
}

internal sealed partial class Provider
{
    /// <summary>What the provider answered at an endpoint: its status (0 when it couldn't be asked), body, error and wait.</summary>
    public readonly record struct Asked(int Status, JsonElement? Body, TimeSpan? RetryAfter)
    {
        public string? Error => Body is { ValueKind: JsonValueKind.Object } body && body.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String
            ? error.GetString()
            : null;
    }

    /// <summary>A post to the endpoint the discovery document names, with the web's client (status 0 when it couldn't be asked).</summary>
    public async Task<Asked> AskAsync(Func<OpenIdConnectConfiguration, string?> endpoint, CancellationToken ct, params (string Key, string Value)[] fields)
    {
        try
        {
            var configuration = await options.ConfigurationManager!.GetConfigurationAsync(ct);
            if (endpoint(configuration) is null)
            {
                // A provider that named none when this web read its discovery may have rolled forward since (a web started
                // beside an older Host): read again, no oftener than the handler's RefreshInterval allows.
                options.ConfigurationManager.RequestRefresh();
                configuration = await options.ConfigurationManager.GetConfigurationAsync(ct);
            }
            if (Endpoint(configuration, endpoint) is not { } uri)
            {
                return new(0, null, null);
            }
            using var response = await options.Backchannel.PostAsync(uri, Form(fields), ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            JsonElement? body;
            try
            {
                body = JsonSerializer.Deserialize<JsonElement>(text);
            }
            catch (JsonException)
            {
                body = null;
            }
            return new((int)response.StatusCode, body, response.Headers.RetryAfter?.Delta);
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            LogUnreachable(log, e);
            return new(0, null, null);
        }
    }

    /// <summary>
    /// One of Levee.Identity's own endpoints, named in its discovery wherever the provider put it and under whatever it's mounted
    /// at; null from a provider that names none (one that isn't Levee.Identity, or one from before 0.15).
    /// </summary>
    public static string? Named(OpenIdConnectConfiguration configuration, string key) =>
        configuration.AdditionalData.TryGetValue(key, out var value) ? value switch
        {
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } text => text.GetString(),
            _ => null,
        } : null;

    /// <summary>The endpoint the discovery document names, null when it names none, or one the web's credentials may not go to.</summary>
    private Uri? Endpoint(OpenIdConnectConfiguration configuration, Func<OpenIdConnectConfiguration, string?> named)
    {
        if (!Uri.TryCreate(named(configuration), UriKind.Absolute, out var uri))
        {
            return null;
        }
        if (!development && uri.Scheme != Uri.UriSchemeHttps)
        {
            LogInsecure(log, uri.GetLeftPart(UriPartial.Path));
            return null;
        }
        return uri;
    }

    [LoggerMessage(LogLevel.Error, "The identity provider's endpoint {Endpoint} isn't https, so the web's credentials aren't sent to it.")]
    private static partial void LogInsecure(ILogger logger, string endpoint);
}
