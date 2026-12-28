using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.ServerSentEvents;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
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

    /// <summary>How long the session lasts at most: its refresh token's lifetime at the provider ends it sooner.</summary>
    public TimeSpan SessionLifetime { get; set; } = TimeSpan.FromDays(14);

    /// <summary>
    /// Over a session store of the web's own (a provider other than Levee.Identity), required: the app's word that its provider,
    /// asked to revoke a refresh token at its revocation endpoint, ends every refresh token rotated from it too (OAuth 2.0's
    /// refresh token family, RFC 9700 §4.14.2), or never rotates one. A rotation whose answer a replica received and lost
    /// before the store kept it (the replica stopped) is ended only so: another replica revokes the token it replaced. A web
    /// over Levee.Identity needs none; its store's own write ends a sign-in.
    /// </summary>
    public bool ProviderRevokesRotatedTokens { get; set; }
}

/// <summary>
/// A web's sign-in, composed: a session over the app's identity provider (OpenID Connect, the authorization code with PKCE,
/// the tokens kept in the web's session store, the browser holding a credential for them), the access token refreshed as the session goes on so it outlives the first, and revoked as it signs
/// out. The web keeps the session; the platform still decides who it is, from the token each call carries. The web's: the
/// Host's <c>LeveeSignIn</c>, which makes the caller from that token, is generated in <c>Levee.Generated</c>.
/// </summary>
[Brief("Signing people in, in production (a password, a passkey, an external login)",
    Shape = "builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration) (Identity:Authority, ClientId, ClientSecret), app.MapLeveeSignIn() with the web's own pages, AddLeveeWeb(o => { o.Pages.SignOut<YourSignOutPage>(); o.Pages.SignInFailed<YourSignInFailedPage>(); o.Pages.SessionUnavailable<YourSessionUnavailablePage>(); }), each page @inherits LeveePage<SignOutState> (its form <PostForm To=\"@State.SignOut\">) in the web's own layout, at /sign-in, /sign-out, /sign-in/continue and /guest unless o.Paths moves them; a session that ended sent to the web's own sign-in page where it names one (o.Paths.SignInAgain = \"/log-in\", its steps at it or beneath it; o.Paths.SignIn = null for a web that signs in only there); User.LeveeCaller(): Guest, Person or Staff; a visitor's guest made on its first write, await HttpContext.SignInAsGuestAsync(ct), from a form carrying <GuestKey />; a person signed in from the web's own pages, its client registered firstParty: true, await http.SendSignInCodeAsync(address, ct), then await http.SignInWithCodeAsync(code, ct: ct) (or VerifySignInCodeAsync for an AddressProof alone, then SignInWithProofAsync(proof, ct)), each a Result; an endpoint signing its caller out returns LeveeSignIn.SignOut(returnUrl); a test signs in with LeveeWebSession.CookieAsync.",
    Index = "`AddLeveeSignIn`, `MapLeveeSignIn` in a web",
    Doc = "docs/web.md#In production")]
public static partial class LeveeSignIn
{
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

    /// <summary>When the session ends, set as it signs in: a refresh renews the session, never this.</summary>
    private const string Ends = "levee.session_ends";

    /// <summary>
    /// Beside each instant's item in Unix seconds, as every version reads and writes it, the instant to the tick: an earlier
    /// version reads only the seconds, and on a refresh rewrites them and leaves this as it was.
    /// </summary>
    private const string Exact = ".exact";

    /// <summary>
    /// Set once a refresh gave the session its token, whose expiry then counts from when it was asked for; the one it signed in
    /// with counts from when it arrived, so it may end sooner than the session says.
    /// </summary>
    private const string Renewed = "levee.renewed";

    private static readonly object KeptThisRequest = new();

    /// <summary>Set on a request whose refresh the provider couldn't answer: its session holds while its access token does.</summary>
    private static readonly object HeldThisRequest = new();

    /// <summary>A request whose session couldn't be read or refreshed just now (the store, a move meanwhile): refused, its session kept.</summary>
    private static readonly object Unrefreshed = new();

    /// <summary>
    /// A request past its access token whose refresh the provider left unanswered (out of reach, asking to be asked again, as it
    /// does while a guest's move is under way), the store answering: refused, its session kept.
    /// </summary>
    private static readonly object Unanswered = new();

    /// <summary>
    /// A request whose refresh the provider answered with a token already expired: refused, its session kept with the refresh
    /// token the answer gave, which the next request refreshes with.
    /// </summary>
    private static readonly object AnsweredLate = new();

    /// <summary>
    /// The web's cookie (the default scheme) over OpenID Connect (the challenge), configured from <c>Identity:Authority</c>,
    /// <c>Identity:ClientId</c> and <c>Identity:ClientSecret</c>: the code flow with PKCE, <c>offline_access</c> for a refresh
    /// token, the tokens saved, the claims keeping their names; the provider over http in Development alone. The session is
    /// kept in the web's session store (<see cref="IWebSessionStore"/>: Levee.Identity's, unless the app registers its own),
    /// the browser holding a credential for it. Each request refreshes the access token past
    /// <see cref="LeveeSignInOptions.Recheck"/> or near its expiry, published to the store over the generation it refreshed;
    /// a refresh the provider refuses ends the session, and that request is answered as signed out rather than sent on as no one.
    /// </summary>
    public static AuthenticationBuilder AddLeveeSignIn(this AuthenticationBuilder authentication, IConfiguration configuration, Action<LeveeSignInOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(authentication);
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new LeveeSignInOptions();
        configure?.Invoke(options);
        authentication.Services.AddSingleton(options);
        // A browser is told apart by its antiforgery cookie: a sign-in begun with no session is bound to it, and a sign-out checks it.
        authentication.Services.AddAntiforgery();
        authentication.Services.TryAddSingleton(TimeProvider.System);
        authentication.Services.TryAddSingleton<SessionRefreshes>();
        authentication.Services.TryAddSingleton<IWebSessionStore, IdentitySessionStore>();
        authentication.Services.TryAddSingleton<WebSessions>();
        authentication.Services.AddHostedService<PendingRevocations>();
        RouteClashes.Register(authentication.Services);
        authentication.Services.TryAddSingleton<Mapped>();
        authentication.Services.AddHostedService<SignInMapped>();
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
            .Configure<IHostEnvironment>((o, environment) => o.Cookie.Name ??= LeveeCookies.Name(LeveeCookies.SignIn, environment));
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
            // How soon discovery is read again when the web finds an endpoint of the provider's missing (a Host rolled forward
            // since it was read) or a key unknown: soon enough that a roll is seen within a minute, never on every request.
            o.RefreshInterval = TimeSpan.FromSeconds(30);
            o.TokenValidationParameters.NameClaimType = LeveeClaims.Subject;
            o.Events.OnRedirectToIdentityProvider = async context =>
            {
                // Where the app began it, read before any same-site step, which carries it on.
                if (!context.Properties.Items.ContainsKey(StartedAt) && Started(context.Request, context.Properties) is { } started)
                {
                    context.Properties.Items[StartedAt] = started;
                    if (HttpMethods.IsGet(context.Request.Method))
                    {
                        context.Properties.Items[StartedByItsGet] = "1";
                    }
                }
                // Every challenge that can install a session takes its same-site step first, a guest's start included.
                if (await GuestMerge.BounceAsync(context))
                {
                    return;
                }
                if (context.Properties.Items.TryGetValue(GuestParameter, out var guest) && guest == "1")
                {
                    if (await GuestMerge.HeldAlreadyAsync(context))
                    {
                        return;
                    }
                    context.ProtocolMessage.SetParameter(GuestParameter, guest);
                }
                else
                {
                    if (await GuestMerge.HeldUnboundAsync(context))
                    {
                        return;
                    }
                    await GuestMerge.BindAsync(context);
                }
                if (context.Properties.Items.TryGetValue(HintItem, out var hint) && hint is not null)
                {
                    context.ProtocolMessage.LoginHint = hint;
                }
                await GuestMerge.NoteStartAsync(context);
            };
            o.Events.OnTicketReceived = async context =>
            {
                // Nothing is merged, ended or written for a browser whose session changed since the challenge began.
                if (!await GuestMerge.StillAsync(context) || !await GuestMerge.MergeAsync(context))
                {
                    return;
                }
                // The failure page's alone: not carried into the session.
                context.Properties!.Items.Remove(StartedAt);
                context.Properties.Items.Remove(StartedByItsGet);
                GuestMerge.Unbind(context.Properties);
                GuestMerge.Unstart(context.Properties);
                Begin(context.Properties!, Now(context.HttpContext), options);
                // Written here, conditional on the session the challenge began from, so a sign-in that finds it changed at the
                // last moment answers its page rather than a redirect claiming it signed in.
                await GuestMerge.SignInAsync(context);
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
    /// The web's sign-in, at the web's paths (<see cref="LeveeWebOptions.Paths"/>, each the app's to move), under its path base. <c>POST</c> at
    /// <see cref="LeveeWebPaths.SignOut"/>, its antiforgery token checked: the refresh token revoked at the provider (ending the
    /// session's every token there), the session ended, and the browser sent to end the provider's own session, then back to
    /// <c>returnUrl</c>; <c>GET</c> there, the app's sign-out page (<see cref="LeveeWebPages.SignOut{TPage}"/>). <c>GET</c> at
    /// <see cref="LeveeWebPaths.SignIn"/> signs in, and back, unless it's null (the app's own page alone, which it then requires);
    /// at <see cref="LeveeWebPaths.Guest"/> starts a guest by a link
    /// (<see cref="SignInAsGuest"/>); at <see cref="LeveeWebPaths.Continue"/> goes on with a sign-in's same-site step. A
    /// <c>returnUrl</c> that isn't a path of this web's is its root, never refused: it's the caller's input, and a link that
    /// carries a bad one still signs in. Refuses to start without each page it answers with, or with a path that isn't a literal
    /// one of the web's own, or that another answers.
    /// </summary>
    public static IEndpointRouteBuilder MapLeveeSignIn(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var services = endpoints.ServiceProvider;
        var paths = LeveeWebPaths.Of(services);
        if (paths.SignIn is null && paths.SignInAgain is null)
        {
            throw new InvalidOperationException(WebChecks.SignInNowhere.Format());
        }
        // The app's own page first: one meeting Levee's paths is the one to move.
        LeveeWebPaths.Require(services, nameof(MapLeveeSignIn), [
            .. paths.SignInAgain is null ? Array.Empty<string>() : [nameof(LeveeWebPaths.SignInAgain)],
            .. paths.SignIn is null ? Array.Empty<string>() : [nameof(LeveeWebPaths.SignIn)],
            nameof(LeveeWebPaths.SignOut), nameof(LeveeWebPaths.Continue), nameof(LeveeWebPaths.Guest)]);
        LeveeWebPages.Require(services, nameof(MapLeveeSignIn),
            (nameof(LeveeWebPages.SignOut), p => p.SignOutPage, nameof(SignOutState)),
            (nameof(LeveeWebPages.SignInFailed), p => p.SignInFailedPage, nameof(SignInFailedState)),
            (nameof(LeveeWebPages.SessionUnavailable), p => p.SessionUnavailablePage, nameof(SessionUnavailableState)));
        if (services.GetService<Mapped>() is { } mapped)
        {
            mapped.Done = true;
        }
        // A browser that's no one signs out too: one whose last sign-in's answer was lost is how it lets another person sign in.
        endpoints.MapPost(paths.SignOut, SignOutAsync).AllowAnonymous().WithMetadata(LeveeWebPaths.Route(nameof(LeveeWebPaths.SignOut)));
        endpoints.MapGet(paths.SignOut, (string? returnUrl, string? step, HttpContext http) => SignOutPageAsync(http, returnUrl, step)).AllowAnonymous()
            .WithMetadata(LeveeWebPaths.Route(nameof(LeveeWebPaths.SignOut)));
        if (paths.SignIn is { } signIn)
        {
            endpoints.MapGet(signIn, (string? returnUrl, string? loginHint, HttpContext http) => SignIn(returnUrl, loginHint, http)).AllowAnonymous()
                .WithMetadata(LeveeWebPaths.Route(nameof(LeveeWebPaths.SignIn)));
        }
        endpoints.MapGet(paths.Continue, (string? state, HttpContext http) => GuestMerge.Continue(state, http)).AllowAnonymous()
            .WithMetadata(LeveeWebPaths.Route(nameof(LeveeWebPaths.Continue)));
        endpoints.MapGet(paths.Guest, (string? returnUrl) => new GuestResult(returnUrl)).AllowAnonymous()
            .WithMetadata(LeveeWebPaths.Route(nameof(LeveeWebPaths.Guest)));
        LeveeWebPaths.CheckedOnceStarted(endpoints, nameof(MapLeveeSignIn), services.GetService<LeveeSignInOptions>() is not null, "builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration)",
            LeveeWebPaths.CallbacksAnswered);
        return endpoints;
    }

    /// <summary>
    /// Starts a guest's session for whoever has none, as an endpoint's result: the provider makes a guest (no page), held to a
    /// partition of its own, which signing in later promotes, and the browser comes back to <paramref name="returnUrl"/>. It's
    /// a challenge, which owns the response, so it's what the endpoint returns. A <paramref name="returnUrl"/> that isn't a
    /// path of this web's is its root. Someone already signed in stays who they are.
    /// </summary>
    public static IResult SignInAsGuest(string? returnUrl = null) => new GuestResult(returnUrl);

    private static IResult SignIn(string? returnUrl, string? loginHint, HttpContext http)
    {
        // A person goes straight back; a guest signs in from here, carrying what it made.
        if (http.User.SignedIn() && http.User.LeveeCaller() != Caller.Guest)
        {
            return Results.LocalRedirect(Local(returnUrl, http.Request));
        }
        var properties = new AuthenticationProperties { RedirectUri = Local(returnUrl, http.Request) };
        // Who's expected (an invitation's address): the provider prefills it and passes it on to an external login's provider, and judges nothing by it.
        if (loginHint is { Length: > 0 and <= HintLongest } hint && !hint.Any(char.IsControl))
        {
            properties.Items[HintItem] = hint;
        }
        return Results.Challenge(properties, [OpenIdConnectDefaults.AuthenticationScheme]);
    }

    private const int HintLongest = 320;

    // An item, not a parameter: the challenge's same-site step starts it again from its properties as they were kept.
    private const string HintItem = "levee.login_hint";

    /// <summary>A guest's session started, unless anyone is signed in to the web already.</summary>
    private sealed class GuestResult(string? returnUrl) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            var back = Local(returnUrl, httpContext.Request);
            if (httpContext.User.SignedIn())
            {
                return Results.LocalRedirect(back).ExecuteAsync(httpContext);
            }
            var properties = new AuthenticationProperties { RedirectUri = back };
            properties.Items[GuestParameter] = "1";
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
        return await EndSessionAsync(http, Local(returnUrl, http.Request), noOneAtProvider: true);
    }

    /// <summary>
    /// <c>GET</c> at <see cref="LeveeWebPaths.SignOut"/>: the app's page whose form posts the sign-out, for a link to reach (one
    /// with no form of its own to carry a token). The token is the browser's antiforgery cookie's: a request that arrives without
    /// it (a link from another site never carries the Strict cookie) takes one same-site step first, proven by a nonce in a
    /// Strict cookie of its own, so a browser that holds one never has it replaced, and one that holds none is given its first.
    /// </summary>
    private static async Task SignOutPageAsync(HttpContext http, string? returnUrl, string? step)
    {
        var request = http.Request;
        var back = Local(returnUrl, request);
        var held = http.RequestServices.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.Name is { } name && request.Cookies.ContainsKey(name);
        var stepCookie = LeveeCookies.Name(LeveeCookies.SignOutStep, http.RequestServices.GetRequiredService<IHostEnvironment>());
        var path = request.PathBase.HasValue ? request.PathBase.Value : "/";
        var signOut = LeveeWebPaths.Of(http.RequestServices).SignOut;
        if (!held)
        {
            var taken = step is not null && request.Cookies.TryGetValue(stepCookie, out var nonce) && nonce is not null
                && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(nonce), Encoding.UTF8.GetBytes(step));
            if (!taken)
            {
                var fresh = WebSessions.NewId();
                http.Response.Cookies.Append(stepCookie, fresh, new CookieOptions
                {
                    HttpOnly = true, Secure = request.IsHttps, SameSite = SameSiteMode.Strict, Path = path, MaxAge = TimeSpan.FromMinutes(1), IsEssential = true,
                });
                var again = $"{request.PathBase}{signOut}{QueryString.Create("returnUrl", back).Add("step", fresh)}";
                // One that didn't hold (carried here from elsewhere) is the app's page offering the step, never taken by itself: a
                // browser that keeps no cookie would refresh forever.
                if (step is not null)
                {
                    await LeveePages.RenderAsync(http, LeveeWebPages.Of(http.RequestServices).SignOutPage, new SignOutState(signOut: null, again),
                        StatusCodes.Status200OK, linksAlone: true);
                    return;
                }
                var encoded = WebUtility.HtmlEncode(again);
                http.Response.ContentType = "text/html; charset=utf-8";
                http.Response.Headers.CacheControl = "no-store";
                await http.Response.WriteAsync($"""
                    <!DOCTYPE html>
                    <html lang="en"><head><meta charset="utf-8" /><meta http-equiv="refresh" content="0;url={encoded}" /><title></title></head><body></body></html>
                    """, http.RequestAborted);
                return;
            }
            http.Response.Cookies.Delete(stepCookie, new CookieOptions { Path = path });
        }
        await LeveePages.RenderAsync(http, LeveeWebPages.Of(http.RequestServices).SignOutPage, new SignOutState(PostTarget.To(http, signOut, back), @continue: null),
            StatusCodes.Status200OK);
    }

    /// <summary>
    /// The session's end, whoever asks: ended in the session store, conditional on the session this request read, so a sign-out
    /// that arrives after the browser began another session (another tab's guest) ends nothing of it; then its refresh token
    /// revoked at the provider (ending the session's every token there), and the browser sent to end the provider's own session
    /// and back to <paramref name="back"/>. A guest has no session in the browser there, so it goes straight back. A guest's
    /// session ends at the provider first, in its turn, never while a merge that may yet give it back is unresolved; anyone else's only once it's ended here, since a session begun since may share the provider's sign-in. No
    /// one signed in goes to the provider's sign-out with <paramref name="noOneAtProvider"/>, as the sign-out's post always
    /// has, else straight back.
    /// </summary>
    private static async Task<IResult> EndSessionAsync(HttpContext http, string back, bool noOneAtProvider)
    {
        var sessions = WebSessions.Of(http);
        var session = await sessions.LoadAsync(http);
        if (session.Status == SessionStatus.Unavailable)
        {
            return new UnavailableResult();
        }
        var held = session.Ticket;
        var guest = held is { Principal: var principal } && GuestMerge.IsGuest(principal);
        // A person the web's first-party sign-in signed in has no session in the browser at the provider either: theirs ends
        // server-to-server, recorded as the sign-out they asked for.
        var madeHere = held?.Principal.FindFirst(LeveeClaims.FirstParty)?.Value is { Length: > 0 };
        // Over Levee.Identity's store the end's own write ends the sign-in there; over another store it's asked first.
        if ((guest || madeHere) && !sessions.EndsWithWrite && !await GuestMerge.EndAsync(http, held!, Log(http)))
        {
            return new UnavailableResult();
        }
        FirstPartyFlow.EndAll(http);
        AuthenticationTicket? cleared;
        try
        {
            cleared = await sessions.EndAsync(http, WebSessions.SignedOut, asked: true);
        }
        catch (Exception e)
        {
            // Its end may have landed with the token to revoke before its answer was lost: read back, under a bound of its own.
            await RevokeUnrevokedAsync(http, readBack: true);
            if (e is OperationCanceledException && http.RequestAborted.IsCancellationRequested)
            {
                throw;
            }
            return new UnavailableResult();
        }
        var ended = cleared is not null;
        // The ticket the end cleared, not the one this request first read: a refresh may have rotated its token since. Its
        // token was kept with the end, so it's asked here however the request goes, and again as the browser comes back; so is
        // one an end whose answer was lost kept, which this request reads as another's.
        await RevokeUnrevokedAsync(http);
        if (!ended && guest && held!.Properties.GetTokenValue("refresh_token") is { } refresh)
        {
            using var bounded = new CancellationTokenSource(RevokeFor);
            await Provider(http).RevokeAsync(refresh, bounded.Token);
        }
        // A guest holds no sign-in in the browser at the provider (none is written for one), so its sign-out never asks the
        // provider's own: a person signed in there since is left signed in, and asked nothing.
        var local = held is not null ? !ended || guest || madeHere : !noOneAtProvider;
        return local
            ? Results.LocalRedirect(back)
            : Results.SignOut(new AuthenticationProperties { RedirectUri = back }, [OpenIdConnectDefaults.AuthenticationScheme]);
    }

    /// <summary>How long a revocation waits for the provider: its own, never the request's, which may stop as the session ends.</summary>
    internal static readonly TimeSpan RevokeFor = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The refresh tokens a sign-out kept on the browser's credential, revoked each under a bound of its own, the latest first,
    /// each the provider acknowledged no longer kept; one it didn't is kept, asked again as the browser comes back. With
    /// <paramref name="readBack"/>, as the store holds them now rather than as the request read them.
    /// </summary>
    internal static async Task RevokeUnrevokedAsync(HttpContext http, bool readBack = false)
    {
        var sessions = WebSessions.Of(http);
        if (await sessions.LoadAsync(http) is not { Selected: { } credential } session)
        {
            return;
        }
        var unrevoked = session.State?.Unrevoked;
        if (readBack)
        {
            using var bounded = new CancellationTokenSource(RevokeFor);
            try
            {
                unrevoked = (await sessions.StateAsync(credential, bounded.Token))?.Unrevoked;
            }
            catch (Exception e) when (e is not OperationCanceledException || bounded.IsCancellationRequested)
            {
                LogUnreadBack(Log(http), e);
                return;
            }
        }
        if (unrevoked is { Count: > 0 })
        {
            await RevokeAsync(sessions, Provider(http), credential, unrevoked, Log(http));
        }
    }

    /// <summary>
    /// As <see cref="RevokeUnrevokedAsync"/>, for a request that isn't the sign-out: begun beside it, never waited on, one at a
    /// time per credential in this process, so a provider slow to answer holds up no page.
    /// </summary>
    internal static async Task RevokeUnrevokedBesideAsync(HttpContext http)
    {
        var sessions = WebSessions.Of(http);
        if (await sessions.LoadAsync(http) is { Selected: { } credential, State.Unrevoked: { Count: > 0 } unrevoked } && sessions.Revoking.TryAdd(credential.Key, 0))
        {
            var (provider, log) = (Provider(http), Log(http));
            _ = Task.Run(async () =>
            {
                try
                {
                    await RevokeAsync(sessions, provider, credential, unrevoked, log);
                }
                finally
                {
                    sessions.Revoking.TryRemove(credential.Key, out _);
                }
            });
        }
    }

    private static async Task RevokeAsync(WebSessions sessions, Provider provider, Credential credential, IReadOnlyList<string> unrevoked, ILogger log)
    {
        List<string> acknowledged = [];
        // The latest first, each bounded alone: one the provider is slow to answer never starves another.
        foreach (var refresh in unrevoked.Reverse())
        {
            using var bounded = new CancellationTokenSource(RevokeFor);
            if (await provider.RevokeAsync(refresh, bounded.Token))
            {
                acknowledged.Add(refresh);
            }
        }
        if (acknowledged.Count == 0)
        {
            return;
        }
        using var forgetting = new CancellationTokenSource(RevokeFor);
        try
        {
            await sessions.RevokedAsync(credential, acknowledged, forgetting.Token);
        }
        // Kept, then: revoked again as the browser comes back, which a provider answers alike.
        catch (Exception e) when (e is not OperationCanceledException || forgetting.IsCancellationRequested)
        {
            LogUnforgotten(log, e);
        }
    }

    /// <summary>Whether <c>MapLeveeSignIn</c> ran: a sign-in registered and never mapped has nothing at the paths it sends a browser to.</summary>
    internal sealed class Mapped
    {
        public bool Done { get; set; }
    }

    private sealed class SignInMapped(Mapped mapped) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => mapped.Done ? Task.CompletedTask
            : throw new InvalidOperationException(WebChecks.SignInUnmapped.Format(nameof(AddLeveeSignIn), nameof(MapLeveeSignIn)));

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>A request whose session can't be ended or refreshed just now: 503, htmx the problem, a page the web's own page.</summary>
    private sealed class UnavailableResult : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => httpContext.Request.IsHtmx()
            ? LeveeResults.Failure(SessionUnavailable).ExecuteAsync(httpContext)
            : UnavailablePageAsync(httpContext);
    }

    // Each request: the access token refreshed once it's past the recheck or near its expiry, and the refresh published to the
    // session store over the generation it refreshed; a refused refresh ends the session.
    private static async Task KeepAsync(CookieValidatePrincipalContext context)
    {
        var http = context.HttpContext;
        // Validated again on each authentication of the request, from the session as it was read: refreshed once, and the once applied after.
        if (http.Items.TryGetValue(KeptThisRequest, out var kept))
        {
            if (kept is AuthenticationTicket refreshedNow)
            {
                context.ReplacePrincipal(refreshedNow.Principal);
                Apply(context, refreshedNow.Properties);
            }
            else if (kept is false)
            {
                await EndAsync(context);
            }
            else if (kept == Unrefreshed || kept == Unanswered || kept == AnsweredLate)
            {
                context.RejectPrincipal();
            }
            return;
        }
        http.Items[KeptThisRequest] = true;
        var now = Now(http);
        var options = http.RequestServices.GetRequiredService<LeveeSignInOptions>();
        var properties = context.Properties;
        var (expires, refreshed, ends) = Times(properties);
        // A session that forwards no token would send its caller on as no one.
        if (now >= ends || properties.GetTokenValue("access_token") is not { Length: > 0 })
        {
            await EndAsync(context);
            return;
        }
        var sessions = WebSessions.Of(http);
        var session = await sessions.LoadAsync(http);
        if (session.State is { Refused: { } refusedAt } refusedState && refusedAt == refusedState.Generation)
        {
            // Refused by a refresh no request was left waiting for: its end is this request's, conditional on that generation.
            http.Items[EndOf] = refusedAt;
            await EndAsync(context);
            return;
        }
        if (expires - now > NearExpiry(expires - refreshed) && now - refreshed < options.Recheck)
        {
            return;
        }
        if (properties.GetTokenValue("refresh_token") is not { } refresh || session is not { Selected: { } credential, State: { } read })
        {
            await EndAsync(context);
            return;
        }
        var (epoch, generation) = (read.Epoch, read.Generation);
        var log = Log(http);
        try
        {
            var provider = Provider(http);
            var time = http.RequestServices.GetRequiredService<TimeProvider>();
            var (principal, held) = (context.Principal!.Clone(), properties.Clone());
            // One refresh per generation on this replica, whichever requests ask at once; at a provider that may not answer a
            // refresh token twice alike, one across replicas too: the generation claimed in the store before it's sent. The
            // claim, the call and the publication are the shared refresh's, so a request that stops waiting loses no answer.
            var shared = await http.RequestServices.GetRequiredService<SessionRefreshes>()
                .RefreshAsync(credential.Key + "\n" + generation.ToString(CultureInfo.InvariantCulture),
                    ct => RefreshAsync(sessions, provider, time, credential, generation, refresh, principal, held, ends, ct), http.RequestAborted);
            if (!shared.Claimed)
            {
                await AwaitClaimAsync(context, sessions, credential, read, expires);
                return;
            }
            var answered = Now(http);
            if (answered >= ends)
            {
                await EndAsync(context);
                return;
            }
            if (shared.Answer is null)
            {
                LeftUnanswered(context, expires, answered, shared.Unsettled);
                return;
            }
            if (shared.Renewed is not { } renewed)
            {
                // Another request or replica may have moved the session on with this refresh token: it's theirs to keep. Only a
                // refusal of the generation the store still holds ends it.
                if (await AdoptAsync(context, sessions, generation) is { } adoptedNow)
                {
                    LeaveAdopted(context, adoptedNow, answered);
                    return;
                }
                if (Refusal(shared.Answer.Value) == WebRefreshMoved)
                {
                    context.HttpContext.Items[KeptThisRequest] = Unrefreshed;
                    context.RejectPrincipal();
                    return;
                }
                // Refused for this generation: a refresh another request published since is never ended by it.
                http.Items[EndOf] = generation;
                await EndAsync(context);
                return;
            }
            if (shared.Published is not { Written: true, Record: { } record, State: { } state })
            {
                // Published by another request first (the same answer, from a provider that answers a refresh token again alike), or
                // the browser's session ended or moved meanwhile: this request goes on as what the store holds, or is refused.
                if (await AdoptAsync(context, sessions, generation) is { } adoptedNow)
                {
                    LeaveAdopted(context, adoptedNow, answered);
                    return;
                }
                http.Items[KeptThisRequest] = Unrefreshed;
                context.RejectPrincipal();
                return;
            }
            WebSessions.Remember(http, credential, record, state);
            Apply(context, renewed.Properties);
            var (renewedExpires, _, _) = Times(renewed.Properties);
            if (renewedExpires != DateTimeOffset.MinValue && renewedExpires <= answered)
            {
                // Shared, or answered again by the provider, it reached this request after its token expired: never forwarded so.
                // The refresh token it replaced is spent, and may be a guest's only credential: its replacement is kept for the
                // next request to refresh with, and this one refused as one the provider couldn't answer.
                http.Items[KeptThisRequest] = AnsweredLate;
                context.RejectPrincipal();
                return;
            }
            http.Items[KeptThisRequest] = new AuthenticationTicket(context.Principal!, context.Properties, CookieAuthenticationDefaults.AuthenticationScheme);
        }
        catch (Exception e) when (e is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            // The session store couldn't be asked: the session is kept as it is, and this request refused.
            LogStoreUnavailable(log, e);
            http.Items[KeptThisRequest] = Unrefreshed;
            context.RejectPrincipal();
        }
    }

    /// <summary>
    /// A generation's refresh, whole, as the requests sharing it wait for it: claimed where the provider may not answer a refresh
    /// token twice alike, asked, and its answer published over the generation it refreshed. It holds only the web's own
    /// services, never a request's, and runs to its end whichever of its requests stops waiting.
    /// </summary>
    private static async Task<SessionRefreshes.Refresh> RefreshAsync(WebSessions sessions, Provider provider, TimeProvider time, Credential credential,
        long generation, string refresh, ClaimsPrincipal principal, AuthenticationProperties properties, DateTimeOffset ends, CancellationToken ct)
    {
        // Its token's lifetime counts from when it was asked for: the provider set it before answering, however late that arrived.
        var at = time.GetUtcNow();
        // Held to the generation it refreshes, never the epoch: a merge's mark moves only that, and a rotated token lost to it would
        // leave the guest's session holding a spent one. The provider is asked within ClaimFor of the start, however long the
        // claim took to write; the claim itself covers the whole refresh, its publication included, so no other replica takes it
        // as abandoned while an answer is being kept.
        var cutoff = at + WebSessions.ClaimFor - PublishFor;
        Provider.Refreshed asked;
        var unreleased = false;
        if (sessions.Idempotent)
        {
            asked = await AskAsync();
        }
        else
        {
            var me = WebSessions.NewId();
            if (!(await sessions.UpdateAsync(credential, null, s => s.Generation != generation || s.Ticket is null || s.MovedTo is not null
                    || s.Uncertain || s.Refreshing is not null || s.Refused is not null ? null
                    : s with { Refreshing = new(me, at + SessionRefreshes.Lifetime) }, ct)).Written)
            {
                return new(Claimed: false, null, null, null);
            }
            asked = await AskAsync();
            if (asked.Answer is null)
            {
                // One it may have redeemed is never presented again; one it certainly didn't is free to ask again.
                var released = await sessions.UpdateAsync(credential, null, s => s.Generation != generation || s.Refreshing?.By != me ? null
                    : asked.Uncertain ? WebSessions.Abandoned(s) : s with { Refreshing = null }, ct);
                unreleased = !released.Written;
            }
        }
        if (asked.Answer is not { } answer)
        {
            return new(Claimed: true, null, null, null) { Unsettled = unreleased || asked.Unasked };
        }
        var next = Refusal(answer) is null ? SessionRefreshes.Next(refresh, answer) : refresh;
        if (Refusal(answer) is { } refused)
        {
            if (refused != WebRefreshMoved)
            {
                // Refused for the generation the store still holds: kept, so the next request on it is answered as refused
                // whichever of its requests still waits.
                await sessions.UpdateAsync(credential, null, s => s.Generation != generation || s.Ticket is null || s.MovedTo is not null ? null
                    : s with { Refused = generation, Refreshing = null }, ct);
            }
            return new(Claimed: true, answer, null, null);
        }
        var tokens = properties.GetTokens().ToDictionary(t => t.Name, t => t.Value, StringComparer.Ordinal);
        tokens["access_token"] = answer.GetProperty("access_token").GetString()!;
        tokens["refresh_token"] = next;
        if (answer.TryGetProperty("id_token", out var id) && id.GetString() is { } idToken)
        {
            tokens["id_token"] = idToken;
        }
        // The new token's expiry is what its answer says, or none: never the token it replaces.
        tokens.Remove("expires_at");
        if (answer.TryGetProperty("expires_in", out var lifetime) && lifetime.TryGetInt32(out var seconds))
        {
            tokens["expires_at"] = at.AddSeconds(seconds).ToString("o", CultureInfo.InvariantCulture);
        }
        properties.StoreTokens(tokens.Select(t => new AuthenticationToken { Name = t.Key, Value = t.Value }));
        Stamp(properties, Refreshed, at);
        properties.Items[Renewed] = "1";
        // Renewed from now to the session's end, not for its whole lifetime again.
        (properties.IssuedUtc, properties.ExpiresUtc) = (at, ends);
        var renewed = new AuthenticationTicket(principal, properties, CookieAuthenticationDefaults.AuthenticationScheme);
        var successor = new Successor(credential, generation, refresh, next, TicketSerializer.Default.Serialize(renewed));
        WebSessions.Updated published;
        try
        {
            published = await PublishAsync(sessions, provider, successor, ct);
        }
        catch (Exception)
        {
            // The successor may be the only copy of a live token: kept on this replica, and asked again by its revoker until the
            // store answers, whatever becomes of this request; tried once more now, as long again as the provider was given.
            sessions.Unpublished[successor.Key] = successor;
            using var again = new CancellationTokenSource(WebSessions.ClaimFor, time);
            published = await PublishAsync(sessions, provider, successor, again.Token);
            sessions.Unpublished.TryRemove(KeyValuePair.Create(successor.Key, successor));
        }
        return new(Claimed: true, answer, renewed, published);

        async Task<Provider.Refreshed> AskAsync()
        {
            // No time left within the claim: not asked, so certainly not redeemed.
            if (cutoff - time.GetUtcNow() is not { Ticks: > 0 } left)
            {
                return new(null, Uncertain: false, Unasked: true);
            }
            using var budget = new CancellationTokenSource(left, time);
            using var asking = CancellationTokenSource.CreateLinkedTokenSource(ct, budget.Token);
            return await provider.RefreshAsync(refresh, sessions.Idempotent ? credential.Key : null, asking.Token);
        }
    }

    /// <summary>
    /// A refresh's successor published over the generation it refreshed. Where the browser signed out of that generation first,
    /// or another replica took its claim as abandoned (the token it refreshed queued already), it's queued to revoke instead, then
    /// asked of the provider once. A session that moved on (a sign-in replaced it) owes no revocation of its own for it, as it owes
    /// none for its own token: the provider sign-in they came from may be the later session's too. Throws until the store has answered one of those: a record
    /// it holds and can't open (its key ring not yet refreshed) answers nothing.
    /// </summary>
    internal static async Task<WebSessions.Updated> PublishAsync(WebSessions sessions, Provider provider, Successor successor, CancellationToken ct)
    {
        var (credential, generation, next) = (successor.Credential, successor.Generation, successor.Next);
        // Never over a generation another replica took as abandoned: that one has queued the token it refreshed, which ends this.
        var published = Opened(await sessions.UpdateAsync(credential, null, s => s.Generation != generation || s.Ticket is null || s.MovedTo is not null
            || s.Uncertain ? null
            : s with { Ticket = successor.Ticket, Generation = generation + 1, Refreshing = null, Uncertain = false }, ct));
        if (published.Written || published.State is not { } read || !Owed(read) || next == successor.Refresh)
        {
            return published;
        }
        Opened(await sessions.UpdateAsync(credential, null, s => !Owed(s) || s.Unrevoked?.Contains(next) == true ? null
            : s with { Unrevoked = WebSessions.Union(s.Unrevoked, [next]) }, ct));
        // Queued, so a provider that doesn't answer now, or a store that doesn't take its acknowledgment, leaves it to the worker
        // on any replica, with or without the browser.
        try
        {
            using var bounded = new CancellationTokenSource(RevokeFor);
            if (await provider.RevokeAsync(next, bounded.Token))
            {
                await sessions.RevokedAsync(credential, [next], bounded.Token);
            }
        }
        catch (Exception)
        {
            // Queued already: the worker asks again.
        }
        return published;

        // Signed out of the generation it refreshed, or that generation taken as abandoned: revoked, never kept.
        bool Owed(SessionState s) => s.SignedOutGeneration == generation || s.Uncertain && s.Generation == generation;

        static WebSessions.Updated Opened(WebSessions.Updated updated) => updated is { Record: not null, State: null }
            ? throw new InvalidOperationException("The web's session record couldn't be opened: its successor is kept until it can.")
            : updated;
    }

    /// <summary>What of <see cref="WebSessions.ClaimFor"/> isn't the provider's: it's asked for no longer than the rest.</summary>
    private static readonly TimeSpan PublishFor = TimeSpan.FromSeconds(2);

    /// <summary>Why a refresh's answer renews nothing (the provider's error, or no access token in it); null for one that renews.</summary>
    private static string? Refusal(JsonElement answer) =>
        answer.ValueKind != JsonValueKind.Object ? "unreadable"
        : answer.TryGetProperty("error", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString() ?? "unreadable"
        : answer.TryGetProperty("access_token", out var access) && access.ValueKind == JsonValueKind.String && access.GetString() is { Length: > 0 } ? null
        : "unreadable";

    /// <summary>The error Levee.Identity answers a refresh token its session has refreshed past: read the session again.</summary>
    private const string WebRefreshMoved = "levee_session_moved";

    /// <summary>
    /// Another replica holds this generation's refresh, at a provider that may not answer one refresh token twice alike: this
    /// request holds while its token does, else waits for that refresh to be published. One whose holder never published it
    /// (its answer may have been lost after the provider redeemed the token) is never sent again: the session holds while its
    /// access token does, then ends.
    /// </summary>
    private static async Task AwaitClaimAsync(CookieValidatePrincipalContext context, WebSessions sessions, Credential credential, SessionState read, DateTimeOffset expires)
    {
        var http = context.HttpContext;
        var time = http.RequestServices.GetRequiredService<TimeProvider>();
        var generation = read.Generation;
        var deadline = time.GetUtcNow() + WebSessions.ClaimFor;
        while (true)
        {
            if (await AdoptAsync(context, sessions, generation) is { } adopted)
            {
                LeaveAdopted(context, adopted, time.GetUtcNow());
                return;
            }
            var current = await sessions.ReadFreshAsync(http, credential);
            var now = time.GetUtcNow();
            if (current is null || current.Ticket is null || current.MovedTo is not null)
            {
                http.Items[KeptThisRequest] = Unrefreshed;
                context.RejectPrincipal();
                return;
            }
            if (current.Refused == current.Generation)
            {
                http.Items[EndOf] = current.Generation;
                await EndAsync(context);
                return;
            }
            if (current.Generation > generation && !current.Uncertain)
            {
                // Published since the last look: this read's own.
                LeaveAdopted(context, TicketSerializer.Default.Deserialize(current.Ticket)!, now);
                return;
            }
            if (current.Refreshing is { } abandoned && abandoned.Until <= now && current.Generation == generation)
            {
                // Lost to a write since (its holder publishing at the last moment): read again before deciding anything.
                if (await sessions.UpdateAsync(http, credential, s => s.Generation != generation || s.Refreshing?.By != abandoned.By ? null
                    : WebSessions.Abandoned(s)) is null)
                {
                    continue;
                }
                current = current with { Uncertain = true };
            }
            // Held to the generation this read found, and to its own access token, not the one this request came with.
            var (held, _, _) = Times(TicketSerializer.Default.Deserialize(current.Ticket)!.Properties);
            if (current.Uncertain && held <= now)
            {
                http.Items[EndOf] = current.Generation;
                await EndAsync(context);
                return;
            }
            if (current.Uncertain)
            {
                if (current.Generation != generation)
                {
                    LeaveAdopted(context, TicketSerializer.Default.Deserialize(current.Ticket)!, now);
                }
                else
                {
                    http.Items[HeldThisRequest] = true;
                }
                return;
            }
            if (expires > now)
            {
                http.Items[HeldThisRequest] = true;
                return;
            }
            if (now >= deadline || current.Refreshing is null)
            {
                http.Items[KeptThisRequest] = Unrefreshed;
                context.RejectPrincipal();
                return;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(100), time, http.RequestAborted);
        }
    }

    /// <summary>The session as the store holds it now, where it's this one refreshed past <paramref name="generation"/>: what this request goes on as.</summary>
    private static async Task<AuthenticationTicket?> AdoptAsync(CookieValidatePrincipalContext context, WebSessions sessions, long generation)
    {
        var http = context.HttpContext;
        var session = await sessions.LoadAsync(http);
        if (session.Selected is not { } credential || await sessions.ReadFreshAsync(http, credential) is not { } current
            || current.Generation <= generation || current.Ticket is null || current.MovedTo is not null
            || current.Refused == current.Generation)
        {
            return null;
        }
        return TicketSerializer.Default.Deserialize(current.Ticket);
    }

    /// <summary>
    /// This request goes on as <paramref name="adopted"/>, unless the session's own end has passed (ended), or its token expired
    /// by the time it was answered (refused, the session kept).
    /// </summary>
    private static void LeaveAdopted(CookieValidatePrincipalContext context, AuthenticationTicket adopted, DateTimeOffset answered)
    {
        // As of now, past whatever reads it took to adopt it, and never earlier than when it was answered.
        var now = Now(context.HttpContext);
        answered = now > answered ? now : answered;
        var (expires, _, ends) = Times(adopted.Properties);
        if (answered >= ends)
        {
            context.HttpContext.Items[KeptThisRequest] = false;
            context.RejectPrincipal();
            return;
        }
        if (expires != DateTimeOffset.MinValue && expires <= answered)
        {
            context.HttpContext.Items[KeptThisRequest] = Unrefreshed;
            context.RejectPrincipal();
            return;
        }
        context.ReplacePrincipal(adopted.Principal);
        Apply(context, adopted.Properties);
        context.HttpContext.Items[KeptThisRequest] = adopted;
    }

    // The provider couldn't be asked: the session holds while its access token does. Past it, the refresh token still holds, and
    // may be a guest's only credential: the request is refused and the session kept for the next to ask again.
    private static void LeftUnanswered(CookieValidatePrincipalContext context, DateTimeOffset expires, DateTimeOffset answered, bool unsettled)
    {
        if (expires <= answered)
        {
            context.HttpContext.Items[KeptThisRequest] = unsettled ? Unrefreshed : Unanswered;
            context.RejectPrincipal();
            return;
        }
        context.HttpContext.Items[HeldThisRequest] = true;
    }

    /// <summary>The refreshed properties whole: what the refresh dropped (an expiry no one said this time) goes too.</summary>
    private static void Apply(CookieValidatePrincipalContext context, AuthenticationProperties refreshed)
    {
        foreach (var key in context.Properties.Items.Keys.Except(refreshed.Items.Keys).ToList())
        {
            context.Properties.Items.Remove(key);
        }
        foreach (var (key, value) in refreshed.Items)
        {
            context.Properties.Items[key] = value;
        }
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

    /// <summary>
    /// Whether this request's token, refused as no one's, may be so only for its time, which a later request's refresh mends:
    /// any but one a refresh gave the session, on whichever request, still short of its expiry (<see cref="Renewed"/>).
    /// </summary>
    internal static async Task<bool> MayBeStaleAsync(HttpContext http) =>
        http.RequestServices.GetService<LeveeSignInOptions>() is not null
        && await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme) is { Succeeded: true, Properties: { } properties }
        && (http.Items.ContainsKey(HeldThisRequest) || !properties.Items.ContainsKey(Renewed)
            || Times(properties).Expires is var expires && expires != DateTimeOffset.MinValue && expires <= Now(http));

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

    /// <summary>The app's page a sign-in that didn't finish answers with, 400 when it was <paramref name="refused"/>, else 502, linking to start it again.</summary>
    internal static Task SignInFailedAsync(HttpContext http, AuthenticationProperties? properties, string? returnUri, bool refused, bool movedToAnother = false)
    {
        var paths = LeveeWebPaths.Of(http.RequestServices);
        // Started again as it was: an app's own start from where it began, so the person passes through what it asked and
        // carried on the way (a consent, a draft) again; a guest's start as a guest's; anyone else's as a sign-in.
        var back = QueryString.Create("returnUrl", Local(returnUri, http.Request));
        var again = properties?.Items.TryGetValue(StartedAt, out var started) == true && Beneath(started, http.Request) is { } at
            ? at
            : (properties?.Items.ContainsKey(GuestParameter) == true ? http.Request.PathBase + paths.Guest : SignInAt(http.Request)) + back;
        // The browser's work went to whoever signed in on it before, whose answer never arrived: until they sign in again or the
        // browser signs out, every other sign-in here is refused, so the page offers both.
        var state = movedToAnother
            ? new SignInFailedState(refused, tryAgain: null, $"{SignInAt(http.Request)}{back}", $"{http.Request.PathBase}{paths.SignOut}{back}", Trace(http))
            : new SignInFailedState(refused, again, finishSignIn: null, signOut: null, Trace(http));
        return LeveePages.RenderAsync(http, LeveeWebPages.Of(http.RequestServices).SignInFailedPage, state,
            refused ? StatusCodes.Status400BadRequest : StatusCodes.Status502BadGateway, linksAlone: true);
    }

    /// <summary>
    /// A page's request whose session couldn't be refreshed just now, answered 503 with the app's page for it: its status
    /// pages, run again for it, would meet the same session. Where a sign-in carrying the guest is still to be answered, it
    /// offers to finish it from the web's sign-in, back to this page (a form's, for a post); otherwise to try the page again.
    /// </summary>
    internal static async Task UnavailablePageAsync(HttpContext http)
    {
        var paths = LeveeWebPaths.Of(http.RequestServices);
        var request = http.Request;
        var back = HttpMethods.IsGet(request.Method) ? Back(request) : Local(Referer(request), request);
        var returning = QueryString.Create("returnUrl", back);
        var state = await GuestMerge.OutstandingAsync(http)
            ? new SessionUnavailableState(tryAgain: null, $"{SignInAt(request)}{returning}", $"{request.PathBase}{paths.SignOut}{returning}", Trace(http))
            : new SessionUnavailableState(HttpMethods.IsGet(request.Method) ? back : null, finishSignIn: null, signOut: null, Trace(http));
        await LeveePages.RenderAsync(http, LeveeWebPages.Of(http.RequestServices).SessionUnavailablePage, state, StatusCodes.Status503ServiceUnavailable,
            linksAlone: true);
    }

    // OpenID Connect's handler fails a state or correlation that doesn't hold with an AuthenticationFailureException, and keeps
    // the provider's own error in the exception's Data.
    private static bool Refused(Exception? failure) =>
        failure is AuthenticationFailureException || failure?.Data["error"] is string error && error is not ("server_error" or "temporarily_unavailable");

    [LoggerMessage(LogLevel.Warning, "The web's session store couldn't be read back after a sign-out's end whose answer was lost: a refresh token it kept is revoked as the browser comes back.")]
    private static partial void LogUnreadBack(ILogger logger, Exception exception);

    [LoggerMessage(LogLevel.Warning, "The web's session store couldn't be asked to forget a sign-out's refresh token the provider revoked: it's revoked again as the browser comes back.")]
    private static partial void LogUnforgotten(ILogger logger, Exception exception);

    [LoggerMessage(LogLevel.Warning, "The web's session store couldn't be asked as a session was refreshed: the request is refused, its session kept.")]
    private static partial void LogStoreUnavailable(ILogger logger, Exception exception);

    [LoggerMessage(LogLevel.Warning, "A sign-in at the identity provider didn't finish ({TraceId}).")]
    private static partial void LogSignInFailed(ILogger logger, Exception? exception, string traceId);

    // SessionGuard ends the session as it answers the request.
    private static Task EndAsync(CookieValidatePrincipalContext context)
    {
        context.HttpContext.Items[KeptThisRequest] = false;
        context.RejectPrincipal();
        return Task.CompletedTask;
    }

    /// <summary>The generation a refresh this request made or waited on ended the session at: its end is conditional on it.</summary>
    internal static readonly object EndOf = new();

    /// <summary>
    /// What this request's validation decided, set aside so a session validated after another (a guest given back) is judged on
    /// its own: validation answers once a request (<see cref="KeepAsync"/>), and that answer was the other session's.
    /// </summary>
    internal static IReadOnlyDictionary<object, object?> SetAside(HttpContext http)
    {
        var aside = Validation.Where(http.Items.ContainsKey).ToDictionary(marker => marker, marker => http.Items[marker]);
        foreach (var marker in Validation)
        {
            http.Items.Remove(marker);
        }
        return aside;
    }

    /// <summary>What <see cref="SetAside"/> took, put back: the session validated meanwhile isn't the request's after all.</summary>
    internal static void Restore(HttpContext http, IReadOnlyDictionary<object, object?> aside)
    {
        foreach (var marker in Validation)
        {
            http.Items.Remove(marker);
        }
        foreach (var (marker, value) in aside)
        {
            http.Items[marker] = value;
        }
    }

    // Every marker a session's validation leaves on its request, which the next validation in it reads.
    private static readonly object[] Validation = [KeptThisRequest, EndOf, HeldThisRequest];

    /// <summary>This request's session couldn't be read: refused, its credential kept.</summary>
    internal static void Unavailable(HttpContext http) => http.Items[KeptThisRequest] = Unrefreshed;

    /// <summary>This request's credential names a session that's gone: answered as ended.</summary>
    internal static void Ended(HttpContext http) => http.Items[KeptThisRequest] = false;

    /// <summary>Whether this request's session ended as it was authenticated (its refresh refused, its lifetime over).</summary>
    internal static bool EndedThisRequest(HttpContext http) => http.Items.TryGetValue(KeptThisRequest, out var kept) && kept is false;

    /// <summary>Whether this request's session couldn't be read or refreshed just now: it's refused, and its session kept.</summary>
    internal static bool UnrefreshedThisRequest(HttpContext http) =>
        http.Items.TryGetValue(KeptThisRequest, out var kept) && (kept == Unrefreshed || kept == Unanswered || kept == AnsweredLate);

    /// <summary>Whether this request was past its access token with its refresh left unanswered by the provider, the store answering.</summary>
    internal static bool UnansweredThisRequest(HttpContext http) => http.Items.TryGetValue(KeptThisRequest, out var kept) && kept == Unanswered;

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
        var paths = LeveeWebPaths.Of(request.HttpContext.RequestServices);
        if (paths.SignIn is { } signIn && request.Path.Equals(signIn, StringComparison.OrdinalIgnoreCase) || request.Path.Equals(paths.Guest, StringComparison.OrdinalIgnoreCase)
            || request.Path.Equals(paths.Continue, StringComparison.OrdinalIgnoreCase) || properties.Items.ContainsKey(GuestParameter)
            || properties.Items.ContainsKey(SignInAfterSessionEnded))
        {
            return null;
        }
        var started = HttpMethods.IsGet(request.Method) ? Back(request) : Beneath(Referer(request), request);
        // Kept in the provider's state, which travels in the redirect's URL.
        return started is { Length: <= 2048 } ? started : null;
    }

    /// <summary>The page of this origin whose form sent <paramref name="request"/>, its <c>Referer</c>'s path and query; null for another origin's.</summary>
    private static string? Referer(HttpRequest request) =>
        Uri.TryCreate(request.Headers.Referer.ToString(), UriKind.Absolute, out var referer) && SameOrigin(referer, request) ? referer.PathAndQuery : null;

    /// <summary>Where a request whose session ended goes back to once it's signed in again: itself, when that's a path of this web's.</summary>
    internal static bool SameOrigin(Uri page, HttpRequest request) =>
        string.Equals(page.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase)
        // HTTP/1.0 may send no Host: no origin to be the same as.
        && Uri.TryCreate($"{request.Scheme}://{request.Host.Value}", UriKind.Absolute, out var origin)
        && string.Equals(page.IdnHost, origin.IdnHost, StringComparison.OrdinalIgnoreCase)
        && page.Port == (request.Host.Port ?? (request.IsHttps ? 443 : 80));

    internal static string Back(HttpRequest request) => Local(request.PathBase + request.Path + request.QueryString, request);

    /// <summary>Where this web signs a browser in (<see cref="LeveeWebPaths.SignIn"/>), its provider's or Development's; null for a web that names none.</summary>
    internal static string? SignInPathOf(IServiceProvider services) => services.GetService<IOptions<LeveeWebOptions>>()?.Value.Paths.SignIn;

    /// <summary>
    /// The address under the request's path base where Levee sends a browser to sign in: the web's sign-in, or the app's own page
    /// where the web maps none (<see cref="LeveeWebPaths.SignIn"/> null), whose first-party sign-in carries a guest as the
    /// provider's would.
    /// </summary>
    internal static string SignInAt(HttpRequest request)
    {
        var paths = LeveeWebPaths.Of(request.HttpContext.RequestServices);
        return paths.SignIn is { } signIn ? $"{request.PathBase}{signIn}"
            : paths.SignInAgain is { } again ? SignInAgainAt(request, again)
            : $"{request.PathBase}/";
    }

    /// <summary>The address of the app's own sign-in page under the request's path base, escaped as a header carries it.</summary>
    internal static string SignInAgainAt(HttpRequest request, string again) => request.PathBase.Add(new PathString(again)).ToUriComponent();

    /// <summary>The app's own sign-in page (<see cref="LeveeWebPaths.SignInAgain"/>), where the web signs in through a provider; null otherwise.</summary>
    internal static string? SignInAgainOf(IServiceProvider services) =>
        services.GetService<LeveeSignInOptions>() is null ? null : services.GetService<IOptions<LeveeWebOptions>>()?.Value.Paths.SignInAgain;

    private static DateTimeOffset Now(HttpContext http) => http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();

    internal static Provider Provider(HttpContext http) => new(
        http.RequestServices.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme),
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(LeveeSignIn)),
        http.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment());

    internal static bool IsLocal(string url) => ReturnAddress.IsLocal(url);

    internal static string Local(string? returnUrl, HttpRequest request) => MountedAddress.Local(returnUrl, request);

    internal static string? Beneath(string? url, HttpRequest request) => MountedAddress.Beneath(url, request);
}

/// <summary>
/// A request whose session ended as it was authenticated is answered as signed out before any endpoint runs, so nothing it
/// would have sent goes to the platform as no one, and the browser is sent to sign in again and back to its page, as a
/// page's own request is: a page by the challenge, htmx by <c>HX-Redirect</c> to the web's sign-in (<see cref="LeveeWebPaths.SignIn"/>), a live
/// page's stream by <c>levee:sign-in</c>; anything else is 401. Where the app names its own sign-in page
/// (<see cref="LeveeWebPaths.SignInAgain"/>), each goes there instead, a page by a redirect, and the page itself, and the web's
/// sign-in, guest start and same-site step a link reaches, run as no one. Runs in <c>UseAuthentication</c>, as OpenID
/// Connect's callbacks do.
/// </summary>
internal sealed class SessionGuard(IOptionsMonitor<OpenIdConnectOptions> provider) : IAuthenticationRequestHandler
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
        if (!WebSessions.Of(_http).Presents(request))
        {
            return false;
        }
        var oidc = provider.Get(OpenIdConnectDefaults.AuthenticationScheme);
        var paths = LeveeWebPaths.Of(_http.RequestServices);
        // Only the methods Levee maps at the sign-out path: an app's own endpoint on another method there is guarded as any.
        if (request.Path == oidc.CallbackPath || request.Path == oidc.SignedOutCallbackPath || request.Path == oidc.RemoteSignOutPath
            || request.Path == paths.SignOut && (HttpMethods.IsGet(request.Method) || HttpMethods.IsPost(request.Method)))
        {
            return false;
        }
        await LeveeSignIn.RevokeUnrevokedBesideAsync(_http);
        var session = await _http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        if (LeveeSignIn.UnrefreshedThisRequest(_http))
        {
            // The cookie is still the session's, which a later request refreshes: nothing signs it out, and only the pages a
            // browser signs in from run as no one. The web's sign-in goes on, so a sign-in carrying a guest's merge still to be answered finishes from it; a
            // guest's with no merge to finish waits, since a sign-in begun now couldn't carry it and would come back to it refused.
            // A refresh answered late leaves the session whole for the next request, which binds its guest to the sign-in as ever.
            if (HttpMethods.IsGet(request.Method) && Is(request.Path, paths.SignIn) && !LeveeSignIn.AnsweredLateThisRequest(_http)
                && !(GuestMerge.IsGuest((await WebSessions.Of(_http).LoadAsync(_http)).Ticket?.Principal) && await WebSessions.Of(_http).ReferenceAsync(_http) is null))
            {
                return false;
            }
            // The app's own sign-in page renders meanwhile: it's where a browser goes to sign in, and it links to the web's sign-in.
            if (HttpMethods.IsGet(request.Method) && paths.SignInAgain is { } page && request.Path == page)
            {
                return false;
            }
            // A web with no sign-in of its provider's finishes a guest's move on its own page, so the page's steps run while one is
            // still to be answered: the guest's refresh waits on the move, which only a sign-in carrying it finishes. A store that
            // can't be asked is no such wait: the steps' own sign-in needs it.
            if (paths.SignIn is null && AtSignInAgain(request, paths) && LeveeSignIn.UnansweredThisRequest(_http) && await GuestMerge.OutstandingAsync(_http))
            {
                return false;
            }
            await UnavailableAsync(_http);
            return true;
        }
        // A credential whose session is gone (swept past its end, its key ring gone) is a session ended too, never no one.
        if (session.Failure is null && !LeveeSignIn.EndedThisRequest(_http))
        {
            return false;
        }
        await _http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme, new AuthenticationProperties { Items = { [SessionCookies.EndedHereItem] = "1" } });
        if (LeveeSignIn.UnrefreshedThisRequest(_http))
        {
            // Its end couldn't be put in the store: a sign-in started now would have nothing its callback could match.
            await UnavailableAsync(_http);
            return true;
        }
        if (await WebSessions.Of(_http).LoadAsync(_http) is { State.Ended: WebSessions.SignedOut })
        {
            // The browser signed out meanwhile: no one, as it asked, and no sign-in started on its behalf.
            return false;
        }
        var again = paths.SignInAgain;
        // The app's own page, and Levee's starts it links to, answer as no one while the ended cookie is still sent: a browser
        // there is signing in again. Its handlers run as they would for anyone (a guest's start, a sign-in back to its returnUrl).
        var leveesStart = HttpMethods.IsGet(request.Method) && !request.IsHtmx() && !IsStream(request)
            && (Is(request.Path, paths.SignIn) || request.Path == paths.Guest || request.Path == paths.Continue);
        if (again is not null && leveesStart || AtSignInAgain(request, paths))
        {
            return false;
        }
        var signIn = again is null ? $"{request.PathBase}{paths.SignIn}" : LeveeSignIn.SignInAgainAt(request, again);
        // A live page's recheck, on whichever replica it lands: the browser leaves the page to sign in, rather than its stream
        // opening again as no one.
        if (request.Path == paths.LiveRecheck)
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
        if (HttpMethods.IsGet(request.Method) && again is not null)
        {
            _http.Response.Redirect(signIn + QueryString.Create("returnUrl", LeveeSignIn.Back(request)));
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


    /// <summary>
    /// The session couldn't be kept just now, answered as its request is: htmx's failure, a stream's bare 503, else the
    /// session-unavailable page.
    /// </summary>
    internal static async Task UnavailableAsync(HttpContext http)
    {
        var request = http.Request;
        if (request.IsHtmx())
        {
            await LeveeResults.Failure(LeveeSignIn.SessionUnavailable).ExecuteAsync(http);
        }
        else if (request.Path == LeveeWebPaths.Of(http.RequestServices).LiveRecheck || IsStream(request))
        {
            http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            http.Response.ContentLength = 0;
        }
        else
        {
            await LeveeSignIn.UnavailablePageAsync(http);
        }
    }

    /// <summary>
    /// The app's own sign-in page (<see cref="LeveeWebPaths.SignInAgain"/>) or a path beneath it, by segment as routing reads it,
    /// any method: its steps are the app's to lay out. One Levee answers beneath it keeps its own answer: the endpoint routing
    /// chose for the request is one Levee maps, or it's one of OpenID Connect's callbacks.
    /// </summary>
    internal static bool AtSignInAgain(HttpRequest request, LeveeWebPaths paths) =>
        Beneath(request.Path, paths) is { } page && (page == request.Path
            || request.HttpContext.GetEndpoint()?.Metadata.GetMetadata<LeveeRoute>() is null && !Callback(request.Path, request.HttpContext.RequestServices));

    /// <summary>The app's own sign-in page where <paramref name="route"/> is it or a path beneath it, by segment; null elsewhere.</summary>
    private static PathString? Beneath(PathString route, LeveeWebPaths paths) =>
        paths.SignInAgain is { } again && route.StartsWithSegments(again, StringComparison.OrdinalIgnoreCase) ? new PathString(again) : default(PathString?);

    /// <summary>One of OpenID Connect's callbacks, which its handler answers before any endpoint, matched as the handler does.</summary>
    private static bool Callback(PathString route, IServiceProvider services) =>
        LeveeWebPaths.CallbacksAnswered(services).Any(c => route == new PathString(c.Path));

    /// <summary>Whether <paramref name="path"/> is <paramref name="levees"/>, a path Levee maps; never an unset one, which an empty path would otherwise equal.</summary>
    private static bool Is(PathString path, string? levees) => levees is not null && path == levees;

    /// <summary>An EventSource's request: a live page's stream.</summary>
    private static bool IsStream(HttpRequest request) =>
        Microsoft.Net.Http.Headers.MediaTypeHeaderValue.TryParseList(request.Headers.Accept, out var accepts)
        && accepts.Any(a => a.MediaType.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether an htmx request came from the app's own sign-in page (<see cref="LeveeWebPaths.SignInAgain"/>) or a page beneath it.</summary>
    internal static bool OnSignInAgain(HttpRequest request) =>
        LeveeSignIn.SignInAgainOf(request.HttpContext.RequestServices) is not null
        && Uri.TryCreate(request.Headers["HX-Current-URL"].ToString(), UriKind.Absolute, out var page) && LeveeSignIn.SameOrigin(page, request)
        // The mount by case, as the proxy forwarded it; the page beneath it as routing reads it.
        && PathString.FromUriComponent(page.AbsolutePath).StartsWithSegments(request.PathBase, StringComparison.Ordinal, out var route)
        && Beneath(route, LeveeWebPaths.Of(request.HttpContext.RequestServices)) is { } signIn
        // A page at a path Levee maps is Levee's whatever method brought it (an app's post there rendering a step too): the
        // address is all a fragment's request says of its page, and Levee's own there (its sign-in's failure page) is no step.
        && (route == signIn || !LeveesPage(route, request));

    /// <summary>
    /// Whether a page another request came from, on the request's own origin, is one Levee answers, as <see cref="AtSignInAgain"/>
    /// reads one: a page of Levee's is at a literal path, read from the endpoints Levee maps (a group's prefix in it), a trailing
    /// slash too, on a host it's held to by name; or a callback.
    /// </summary>
    private static bool LeveesPage(PathString route, HttpRequest request) =>
        route.Value is { } path && (request.HttpContext.RequestServices.GetService<EndpointDataSource>()?.Endpoints ?? []).OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<LeveeRoute>() is not null && (e.Metadata.GetMetadata<IHostMetadata>()?.Hosts is not { Count: > 0 } hosts
                || HostString.MatchesAny(request.Host.Host, [.. hosts.Select(h => (Microsoft.Extensions.Primitives.StringSegment)new HostString(h).Host)])))
            .Select(e => RouteClashes.Literal(e.RoutePattern, null)).OfType<string>()
            .Any(levees => string.Equals(path, levees, StringComparison.OrdinalIgnoreCase) || string.Equals(path, levees + "/", StringComparison.OrdinalIgnoreCase))
        || Callback(route, request.HttpContext.RequestServices);

    /// <summary>The page an htmx request came from (<c>HX-Current-URL</c>), when it's this web's; its root otherwise.</summary>
    internal static string Page(HttpRequest request) =>
        Uri.TryCreate(request.Headers["HX-Current-URL"].ToString(), UriKind.Absolute, out var page) && LeveeSignIn.SameOrigin(page, request)
            ? LeveeSignIn.Local(page.PathAndQuery, request)
            : $"{request.PathBase}/";

    public Task<AuthenticateResult> AuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());

    public Task ChallengeAsync(AuthenticationProperties? properties) => Task.CompletedTask;

    public Task ForbidAsync(AuthenticationProperties? properties) => Task.CompletedTask;
}

/// <summary>
/// The session refreshes in flight on this replica, by the session and the generation they refresh: requests that refresh
/// it at once share one, which claims, asks the provider and publishes to the session store on its own, for at most
/// <see cref="Lifetime"/>. Once published it's the store's: the next request reads the refresh there.
/// </summary>
internal sealed class SessionRefreshes(TimeProvider time)
{
    /// <summary>
    /// How long a shared refresh runs at most, whoever still waits for it, and how long its claim holds at a provider that may
    /// not answer one refresh token twice alike. Its provider call ends within <see cref="WebSessions.ClaimFor"/>; the rest is
    /// publishing an answer the provider gave, which a slow store mustn't lose to another replica taking the claim as abandoned.
    /// </summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, Lazy<Task<Refresh>>> _flights = new(StringComparer.Ordinal);

    /// <summary>The refresh <paramref name="flight"/> names, run once however many requests ask; <paramref name="ct"/> stops only this request's wait.</summary>
    public Task<Refresh> RefreshAsync(string flight, Func<CancellationToken, Task<Refresh>> refresh, CancellationToken ct)
    {
        // Made whole before it's published: another request may run it before this one reads what was published.
        Lazy<Task<Refresh>> made = null!;
        made = new Lazy<Task<Refresh>>(() => FlyAsync(flight, refresh, made));
        return _flights.GetOrAdd(flight, made).Value.WaitAsync(ct);
    }

    private async Task<Refresh> FlyAsync(string flight, Func<CancellationToken, Task<Refresh>> refresh, Lazy<Task<Refresh>> self)
    {
        try
        {
            using var bounded = new CancellationTokenSource(Lifetime, time);
            return await refresh(bounded.Token);
        }
        finally
        {
            _flights.TryRemove(KeyValuePair.Create(flight, self));
        }
    }

    /// <summary>The refresh token a session refreshed with <paramref name="asked"/> presents next: the answer's, or the one it asked with.</summary>
    internal static string Next(string asked, JsonElement answer) =>
        answer.TryGetProperty("refresh_token", out var next) && next.ValueKind == JsonValueKind.String ? next.GetString()! : asked;

    /// <summary>
    /// A shared refresh's outcome: whether this replica held it at all (another's claim in the store may have); the provider's
    /// answer, null when it couldn't be asked; the session it renewed, where the answer renews one; and its publication over
    /// the generation it refreshed.
    /// </summary>
    internal sealed record Refresh(bool Claimed, JsonElement? Answer, AuthenticationTicket? Renewed, WebSessions.Updated? Published)
    {
        /// <summary>
        /// Whether, unanswered, the session isn't as the provider left it: never asked (no time left within the claim once it was
        /// written, no token endpoint to ask), or its claim's release not kept (the store unreadable, the session ended or moved
        /// meanwhile).
        /// </summary>
        public bool Unsettled { get; init; }
    }
}

/// <summary>The provider's token and revocation endpoints, as its discovery document names them, reached with the web's client.</summary>
/// <remarks>Outside <paramref name="development"/> the web's credentials go to an https endpoint alone, whatever the discovery document names.</remarks>
internal sealed partial class Provider(OpenIdConnectOptions options, ILogger log, bool development)
{
    /// <summary>
    /// A refresh's answer (an error included), null when it couldn't be asked; whether it may have been redeemed unanswered; and
    /// whether it was never sent (no token endpoint to send it to, no time left to).
    /// </summary>
    public readonly record struct Refreshed(JsonElement? Answer, bool Uncertain, bool Unasked = false);

    /// <summary>
    /// The provider's answer to a refresh; naming the <paramref name="session"/> it's for where the provider (Levee.Identity)
    /// answers one refresh token again alike for it.
    /// </summary>
    public async Task<Refreshed> RefreshAsync(string refresh, string? session, CancellationToken ct)
    {
        try
        {
            if (Endpoint(await options.ConfigurationManager!.GetConfigurationAsync(ct), c => c.TokenEndpoint) is not { } token)
            {
                return new(null, false, Unasked: true);
            }
            List<(string, string)> fields = [("grant_type", "refresh_token"), ("refresh_token", refresh)];
            if (session is not null)
            {
                fields.Add(("levee_session", session));
            }
            using var response = await options.Backchannel.PostAsync(token, Form([.. fields]), ct);
            if ((int)response.StatusCode >= 500)
            {
                LogUnavailable(log, (int)response.StatusCode);
                return new(null, true);
            }
            var answer = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(ct));
            var error = answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("error", out var named) && named.ValueKind == JsonValueKind.String
                ? named.GetString()
                : null;
            // The provider asked to be asked again (the app's sign-in decision couldn't answer): no refusal of the session.
            if (error == "temporarily_unavailable")
            {
                LogUnavailable(log, (int)response.StatusCode);
                return new(null, false);
            }
            // The web's own credentials refused (a secret rolled on one replica first): the provider decided nothing of the
            // session, whose refresh token may be a guest's only credential.
            if (error == "invalid_client")
            {
                LogClientRefused(log);
                return new(null, false);
            }
            return new(answer, false);
        }
        catch (HttpRequestException e) when (e.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError)
        {
            LogUnreachable(log, e);
            return new(null, false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
        {
            // Sent, perhaps redeemed, and never answered.
            LogUnreachable(log, e);
            return new(null, e is not InvalidOperationException);
        }
    }

    /// <summary>
    /// Revokes the session's refresh token: whether it's done, the endpoint itself acknowledging it (RFC 7009's 200, a token it
    /// no longer holds too). A provider naming no revocation endpoint, one it names that the web's credentials may not go to,
    /// one that answers elsewhere (a redirect), or a provider that couldn't be asked within <paramref name="ct"/>, isn't: the
    /// token is kept, and asked again.
    /// </summary>
    public async Task<bool> RevokeAsync(string refresh, CancellationToken ct)
    {
        try
        {
            // A first discovery is fetched whatever token asks for it: the wait for it is held to this one.
            var configuration = await options.ConfigurationManager!.GetConfigurationAsync(ct).WaitAsync(ct);
            if (Endpoint(configuration, c => c.RevocationEndpoint) is not { } endpoint)
            {
                if (string.IsNullOrEmpty(configuration.RevocationEndpoint))
                {
                    LogNoRevocation(log);
                }
                return false;
            }
            using var response = await options.Backchannel.PostAsync(endpoint, Form(("token", refresh), ("token_type_hint", "refresh_token")), ct);
            if (response.StatusCode != HttpStatusCode.OK || response.RequestMessage?.RequestUri is { } answered && answered != endpoint)
            {
                LogUnrevoked(log, (int)response.StatusCode);
                return false;
            }
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            LogUnreachable(log, e);
            return false;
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

    [LoggerMessage(LogLevel.Error, "The identity provider's discovery names no revocation endpoint, so a signed-out session's refresh token can't be revoked: it's kept, and asked again. Fix: a provider that revokes refresh tokens (RFC 7009) at the endpoint its discovery names.")]
    private static partial void LogNoRevocation(ILogger logger);
}
