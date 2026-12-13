using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.ServerSentEvents;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Levee.Web;

/// <summary>What of a web's sign-in is the app's to choose; the rest is composed by <c>AddLeveeSignIn</c>.</summary>
public sealed class LeveeSignInOptions
{
    /// <summary>
    /// How often a session's access token is refreshed, however long the provider lets it live: the longest a session goes
    /// on after the provider ended it (a sign-out elsewhere, a revoked session). A token is refreshed sooner once it's near its
    /// expiry: the last quarter of its lifetime, at most its last minute. A live page's stream pushes with its opening token
    /// no longer than this either: it ends, to be opened again by a request that refreshes.
    /// </summary>
    public TimeSpan Recheck { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How long the session's cookie lasts at most: its refresh token's lifetime at the provider ends it sooner.</summary>
    public TimeSpan SessionLifetime { get; set; } = TimeSpan.FromDays(14);

    /// <summary>
    /// Where Levee sends a browser to sign in (a session's end, a live page's, a sign-in that didn't finish), under the web's
    /// path base, and where <c>MapLeveeSignIn</c> answers it: a path of the web's own, <c>/_levee/sign-in</c> unless the app
    /// names one (<c>/login</c>).
    /// </summary>
    public string SignInPath { get; set; } = LeveeSignIn.SignInPath;
}

/// <summary>
/// A web's sign-in, composed: its cookie over the app's identity provider (OpenID Connect, the authorization code with PKCE,
/// the tokens kept), the access token refreshed as the session goes on so it outlives the first, and revoked as it signs
/// out. The web keeps the session; the platform still decides who it is, from the token each call carries. The web's: the
/// Host's <c>LeveeSignIn</c>, which makes the caller from that token, is generated in <c>Levee.Generated</c>.
/// </summary>
[Brief("Signing people in, in production (a password, a passkey, an external login)",
    Shape = "builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration) (Identity:Authority, ClientId, ClientSecret), app.MapLeveeSignIn(); User.LeveeCaller(): Guest, Person or Staff; a visitor's guest made on its first write, await HttpContext.SignInAsGuestAsync(ct); an endpoint signing its caller out returns LeveeSignIn.SignOut(returnUrl); a test signs in with LeveeWebSession.CookieAsync.",
    Index = "`AddLeveeSignIn`, `MapLeveeSignIn` in a web",
    Doc = "docs/web.md#In production")]
public static partial class LeveeSignIn
{
    /// <summary>Where a web's sign-out posts: the session's tokens revoked, its cookie cleared, the provider's session ended.</summary>
    public const string SignOutPath = "/_levee/sign-out";

    /// <summary>Where a page links to start a guest (<c>?returnUrl=</c> a path of this web's): the provider makes one, with no page.</summary>
    public const string GuestPath = "/_levee/guest";

    /// <summary>
    /// Where a guest's page links for its way back (<c>?returnUrl=</c> a path of this web's): the provider's page that makes the
    /// guest a link it keeps, to come back to itself from another browser, short of verifying.
    /// </summary>
    public const string GuestLinkPath = "/_levee/guest/link";

    /// <summary>
    /// Where a browser whose session ended is sent to sign in again (<c>?returnUrl=</c> a path of this web's, back to it once
    /// signed in), unless the app names another (<see cref="LeveeSignInOptions.SignInPath"/>): the provider's sign-in, or
    /// straight back for a person signed in already. Development's sign-in page has the same path.
    /// </summary>
    public const string SignInPath = "/_levee/sign-in";

    /// <summary>A live page's stream telling its browser the session ended: its data is the web's sign-in path, under the web's path base.</summary>
    internal const string SignInEvent = "levee:sign-in";

    /// <summary>A live page's recheck answered the same, 401 with the web's sign-in path, under the web's path base.</summary>
    internal const string SignInHeader = "Levee-Sign-In";

    internal static readonly Error SessionEnded = Error.Of(ErrorKind.Unauthenticated, LeveeErrors.Unauthenticated, "The session ended; sign in again.");

    internal static readonly Error SessionUnavailable = Error.Unavailable(LeveeErrors.SessionUnavailable, "The session couldn't be refreshed just now; try again in a moment.");

    /// <summary>The authorization request's parameter that starts a guest, as Levee.Identity reads it.</summary>
    internal const string GuestParameter = "levee_guest";

    /// <summary>Where an app's own sign-in began, kept in the challenge's state for its failure page.</summary>
    internal const string StartedAt = "levee.started_at";

    /// <summary>Set beside <see cref="StartedAt"/> when it's the page whose own GET asked for the sign-in, not a form's page.</summary>
    internal const string StartedByItsGet = "levee.started_get";

    /// <summary>Marks the sign-in a session's end starts, which the failure page starts again as Levee's own.</summary>
    internal const string SignInAfterSessionEnded = "levee.session_ended";

    /// <summary>The scheme that answers a request whose session ended as it was authenticated, before anything else runs.</summary>
    private const string SessionScheme = "Levee.Session";

    private const string Refreshed = "levee.refreshed";

    /// <summary>When the session ends, set as it signs in: a refresh renews the cookie, never this.</summary>
    private const string Ends = "levee.session_ends";

    /// <summary>
    /// Beside each instant's item in Unix seconds, as every version reads and writes it, the instant to the tick: an earlier
    /// version reads only the seconds, and on a refresh rewrites them and leaves this as it was.
    /// </summary>
    private const string Exact = ".exact";

    private static readonly object KeptThisRequest = new();

    /// <summary>Set on a request whose refresh the provider couldn't answer: its session holds while its access token does.</summary>
    private static readonly object HeldThisRequest = new();

    /// <summary>A request whose refresh the provider couldn't answer once its access token had expired: refused, its session kept.</summary>
    private static readonly object Unrefreshed = new();

    /// <summary>
    /// A request whose refresh the provider answered with a token already expired: refused, its session kept with the refresh
    /// token the answer gave, which the next request refreshes with.
    /// </summary>
    private static readonly object AnsweredLate = new();

    /// <summary>
    /// The web's cookie (the default scheme) over OpenID Connect (the challenge), configured from <c>Identity:Authority</c>,
    /// <c>Identity:ClientId</c> and <c>Identity:ClientSecret</c>: the code flow with PKCE, <c>offline_access</c> for a refresh
    /// token, the tokens saved, the claims keeping their names; the provider over http in Development alone. Each request
    /// refreshes the access token past <see cref="LeveeSignInOptions.Recheck"/> or near its expiry, one refresh shared by the
    /// requests that present the same refresh token; a refresh the provider refuses ends the session, and that request is
    /// answered as signed out rather than sent on as no one.
    /// </summary>
    public static AuthenticationBuilder AddLeveeSignIn(this AuthenticationBuilder authentication, IConfiguration configuration, Action<LeveeSignInOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(authentication);
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new LeveeSignInOptions();
        configure?.Invoke(options);
        if (options.SignInPath is not { Length: > 1 } path || !IsLocal(path) || path.IndexOfAny(['?', '#']) >= 0 || path.EndsWith('/'))
        {
            throw new ArgumentException($"LeveeSignInOptions.SignInPath is '{options.SignInPath}', which isn't a path of the web's own. "
                + "Fix: name a path of the app's, no query, o => o.SignInPath = \"/<your-path>\", or leave it as LeveeSignIn.SignInPath.", nameof(configure));
        }
        authentication.Services.AddSingleton(options);
        authentication.Services.TryAddSingleton(TimeProvider.System);
        authentication.Services.TryAddSingleton<SessionRefreshes>();
        authentication.Services.Configure<AuthenticationOptions>(o =>
        {
            o.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            o.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
        });
        authentication.AddCookie(o =>
        {
            // The session ends with its own lifetime or a refused refresh, never sliding past either.
            o.SlidingExpiration = false;
            o.ExpireTimeSpan = options.SessionLifetime;
            o.Events.OnValidatePrincipal = KeepAsync;
        });
        authentication.Services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
            .Configure<IHostEnvironment>((o, environment) => o.Cookie.Name ??= LeveeCookies.Name(LeveeCookies.SignIn, environment.ApplicationName));
        // A ticket signed in mid-request (a guest made server-to-server) is what the rest of that request authenticates as.
        authentication.Services.Configure<AuthenticationOptions>(o => o.SchemeMap[CookieAuthenticationDefaults.AuthenticationScheme].HandlerType = typeof(SessionCookies));
        authentication.AddOpenIdConnect(o =>
        {
            o.Authority = configuration["Identity:Authority"];
            o.ClientId = configuration["Identity:ClientId"];
            o.ClientSecret = configuration["Identity:ClientSecret"];
            o.ResponseType = "code";
            // The provider answers with a redirect the browser follows, never a page that posts itself.
            o.ResponseMode = OpenIdConnectResponseMode.Query;
            o.UsePkce = true;
            o.SaveTokens = true;
            o.MapInboundClaims = false;
            o.UseTokenLifetime = false;
            o.GetClaimsFromUserInfoEndpoint = false;
            o.Scope.Add("offline_access");
            o.TokenValidationParameters.NameClaimType = LeveeClaims.Subject;
            o.Events.OnRedirectToIdentityProvider = async context =>
            {
                if (context.Properties.Items.TryGetValue(GuestParameter, out var guest) && guest is "1" or "resume")
                {
                    context.ProtocolMessage.SetParameter(GuestParameter, guest);
                    if (guest == "resume")
                    {
                        await GuestMerge.NoteReplacedAsync(context);
                    }
                }
                else
                {
                    await GuestMerge.BindAsync(context);
                }
                if (Started(context.Request, context.Properties) is { } started)
                {
                    context.Properties.Items[StartedAt] = started;
                    if (HttpMethods.IsGet(context.Request.Method))
                    {
                        context.Properties.Items[StartedByItsGet] = "1";
                    }
                }
            };
            o.Events.OnTicketReceived = async context =>
            {
                if (!await GuestMerge.MergeAsync(context))
                {
                    return;
                }
                // The failure page's alone: not carried into the session's cookie.
                context.Properties!.Items.Remove(StartedAt);
                context.Properties.Items.Remove(StartedByItsGet);
                GuestMerge.Unbind(context.Properties);
                Begin(context.Properties!, Now(context.HttpContext), options);
            };
            o.Events.OnRemoteFailure = SignInFailedAsync;
            // A guest's session ends at the provider, in its turn, before anything here clears it; the provider sends no
            // front-channel sign-out, so one that reaches here leaves a guest's cookie, possibly its only credential, as it is.
            o.Events.OnRemoteSignOut = async context =>
            {
                if (await GuestMerge.HeldAsync(context.HttpContext) is { Principal: var held } && LeveeClaims.Parse(held.FindFirst(LeveeClaims.Caller)?.Value) == Caller.Guest)
                {
                    context.HandleResponse();
                }
            };
        });
        // dev serves the Host over http; anywhere else an http provider's metadata refuses the first sign-in.
        authentication.Services.AddOptions<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme)
            .Configure<IHostEnvironment>((o, environment) =>
            {
                o.RequireHttpsMetadata = !environment.IsDevelopment();
                if (environment.IsDevelopment())
                {
                    // A browser keeps no Secure cookie from http://localhost (WebKit), and SameSite=None demands Secure. The
                    // provider's answer is a top-level GET from another port of the same host, one site, so Lax carries them.
                    foreach (var cookie in new[] { o.CorrelationCookie, o.NonceCookie })
                    {
                        (cookie.SameSite, cookie.SecurePolicy) = (SameSiteMode.Lax, CookieSecurePolicy.SameAsRequest);
                    }
                }
            });
        // After OpenID Connect, whose callbacks it leaves to it.
        authentication.Services.Configure<AuthenticationOptions>(o => o.AddScheme(SessionScheme, scheme => scheme.HandlerType = typeof(SessionGuard)));
        return authentication;
    }

    /// <summary>
    /// <c>POST /_levee/sign-out</c>, its antiforgery token checked: the refresh token revoked at the provider (ending the
    /// session's every token there), the cookie cleared, and the browser sent to end the provider's own session, then back to
    /// <c>returnUrl</c>. <c>GET</c> at <see cref="LeveeSignInOptions.SignInPath"/> signs in, and back; <c>GET /_levee/guest?returnUrl=</c>
    /// starts a guest by a link (<see cref="SignInAsGuest"/>). A <c>returnUrl</c> that isn't a path of this web's is its root, never
    /// refused: it's the caller's input, and a link that carries a bad one still signs in.
    /// </summary>
    public static IEndpointRouteBuilder MapLeveeSignIn(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var signIn = SignInPathOf(endpoints.ServiceProvider);
        PathString[] callbacks;
        try
        {
            var oidc = endpoints.ServiceProvider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme);
            callbacks = [oidc.CallbackPath, oidc.SignedOutCallbackPath, oidc.RemoteSignOutPath];
        }
        catch (InvalidOperationException)
        {
            // Options the handler refuses (an http provider outside Development) refuse the first sign-in, as they always have.
            callbacks = [];
        }
        // Answered before any endpoint (the provider's callbacks) or mapped beside it (Levee's own): the sign-in would never run.
        if (callbacks.Concat([SignOutPath, GuestPath, GuestLinkPath, LiveCaller.RecheckPath])
            .FirstOrDefault(taken => taken.Equals(signIn, StringComparison.OrdinalIgnoreCase)) is { HasValue: true } answered)
        {
            throw new InvalidOperationException($"LeveeSignInOptions.SignInPath is {answered}, which the web answers already (the provider's callback, or "
                + "Levee's own path), so its sign-in would never run. Fix: name a path of the app's own, o => o.SignInPath = \"/<your-path>\".");
        }
        endpoints.MapPost(SignOutPath, SignOutAsync);
        endpoints.MapGet(signIn, (string? returnUrl, HttpContext http) => SignIn(returnUrl, http)).AllowAnonymous();
        endpoints.MapGet(GuestPath, (string? returnUrl, string? resume) => new GuestResult(returnUrl, resume == "1")).AllowAnonymous();
        endpoints.MapGet(GuestLinkPath, GuestLink).AllowAnonymous();
        return endpoints;
    }

    /// <summary>
    /// Starts a guest's session for whoever has none, as an endpoint's result: the provider makes a guest (no page), held to a
    /// partition of its own, which signing in later promotes, and the browser comes back to <paramref name="returnUrl"/>. It's
    /// a challenge, which owns the response, so it's what the endpoint returns. A <paramref name="returnUrl"/> that isn't a
    /// path of this web's is its root. Someone already signed in stays who they are.
    /// </summary>
    public static IResult SignInAsGuest(string? returnUrl = null) => new GuestResult(returnUrl, resume: false);

    private static IResult SignIn(string? returnUrl, HttpContext http)
    {
        // A person goes straight back; a guest signs in from here, carrying what it made.
        return http.User.SignedIn() && http.User.LeveeCaller() != Caller.Guest
            ? Results.LocalRedirect(Local(returnUrl))
            : Results.Challenge(new AuthenticationProperties { RedirectUri = Local(returnUrl) }, [OpenIdConnectDefaults.AuthenticationScheme]);
    }

    /// <summary>The provider's page that makes this browser's guest its link back, for this web, at <paramref name="returnUrl"/>.</summary>
    private static async Task<IResult> GuestLink(string? returnUrl, IOptionsMonitor<OpenIdConnectOptions> oidc, HttpContext http)
    {
        if (await GuestMerge.MadeByTheWebAsync(http))
        {
            return Results.Text("This guest is kept by this browser alone and has no link back: sign in to keep what you've made.", "text/plain; charset=utf-8",
                statusCode: StatusCodes.Status409Conflict);
        }
        var options = oidc.Get(OpenIdConnectDefaults.AuthenticationScheme);
        var authority = (options.Authority ?? "").TrimEnd('/');
        return Results.Redirect($"{authority}/Identity/Account/Guest?client_id={Uri.EscapeDataString(options.ClientId ?? "")}"
            + $"&returnUrl={Uri.EscapeDataString(Local(returnUrl))}");
    }

    /// <summary>
    /// A guest's session started, or, with <paramref name="resume"/>, taken again from the provider: the guest this browser just
    /// came back to by its link replaces the one it had, and none is started where there's none to take.
    /// </summary>
    private sealed class GuestResult(string? returnUrl, bool resume) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            var back = Local(returnUrl);
            // Signed in to the web already (a person whose provider cookie lapsed, say): no guest replaces them; a guest is replaced
            // only by the one its link brought back.
            if (httpContext.User.SignedIn() && (!resume || httpContext.User.LeveeCaller() != Caller.Guest))
            {
                return Results.LocalRedirect(back).ExecuteAsync(httpContext);
            }
            var properties = new AuthenticationProperties { RedirectUri = back };
            properties.Items[GuestParameter] = resume ? "resume" : "1";
            return Results.Challenge(properties, [OpenIdConnectDefaults.AuthenticationScheme]).ExecuteAsync(httpContext);
        }
    }

    /// <summary>
    /// Which kind of caller the session signed in (<see cref="Caller.Person"/>, <see cref="Caller.Staff"/> or
    /// <see cref="Caller.Guest"/>), as the provider's identity token named it (<c>levee_caller</c>); null for no one, or a sign-in
    /// that doesn't name it. A page renders a guest's or staff's view from it with no call to the platform, which still decides
    /// what the caller may do.
    /// </summary>
    public static Caller? LeveeCaller(this ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        // Named by a signed-in identity only: one that isn't may come first and name anything.
        var named = user.Identities.Where(i => i.IsAuthenticated).Select(i => i.FindFirst(LeveeClaims.Caller)).FirstOrDefault(c => c is not null);
        return LeveeClaims.Parse(named?.Value) is { } caller && caller is Caller.Person or Caller.Guest or Caller.Staff ? caller : null;
    }

    /// <summary>
    /// Whether anyone is signed in: any of the principal's identities, not only its first, which may be one that isn't. What
    /// a web sends under a caller's name and what it sends as no one are both decided by it.
    /// </summary>
    internal static bool SignedIn(this ClaimsPrincipal user) => user.Identities.Any(i => i.IsAuthenticated);

    /// <summary>A session's own items as it begins: refreshed now, and ending a <see cref="LeveeSignInOptions.SessionLifetime"/> on.</summary>
    internal static void Begin(AuthenticationProperties properties, DateTimeOffset now, LeveeSignInOptions options)
    {
        Stamp(properties, Refreshed, now);
        Stamp(properties, Ends, now + options.SessionLifetime);
    }

    private static async Task<IResult> SignOutAsync(HttpContext http, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.BadRequest();
        }
        var returnUrl = http.Request.HasFormContentType ? (await http.Request.ReadFormAsync(http.RequestAborted))["returnUrl"].ToString() : null;
        return await EndSessionAsync(http, Local(returnUrl), noOneAtProvider: true);
    }

    /// <summary>
    /// The session's end, whoever asks: its refresh token revoked at the provider (ending the session's every token there), its
    /// cookie cleared, and the browser sent to end the provider's own session and back to <paramref name="back"/>; a guest the
    /// web made server-to-server has no session there, so it goes straight back. No one signed in goes to the provider's
    /// sign-out with <paramref name="noOneAtProvider"/>, as <c>POST /_levee/sign-out</c> always has, else straight back.
    /// </summary>
    private static async Task<IResult> EndSessionAsync(HttpContext http, string back, bool noOneAtProvider)
    {
        var session = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        // A guest's, as the browser sent it, refreshed or not: its cookie may be its only credential, so it's cleared only once the
        // provider has ended the session in the guest's turn, never while a merge that may yet give it back is unresolved.
        var held = await GuestMerge.HeldAsync(http);
        if (held is { Principal: var guest } && LeveeClaims.Parse(guest.FindFirst(LeveeClaims.Caller)?.Value) == Caller.Guest
            && !await GuestMerge.EndAsync(http, held, replacement: null, Log(http)))
        {
            return new UnavailableResult();
        }
        var local = session.Succeeded ? GuestMerge.MadeByTheWeb(session.Properties) : held is not null ? GuestMerge.MadeByTheWeb(held.Properties) : !noOneAtProvider;
        if ((session.Properties ?? held?.Properties)?.GetTokenValue("refresh_token") is { } refresh)
        {
            await Provider(http).RevokeAsync(refresh, http.RequestAborted);
        }
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        GuestMerge.Forget(http);
        return local
            ? Results.LocalRedirect(back)
            : Results.SignOut(new AuthenticationProperties { RedirectUri = back }, [OpenIdConnectDefaults.AuthenticationScheme]);
    }

    /// <summary>A request whose session can't be ended or refreshed just now: 503, htmx the problem, a page the web's own page.</summary>
    private sealed class UnavailableResult : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => httpContext.Request.IsHtmx()
            ? LeveeResults.Failure(SessionUnavailable).ExecuteAsync(httpContext)
            : UnavailablePageAsync(httpContext);
    }

    // Each request: the access token refreshed once it's past the recheck or near its expiry; a refused refresh ends the session.
    private static async Task KeepAsync(CookieValidatePrincipalContext context)
    {
        // Validated again on each authentication of the request, from the cookie as it came: refreshed once, and the once applied after.
        if (context.HttpContext.Items.TryGetValue(KeptThisRequest, out var kept))
        {
            if (kept is AuthenticationProperties refreshedNow)
            {
                // The refreshed properties whole: what the refresh dropped (an expiry no one said this time) goes too.
                foreach (var key in context.Properties.Items.Keys.Except(refreshedNow.Items.Keys).ToList())
                {
                    context.Properties.Items.Remove(key);
                }
                foreach (var (key, value) in refreshedNow.Items)
                {
                    context.Properties.Items[key] = value;
                }
                context.ShouldRenew = true;
            }
            else if (kept is false)
            {
                await EndAsync(context);
            }
            else if (kept == Unrefreshed || kept == AnsweredLate)
            {
                context.RejectPrincipal();
            }
            return;
        }
        context.HttpContext.Items[KeptThisRequest] = true;
        var now = Now(context.HttpContext);
        var options = context.HttpContext.RequestServices.GetRequiredService<LeveeSignInOptions>();
        var properties = context.Properties;
        var (expires, refreshed, ends) = Times(properties);
        // A session that forwards no token would send its caller on as no one.
        if (now >= ends || properties.GetTokenValue("access_token") is not { Length: > 0 })
        {
            await EndAsync(context);
            return;
        }
        if (expires - now > NearExpiry(expires - refreshed) && now - refreshed < options.Recheck)
        {
            return;
        }
        if (properties.GetTokenValue("refresh_token") is not { } refresh)
        {
            await EndAsync(context);
            return;
        }
        var provider = Provider(context.HttpContext);
        var shared = await context.HttpContext.RequestServices.GetRequiredService<SessionRefreshes>()
            .RefreshAsync(refresh, provider.RefreshAsync, context.HttpContext.RequestAborted);
        var answered = Now(context.HttpContext);
        if (answered >= ends)
        {
            await EndAsync(context);
            return;
        }
        if (shared.Answer is not { } answer)
        {
            // The provider couldn't be asked: the session holds while its access token does. Past it, the refresh token still
            // holds, and may be a guest's only credential: the request is refused and the session kept for the next to ask again.
            if (expires <= answered)
            {
                context.HttpContext.Items[KeptThisRequest] = Unrefreshed;
                context.RejectPrincipal();
                return;
            }
            context.HttpContext.Items[HeldThisRequest] = true;
            return;
        }
        // Every request sharing the answer keeps it as of when it was asked for, so none stretches the token's life.
        now = shared.At;
        if (answer.ValueKind != JsonValueKind.Object || answer.TryGetProperty("error", out _) || !answer.TryGetProperty("access_token", out var access)
            || access.ValueKind != JsonValueKind.String || access.GetString() is not { Length: > 0 })
        {
            await EndAsync(context);
            return;
        }
        var tokens = properties.GetTokens().ToDictionary(t => t.Name, t => t.Value, StringComparer.Ordinal);
        tokens["access_token"] = access.GetString()!;
        tokens["refresh_token"] = SessionRefreshes.Next(refresh, answer);
        if (answer.TryGetProperty("id_token", out var id) && id.GetString() is { } idToken)
        {
            tokens["id_token"] = idToken;
        }
        // The new token's expiry is what its answer says, or none: never the token it replaces.
        tokens.Remove("expires_at");
        var late = false;
        if (answer.TryGetProperty("expires_in", out var lifetime) && lifetime.TryGetInt32(out var seconds))
        {
            // Shared, it may reach a request after its token expired: never forwarded so.
            late = now.AddSeconds(seconds) <= answered;
            tokens["expires_at"] = now.AddSeconds(seconds).ToString("o", CultureInfo.InvariantCulture);
        }
        properties.StoreTokens(tokens.Select(t => new AuthenticationToken { Name = t.Key, Value = t.Value }));
        Stamp(properties, Refreshed, now);
        // Renewed from now to the session's end, not for its whole lifetime again.
        (properties.IssuedUtc, properties.ExpiresUtc) = (now, ends);
        if (late)
        {
            // The refresh token it replaced is spent, and may be a guest's only credential: its replacement is kept for the next
            // request to refresh with, and this one refused as one the provider couldn't answer. Written as the handler writes
            // a ticket, not signed in: the handler would then answer the rest of the request with the expired token.
            context.HttpContext.Items[KeptThisRequest] = AnsweredLate;
            if (await context.HttpContext.RequestServices.GetRequiredService<IAuthenticationHandlerProvider>()
                .GetHandlerAsync(context.HttpContext, context.Scheme.Name) is SessionCookies cookies)
            {
                await cookies.KeepAsync(context.Principal!, properties);
            }
            context.RejectPrincipal();
            return;
        }
        context.ShouldRenew = true;
        context.HttpContext.Items[KeptThisRequest] = properties;
    }

    /// <summary>
    /// When this request's token is due a refresh it can't make for what it opened, on the session's clock: the first of
    /// <see cref="LeveeSignInOptions.Recheck"/> after its last refresh, its token near expiry, and the session's end, even one
    /// already past. A request the provider couldn't refresh holds while its token does: until that token's expiry,
    /// or the session's end if sooner. Null without this sign-in. A live page's stream, which can't refresh what it opened
    /// with, pushes nothing past it.
    /// </summary>
    internal static async Task<DateTimeOffset?> PushDueAsync(HttpContext http)
    {
        if (http.RequestServices.GetService<LeveeSignInOptions>() is not { } options
            || await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme) is not { Succeeded: true, Properties: { } properties })
        {
            return null;
        }
        var (expires, refreshed, ends) = Times(properties);
        if (http.Items.ContainsKey(HeldThisRequest))
        {
            return expires == DateTimeOffset.MinValue || ends < expires ? ends : expires;
        }
        // A token whose expiry nobody said is refreshed by each request: only the recheck and the session's end hold it.
        var due = expires == DateTimeOffset.MinValue ? ends : expires - NearExpiry(expires - refreshed);
        if (ends < due)
        {
            due = ends;
        }
        if (options.Recheck <= TimeSpan.Zero)
        {
            return refreshed;
        }
        // Compared as what's left, so a Recheck of TimeSpan.MaxValue is never added.
        return options.Recheck < due - refreshed ? refreshed + options.Recheck : due;
    }

    private static (DateTimeOffset Expires, DateTimeOffset Refreshed, DateTimeOffset Ends) Times(AuthenticationProperties properties) =>
    (
        properties.GetTokenValue("expires_at") is { } at && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var e) ? e : DateTimeOffset.MinValue,
        Instant(properties, Refreshed),
        Instant(properties, Ends)
    );

    // Whole beside the seconds, as the shared refresh's expiry and the push's deadline count it: cut to the second, a session
    // would be due again while the cache still hands it the answer it has, which leaves its stream nothing to push.
    private static void Stamp(AuthenticationProperties properties, string item, DateTimeOffset at)
    {
        properties.Items[item] = at.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        properties.Items[item + Exact] = at.ToString("o", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// An instant as <see cref="Stamp"/> wrote it, to the tick; in its seconds where an earlier version wrote them, with
    /// none beside them or over one it left behind.
    /// </summary>
    private static DateTimeOffset Instant(AuthenticationProperties properties, string item) =>
        !properties.Items.TryGetValue(item, out var stamped) || !long.TryParse(stamped, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.MinValue
        : properties.Items.TryGetValue(item + Exact, out var exact)
            && DateTimeOffset.TryParse(exact, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) && at.ToUnixTimeSeconds() == seconds
            ? at
        : DateTimeOffset.FromUnixTimeSeconds(seconds);

    /// <summary>How near its expiry a token is refreshed: the last quarter of its lifetime, at most its last minute.</summary>
    internal static TimeSpan NearExpiry(TimeSpan lifetime) =>
        lifetime <= TimeSpan.Zero ? TimeSpan.FromMinutes(1) : TimeSpan.FromTicks(Math.Min(TimeSpan.FromMinutes(1).Ticks, lifetime.Ticks / 4));

    // The callback signed no one in (the provider refused or failed, or the browser came back without the state it left
    // with): a page of the web's to start again from, the trace id tying it to the log, never an unhandled exception's 500.
    private static Task SignInFailedAsync(RemoteFailureContext context)
    {
        LogSignInFailed(context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(LeveeSignIn)), context.Failure, Trace(context.HttpContext));
        context.HandleResponse();
        // A refusal (the provider's answer, a state or correlation that didn't hold) is the callback's; anything else, the provider
        // failing, out of reach or answering what can't be read, is the provider's, which an operator watches 5xx for.
        return SignInFailedAsync(context.HttpContext, context.Properties, context.Properties?.RedirectUri, Refused(context.Failure));
    }

    private static string Trace(HttpContext http) => System.Diagnostics.Activity.Current?.Id ?? http.TraceIdentifier;

    /// <summary>The page a sign-in that didn't finish answers, 400 when it was <paramref name="refused"/>, else 502, linking to start it again.</summary>
    internal static async Task SignInFailedAsync(HttpContext http, AuthenticationProperties? properties, string? returnUri, bool refused)
    {
        var trace = Trace(http);
        // Started again as it was: an app's own start from where it began, so the person passes through what it asked and
        // carried on the way (a consent, a draft) again; a guest's start or its way back as a guest's; anyone else's as a sign-in.
        var back = QueryString.Create("returnUrl", Local(returnUri));
        var again = properties?.Items.TryGetValue(StartedAt, out var started) == true && started is { } at && IsLocal(at)
            ? at
            : http.Request.PathBase + (properties?.Items.TryGetValue(GuestParameter, out var guest) == true
                ? GuestPath + (guest == "resume" ? back.Add("resume", "1") : back)
                : SignInPathOf(http.RequestServices) + back);
        http.Response.StatusCode = refused ? StatusCodes.Status400BadRequest : StatusCodes.Status502BadGateway;
        http.Response.ContentType = "text/html; charset=utf-8";
        http.Response.Headers.CacheControl = "no-store";
        await http.Response.WriteAsync($$"""
            <!DOCTYPE html>
            <html lang="en">
            <head><meta charset="utf-8" /><meta name="viewport" content="width=device-width, initial-scale=1" /><link rel="icon" href="data:," /><title>Sign-in didn't finish</title></head>
            <body style="font-family: system-ui, sans-serif; max-width: 28rem; margin: 3rem auto; padding: 0 1rem">
            <h1>Sign-in didn't finish</h1>
            <p>The sign-in was refused or interrupted before it came back here.</p>
            <p><a href="{{WebUtility.HtmlEncode(again)}}">Try again</a></p>
            <p><small>Trace id: <code>{{WebUtility.HtmlEncode(trace)}}</code></small></p>
            </body>
            </html>
            """, http.RequestAborted);
    }

    /// <summary>
    /// A page's request whose session couldn't be refreshed just now, answered 503 with a page of its own: the app's status
    /// pages, run again for it, would meet the same session. Where a sign-in carrying the guest is still to be answered, it
    /// offers to finish it from the web's sign-in, back to this page (a form's, for a post); otherwise to try the page again.
    /// </summary>
    internal static async Task UnavailablePageAsync(HttpContext http)
    {
        var request = http.Request;
        var back = HttpMethods.IsGet(request.Method) ? Back(request)
            : Uri.TryCreate(request.Headers.Referer.ToString(), UriKind.Absolute, out var referer) && SameOrigin(referer, request) && IsLocal(referer.PathAndQuery)
                ? referer.PathAndQuery
                : Local(request.PathBase + "/");
        var (said, again) = await GuestMerge.OutstandingAsync(http)
            ? ("The sign-in you started hasn't finished, and nothing of what you made is lost.",
                $"""<p><a href="{WebUtility.HtmlEncode($"{request.PathBase}{SignInPathOf(http.RequestServices)}{QueryString.Create("returnUrl", back)}")}">Finish signing in</a></p>""")
            : ("Your session couldn't be checked just now, and nothing of it is lost. Try again in a moment.",
                HttpMethods.IsGet(request.Method) ? $"""<p><a href="{WebUtility.HtmlEncode(back)}">Try again</a></p>""" : "");
        http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        http.Response.ContentType = "text/html; charset=utf-8";
        http.Response.Headers.CacheControl = "no-store";
        await http.Response.WriteAsync($$"""
            <!DOCTYPE html>
            <html lang="en">
            <head><meta charset="utf-8" /><meta name="viewport" content="width=device-width, initial-scale=1" /><link rel="icon" href="data:," /><title>Not available just now</title></head>
            <body style="font-family: system-ui, sans-serif; max-width: 28rem; margin: 3rem auto; padding: 0 1rem">
            <h1>Not available just now</h1>
            <p>{{said}}</p>
            {{again}}
            <p><small>Trace id: <code>{{WebUtility.HtmlEncode(Trace(http))}}</code></small></p>
            </body>
            </html>
            """, http.RequestAborted);
    }

    // OpenID Connect's handler fails a state or correlation that doesn't hold with an AuthenticationFailureException, and keeps
    // the provider's own error in the exception's Data.
    private static bool Refused(Exception? failure) =>
        failure is AuthenticationFailureException || failure?.Data["error"] is string error && error is not ("server_error" or "temporarily_unavailable");

    [LoggerMessage(LogLevel.Warning, "A sign-in at the identity provider didn't finish ({TraceId}).")]
    private static partial void LogSignInFailed(ILogger logger, Exception? exception, string traceId);

    // SessionGuard clears the cookie as it answers the request.
    private static Task EndAsync(CookieValidatePrincipalContext context)
    {
        context.HttpContext.Items[KeptThisRequest] = false;
        context.RejectPrincipal();
        return Task.CompletedTask;
    }

    /// <summary>Whether this request's session ended as it was authenticated (its refresh refused, its lifetime over).</summary>
    internal static bool EndedThisRequest(HttpContext http) => http.Items.TryGetValue(KeptThisRequest, out var kept) && kept is false;

    /// <summary>Whether this request's expired token couldn't be refreshed just now: it's refused, and its session kept.</summary>
    internal static bool UnrefreshedThisRequest(HttpContext http) => http.Items.TryGetValue(KeptThisRequest, out var kept) && (kept == Unrefreshed || kept == AnsweredLate);

    /// <summary>Whether this request's refresh was answered with a token already expired: refused, its new refresh token kept.</summary>
    internal static bool AnsweredLateThisRequest(HttpContext http) => http.Items.TryGetValue(KeptThisRequest, out var kept) && kept == AnsweredLate;

    /// <summary>
    /// The page an app's own challenge began on: the page itself where a GET asked for it, else the page of this web's whose
    /// form sent it (its <c>Referer</c>, same scheme, host and port), since only a GET is what a link makes again. Null for
    /// Levee's own starts (its sign-in, a guest's, a session's end, which would come back to its page signed out), which the
    /// failure page makes again from their properties, and where it can't be told.
    /// </summary>
    private static string? Started(HttpRequest request, AuthenticationProperties properties)
    {
        if (request.Path.Equals(SignInPathOf(request.HttpContext.RequestServices), StringComparison.OrdinalIgnoreCase) || request.Path.StartsWithSegments(GuestPath)
            || properties.Items.ContainsKey(GuestParameter) || properties.Items.ContainsKey(SignInAfterSessionEnded))
        {
            return null;
        }
        var started = HttpMethods.IsGet(request.Method)
            ? Back(request)
            : Uri.TryCreate(request.Headers.Referer.ToString(), UriKind.Absolute, out var referer) && SameOrigin(referer, request)
                ? referer.PathAndQuery
                : null;
        // Kept in the provider's state, which travels in the redirect's URL.
        return started is { Length: <= 2048 } && IsLocal(started) ? started : null;
    }

    /// <summary>Where a request whose session ended goes back to once it's signed in again: itself, when that's a path of this web's.</summary>
    private static bool SameOrigin(Uri page, HttpRequest request) =>
        string.Equals(page.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(page.IdnHost, new Uri($"{request.Scheme}://{request.Host.Value}").IdnHost, StringComparison.OrdinalIgnoreCase)
        && page.Port == (request.Host.Port ?? (request.IsHttps ? 443 : 80));

    internal static string Back(HttpRequest request) => Local(request.PathBase + request.Path + request.QueryString);

    /// <summary>Where this web signs a browser in: the app's <see cref="LeveeSignInOptions.SignInPath"/>, else Levee's, as Development's sign-in answers.</summary>
    internal static string SignInPathOf(IServiceProvider services) => services.GetService<LeveeSignInOptions>()?.SignInPath ?? SignInPath;

    private static DateTimeOffset Now(HttpContext http) => http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();

    internal static Provider Provider(HttpContext http) => new(
        http.RequestServices.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme),
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(LeveeSignIn)),
        http.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment());

    /// <summary>A path of this web's: root-relative, never <c>//</c> or <c>/\\</c> (another host), no control character.</summary>
    internal static bool IsLocal(string url) =>
        url.Length > 0 && url[0] == '/' && (url.Length == 1 || url[1] is not ('/' or '\\')) && !url.Any(char.IsControl);

    internal static string Local(string? returnUrl) => returnUrl is { Length: > 0 } url && IsLocal(url) ? url : "/";
}

/// <summary>
/// A request whose session ended as it was authenticated is answered as signed out before any endpoint runs, so nothing it
/// would have sent goes to the platform as no one, and the browser is sent to sign in again and back to its page, as a
/// page's own request is: a page by the challenge, htmx by <c>HX-Redirect</c> to the web's sign-in (<see cref="LeveeSignInOptions.SignInPath"/>), a live
/// page's stream by <c>levee:sign-in</c>; anything else is 401. Runs in <c>UseAuthentication</c>, as OpenID Connect's
/// callbacks do.
/// </summary>
internal sealed class SessionGuard(IOptionsMonitor<CookieAuthenticationOptions> cookies, IOptionsMonitor<OpenIdConnectOptions> provider) : IAuthenticationRequestHandler
{
    private HttpContext _http = null!;

    public Task InitializeAsync(AuthenticationScheme scheme, HttpContext context)
    {
        _http = context;
        return Task.CompletedTask;
    }

    public async Task<bool> HandleRequestAsync()
    {
        var request = _http.Request;
        if (cookies.Get(CookieAuthenticationDefaults.AuthenticationScheme).Cookie.Name is not { } name || !request.Cookies.ContainsKey(name))
        {
            return false;
        }
        var oidc = provider.Get(OpenIdConnectDefaults.AuthenticationScheme);
        if (request.Path == oidc.CallbackPath || request.Path == oidc.SignedOutCallbackPath || request.Path == oidc.RemoteSignOutPath
            || request.Path == LeveeSignIn.SignOutPath)
        {
            return false;
        }
        var session = await _http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        if (LeveeSignIn.UnrefreshedThisRequest(_http))
        {
            // The cookie is still the session's, which a later request refreshes: nothing runs as no one, and nothing signs it
            // out. The web's sign-in goes on, so a sign-in carrying a guest's merge still to be answered finishes from it.
            // A refresh answered late leaves the session whole for the next request, which binds its guest to the sign-in as ever.
            if (HttpMethods.IsGet(request.Method) && request.Path == LeveeSignIn.SignInPathOf(_http.RequestServices) && !LeveeSignIn.AnsweredLateThisRequest(_http))
            {
                return false;
            }
            if (request.IsHtmx())
            {
                await LeveeResults.Failure(LeveeSignIn.SessionUnavailable).ExecuteAsync(_http);
            }
            else if (request.Path == LiveCaller.RecheckPath || IsStream(request))
            {
                _http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                _http.Response.ContentLength = 0;
            }
            else
            {
                await LeveeSignIn.UnavailablePageAsync(_http);
            }
            return true;
        }
        // A cookie that no longer holds (its session over, its key ring gone) is a session ended too, never no one.
        if (session.Failure is null && !LeveeSignIn.EndedThisRequest(_http))
        {
            return false;
        }
        // A guest's link come back here: the provider ended the session it replaces as it opened, so the refresh was refused.
        // Its own challenge asks for the guest the link brought, and its callback writes it over this one only as that
        // session's recorded successor; an ordinary sign-in here would ask the guest to log in.
        if (LeveeSignIn.EndedThisRequest(_http) && HttpMethods.IsGet(request.Method) && request.Path.Equals(LeveeSignIn.GuestPath, StringComparison.OrdinalIgnoreCase)
            && request.Query["resume"] == "1" && await GuestMerge.HeldAsync(_http) is { Principal: var held } && GuestMerge.IsGuest(held))
        {
            return false;
        }
        await _http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var signIn = $"{request.PathBase}{LeveeSignIn.SignInPathOf(_http.RequestServices)}";
        // A live page's recheck, on whichever replica it lands: the browser leaves the page to sign in, rather than its stream
        // opening again as no one.
        if (request.Path == LiveCaller.RecheckPath)
        {
            _http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            _http.Response.Headers[LeveeSignIn.SignInHeader] = signIn;
            // An answer for the runtime, not a page: the app's status pages would re-execute it into a sign-in challenge.
            _http.Response.ContentLength = 0;
            return true;
        }
        if (HttpMethods.IsGet(request.Method) && !request.IsHtmx() && IsStream(request))
        {
            await TypedResults.ServerSentEvents(new[] { new SseItem<string>(signIn, LeveeSignIn.SignInEvent) }.ToAsyncEnumerable()).ExecuteAsync(_http);
            return true;
        }
        if (request.IsHtmx())
        {
            await LeveeResults.SignInAgain(LeveeSignIn.SessionEnded, $"{signIn}?returnUrl={Uri.EscapeDataString(Page(request))}").ExecuteAsync(_http);
            return true;
        }
        if (HttpMethods.IsGet(request.Method))
        {
            await _http.ChallengeAsync(OpenIdConnectDefaults.AuthenticationScheme, new AuthenticationProperties
            {
                RedirectUri = LeveeSignIn.Back(request),
                Items = { [LeveeSignIn.SignInAfterSessionEnded] = "1" },
            });
            return true;
        }
        await LeveeResults.Failure(LeveeSignIn.SessionEnded).ExecuteAsync(_http);
        return true;
    }

    /// <summary>An EventSource's request: a live page's stream.</summary>
    private static bool IsStream(HttpRequest request) =>
        Microsoft.Net.Http.Headers.MediaTypeHeaderValue.TryParseList(request.Headers.Accept, out var accepts)
        && accepts.Any(a => a.MediaType.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase));

    /// <summary>The page an htmx request came from (<c>HX-Current-URL</c>), when it's this web's; its root otherwise.</summary>
    internal static string Page(HttpRequest request) =>
        Uri.TryCreate(request.Headers["HX-Current-URL"].ToString(), UriKind.Absolute, out var page)
        && string.Equals(page.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(page.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase)
        && LeveeSignIn.IsLocal(page.PathAndQuery)
            ? page.PathAndQuery
            : $"{request.PathBase}/";

    public Task<AuthenticateResult> AuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());

    public Task ChallengeAsync(AuthenticationProperties? properties) => Task.CompletedTask;

    public Task ForbidAsync(AuthenticationProperties? properties) => Task.CompletedTask;
}

/// <summary>
/// The session refreshes in flight, by the refresh token they present: requests that present the same one share one call to
/// the provider, and its answer for <see cref="Shared"/> after, so a request sent with the cookie from before the refresh gets
/// the same tokens rather than redeeming a token already redeemed. A refusal is asked once more after a moment: another
/// replica may have redeemed it at the same instant, and once that redemption commits the provider honors it again within its
/// reuse leeway.
/// </summary>
internal sealed class SessionRefreshes(TimeProvider time, LeveeSignInOptions options)
{
    /// <summary>How long an answer is shared, as long as Levee.Identity honors a refresh token again after its first use.</summary>
    internal static readonly TimeSpan Shared = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, Flight> _flights = new(StringComparer.Ordinal);

    /// <summary>The provider's answer to refreshing with <paramref name="refresh"/> (null when it couldn't be asked), and when it was asked.</summary>
    public Task<Refresh> RefreshAsync(string refresh, Func<string, CancellationToken, Task<JsonElement?>> ask, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        foreach (var (key, done) in _flights)
        {
            if (done.Over(now))
            {
                _flights.TryRemove(KeyValuePair.Create(key, done));
            }
        }
        var flight = _flights.GetOrAdd(refresh, _ => new Flight());
        // Not the request's cancellation: the requests sharing it outlive whichever asked first. Each stops waiting on its own.
        return flight.Answer(() => FlyAsync(refresh, flight, ask)).WaitAsync(ct);
    }

    private async Task<Refresh> FlyAsync(string refresh, Flight flight, Func<string, CancellationToken, Task<JsonElement?>> ask)
    {
        try
        {
            // Its token's lifetime counts from when it was asked for: the provider set it before answering, however late that arrived.
            var at = time.GetUtcNow();
            var answer = await ask(refresh, CancellationToken.None);
            if (Refused(answer))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(100, 301)), time);
                at = time.GetUtcNow();
                answer = await ask(refresh, CancellationToken.None);
            }
            if (answer is null)
            {
                _flights.TryRemove(KeyValuePair.Create(refresh, flight));
            }
            else
            {
                flight.Keep(at + KeptFor(refresh, answer.Value, options.Recheck));
            }
            return new(answer, at);
        }
        catch
        {
            _flights.TryRemove(KeyValuePair.Create(refresh, flight));
            throw;
        }
    }

    // As long as the provider's leeway, but never past where its token is near its expiry, so the cache hands out none expired.
    // Tokens that leave the session presenting the refresh token it was asked with, omitted or echoed back, are kept no longer
    // than the recheck: the session they make asks again with that token once it's due, and must be answered anew, not handed
    // this answer as of a recheck ago, which would end a live page's stream as it opens.
    private static TimeSpan KeptFor(string asked, JsonElement answer, TimeSpan recheck)
    {
        var kept = Shared;
        if (answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("access_token", out _)
            && string.Equals(Next(asked, answer), asked, StringComparison.Ordinal) && recheck < kept)
        {
            kept = recheck;
        }
        if (answer.ValueKind != JsonValueKind.Object || !answer.TryGetProperty("expires_in", out var expires) || !expires.TryGetInt32(out var seconds))
        {
            return kept;
        }
        var lifetime = TimeSpan.FromSeconds(seconds);
        var usable = lifetime - LeveeSignIn.NearExpiry(lifetime);
        return usable < kept ? usable : kept;
    }

    /// <summary>The refresh token a session refreshed with <paramref name="asked"/> presents next: the answer's, or the one it asked with.</summary>
    internal static string Next(string asked, JsonElement answer) =>
        answer.TryGetProperty("refresh_token", out var next) && next.ValueKind == JsonValueKind.String ? next.GetString()! : asked;

    private static bool Refused(JsonElement? answer) =>
        answer is { ValueKind: JsonValueKind.Object } refused && refused.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String
        && error.GetString() == "invalid_grant";

    /// <summary>A refresh's answer, null when the provider couldn't be asked, and the instant it was asked for.</summary>
    internal readonly record struct Refresh(JsonElement? Answer, DateTimeOffset At);

    private sealed class Flight
    {
        private readonly Lock _gate = new();
        private Task<Refresh>? _answer;
        private DateTimeOffset? _keptUntil;

        public Task<Refresh> Answer(Func<Task<Refresh>> fly)
        {
            lock (_gate)
            {
                return _answer ??= fly();
            }
        }

        public void Keep(DateTimeOffset until)
        {
            lock (_gate)
            {
                _keptUntil = until;
            }
        }

        public bool Over(DateTimeOffset now)
        {
            lock (_gate)
            {
                return _keptUntil is { } until && until <= now;
            }
        }
    }
}

/// <summary>The provider's token and revocation endpoints, as its discovery document names them, reached with the web's client.</summary>
/// <remarks>Outside <paramref name="development"/> the web's credentials go to an https endpoint alone, whatever the discovery document names.</remarks>
internal sealed partial class Provider(OpenIdConnectOptions options, ILogger log, bool development)
{
    /// <summary>The provider's answer to a refresh (an error included), or null when it couldn't be asked.</summary>
    public async Task<JsonElement?> RefreshAsync(string refresh, CancellationToken ct)
    {
        try
        {
            if (Endpoint(await options.ConfigurationManager!.GetConfigurationAsync(ct), c => c.TokenEndpoint) is not { } token)
            {
                return null;
            }
            using var response = await options.Backchannel.PostAsync(token, Form(("grant_type", "refresh_token"), ("refresh_token", refresh)), ct);
            if ((int)response.StatusCode >= 500)
            {
                LogUnavailable(log, (int)response.StatusCode);
                return null;
            }
            var answer = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(ct));
            var error = answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("error", out var named) && named.ValueKind == JsonValueKind.String
                ? named.GetString()
                : null;
            // The provider asked to be asked again (the app's sign-in decision couldn't answer): no refusal of the session.
            if (error == "temporarily_unavailable")
            {
                LogUnavailable(log, (int)response.StatusCode);
                return null;
            }
            // The web's own credentials refused (a secret rolled on one replica first): the provider decided nothing of the
            // session, whose refresh token may be a guest's only credential.
            if (error == "invalid_client")
            {
                LogClientRefused(log);
                return null;
            }
            return answer;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
        {
            LogUnreachable(log, e);
            return null;
        }
    }

    /// <summary>Revokes the session's refresh token; a provider that can't be asked leaves it to expire.</summary>
    public async Task RevokeAsync(string refresh, CancellationToken ct)
    {
        try
        {
            if (Endpoint(await options.ConfigurationManager!.GetConfigurationAsync(ct), c => c.RevocationEndpoint) is not { } endpoint)
            {
                return;
            }
            using var response = await options.Backchannel.PostAsync(endpoint, Form(("token", refresh), ("token_type_hint", "refresh_token")), ct);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                LogUnrevoked(log, (int)response.StatusCode);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            LogUnreachable(log, e);
        }
    }

    private FormUrlEncodedContent Form(params (string Key, string Value)[] fields) =>
        new([.. fields.Select(f => KeyValuePair.Create(f.Key, f.Value)),
            KeyValuePair.Create("client_id", options.ClientId ?? ""), KeyValuePair.Create("client_secret", options.ClientSecret ?? "")]);

    [LoggerMessage(LogLevel.Warning, "The identity provider answered {Status} to a session's refresh; the session holds while its access token does.")]
    private static partial void LogUnavailable(ILogger logger, int status);

    [LoggerMessage(LogLevel.Error, "The identity provider refused the web's client credentials (invalid_client) to a session's refresh: check Identity:ClientId and Identity:ClientSecret; the session holds while its access token does.")]
    private static partial void LogClientRefused(ILogger logger);

    [LoggerMessage(LogLevel.Warning, "The identity provider couldn't be reached for the session's tokens.")]
    private static partial void LogUnreachable(ILogger logger, Exception exception);

    [LoggerMessage(LogLevel.Warning, "The identity provider answered {Status} to revoking a session's refresh token.")]
    private static partial void LogUnrevoked(ILogger logger, int status);
}
