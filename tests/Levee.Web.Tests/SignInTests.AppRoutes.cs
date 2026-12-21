using System.Net;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Web.Tests;

/// <summary>
/// Every path the web's sign-in answers at is the app's, named where the web composes, and every page a person reads is the
/// app's component: a web missing one, or mapping none of it, doesn't start.
/// </summary>
public sealed partial class SignInTests
{
    /// <summary>A web of the sign-in's alone, its paths and pages as <paramref name="name"/> names them, mapped unless <paramref name="map"/> is false.</summary>
    private static async Task<WebApplication> ComposedAsync(Action<LeveeWebOptions> name, bool map = true, Action<WebApplication>? apps = null,
        Action<IServiceCollection>? services = null, string environment = "Production")
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        // As IIS's in-process hosting has it: a pipeline that fails to build is a page of the error, the host started.
        builder.WebHost.CaptureStartupErrors(true);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:Authority"] = "https://identity.test/", ["Identity:ClientId"] = "web", ["Identity:ClientSecret"] = "web-secret",
        });
        builder.Services.AddRazorComponents();
        builder.Services.Configure(name);
        builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration);
        services?.Invoke(builder.Services);
        var web = builder.Build();
        if (map)
        {
            web.MapLeveeSignIn();
        }
        apps?.Invoke(web);
        await web.StartAsync(Ct);
        return web;
    }

    [Fact]
    public async Task An_apps_own_endpoint_at_the_sign_in_is_refused_as_the_web_starts_with_where_to_move_it()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => ComposedAsync(o => AppSignIn.Use(o), apps: web => web.MapGet("/sign-in", () => "the app's")));

        Assert.Contains("LeveeWebPaths.SignIn answers /sign-in, which the app's own endpoint 'HTTP: GET /sign-in' answers", refused.Message, StringComparison.Ordinal);
        Assert.Contains("o => o.Paths.SignIn = \"/<your-path>\"", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_apps_own_endpoint_in_a_group_at_the_sign_out_is_refused_and_so_is_one_at_a_callback()
    {
        var grouped = await Assert.ThrowsAsync<InvalidOperationException>(() => ComposedAsync(o => AppSignIn.Use(o),
            apps: web => web.MapGroup("/sign-out").MapPost("", () => "the app's")));
        var callback = await Assert.ThrowsAsync<InvalidOperationException>(() => ComposedAsync(o => AppSignIn.Use(o),
            apps: web => web.MapGet("/signin-oidc", () => "the app's")));

        Assert.Contains("LeveeWebPaths.SignOut answers /sign-out", grouped.Message, StringComparison.Ordinal);
        Assert.Contains("OpenID Connect's CallbackPath is /signin-oidc", callback.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_apps_own_endpoint_on_every_method_at_the_sign_in_is_refused_and_one_at_a_callback_slashed()
    {
        var any = await Assert.ThrowsAsync<InvalidOperationException>(() => ComposedAsync(o => AppSignIn.Use(o),
            apps: web => web.Map("/sign-in", () => "the app's")));
        var fallback = await Assert.ThrowsAsync<InvalidOperationException>(() => ComposedAsync(o => AppSignIn.Use(o),
            apps: web => web.MapFallback("/SIGN-IN", () => "the app's")));
        var slashed = await Assert.ThrowsAsync<InvalidOperationException>(() => ComposedAsync(o => AppSignIn.Use(o),
            apps: web => web.MapGet("/signin-oidc", () => "the app's"),
            services: s => s.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o => o.CallbackPath = "/signin-oidc/")));

        Assert.Contains("LeveeWebPaths.SignIn answers /sign-in, which the app's own endpoint '/sign-in' answers too", any.Message, StringComparison.Ordinal);
        Assert.Contains("LeveeWebPaths.SignIn answers /sign-in, which the app's own endpoint 'Fallback /SIGN-IN' answers too", fallback.Message, StringComparison.Ordinal);
        Assert.Contains("OpenID Connect's CallbackPath is /signin-oidc/", slashed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_apps_own_endpoint_whose_route_has_parameters_is_left_to_routing_and_starts()
    {
        await using var all = await ComposedAsync(o => AppSignIn.Use(o), apps: web => web.MapGet("/{**page}", (string? page) => page).WithOrder(-1));
        await using var complex = await ComposedAsync(o => AppSignIn.Use(o), apps: web => web.MapGet("/sign-{step}", (string step) => step).WithOrder(-1));
    }

    [Fact]
    public async Task An_apps_own_endpoint_in_a_group_is_compared_at_its_path_beneath_the_groups_prefix()
    {
        await using var beside = await ComposedAsync(o => AppSignIn.Use(o), map: false, apps: web =>
        {
            var api = web.MapGroup("/api");
            api.MapLeveeSignIn();
            api.MapGet("/signin-oidc", () => "the app's");
        });

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => ComposedAsync(o => AppSignIn.Use(o), map: false, apps: web =>
        {
            var api = web.MapGroup("/api");
            api.MapLeveeSignIn();
            api.MapGet("/sign-in", () => "the app's");
        }));
        // A method the group holds its endpoints to is theirs: Levee's sign-in is posted to there.
        var posted = await Assert.ThrowsAsync<InvalidOperationException>(() => ComposedAsync(o => AppSignIn.Use(o), map: false, apps: web =>
        {
            var api = web.MapGroup("/api").WithMetadata(new HttpMethodMetadata(["POST"]));
            api.MapLeveeSignIn();
            api.MapPost("/sign-in", () => "the app's");
        }));
        Assert.Contains("LeveeWebPaths.SignIn answers /api/sign-in", refused.Message, StringComparison.Ordinal);
        Assert.Contains("LeveeWebPaths.SignIn answers /api/sign-in", posted.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_apps_own_endpoint_the_sign_ins_never_takes_starts_beside_it()
    {
        await using var web = await ComposedAsync(o => AppSignIn.Use(o), apps: web =>
        {
            // Which endpoint routing chose for a GET of the sign-in, without running it.
            web.Use((http, next) => http.Request.Path == "/sign-in" && HttpMethods.IsGet(http.Request.Method)
                ? http.Response.WriteAsync(http.GetEndpoint()?.DisplayName ?? "", Ct)
                : next(http));
            web.MapPost("/sign-in", () => "the app's");
            web.MapGet("/sign-in/{step}", (string step) => step);
            web.MapGet("/signin-oidc/{rest}", (string rest) => rest);
            web.MapGet("/{**number:int}", (int number) => number).WithOrder(-1);
            // A branch of its own, its routes a table of their own.
            web.Map("/admin", admin =>
            {
                admin.UseRouting();
                admin.UseEndpoints(e => e.MapGet("/sign-in", () => "the admin's"));
            });
        });
        using var client = web.GetTestClient();

        using var posted = await client.PostAsync("/sign-in", null, Ct);

        Assert.Equal("the app's", await posted.Content.ReadAsStringAsync(Ct));
        Assert.Equal("HTTP: GET /sign-in", await client.GetStringAsync("/sign-in", Ct));
        Assert.Equal("the admin's", await client.GetStringAsync("/admin/sign-in", Ct));
    }

    [Fact]
    public void A_sign_in_mapped_where_none_is_registered_is_refused_as_it_maps_with_the_registration()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddRazorComponents();
        builder.Services.Configure<LeveeWebOptions>(o => AppSignIn.Use(o));
        var web = builder.Build();

        var refused = Assert.Throws<InvalidOperationException>(() => web.MapLeveeSignIn());
        var webOnly = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        webOnly.WebHost.UseTestServer();
        webOnly.Services.AddLeveeWeb(o => AppSignIn.Use(o));
        var withWeb = webOnly.Build();

        Assert.StartsWith("MapLeveeSignIn maps", Assert.Throws<InvalidOperationException>(() => withWeb.MapLeveeSignIn()).Message, StringComparison.Ordinal);
        Assert.StartsWith("MapLeveeSignIn maps the web's paths in a host that registers none of what it maps", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: register it before the app builds, builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration)", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sign_in_with_no_web_mapped_may_sit_where_a_webs_assets_would()
    {
        await using var web = await ComposedAsync(o =>
        {
            AppSignIn.Use(o);
            o.Paths.SignIn = "/_vite/login";
        }, services: s => s.AddLeveeWeb(o => o.RunVite = false), environment: "Development");
    }

    [Fact]
    public async Task A_sign_in_mapped_in_a_group_is_held_to_its_own_routing_table_not_a_branchs()
    {
        await using var web = await ComposedAsync(o => AppSignIn.Use(o), map: false, apps: web =>
        {
            web.MapGroup("").MapGroup("").MapLeveeSignIn();
            web.Map("/admin", admin =>
            {
                admin.UseRouting();
                admin.UseEndpoints(e => e.MapGet("/sign-in", () => "the admin's"));
            });
        });

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => ComposedAsync(o => AppSignIn.Use(o), map: false, apps: web =>
        {
            var group = web.MapGroup("").MapGroup("");
            group.MapLeveeSignIn();
            group.MapGet("/sign-in", () => "the app's");
        }));
        Assert.Contains("LeveeWebPaths.SignIn answers /sign-in", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_web_that_names_every_path_and_page_starts_and_one_that_registers_its_sign_in_and_never_maps_it_doesnt()
    {
        await using var mapped = await ComposedAsync(o => AppSignIn.Use(o));

        var unmapped = await Assert.ThrowsAsync<InvalidOperationException>(() => ComposedAsync(o => AppSignIn.Use(o), map: false));

        Assert.StartsWith("This web registers its sign-in (AddLeveeSignIn) and never maps it", unmapped.Message, StringComparison.Ordinal);
        Assert.EndsWith("Fix: map it after UseAuthentication and UseAuthorization: app.MapLeveeSignIn();", unmapped.Message, StringComparison.Ordinal);
    }

    // An unset LeveeWebPaths.SignIn is a web that signs in only on its own page: SignInTests.FirstPartyOnly.
    [Theory]
    [InlineData(nameof(LeveeWebPaths.SignOut))]
    [InlineData(nameof(LeveeWebPaths.Continue))]
    [InlineData(nameof(LeveeWebPaths.Guest))]
    public async Task A_path_the_app_unsets_is_refused_with_where_to_move_it(string path)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => ComposedAsync(o =>
        {
            AppSignIn.Use(o);
            typeof(LeveeWebPaths).GetProperty(path)!.SetValue(o.Paths, null);
        }));

        Assert.StartsWith($"LeveeWebPaths.{path} is '', which isn't a literal path of the web's own: it's unset.", refused.Message, StringComparison.Ordinal);
        Assert.Contains($"Fix: name a path of the app's where the web composes, builder.Services.AddLeveeWeb(o => o.Paths.{path} = \"/<your-path>\").",
            refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Developments_sign_in_unset_is_refused_with_where_to_move_it_its_form_being_the_webs_sign_in()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => DevelopmentAsync(o =>
        {
            AppSignIn.Use(o);
            o.Paths.SignIn = null;
        }, map: true));

        Assert.StartsWith("LeveeWebPaths.SignIn is '', which isn't a literal path of the web's own: it's unset.", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Developments_sign_in_without_its_page_or_never_mapped_doesnt_start()
    {
        var noPage = await Assert.ThrowsAsync<InvalidOperationException>(() => DevelopmentAsync(o => AppSignIn.Name(o.Pages, nameof(LeveeWebPages.SignOut)), map: true));
        var unmapped = await Assert.ThrowsAsync<InvalidOperationException>(() => DevelopmentAsync(o => AppSignIn.Use(o), map: false));

        Assert.StartsWith("MapLeveeDevelopmentSignIn answers with the DevelopmentSignIn page, which the web doesn't name", noPage.Message, StringComparison.Ordinal);
        Assert.Contains("@inherits LeveePage<DevelopmentSignInState>", noPage.Message, StringComparison.Ordinal);
        Assert.StartsWith("This web registers its sign-in (AddLeveeDevelopmentSignIn) and never maps it", unmapped.Message, StringComparison.Ordinal);
        Assert.EndsWith("app.MapLeveeDevelopmentSignIn();", unmapped.Message, StringComparison.Ordinal);
    }

    private static async Task<WebApplication> DevelopmentAsync(Action<LeveeWebOptions> name, bool map)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddRazorComponents();
        builder.Services.AddAntiforgery();
        builder.Services.Configure(name);
        builder.Services.AddAuthentication().AddLeveeDevelopmentSignIn(new DevelopmentSignInField("sub", "Subject"));
        var web = builder.Build();
        if (map)
        {
            web.MapLeveeDevelopmentSignIn();
        }
        await web.StartAsync(Ct);
        return web;
    }

    [Fact]
    public async Task A_web_that_moves_no_path_answers_at_levees_plain_defaults_and_never_at_a_levee_branded_one()
    {
        await using var web = await ComposedAsync(o => (new[] { "SignOut", "SignInFailed", "SessionUnavailable" }).ToList().ForEach(p => AppSignIn.Name(o.Pages, p)));
        using var client = web.GetTestClient();
        var mapped = web.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText).ToHashSet();

        using var levees = await client.GetAsync("/_levee/sign-in", Ct);

        Assert.Superset(new HashSet<string?> { "/sign-in", "/sign-out", "/sign-in/continue", "/guest" }, mapped);
        Assert.DoesNotContain(mapped, p => p?.Contains("_levee", StringComparison.Ordinal) == true);
        Assert.Equal(HttpStatusCode.NotFound, levees.StatusCode);
    }

    [Theory]
    [InlineData(nameof(LeveeWebPages.SignOut), nameof(SignOutState))]
    [InlineData(nameof(LeveeWebPages.SignInFailed), nameof(SignInFailedState))]
    [InlineData(nameof(LeveeWebPages.SessionUnavailable), nameof(SessionUnavailableState))]
    public async Task A_page_the_sign_in_answers_with_that_the_app_doesnt_name_is_refused_with_its_shape(string page, string state)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => ComposedAsync(o =>
        {
            (o.Paths.SignIn, o.Paths.SignOut, o.Paths.Continue, o.Paths.Guest) = ("/sign-in", "/sign-out", "/sign-in/continue", "/guest");
            foreach (var named in new[] { nameof(LeveeWebPages.SignOut), nameof(LeveeWebPages.SignInFailed), nameof(LeveeWebPages.SessionUnavailable) }.Where(p => p != page))
            {
                AppSignIn.Name(o.Pages, named);
            }
        }));

        Assert.StartsWith($"MapLeveeSignIn answers with the {page} page, which the web doesn't name", refused.Message, StringComparison.Ordinal);
        Assert.Contains($"@inherits LeveePage<{state}>", refused.Message, StringComparison.Ordinal);
        Assert.Contains($"builder.Services.AddLeveeWeb(o => o.Pages.{page}<Your{page}Page>())", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_apps_own_start_beneath_its_guest_path_is_started_again_as_its_own()
    {
        await WebAsync(pathBase: "/app", services: s => s.PostConfigure<LeveeWebOptions>(o => o.Paths.Guest = "/account"));
        var at = await ChallengedAsync("/app/account/checkout?cart=3");

        using var refused = await CallbackAsync(at.Cookies, ("error", "access_denied"), ("state", at.State));

        Assert.Contains("href=\"/app/account/checkout?cart=3\"", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_page_of_links_whose_layout_asks_for_a_token_never_replaces_the_browsers_antiforgery_cookie()
    {
        await WebAsync(services: s => s.PostConfigure<LeveeWebOptions>(o => o.Pages.SignInFailed<FailedAskingForAToken>()));
        var at = await ChallengedAsync("/me");

        // The provider's answer arrives from its own site: the browser's Strict antiforgery cookie stays behind.
        using var refused = await CallbackAsync(at.Cookies, ("error", "access_denied"), ("state", at.State));

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("name=\"__RequestVerificationToken\"", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.DoesNotContain(Written(refused), c => c.Name == AntiforgeryCookie);
    }

    [Theory]
    [InlineData("https://web.test/app/form?tab=2", "/app/form?tab=2")]
    [InlineData("https://web.test/other/form", "/app/sign-in?returnUrl=%2Fapp%2F")]
    [InlineData("https://web.test/application/form", "/app/sign-in?returnUrl=%2Fapp%2F")]
    [InlineData("https://web.test/app/%2E%2E/other/form", "/app/sign-in?returnUrl=%2Fapp%2F")]
    [InlineData("https://web.test/App/form", "/app/sign-in?returnUrl=%2Fapp%2F")]
    public async Task A_form_page_its_referer_names_is_tried_again_only_under_the_webs_path_base(string referer, string again)
    {
        await WebAsync(pathBase: "/app");
        var at = await ChallengedAsync("/app/log-in", referer: referer, method: HttpMethod.Post);

        using var refused = await CallbackAsync(at.Cookies, ("error", "access_denied"), ("state", at.State));

        Assert.Contains($"href=\"{WebUtility.HtmlEncode(again)}\">Try again", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://web.test/app/notes?tab=2", "/app/sign-in?returnUrl=%2Fapp%2Fnotes%3Ftab%3D2")]
    [InlineData("https://web.test/other/notes", "/app/sign-in?returnUrl=%2Fapp%2F")]
    [InlineData("https://web.test/application/notes", "/app/sign-in?returnUrl=%2Fapp%2F")]
    [InlineData("https://web.test/App/notes", "/app/sign-in?returnUrl=%2Fapp%2F")]
    [InlineData("https://web.test/%61pp/notes", "/app/sign-in?returnUrl=%2Fapp%2Fnotes")]
    public async Task An_htmx_page_is_signed_in_again_back_to_itself_only_under_the_webs_path_base(string current, string signIn)
    {
        await WebAsync(pathBase: "/app");
        using var client = _web!.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://web.test/app/unauthenticated");
        request.Headers.Add("HX-Request", "true");
        request.Headers.Add("HX-Current-URL", current);

        using var answered = await client.SendAsync(request, Ct);

        Assert.Equal(signIn, answered.Headers.GetValues("HX-Redirect").Single());
    }

    [Theory]
    [InlineData("/app/drafts?tab=2", "/app/drafts?tab=2")]
    [InlineData("/other/drafts", "/app/")]
    [InlineData("/application", "/app/")]
    [InlineData("/app/../other", "/app/")]
    [InlineData("/app/%2e%2e/other", "/app/")]
    [InlineData("/app/..\\other", "/app/")]
    [InlineData("/app/%5C..%5Cother", "/app/")]
    [InlineData("/App/orders", "/app/")]
    [InlineData("/%61pp/orders?tab=2", "/app/orders?tab=2")]
    [InlineData("/app/%2561/orders", "/app/")]
    public async Task A_return_address_outside_the_webs_path_base_is_its_root(string returnUrl, string back)
    {
        await WebAsync(pathBase: "/app");

        using var signedIn = await SendAsync("/app/sign-in?returnUrl=" + Uri.EscapeDataString(returnUrl), await SignedInAsync(madeHere: false));

        Assert.Equal(back, signedIn.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_sign_ins_same_site_step_shows_nothing_but_where_it_goes_on()
    {
        await WebAsync();

        using var first = await SendAsync("/account/fresh", cookie: null, browser: null);
        var (at, _) = await StepAsync(first);

        Assert.StartsWith(AppSignIn.Continue + "?state=", at, StringComparison.Ordinal);
        Assert.EndsWith("<title></title></head><body></body></html>", await first.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    /// <summary>An app's failure page in a layout whose form asks for the browser's token, as a header's "Try it first" would.</summary>
    private sealed class FailedAskingForAToken : LeveePage<SignInFailedState>
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "form");
            builder.OpenComponent<AntiforgeryToken>(1);
            builder.CloseComponent();
            builder.CloseElement();
            builder.AddMarkupContent(2, $"""<a href="{WebUtility.HtmlEncode(State.TryAgain)}">Try again</a>""");
        }
    }
}
