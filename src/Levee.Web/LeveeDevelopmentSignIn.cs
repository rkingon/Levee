using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Levee.Web;

/// <summary>
/// Development's sign-in for a web, before the app's identity provider is wired: the app's page at
/// <see cref="LeveeWebPaths.SignIn"/> asks who you are, by the fields the app names (no password), and signs you in with a cookie holding the token a Host's Development
/// authentication reads, the one <c>ForwardCredentials</c> forwards, as it does the access token the app's own sign-in saves.
/// What the fields are is the app's: each is a claim the Host's own mapping reads, as it reads its identity provider's. The
/// web refuses to start outside Development with it registered.
/// </summary>
public static class LeveeDevelopmentSignIn
{
    /// <summary>The cookie scheme's name, the default one in Development unless the app names another.</summary>
    public const string Scheme = "LeveeDevelopmentSignIn";

    /// <summary>The token a sign-in saves, as OpenID Connect's <c>SaveTokens</c> names it, so one handler forwards either's.</summary>
    private const string AccessToken = "access_token";

    private const string Example = "AddLeveeDevelopmentSignIn(new DevelopmentSignInField(\"sub\", \"Subject\"))";

    /// <summary>
    /// The cookie a Development sign-in holds, the default scheme unless the app names one, its sign-in page at
    /// <see cref="LeveeWebPaths.SignIn"/> asking for <paramref name="fields"/>, in their order, each a claim of its name on the caller the
    /// Host makes. Named for the web and its checkout (<c>.Levee.DevelopmentSignIn.Acme.Admin.&lt;checkout&gt;</c>), so the app's
    /// webs on localhost, and two checkouts of one, each keep their own. Map its endpoints with <see cref="MapLeveeDevelopmentSignIn"/>.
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
        authentication.Services.TryAddSingleton<Mapped>();
        authentication.Services.AddHostedService<SignInMapped>();
        RouteClashes.Register(authentication.Services);
        authentication.Services.PostConfigure<AuthenticationOptions>(o => o.DefaultScheme ??= Scheme);
        authentication.AddCookie(Scheme);
        authentication.Services.AddOptions<CookieAuthenticationOptions>(Scheme).Configure<IHostEnvironment, IOptions<LeveeWebOptions>>((o, environment, web) =>
        {
            o.Cookie.Name ??= LeveeCookies.Name(LeveeCookies.DevelopmentSignIn, environment);
            (o.LoginPath, o.LogoutPath) = (web.Value.Paths.SignIn, web.Value.Paths.SignOut);
        });
        return authentication;
    }

    /// <summary>
    /// <c>GET</c> at <see cref="LeveeWebPaths.SignIn"/>, the app's page (<see cref="LeveeWebPages.DevelopmentSignIn{TPage}"/>);
    /// <c>POST</c> there signs in as what it was given (a field left empty is left out, none at all is the page again, 422) and
    /// goes back to <c>returnUrl</c> (a path of this web's, else its root); <c>POST</c> at <see cref="LeveeWebPaths.SignOut"/>
    /// signs out. Refuses to start without the page, or with a path that isn't a literal one of the web's own.
    /// </summary>
    public static IEndpointRouteBuilder MapLeveeDevelopmentSignIn(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var fields = endpoints.ServiceProvider.GetService<Fields>()?.All ?? throw new InvalidOperationException(
            "MapLeveeDevelopmentSignIn maps a sign-in no AddLeveeDevelopmentSignIn registered, so it has no fields to ask for. Fix: "
            + $"register it behind builder.Environment.IsDevelopment(), with the fields the Host reads: builder.Services.AddAuthentication().{Example}.");
        LeveeWebPaths.Require(endpoints.ServiceProvider, nameof(MapLeveeDevelopmentSignIn), nameof(LeveeWebPaths.SignIn), nameof(LeveeWebPaths.SignOut));
        LeveeWebPages.Require(endpoints.ServiceProvider, nameof(MapLeveeDevelopmentSignIn),
            (nameof(LeveeWebPages.DevelopmentSignIn), p => p.DevelopmentSignInPage, nameof(DevelopmentSignInState)));
        if (endpoints.ServiceProvider.GetService<Mapped>() is { } mapped)
        {
            mapped.Done = true;
        }
        var paths = LeveeWebPaths.Of(endpoints.ServiceProvider);
        // Required above: Development's form is the web's sign-in, never unset.
        var signIn = paths.SignIn!;
        endpoints.MapGet(signIn, (HttpContext http, string? returnUrl) => Form(http, signIn, fields, returnUrl, error: null))
            .WithMetadata(LeveeWebPaths.Route(nameof(LeveeWebPaths.SignIn)));
        endpoints.MapPost(signIn, async (HttpContext http) =>
        {
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var returnUrl = form["returnUrl"].ToString();
            var given = fields.Select(f => new KeyValuePair<string, string>(f.Name, form[f.Name].ToString().Trim())).Where(v => v.Value.Length > 0).ToList();
            if (given.Count == 0)
            {
                return Form(http, signIn, fields, returnUrl, $"Say who you are ({string.Join(", ", fields.Select(f => f.Label))}), as the identity provider's token would.");
            }
            var user = new ClaimsPrincipal(new ClaimsIdentity(given.Select(v => new Claim(v.Key, v.Value)), Scheme, given[0].Key, "role"));
            var properties = new AuthenticationProperties();
            properties.StoreTokens([new AuthenticationToken { Name = AccessToken, Value = DevelopmentToken.Make(given) }]);
            await http.SignInAsync(Scheme, user, properties);
            return Results.LocalRedirect(LeveeSignIn.Local(returnUrl, http.Request));
        }).WithMetadata(LeveeWebPaths.Route(nameof(LeveeWebPaths.SignIn)));
        endpoints.MapPost(paths.SignOut, async (HttpContext http) =>
        {
            await http.SignOutAsync(Scheme);
            return Results.LocalRedirect(LeveeSignIn.Local(null, http.Request));
        }).WithMetadata(LeveeWebPaths.Route(nameof(LeveeWebPaths.SignOut)));
        LeveeWebPaths.CheckedOnceStarted(endpoints, nameof(MapLeveeDevelopmentSignIn), Registered(endpoints.ServiceProvider), $"builder.Services.AddAuthentication().{Example}", _ => []);
        return endpoints;
    }


    private static PageResult Form(HttpContext http, string signIn, IReadOnlyList<DevelopmentSignInField> fields, string? returnUrl, string? error)
    {
        var paths = LeveeWebPaths.Of(http.RequestServices);
        var back = LeveeSignIn.Local(returnUrl, http.Request);
        var signedInAs = http.User.SignedIn()
            ? fields.Where(f => http.User.FindFirstValue(f.Name) is not null).Select(f => KeyValuePair.Create(f.Label, http.User.FindFirstValue(f.Name)!)).ToList()
            : [];
        var state = new DevelopmentSignInState(fields, signedInAs, error, PostTarget.To(http, signIn, back),
            signedInAs.Count > 0 ? PostTarget.To(http, paths.SignOut, back) : null);
        return new PageResult(LeveeWebPages.Of(http.RequestServices).DevelopmentSignInPage, state,
            error is null ? StatusCodes.Status200OK : StatusCodes.Status422UnprocessableEntity);
    }

    private sealed record Fields(IReadOnlyList<DevelopmentSignInField> All);

    internal static bool Registered(IServiceProvider services) => services.GetService<Fields>() is not null;

    /// <summary>Whether <c>MapLeveeDevelopmentSignIn</c> ran: registered and never mapped, its paths answer nothing.</summary>
    private sealed class Mapped
    {
        public bool Done { get; set; }
    }

    private sealed class SignInMapped(Mapped mapped) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => mapped.Done ? Task.CompletedTask
            : throw new InvalidOperationException(WebChecks.SignInUnmapped.Format(nameof(AddLeveeDevelopmentSignIn), nameof(MapLeveeDevelopmentSignIn)));

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class OnlyInDevelopment(IHostEnvironment environment) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => environment.IsDevelopment() ? Task.CompletedTask
            : throw new InvalidOperationException(DevelopmentCredential.OutsideDevelopment.Format("The web's Development sign-in (AddLeveeDevelopmentSignIn)", environment.EnvironmentName));

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
