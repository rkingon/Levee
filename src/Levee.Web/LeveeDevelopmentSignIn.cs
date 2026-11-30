using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Levee.Web;

/// <summary>
/// Development's sign-in for a web, before the app's identity provider is wired: <c>/_levee/sign-in</c> asks who you are (a
/// subject and a tenant, no password) and signs you in with a cookie holding the token a Host's Development authentication
/// reads, the one <c>ForwardCredentials</c> forwards, as it does the access token the app's own sign-in saves. The web
/// refuses to start outside Development with it registered.
/// </summary>
public static class LeveeDevelopmentSignIn
{
    /// <summary>The cookie scheme's name, the default one in Development unless the app names another.</summary>
    public const string Scheme = "LeveeDevelopmentSignIn";

    /// <summary>Where it asks who you are, and where a page that needs a caller sends you.</summary>
    public const string Path = "/_levee/sign-in";

    private const string SignOutPath = "/_levee/sign-out";

    /// <summary>The token a sign-in saves, as OpenID Connect's <c>SaveTokens</c> names it, so one handler forwards either's.</summary>
    private const string AccessToken = "access_token";

    /// <summary>
    /// The cookie a Development sign-in holds, the default scheme unless the app names one, its sign-in page
    /// <see cref="Path"/>, named for the web (<c>.Levee.DevelopmentSignIn.Acme.Admin</c>), so the app's webs on localhost each
    /// keep their own. Map its endpoints with <see cref="MapLeveeDevelopmentSignIn"/>.
    /// </summary>
    public static AuthenticationBuilder AddLeveeDevelopmentSignIn(this AuthenticationBuilder authentication)
    {
        ArgumentNullException.ThrowIfNull(authentication);
        authentication.Services.AddHostedService<OnlyInDevelopment>();
        authentication.Services.PostConfigure<AuthenticationOptions>(o => o.DefaultScheme ??= Scheme);
        authentication.AddCookie(Scheme, o =>
        {
            o.LoginPath = Path;
            o.LogoutPath = SignOutPath;
        });
        authentication.Services.AddOptions<CookieAuthenticationOptions>(Scheme).Configure<IHostEnvironment>((o, environment) =>
            o.Cookie.Name ??= LeveeCookies.Name(LeveeCookies.DevelopmentSignIn, environment.ApplicationName));
        return authentication;
    }

    /// <summary>
    /// <c>GET /_levee/sign-in</c>, the form; <c>POST /_levee/sign-in</c> signs in as its subject and tenant and goes back to
    /// <c>returnUrl</c> (a path of this web's, else its root); <c>POST /_levee/sign-out</c> signs out.
    /// </summary>
    public static IEndpointRouteBuilder MapLeveeDevelopmentSignIn(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapGet(Path, (HttpContext http, string? returnUrl) => Form(http, returnUrl, error: null));
        endpoints.MapPost(Path, async (HttpContext http) =>
        {
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var subject = form["subject"].ToString().Trim();
            var tenant = form["tenant"].ToString().Trim();
            var returnUrl = form["returnUrl"].ToString();
            if (subject.Length == 0)
            {
                return Form(http, returnUrl, "Say who you are: a subject, as the identity provider's sub would be.");
            }
            var user = new ClaimsPrincipal(new ClaimsIdentity(
                [new(DevelopmentCredential.SubjectClaim, subject), .. tenant.Length > 0 ? [new Claim(DevelopmentCredential.TenantClaim, tenant)] : Array.Empty<Claim>()],
                Scheme, DevelopmentCredential.SubjectClaim, "role"));
            var properties = new AuthenticationProperties();
            properties.StoreTokens([new AuthenticationToken { Name = AccessToken, Value = DevelopmentCredential.Make(subject, tenant.Length > 0 ? tenant : null) }]);
            await http.SignInAsync(Scheme, user, properties);
            return Results.LocalRedirect(Local(returnUrl));
        });
        endpoints.MapPost(SignOutPath, async (HttpContext http) =>
        {
            await http.SignOutAsync(Scheme);
            return Results.LocalRedirect("/");
        });
        return endpoints;
    }

    private static string Local(string? returnUrl) =>
        returnUrl is { Length: > 1 } url && url[0] == '/' && url[1] != '/' && url[1] != '\\' ? url : "/";

    private static IResult Form(HttpContext http, string? returnUrl, string? error)
    {
        var token = http.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(http);
        var signedIn = http.User.Identity?.IsAuthenticated == true
            ? $"<p>Signed in as {Encode(http.User.FindFirstValue(DevelopmentCredential.SubjectClaim))}"
                + (http.User.FindFirstValue(DevelopmentCredential.TenantClaim) is { } t ? $" in {Encode(t)}" : "") + $""". <form method="post" action="{SignOutPath}" style="display:inline"><input type="hidden" name="{Encode(token.FormFieldName)}" value="{Encode(token.RequestToken)}" /><button type="submit">Sign out</button></form></p>"""
            : "";
        var html = $"""
            <!DOCTYPE html>
            <html lang="en">
            <head><meta charset="utf-8" /><meta name="viewport" content="width=device-width, initial-scale=1" /><link rel="icon" href="data:," /><title>Sign in (Development)</title></head>
            <body style="font-family: system-ui, sans-serif; max-width: 28rem; margin: 3rem auto; padding: 0 1rem">
            <h1>Sign in</h1>
            <p>Development only: whoever you say you are, with no password. The app's own sign-in takes this place everywhere else.</p>
            {signedIn}
            {(error is null ? "" : $"<p role=\"alert\" style=\"color: #b91c1c\">{Encode(error)}</p>")}
            <form method="post" action="{Path}" style="display: flex; flex-direction: column; gap: 0.5rem">
            <input type="hidden" name="{Encode(token.FormFieldName)}" value="{Encode(token.RequestToken)}" />
            <input type="hidden" name="returnUrl" value="{Encode(Local(returnUrl))}" />
            <label for="subject">Subject</label><input id="subject" name="subject" required autofocus value="ada" />
            <label for="tenant">Tenant</label><input id="tenant" name="tenant" value="acme" />
            <button type="submit">Sign in</button>
            </form>
            </body>
            </html>
            """;
        return Results.Content(html, "text/html; charset=utf-8", statusCode: error is null ? StatusCodes.Status200OK : StatusCodes.Status422UnprocessableEntity);
    }

    private static string Encode(string? text) => WebUtility.HtmlEncode(text ?? "");

    private sealed class OnlyInDevelopment(IHostEnvironment environment) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => environment.IsDevelopment() ? Task.CompletedTask
            : throw new InvalidOperationException(DevelopmentCredential.OutsideDevelopment.Format("The web's Development sign-in (AddLeveeDevelopmentSignIn)", environment.EnvironmentName));

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
