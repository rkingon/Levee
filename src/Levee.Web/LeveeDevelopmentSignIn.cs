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
/// Development's sign-in for a web, before the app's identity provider is wired: <c>/_levee/sign-in</c> asks who you are, by
/// the fields the app names (no password), and signs you in with a cookie holding the token a Host's Development
/// authentication reads, the one <c>ForwardCredentials</c> forwards, as it does the access token the app's own sign-in saves.
/// What the fields are is the app's: each is a claim the Host's own mapping reads, as it reads its identity provider's. The
/// web refuses to start outside Development with it registered.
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

    private const string Example = "AddLeveeDevelopmentSignIn(new DevelopmentSignInField(\"sub\", \"Subject\"))";

    /// <summary>
    /// The cookie a Development sign-in holds, the default scheme unless the app names one, its sign-in page
    /// <see cref="Path"/> asking for <paramref name="fields"/>, in their order, each a claim of its name on the caller the
    /// Host makes. Named for the web (<c>.Levee.DevelopmentSignIn.Acme.Admin</c>), so the app's webs on localhost each keep
    /// their own. Map its endpoints with <see cref="MapLeveeDevelopmentSignIn"/>.
    /// </summary>
    /// <param name="authentication">The web's authentication.</param>
    /// <param name="fields">
    /// What the app's callers are, as its identity provider's tokens say: <c>new("sub", "Subject")</c> and whatever else its
    /// Host reads (a tenant; an org and a workspace; nothing more), who signs in first. At least one, each named once.
    /// </param>
    public static AuthenticationBuilder AddLeveeDevelopmentSignIn(this AuthenticationBuilder authentication, params DevelopmentSignInField[] fields)
    {
        ArgumentNullException.ThrowIfNull(authentication);
        ArgumentNullException.ThrowIfNull(fields);
        if (fields.Length == 0)
        {
            throw new ArgumentException("A Development sign-in asks for at least one field. Fix: name what the Host reads to make its "
                + $"caller, as its identity provider's token carries it: {Example}.", nameof(fields));
        }
        if (fields.GroupBy(f => f.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw new ArgumentException($"The Development sign-in's field '{twice.Key}' is named twice. Fix: name each field once.", nameof(fields));
        }
        authentication.Services.AddSingleton(new Fields([.. fields]));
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
    /// <c>GET /_levee/sign-in</c>, the form; <c>POST /_levee/sign-in</c> signs in as what it was given (a field left empty is
    /// left out, none at all is the form again, 422) and goes back to <c>returnUrl</c> (a path of this web's, else its
    /// root); <c>POST /_levee/sign-out</c> signs out.
    /// </summary>
    public static IEndpointRouteBuilder MapLeveeDevelopmentSignIn(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var fields = endpoints.ServiceProvider.GetService<Fields>()?.All ?? throw new InvalidOperationException(
            "MapLeveeDevelopmentSignIn maps a sign-in no AddLeveeDevelopmentSignIn registered, so it has no fields to ask for. Fix: "
            + $"register it behind builder.Environment.IsDevelopment(), with the fields the Host reads: builder.Services.AddAuthentication().{Example}.");
        endpoints.MapGet(Path, (HttpContext http, string? returnUrl) => Form(http, fields, returnUrl, error: null));
        endpoints.MapPost(Path, async (HttpContext http) =>
        {
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var returnUrl = form["returnUrl"].ToString();
            var given = fields.Select(f => new KeyValuePair<string, string>(f.Name, form[f.Name].ToString().Trim())).Where(v => v.Value.Length > 0).ToList();
            if (given.Count == 0)
            {
                return Form(http, fields, returnUrl, $"Say who you are ({string.Join(", ", fields.Select(f => f.Label))}), as the identity provider's token would.");
            }
            var user = new ClaimsPrincipal(new ClaimsIdentity(given.Select(v => new Claim(v.Key, v.Value)), Scheme, given[0].Key, "role"));
            var properties = new AuthenticationProperties();
            properties.StoreTokens([new AuthenticationToken { Name = AccessToken, Value = DevelopmentToken.Make(given) }]);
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

    private static IResult Form(HttpContext http, IReadOnlyList<DevelopmentSignInField> fields, string? returnUrl, string? error)
    {
        var token = http.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(http);
        var signedIn = http.User.SignedIn()
            ? "<p>Signed in as " + string.Join(", ", fields.Where(f => http.User.FindFirstValue(f.Name) is not null)
                .Select((f, i) => (i == 0 ? "" : Encode(f.Label) + " ") + Encode(http.User.FindFirstValue(f.Name))))
                + $""". <form method="post" action="{Encode(http.Request.PathBase + SignOutPath)}" style="display:inline"><input type="hidden" name="{Encode(token.FormFieldName)}" value="{Encode(token.RequestToken)}" /><button type="submit">Sign out</button></form></p>"""
            : "";
        var inputs = string.Join("\n", fields.Select((f, i) =>
            $"""<label for="field-{Encode(f.Name)}">{Encode(f.Label)}</label><input id="field-{Encode(f.Name)}" name="{Encode(f.Name)}" value="{Encode(f.Value)}"{(i == 0 ? " autofocus" : "")} />"""));
        var html = $"""
            <!DOCTYPE html>
            <html lang="en">
            <head><meta charset="utf-8" /><meta name="viewport" content="width=device-width, initial-scale=1" /><link rel="icon" href="data:," /><title>Sign in (Development)</title></head>
            <body style="font-family: system-ui, sans-serif; max-width: 28rem; margin: 3rem auto; padding: 0 1rem">
            <h1>Sign in</h1>
            <p>Development only: whoever you say you are, with no password. The app's own sign-in takes this place everywhere else.</p>
            {signedIn}
            {(error is null ? "" : $"<p role=\"alert\" style=\"color: #b91c1c\">{Encode(error)}</p>")}
            <form method="post" action="{Encode(http.Request.PathBase + Path)}" style="display: flex; flex-direction: column; gap: 0.5rem">
            <input type="hidden" name="{Encode(token.FormFieldName)}" value="{Encode(token.RequestToken)}" />
            <input type="hidden" name="returnUrl" value="{Encode(Local(returnUrl))}" />
            {inputs}
            <button type="submit">Sign in</button>
            </form>
            </body>
            </html>
            """;
        return Results.Content(html, "text/html; charset=utf-8", statusCode: error is null ? StatusCodes.Status200OK : StatusCodes.Status422UnprocessableEntity);
    }

    private static string Encode(string? text) => WebUtility.HtmlEncode(text ?? "");

    private sealed record Fields(IReadOnlyList<DevelopmentSignInField> All);

    private sealed class OnlyInDevelopment(IHostEnvironment environment) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => environment.IsDevelopment() ? Task.CompletedTask
            : throw new InvalidOperationException(DevelopmentCredential.OutsideDevelopment.Format("The web's Development sign-in (AddLeveeDevelopmentSignIn)", environment.EnvironmentName));

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
