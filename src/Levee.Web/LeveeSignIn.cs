using System.Globalization;
using System.Net;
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

namespace Levee.Web;

/// <summary>What of a web's sign-in is the app's to choose; the rest is composed by <c>AddLeveeSignIn</c>.</summary>
public sealed class LeveeSignInOptions
{
    /// <summary>
    /// How often a session's access token is refreshed, however long the provider lets it live: the longest a session goes
    /// on after the provider ended it (a sign-out elsewhere, a revoked session).
    /// </summary>
    public TimeSpan Recheck { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How long the session's cookie lasts at most: its refresh token's lifetime at the provider ends it sooner.</summary>
    public TimeSpan SessionLifetime { get; set; } = TimeSpan.FromDays(14);
}

/// <summary>
/// A web's sign-in, composed: its cookie over the app's identity provider (OpenID Connect, the authorization code with PKCE,
/// the tokens kept), the access token refreshed as the session goes on so it outlives the first, and revoked as it signs
/// out. The web keeps the session; the platform still decides who it is, from the token each call carries.
/// </summary>
[Brief("Signing people in, in production (staff, members, customers: a password, a passkey, an external login)",
    Shape = "builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration) (Identity:Authority, Identity:ClientId, Identity:ClientSecret) and app.MapLeveeSignIn() (POST /_levee/sign-out); a guest's session starts with await http.SignInAsGuestAsync(returnUrl); each platform call forwards await http.GetTokenAsync(\"access_token\").",
    Index = "`AddLeveeSignIn` and `MapLeveeSignIn` in a web",
    Doc = "docs/web.md#Signing in")]
public static partial class LeveeSignIn
{
    /// <summary>Where a web's sign-out posts: the session's tokens revoked, its cookie cleared, the provider's session ended.</summary>
    public const string SignOutPath = "/_levee/sign-out";

    /// <summary>The authorization request's parameter that starts a guest, as Levee.Identity reads it.</summary>
    private const string GuestParameter = "levee_guest";

    private const string Refreshed = "levee.refreshed";

    /// <summary>When the session ends, set as it signs in: a refresh renews the cookie, never this.</summary>
    private const string Ends = "levee.session_ends";

    private static readonly object KeptThisRequest = new();

    /// <summary>
    /// The web's cookie (the default scheme) over OpenID Connect (the challenge), configured from <c>Identity:Authority</c>,
    /// <c>Identity:ClientId</c> and <c>Identity:ClientSecret</c>: the code flow with PKCE, <c>offline_access</c> for a refresh
    /// token, the tokens saved, the claims keeping their names. Each request refreshes the access token past
    /// <see cref="LeveeSignInOptions.Recheck"/> or near its expiry; a refresh the provider refuses ends the session.
    /// </summary>
    public static AuthenticationBuilder AddLeveeSignIn(this AuthenticationBuilder authentication, IConfiguration configuration, Action<LeveeSignInOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(authentication);
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new LeveeSignInOptions();
        configure?.Invoke(options);
        authentication.Services.AddSingleton(options);
        authentication.Services.TryAddSingleton(TimeProvider.System);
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
        authentication.AddOpenIdConnect(o =>
        {
            o.Authority = configuration["Identity:Authority"];
            o.ClientId = configuration["Identity:ClientId"];
            o.ClientSecret = configuration["Identity:ClientSecret"];
            o.ResponseType = "code";
            o.UsePkce = true;
            o.SaveTokens = true;
            o.MapInboundClaims = false;
            o.UseTokenLifetime = false;
            o.GetClaimsFromUserInfoEndpoint = false;
            o.Scope.Add("offline_access");
            o.TokenValidationParameters.NameClaimType = "sub";
            o.Events.OnRedirectToIdentityProvider = context =>
            {
                if (context.Properties.Items.TryGetValue(GuestParameter, out var guest) && guest == "1")
                {
                    context.ProtocolMessage.SetParameter(GuestParameter, "1");
                }
                return Task.CompletedTask;
            };
            o.Events.OnTicketReceived = context =>
            {
                var now = Now(context.HttpContext);
                context.Properties!.Items[Refreshed] = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                context.Properties.Items[Ends] = (now + options.SessionLifetime).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                return Task.CompletedTask;
            };
        });
        return authentication;
    }

    /// <summary>
    /// <c>POST /_levee/sign-out</c>, its antiforgery token checked: the refresh token revoked at the provider (ending the
    /// session's every token there), the cookie cleared, and the browser sent to end the provider's own session, then back to
    /// <c>returnUrl</c> (a path of this web's, else its root).
    /// </summary>
    public static IEndpointRouteBuilder MapLeveeSignIn(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(SignOutPath, SignOutAsync);
        return endpoints;
    }

    /// <summary>
    /// Starts a guest's session for whoever has none: the provider makes a guest (no page), held to a partition of its own,
    /// which signing in later promotes. Someone already signed in stays who they are.
    /// </summary>
    public static Task SignInAsGuestAsync(this HttpContext http, string? returnUrl = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        var properties = new AuthenticationProperties { RedirectUri = Local(returnUrl) };
        properties.Items[GuestParameter] = "1";
        return http.ChallengeAsync(OpenIdConnectDefaults.AuthenticationScheme, properties);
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
        if (await http.GetTokenAsync("refresh_token") is { } refresh)
        {
            await Provider(http).RevokeAsync(refresh, http.RequestAborted);
        }
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Results.SignOut(new AuthenticationProperties { RedirectUri = Local(returnUrl) }, [OpenIdConnectDefaults.AuthenticationScheme]);
    }

    // Each request: the access token refreshed once it's past the recheck or near its expiry; a refused refresh ends the session.
    private static async Task KeepAsync(CookieValidatePrincipalContext context)
    {
        // Validated again on each authentication of the request, from the cookie as it came: refreshed once, and the once applied after.
        if (context.HttpContext.Items.TryGetValue(KeptThisRequest, out var kept))
        {
            if (kept is AuthenticationProperties refreshedNow)
            {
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
            return;
        }
        context.HttpContext.Items[KeptThisRequest] = true;
        var now = Now(context.HttpContext);
        var options = context.HttpContext.RequestServices.GetRequiredService<LeveeSignInOptions>();
        var properties = context.Properties;
        var expires = properties.GetTokenValue("expires_at") is { } at && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var e)
            ? e : DateTimeOffset.MinValue;
        var refreshed = properties.Items.TryGetValue(Refreshed, out var r) && long.TryParse(r, out var s) ? DateTimeOffset.FromUnixTimeSeconds(s) : DateTimeOffset.MinValue;
        var ends = properties.Items.TryGetValue(Ends, out var d) && long.TryParse(d, out var u) ? DateTimeOffset.FromUnixTimeSeconds(u) : DateTimeOffset.MinValue;
        if (now >= ends)
        {
            await EndAsync(context);
            return;
        }
        if (expires - now > TimeSpan.FromMinutes(1) && now - refreshed < options.Recheck)
        {
            return;
        }
        if (properties.GetTokenValue("refresh_token") is not { } refresh)
        {
            await EndAsync(context);
            return;
        }
        var answer = await Provider(context.HttpContext).RefreshAsync(refresh, context.HttpContext.RequestAborted);
        if (answer is null)
        {
            // The provider couldn't be asked: the session holds while its access token does.
            if (expires <= now)
            {
                await EndAsync(context);
            }
            return;
        }
        if (answer.Value.ValueKind != JsonValueKind.Object || answer.Value.TryGetProperty("error", out _) || !answer.Value.TryGetProperty("access_token", out var access))
        {
            await EndAsync(context);
            return;
        }
        var tokens = properties.GetTokens().ToDictionary(t => t.Name, t => t.Value, StringComparer.Ordinal);
        tokens["access_token"] = access.GetString()!;
        if (answer.Value.TryGetProperty("refresh_token", out var next) && next.GetString() is { } rolled)
        {
            tokens["refresh_token"] = rolled;
        }
        if (answer.Value.TryGetProperty("id_token", out var id) && id.GetString() is { } idToken)
        {
            tokens["id_token"] = idToken;
        }
        if (answer.Value.TryGetProperty("expires_in", out var lifetime) && lifetime.TryGetInt32(out var seconds))
        {
            tokens["expires_at"] = now.AddSeconds(seconds).ToString("o", CultureInfo.InvariantCulture);
        }
        properties.StoreTokens(tokens.Select(t => new AuthenticationToken { Name = t.Key, Value = t.Value }));
        properties.Items[Refreshed] = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        // Renewed from now to the session's end, not for its whole lifetime again.
        (properties.IssuedUtc, properties.ExpiresUtc) = (now, ends);
        context.ShouldRenew = true;
        context.HttpContext.Items[KeptThisRequest] = properties;
    }

    private static async Task EndAsync(CookieValidatePrincipalContext context)
    {
        context.HttpContext.Items[KeptThisRequest] = false;
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    private static DateTimeOffset Now(HttpContext http) => http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();

    private static Provider Provider(HttpContext http) => new(
        http.RequestServices.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme),
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(LeveeSignIn)));

    private static string Local(string? returnUrl) =>
        returnUrl is { Length: > 0 } url && url[0] == '/' && (url.Length == 1 || url[1] is not ('/' or '\\')) ? url : "/";
}

/// <summary>The provider's token and revocation endpoints, as its discovery document names them, reached with the web's client.</summary>
internal sealed partial class Provider(OpenIdConnectOptions options, ILogger log)
{
    /// <summary>The provider's answer to a refresh (an error included), or null when it couldn't be asked.</summary>
    public async Task<JsonElement?> RefreshAsync(string refresh, CancellationToken ct)
    {
        try
        {
            var configuration = await options.ConfigurationManager!.GetConfigurationAsync(ct);
            using var response = await options.Backchannel.PostAsync(configuration.TokenEndpoint, Form(("grant_type", "refresh_token"), ("refresh_token", refresh)), ct);
            if ((int)response.StatusCode >= 500)
            {
                LogUnavailable(log, (int)response.StatusCode);
                return null;
            }
            return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(ct));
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
            var configuration = await options.ConfigurationManager!.GetConfigurationAsync(ct);
            var endpoint = configuration.RevocationEndpoint;
            if (string.IsNullOrEmpty(endpoint))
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

    [LoggerMessage(LogLevel.Warning, "The identity provider couldn't be reached for the session's tokens.")]
    private static partial void LogUnreachable(ILogger logger, Exception exception);

    [LoggerMessage(LogLevel.Warning, "The identity provider answered {Status} to revoking a session's refresh token.")]
    private static partial void LogUnrevoked(ILogger logger, int status);
}
