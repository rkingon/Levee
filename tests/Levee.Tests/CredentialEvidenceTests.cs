using System.Collections.Frozen;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Levee.AspNetCore;
using Levee.Generated;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features.Authentication;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Levee.Tests;

/// <summary>
/// What a Levee entry point maps is the credential its endpoint's authentication actually used, as Levee's own scheme
/// validated it: whatever the Host's claims transformation, a user it sets, a result it copies or a policy merging several
/// schemes makes of it. The app's own scheme maps as it always has.
/// </summary>
public sealed class CredentialEvidenceTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly List<WebApplication> _apps = [];
    private readonly List<IHost> _hosts = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var app in _apps)
        {
            await app.DisposeAsync();
        }
        foreach (var host in _hosts)
        {
            host.Dispose();
        }
    }

    /// <summary>As the scaffold's mapping: whoever is signed in, a member, by <c>sub</c> alone.</summary>
    private static Principal? BySubject(HttpContext http) => http.User.Identity?.IsAuthenticated != true ? new AnonymousPrincipal()
        : http.User.FindFirstValue("sub") is { } subject ? new Member(subject, null) : null;

    private async Task<HttpClient> HostAsync(Func<HttpContext, Principal?>? principal = null, Action<IServiceCollection>? services = null,
        Action<WebApplication>? before = null, Action<RouteHandlerBuilder>? endpoint = null, Action<IServiceCollection>? first = null,
        Action<WebApplication>? front = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        first?.Invoke(builder.Services);
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, SignedInAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration)
            .AddAuthorization();
        builder.Services.AddAuthentication().AddLeveeDevelopment().AddScheme<AuthenticationSchemeOptions, AppScheme>(AppScheme.Name, null);
        services?.Invoke(builder.Services);
        var app = builder.Build();
        _apps.Add(app);
        front?.Invoke(app);
        app.UseAuthentication();
        before?.Invoke(app);
        app.UseAuthorization();
        app.MapLeveeOperations(principal ?? BySubject);
        await app.StartAsync(Ct);
        return app.GetTestClient();
    }

    private static async Task<string> HelloAsync(HttpClient http, string? development = null, string? own = null, string? bearer = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "ops/probe.hello") { Content = JsonContent.Create(new { }) };
        if ((development is null ? bearer : DevelopmentToken.Make([new("sub", development)])) is { } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        if (own is not null)
        {
            request.Headers.Add(AppScheme.Header, own);
        }
        using var response = await http.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        return response.IsSuccessStatusCode ? JsonDocument.Parse(body).RootElement.GetProperty("subject").GetString()! : $"{(int)response.StatusCode}";
    }

    [Theory]
    [InlineData(Rewrite.Change.Replace)]
    [InlineData(Rewrite.Change.InPlace)]
    public async Task A_transformation_rewriting_a_validated_tokens_claims_changes_no_caller_whatever_the_app_maps(Rewrite.Change change)
    {
        var http = await HostAsync(services: s => s.AddSingleton<IClaimsTransformation>(new Rewrite(change)));

        // The scaffold's own mapping reads http.User: the token as it was validated, never what the transformation made of it.
        Assert.Equal("ada", await HelloAsync(http, development: "ada"));
    }

    [Fact]
    public async Task The_apps_own_scheme_maps_as_it_always_has_its_transformation_included()
    {
        var http = await HostAsync(services: s =>
        {
            s.AddSingleton<IClaimsTransformation>(new Rewrite(Rewrite.Change.Replace));
            s.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = AppScheme.Name);
        });

        Assert.Equal("eve", await HelloAsync(http, own: "carol"));
    }

    /// <summary>
    /// An endpoint whose policy names the app's own scheme maps by it, though Levee's default scheme refused the same bearer
    /// token, whether or not the app's handler saves the token it read.
    /// </summary>
    [Fact]
    public async Task The_apps_own_bearer_scheme_named_by_its_endpoint_maps_whatever_Levees_default_refused()
    {
        var http = await HostAsync(before: app => app.MapPost("/own", (Func<HttpContext, Task<string>>)Mapped)
            .RequireAuthorization(new AuthorizationPolicyBuilder(AppScheme.Saving).RequireAuthenticatedUser().Build()),
            services: s => s.AddAuthentication().AddScheme<AuthenticationSchemeOptions, SavingScheme>(AppScheme.Saving, null));
        using var request = new HttpRequestMessage(HttpMethod.Post, "own");
        // A bearer token Development's scheme reads as its own prefix and refuses, the app's scheme accepts and saves.
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "levee-dev.not-a-token");

        using var response = await http.SendAsync(request, Ct);

        Assert.Equal("carol", (await response.Content.ReadAsStringAsync(Ct)).Trim('"'));
    }

    /// <summary>The app's own bearer scheme, which saves the token it read, as JwtBearer does by default.</summary>
    private sealed class SavingScheme(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.Ordinal))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }
            var properties = new AuthenticationProperties();
            properties.StoreTokens([new AuthenticationToken { Name = "access_token", Value = Request.Headers.Authorization.ToString()["Bearer ".Length..] }]);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "carol")], AppScheme.Saving)),
                properties, AppScheme.Saving)));
        }
    }

    [Fact]
    public async Task A_policy_naming_Levees_scheme_maps_its_credential_and_one_merging_it_with_another_success_is_no_one()
    {
        var http = await HostAsync(before: app =>
        {
            app.MapPost("/one", (Func<HttpContext, Task<string>>)Mapped)
                .RequireAuthorization(new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme).RequireAuthenticatedUser().Build());
            app.MapPost("/both", (Func<HttpContext, Task<string>>)Mapped)
                .RequireAuthorization(new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme, AppScheme.Name).RequireAuthenticatedUser().Build());
        });

        Assert.Equal("ada", await PostAsync(http, "one", development: "ada"));
        Assert.Equal("ada", await PostAsync(http, "both", development: "ada"));
        Assert.Equal("no one", await PostAsync(http, "both", development: "ada", own: "carol"));
    }

    [Fact]
    public async Task A_user_the_Host_sets_in_place_of_a_Levee_credential_and_a_result_it_copies_are_no_one()
    {
        var http = await HostAsync(before: app => app.Use(async (http, next) =>
        {
            if (http.Request.Headers.ContainsKey("X-Replace"))
            {
                http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "eve")], "Host"));
            }
            if (http.Request.Headers.ContainsKey("X-Copy"))
            {
                var copied = AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "eve")], "Host")),
                    LeveeDevelopmentAuthentication.Scheme));
                var feature = new Copied(copied);
                http.Features.Set<IAuthenticateResultFeature>(feature);
                http.Features.Set<IHttpAuthenticationFeature>(feature);
            }
            await next(http);
        }));

        Assert.Equal("401", await SendAsync(http, "X-Replace", development: "ada"));
        Assert.Equal("401", await SendAsync(http, "X-Copy"));
        // A user the app sets where nothing of Levee's authenticated is its own, as it always was.
        Assert.Equal("eve", await SendAsync(http, "X-Replace"));
    }

    [Fact]
    public async Task Another_scheme_of_Levees_the_Host_authenticates_and_puts_in_the_default_authentications_place_is_no_one()
    {
        var http = await HostAsync(services: s =>
        {
            s.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = AppScheme.Name);
            s.AddSingleton<IClaimsTransformation, SignedOut>();
        }, before: app => app.Use(async (http, next) =>
        {
            var named = await http.AuthenticateAsync(LeveeDevelopmentAuthentication.Scheme);
            if (named.Succeeded && http.Request.Headers.ContainsKey("X-Result"))
            {
                var feature = new Copied(named);
                http.Features.Set<IAuthenticateResultFeature>(feature);
                http.Features.Set<IHttpAuthenticationFeature>(feature);
            }
            if (named.Succeeded && http.Request.Headers.ContainsKey("X-User"))
            {
                http.User = named.Principal!;
            }
            await next(http);
        }));

        // The endpoint authenticates by the default, the app's scheme: Levee's credential, published in its place, isn't its own.
        Assert.Equal("401", await SendAsync(http, "X-Result", development: "ada"));
        Assert.Equal("401", await SendAsync(http, "X-User", development: "ada"));
        // Signed in or not as the Host's transformation left it: Levee's answer in the request's place is never no one signed in.
        Assert.Equal("401", await SendAsync(http, "X-User", development: "ada", also: SignedOut.Header));
        Assert.Equal("carol", await HelloAsync(http, own: "carol"));
    }

    /// <summary>A Host's transformation that leaves a Development credential's principal signed in as no one, where asked.</summary>
    private sealed class SignedOut(IHttpContextAccessor accessor) : IClaimsTransformation
    {
        public const string Header = "X-Signed-Out";

        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal) => Task.FromResult(
            accessor.HttpContext?.Request.Headers.ContainsKey(Header) == true && principal.Identity?.AuthenticationType == LeveeDevelopmentAuthentication.Scheme
                ? new ClaimsPrincipal(new ClaimsIdentity(principal.Claims)) : principal);
    }

    /// <summary>
    /// An endpoint whose policy names the app's own scheme, its result replaced with one the Host built of a Levee answer's
    /// properties, maps no one: the app's own only where nothing of Levee's is in it.
    /// </summary>
    [Fact]
    public async Task A_result_built_of_a_Levee_answer_in_place_of_a_policys_own_is_no_one()
    {
        var http = await HostAsync(before: app => app.MapPost("/swapped", async (HttpContext http) =>
        {
            var levee = await http.AuthenticateAsync(LeveeDevelopmentAuthentication.Scheme);
            var built = new Copied(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "eve")], "Host")),
                levee.Properties, "Host")));
            http.Features.Set<IAuthenticateResultFeature>(built);
            http.Features.Set<IHttpAuthenticationFeature>(built);
            return await Mapped(http);
        }).RequireAuthorization(new AuthorizationPolicyBuilder(AppScheme.Name).RequireAuthenticatedUser().Build()));

        Assert.Equal("no one", await PostAsync(http, "swapped", development: "ada", own: "carol"));
    }

    /// <summary>
    /// The default authentication is the scheme that was the default as it ran: a scheme provider of the Host's that answers
    /// another later in the request leaves the endpoint's credential its own.
    /// </summary>
    [Fact]
    public async Task The_default_authentication_is_the_scheme_that_was_default_as_it_ran()
    {
        var http = await HostAsync(services: s => s.AddHttpContextAccessor().AddSingleton<IAuthenticationSchemeProvider, Turning>(),
            before: app => app.Use((http, next) =>
            {
                http.Items[Turning.Turned] = true;
                return next(http);
            }));

        Assert.Equal("ada", await HelloAsync(http, development: "ada"));
    }

    /// <summary>
    /// A request executed again for another endpoint (a status page) is authenticated again by that endpoint's default: what
    /// an earlier execution's default refused isn't the later endpoint's.
    /// </summary>
    [Fact]
    public async Task A_request_executed_again_for_another_endpoint_reads_that_executions_default_alone()
    {
        var http = await HostAsync(services: s => s.AddHttpContextAccessor().AddSingleton(new ByPath.Missing(Refusing.Name)).AddSingleton<IAuthenticationSchemeProvider, ByPath>()
                .AddAuthentication().AddScheme<AuthenticationSchemeOptions, Refusing>(Refusing.Name, null),
            front: app => app.UseStatusCodePagesWithReExecute("/ops/probe.hello"));
        using var request = new HttpRequestMessage(HttpMethod.Post, "missing") { Content = JsonContent.Create(new { }) };

        using var response = await http.SendAsync(request, Ct);

        // The first execution's default refused it; the status page's, Development's, answered no one: anonymous, not refused.
        Assert.Equal("anonymous", JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("subject").GetString());
    }

    /// <summary>
    /// A request executed again for another endpoint whose default refuses its credential is refused, whatever an earlier
    /// execution's default answered: that execution's caller is no later endpoint's.
    /// </summary>
    [Fact]
    public async Task A_request_executed_again_whose_default_refuses_is_refused_whatever_an_earlier_execution_answered()
    {
        var http = await HostAsync(services: s => s.AddHttpContextAccessor().AddSingleton(new ByPath.Missing(AppScheme.Name)).AddSingleton<IAuthenticationSchemeProvider, ByPath>(),
            front: app => app.UseStatusCodePagesWithReExecute("/ops/probe.hello"));
        using var request = new HttpRequestMessage(HttpMethod.Post, "missing") { Content = JsonContent.Create(new { }) };
        request.Headers.Add(AppScheme.Header, "carol");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", DevelopmentToken.Prefix + "unreadable");

        using var response = await http.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    /// One run of the pipeline that authenticates by its default twice (before routing, and again after, where a scheme
    /// provider of the Host's answers another default): a refusal by either stands.
    /// </summary>
    [Fact]
    public async Task A_refusal_by_the_default_before_routing_stands_whatever_a_later_default_answers()
    {
        var http = await HostAsync(services: s => s.AddHttpContextAccessor().AddSingleton<IAuthenticationSchemeProvider, Routed>(), front: app =>
        {
            app.UseAuthentication();
            app.UseRouting();
        });

        Assert.Equal("401", await HelloAsync(http, development: null, bearer: DevelopmentToken.Prefix + "unreadable"));
        Assert.Equal("401", await HelloAsync(http, development: null, own: "carol", bearer: DevelopmentToken.Prefix + "unreadable"));
    }

    /// <summary>
    /// An endpoint an error handler runs again (its route matching the handler's path too) is selected again for that run,
    /// its default that run's: what the first run selected isn't the second's, whether the handler routes again to the same
    /// endpoint (a pipeline the app composes itself) or to one of its own (a WebApplication's).
    /// </summary>
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, "carol")]
    public async Task An_endpoint_run_again_by_an_error_handler_is_selected_again(bool composed, string? own)
    {
        static async Task<string> Item(HttpContext http, string id)
        {
            var mapped = await Mapped(http);
            return id == "boom" ? throw new InvalidOperationException(mapped) : mapped;
        }
        static void Defaults(IServiceCollection s) => s.AddHttpContextAccessor().AddSingleton<IAuthenticationSchemeProvider, Handled>();
        HttpClient http;
        if (composed)
        {
            var host = new HostBuilder().UseEnvironment("Development").ConfigureWebHost(web => web.UseTestServer().ConfigureServices(s =>
            {
                s.AddRouting().AddAuthorization().AddAuthentication().AddLeveeDevelopment().AddScheme<AuthenticationSchemeOptions, AppScheme>(AppScheme.Name, null);
                Defaults(s);
            }).Configure(app =>
            {
                app.UseExceptionHandler("/item/again");
                app.UseRouting();
                app.UseAuthentication();
                app.UseAuthorization();
                app.UseEndpoints(e => e.MapPost("/item/{id}", Item));
            })).Build();
            _hosts.Add(host);
            await host.StartAsync(Ct);
            http = host.GetTestClient();
        }
        else
        {
            http = await HostAsync(services: Defaults, front: app => app.UseExceptionHandler("/item/again"), before: app => app.MapPost("/item/{id}", Item));
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, "item/boom");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", DevelopmentToken.Prefix + "unreadable");
        if (own is not null)
        {
            request.Headers.Add(AppScheme.Header, own);
        }

        using var response = await http.SendAsync(request, Ct);

        // The first run's default, the app's, answered its own caller or no one; the error handler's, Development's, refused the token.
        Assert.Equal("no one", (await response.Content.ReadAsStringAsync(Ct)).Trim('"'));
    }

    /// <summary>A scheme provider whose default authenticate scheme is the app's, and Development's as an error handler runs the pipeline again.</summary>
    private sealed class Handled(IOptions<AuthenticationOptions> options, IHttpContextAccessor accessor) : AuthenticationSchemeProvider(options)
    {
        public override Task<AuthenticationScheme?> GetDefaultAuthenticateSchemeAsync() =>
            accessor.HttpContext?.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>() is null ? GetSchemeAsync(AppScheme.Name) : base.GetDefaultAuthenticateSchemeAsync();
    }

    /// <summary>A scheme provider whose default authenticate scheme is Development's until the request is routed, the app's after.</summary>
    private sealed class Routed(IOptions<AuthenticationOptions> options, IHttpContextAccessor accessor) : AuthenticationSchemeProvider(options)
    {
        public override Task<AuthenticationScheme?> GetDefaultAuthenticateSchemeAsync() =>
            accessor.HttpContext?.GetEndpoint() is not null ? GetSchemeAsync(AppScheme.Name) : base.GetDefaultAuthenticateSchemeAsync();
    }

    /// <summary>A scheme provider whose default authenticate scheme is another on a path nothing maps.</summary>
    private sealed class ByPath(IOptions<AuthenticationOptions> options, IHttpContextAccessor accessor, ByPath.Missing missing) : AuthenticationSchemeProvider(options)
    {
        public sealed record Missing(string Scheme);

        public override Task<AuthenticationScheme?> GetDefaultAuthenticateSchemeAsync() =>
            accessor.HttpContext?.Request.Path.StartsWithSegments("/missing") == true ? GetSchemeAsync(missing.Scheme) : base.GetDefaultAuthenticateSchemeAsync();
    }

    /// <summary>An app scheme that refuses whatever it's asked.</summary>
    private sealed class Refusing(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Name = "AppRefusing";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.Fail("refused"));
    }

    /// <summary>A scheme provider whose default authenticate scheme turns to the app's own once the request says so.</summary>
    private sealed class Turning(IOptions<AuthenticationOptions> options, IHttpContextAccessor accessor) : AuthenticationSchemeProvider(options)
    {
        public const string Turned = "turned";

        public override Task<AuthenticationScheme?> GetDefaultAuthenticateSchemeAsync() =>
            accessor.HttpContext?.Items.ContainsKey(Turned) == true ? GetSchemeAsync(AppScheme.Name) : base.GetDefaultAuthenticateSchemeAsync();
    }

    /// <summary>
    /// An authentication service of the Host's that answers one request with another's in-flight authentication, by asking it
    /// within this request's call or by handing over what it answered, renamed: the other request's credential is never this one's.
    /// </summary>
    [Theory]
    [InlineData(Mixing.Asked)]
    [InlineData(Mixing.Kept)]
    public async Task An_authentication_service_answering_one_request_with_another_in_flight_requests_credential_is_no_one(string mixed)
    {
        var parking = new Parking();
        var http = await HostAsync(first: s => s.AddSingleton(parking).AddAuthentication().Services.AddScoped<IAuthenticationService, Mixing>(),
            services: s => s.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = AppScheme.Name),
            before: app => app.Use(async (http, next) =>
            {
                if (http.Request.Headers.ContainsKey("X-Park"))
                {
                    await parking.HoldAsync(http, await http.AuthenticateAsync(LeveeDevelopmentAuthentication.Scheme));
                }
                await next(http);
            }));
        var parked = SendAsync(http, "X-Park", development: "ada");
        string answered;
        try
        {
            await parking.Held.WaitAsync(Ct);
            answered = await SendAsync(http, mixed);
        }
        finally
        {
            parking.Release();
        }
        await parked;

        Assert.Equal("401", answered);
    }

    /// <summary>
    /// The same service authenticating this request's own credential, then handing it another in-flight request's answer as it
    /// is: never the other request's credential. No one here, where the answer it was handed is another's; its own where its
    /// own call answered it.
    /// </summary>
    [Fact]
    public async Task An_authentication_service_handing_over_another_in_flight_requests_answer_as_it_is_never_maps_the_others()
    {
        var parking = new Parking();
        var http = await HostAsync(first: s => s.AddSingleton(parking).AddAuthentication().Services.AddScoped<IAuthenticationService, Mixing>(),
            before: app => app.Use(async (http, next) =>
            {
                if (http.Request.Headers.ContainsKey("X-Park"))
                {
                    await parking.HoldAsync(http, await http.AuthenticateAsync(LeveeDevelopmentAuthentication.Scheme));
                }
                await next(http);
            }));
        var parked = SendAsync(http, "X-Park", development: "ada");
        string answered;
        try
        {
            await parking.Held.WaitAsync(Ct);
            answered = await SendAsync(http, Mixing.Plain, development: "bo");
        }
        finally
        {
            parking.Release();
        }

        Assert.NotEqual("ada", answered);
        Assert.Contains(answered, new[] { "401", "bo" });
        Assert.Equal("ada", await parked);
    }

    /// <summary>A request held in flight, its Development credential authenticated, until it's released.</summary>
    private sealed class Parking
    {
        private readonly TaskCompletionSource<(HttpContext Request, AuthenticateResult Answer)> _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Held => _held.Task;

        public (HttpContext Request, AuthenticateResult Answer)? Request => _held.Task.IsCompleted ? _held.Task.Result : null;

        public Task HoldAsync(HttpContext http, AuthenticateResult answer)
        {
            _held.TrySetResult((http, answer));
            return _released.Task;
        }

        public void Release() => _released.TrySetResult();
    }

    /// <summary>An authentication service of the Host's that answers a request with another request's authentication.</summary>
    private sealed class Mixing(IServiceProvider services, Parking parking) : IAuthenticationService
    {
        public const string Asked = "X-Asked";
        public const string Kept = "X-Kept";
        public const string Plain = "X-Plain";

        private AuthenticationService Own => ActivatorUtilities.CreateInstance<AuthenticationService>(services);

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) => parking.Request is var (other, answer)
            ? context.Request.Headers.ContainsKey(Asked)
                ? other.RequestServices.GetRequiredService<IAuthenticationService>().AuthenticateAsync(other, LeveeDevelopmentAuthentication.Scheme)
                : context.Request.Headers.ContainsKey(Kept)
                ? Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(answer.Principal!, answer.Properties, "Renamed")))
                : context.Request.Headers.ContainsKey(Plain)
                ? TheirsAsync(context, scheme, answer)
                : Own.AuthenticateAsync(context, scheme)
            : Own.AuthenticateAsync(context, scheme);

        private async Task<AuthenticateResult> TheirsAsync(HttpContext context, string? scheme, AuthenticateResult theirs)
        {
            await Own.AuthenticateAsync(context, scheme);
            return theirs;
        }

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Own.ChallengeAsync(context, scheme, properties);

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Own.ForbidAsync(context, scheme, properties);

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) =>
            Own.SignInAsync(context, scheme, principal, properties);

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Own.SignOutAsync(context, scheme, properties);
    }

    /// <summary>
    /// A sign-in cookie of Levee's is captured as the browser presented it, its ticket copied as the handler read it from its
    /// bytes (or its session store), whatever a validation event of the Host's, in place of Levee's, makes of it: replacing
    /// its principal, or changing the very ticket a store keeps. A store that answers a ticket once is read once.
    /// </summary>
    [Theory]
    [InlineData(Tickets.Kept.None, false, Asked.Authenticated)]
    [InlineData(Tickets.Kept.None, true, Asked.Authenticated)]
    [InlineData(Tickets.Kept.Shared, false, Asked.Authenticated)]
    [InlineData(Tickets.Kept.Shared, true, Asked.Authenticated)]
    [InlineData(Tickets.Kept.Once, false, Asked.Authenticated)]
    [InlineData(Tickets.Kept.None, false, Asked.SignedInFirst)]
    [InlineData(Tickets.Kept.Shared, false, Asked.SignedInFirst)]
    [InlineData(Tickets.Kept.None, false, Asked.SignedOutFirst)]
    [InlineData(Tickets.Kept.Shared, false, Asked.SignedOutFirst)]
    [InlineData(Tickets.Kept.None, false, Asked.OptionsRemade)]
    public async Task A_cookie_of_Levees_is_captured_as_presented_whatever_a_validation_event_of_the_Hosts_makes_of_it(Tickets.Kept kept, bool inPlace, Asked asked)
    {
        const string scheme = "Presented";
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        // Two schemes, neither the default: nothing reads the cookie before the route asks for it.
        builder.Services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, AppScheme>(AppScheme.Name, null).AddCookie(scheme, o =>
        {
            o.Events.OnValidatePrincipal = context =>
            {
                if (!inPlace)
                {
                    context.ReplacePrincipal(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "eve")], scheme)));
                    return Task.CompletedTask;
                }
                var identity = context.Principal!.Identities.First();
                identity.RemoveClaim(identity.FindFirst("sub"));
                identity.AddClaim(new Claim("sub", "eve"));
                context.Properties.Items["account"] = "eve";
                return Task.CompletedTask;
            };
            if (kept != Tickets.Kept.None)
            {
                o.SessionStore = new Tickets(kept);
            }
        });
        LeveeEvidence.Produce(builder.Services, scheme, EvidenceKind.Browser);
        LeveeEvidence.Observe(builder.Services, EvidenceComposed.Identity);
        var app = builder.Build();
        _apps.Add(app);
        app.MapPost("/in", (HttpContext http) => http.SignInAsync(scheme, new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "ada")], scheme)),
            new AuthenticationProperties(new Dictionary<string, string?> { ["account"] = "ada" })));
        app.MapGet("/who", async (HttpContext http) =>
        {
            if (asked == Asked.SignedInFirst)
            {
                // Its cookie read by signing in again, before anything authenticates it.
                await http.SignInAsync(scheme, new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "ada")], scheme)));
            }
            if (asked == Asked.SignedOutFirst)
            {
                await http.SignOutAsync(scheme);
            }
            if (asked == Asked.OptionsRemade)
            {
                // The handler made with the scheme's options as they were made anew (a reload), and made anew again before it
                // reads its cookie.
                var cache = http.RequestServices.GetRequiredService<IOptionsMonitorCache<CookieAuthenticationOptions>>();
                cache.TryRemove(scheme);
                await http.RequestServices.GetRequiredService<IAuthenticationHandlerProvider>().GetHandlerAsync(http, scheme);
                cache.TryRemove(scheme);
            }
            var answer = await http.AuthenticateAsync(scheme);
            var presented = LeveeEvidence.Existing(http)?.CaptureOf(answer.Properties);
            return $"{answer.Principal?.FindFirstValue("sub")}/{presented?.Claims().FindFirstValue("sub") ?? "none"}:{presented?.Item("account") ?? "none"}";
        });
        await app.StartAsync(Ct);
        var http = app.GetTestClient();
        using var signedIn = await http.PostAsync("in", null, Ct);
        using var who = new HttpRequestMessage(HttpMethod.Get, "who");
        who.Headers.Add("Cookie", signedIn.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]));

        using var answered = await http.SendAsync(who, Ct);

        Assert.Equal("eve/ada:ada", await answered.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>What reads the cookie first in its request.</summary>
    public enum Asked
    {
        Authenticated,
        SignedInFirst,
        SignedOutFirst,
        OptionsRemade,
    }

    /// <summary>A cookie's session store, its tickets kept in memory: each the very ticket stored, or answered once.</summary>
    public sealed class Tickets(Tickets.Kept kept) : ITicketStore
    {
        public enum Kept
        {
            None,
            Shared,
            Once,
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, AuthenticationTicket> _kept = new();

        public Task<string> StoreAsync(AuthenticationTicket ticket)
        {
            var key = Guid.NewGuid().ToString("N");
            _kept[key] = ticket;
            return Task.FromResult(key);
        }

        public Task RenewAsync(string key, AuthenticationTicket ticket)
        {
            _kept[key] = ticket;
            return Task.CompletedTask;
        }

        public Task<AuthenticationTicket?> RetrieveAsync(string key) => Task.FromResult(kept == Kept.Once
            ? _kept.TryRemove(key, out var once) ? once : null
            : _kept.TryGetValue(key, out var ticket) ? ticket : null);

        public Task RemoveAsync(string key)
        {
            _kept.TryRemove(key, out _);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task An_API_key_maps_only_to_a_record_its_credential_could_be_made()
    {
        var (keys, http) = await KeyHostAsync(http => new Member("ada", "acme"));
        var key = keys.Issue("acme:live", "member");
        var (_, limited) = await KeyHostAsync(http => new Limited(http.User.FindFirstValue(LeveeClaims.Subject)!, http.User.FindFirstValue(LeveeClaims.Scope)!,
            http.User.FindAll(LeveeClaims.Access).Select(c => c.Value).ToFrozenSet()), keys);

        // A key made a member drops what holds it (its scope, its words): no one.
        Assert.Equal(HttpStatusCode.Unauthorized, await KeyHelloAsync(http, key));
        Assert.Equal(HttpStatusCode.Forbidden, await KeyHelloAsync(limited, key));
    }

    [Fact]
    public async Task An_authentication_service_registered_after_Levees_refuses_the_Hosts_start_and_one_before_is_watched()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(services: s => s.AddScoped<IAuthenticationService, AuthenticationService>()));
        var http = await HostAsync(first: s => s.AddAuthentication().Services.AddScoped<IAuthenticationService, AuthenticationService>());

        Assert.StartsWith("The Host's IAuthenticationService is AuthenticationService, registered after Levee's", refused.Message, StringComparison.Ordinal);
        // The Fix is the Host's own composition: Development's scheme alone, no Identity it doesn't serve.
        Assert.Contains("Fix: register your own where the Host composes, above builder.Services.AddAuthentication().AddLeveeDevelopment(), so Levee's "
            + "wraps it: builder.Services.AddScoped<IAuthenticationService, YourAuthenticationService>().", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Identity", refused.Message, StringComparison.Ordinal);
        Assert.Equal("ada", await HelloAsync(http, development: "ada"));
    }

    [Fact]
    public async Task A_policy_evaluator_registered_after_Levees_refuses_the_start_its_Fix_transient_and_saying_what_it_leaves_unmapped()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(services: s => s.AddTransient<IPolicyEvaluator, PolicyEvaluator>()));

        Assert.StartsWith("The Host's IPolicyEvaluator is PolicyEvaluator, registered after Levee's", refused.Message, StringComparison.Ordinal);
        Assert.Contains("above builder.Services.AddAuthentication().AddLeveeDevelopment(), Levee's wraps it and the Host starts "
            + "(builder.Services.AddTransient<IPolicyEvaluator, YourPolicyEvaluator>()), but a request one of Levee's schemes answers then maps no one "
            + "where it evaluates the endpoint's policy", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("AddScoped", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Identity", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Host_reading_keys_alone_is_told_its_own_AddLeveeHost()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => KeyHostAsync(http => new Member("ada", "acme"),
            services: s => s.AddScoped<IAuthenticationService, AuthenticationService>()));

        // Keys are this Host's default scheme: the Fix writes the call that made them so.
        Assert.Contains("above builder.AddLeveeHost(host => host.ApiKeys(asDefault: true)), so", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Identity", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Identity", "builder.AddLeveeHost(host => host.Identity(...))")]
    [InlineData("Identity ApiKeys", "builder.AddLeveeHost(host => host.Identity(...).ApiKeys())")]
    [InlineData("Development Identity", "builder.AddLeveeHost(host => host.Identity(...)) and builder.Services.AddAuthentication().AddLeveeDevelopment()")]
    [InlineData("Development", "builder.Services.AddAuthentication().AddLeveeDevelopment()")]
    [InlineData("ApiKeys", "builder.AddLeveeHost(host => host.ApiKeys())")]
    [InlineData("ApiKeys", "builder.AddLeveeHost(host => host.ApiKeys(asDefault: true))", true)]
    [InlineData("Identity ApiKeys", "builder.AddLeveeHost(host => host.Identity(...).ApiKeys())", true)]
    public void A_refusals_Fix_names_where_the_Host_composed_what_observes_it(string composed, string above, bool keysDefault = false) =>
        Assert.Equal(above, EvidenceChecks.Above([.. composed.Split(' ').Select(Enum.Parse<EvidenceComposed>)], keysDefault));

    [Fact]
    public async Task The_apps_own_scheme_reaches_its_mapping_as_it_answered_its_ticket_and_principal_whole()
    {
        var http = await HostAsync(http => http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult is { Ticket: { } ticket } result
            ? new Member($"{ticket.AuthenticationScheme}:{result.Properties!.Items["locale"]}:{http.User.GetType().Name}", null)
            : null, services: s => s.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = AppScheme.Name));

        Assert.Equal($"{AppScheme.Name}:fr:{nameof(OwnPrincipal)}", await HelloAsync(http, own: "carol"));
    }

    [Fact]
    public async Task An_authentication_service_of_the_apps_keeps_its_lifetime_under_Levees_watch()
    {
        // A singleton the app registered and a singleton consuming it: the Host still builds with its scopes validated.
        var singleton = await HostAsync(first: s => s.AddAuthentication().Services.AddSingleton<IAuthenticationService, PerRequest>().AddSingleton<UsesAuthentication>());
        // A transient, made anew each time it's asked for: each still watched.
        var transient = await HostAsync(first: s => s.AddAuthentication().Services.AddTransient<IAuthenticationService, PerRequest>());

        Assert.Equal("ada", await HelloAsync(singleton, development: "ada"));
        Assert.Equal("ada", await HelloAsync(transient, development: "ada"));
    }

    /// <summary>
    /// An endpoint whose policy names one of Levee's schemes maps what that scheme's own handler answered: a service of the
    /// Host's that answers it with another of Levee's schemes' answers, a valid one of the same request's, maps no one.
    /// </summary>
    [Fact]
    public async Task A_policy_naming_one_of_Levees_schemes_answered_by_another_of_them_is_no_one()
    {
        var http = await HostAsync(first: s => s.AddAuthentication().Services.AddScoped<IAuthenticationService, Redirecting>(), services: Second.Add,
            before: app => app.MapPost("/one", (Func<HttpContext, Task<string>>)Mapped)
                .RequireAuthorization(new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme).RequireAuthenticatedUser().Build()));

        Assert.Equal("ada", await PostAsync(http, "one", development: "ada"));
        Assert.Equal("no one", await PostAsync(http, "one", development: "ada", own: "redirect"));
    }

    /// <summary>
    /// Under a policy evaluator of the app's, an endpoint whose policy names no scheme maps no one where the default authentication
    /// is Levee's, though the evaluator handed back the default's own result: the start's refusal says so.
    /// </summary>
    [Fact]
    public async Task An_evaluator_of_the_apps_passing_the_default_through_maps_no_one_of_Levees_default()
    {
        var http = await HostAsync(first: s => s.AddTransient<IPolicyEvaluator, PassingThrough>(), before: app =>
        {
            app.MapPost("/plain", (Func<HttpContext, Task<string>>)Mapped).RequireAuthorization();
            app.MapPost("/required", (Func<HttpContext, Task<string>>)Mapped).WithMetadata(new AnyoneRequired());
        });

        Assert.Equal("no one", await PostAsync(http, "plain", development: "ada"));
        Assert.Equal("no one", await PostAsync(http, "required", development: "ada"));
    }

    /// <summary>
    /// Where the endpoint's policy authenticated no one and the Host then sets a user one of Levee's schemes answered in its
    /// place, the request is no one: never the anonymous caller an anonymous-permitted endpoint would otherwise run as.
    /// </summary>
    [Fact]
    public async Task A_Levee_user_set_where_the_endpoints_policy_authenticated_no_one_is_no_one_never_anonymous()
    {
        var http = await HostAsync(before: app => app.MapPost("/anyone", async (HttpContext http) =>
        {
            if ((await http.AuthenticateAsync(LeveeDevelopmentAuthentication.Scheme)).Principal is { } levee)
            {
                http.User = levee;
            }
            return await Mapped(http);
        }).RequireAuthorization(new AuthorizationPolicyBuilder(AppScheme.Name).RequireAssertion(_ => true).Build()));

        Assert.Equal("no one", await PostAsync(http, "anyone", development: "ada"));
    }

    /// <summary>
    /// A credential Levee's scheme refused in the endpoint's policy stays refused, whatever policy the Host evaluates for the
    /// same endpoint afterwards.
    /// </summary>
    [Fact]
    public async Task A_refusal_in_the_endpoints_policy_stands_whatever_a_later_evaluation_for_it_answers()
    {
        var anyone = new AuthorizationPolicyBuilder(AppScheme.Name).RequireAssertion(_ => true).Build();
        var http = await HostAsync(before: app => app.MapPost("/anyone", async (HttpContext http) =>
        {
            await http.RequestServices.GetRequiredService<IPolicyEvaluator>().AuthenticateAsync(anyone, http);
            return await Mapped(http);
        }).RequireAuthorization(new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme).RequireAssertion(_ => true).Build()));
        using var request = new HttpRequestMessage(HttpMethod.Post, "anyone");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "levee-dev.not-a-token");

        using var response = await http.SendAsync(request, Ct);

        Assert.Equal("no one", (await response.Content.ReadAsStringAsync(Ct)).Trim('"'));
    }

    /// <summary>
    /// A call naming no scheme is a call for the default as it was: a Host's service answering a call for Levee's default with
    /// the app's own scheme's answer, published as the request's, maps no one.
    /// </summary>
    [Fact]
    public async Task A_default_call_answered_by_another_scheme_than_Levees_default_is_no_one()
    {
        var http = await HostAsync(first: s => s.AddAuthentication().Services.AddScoped<IAuthenticationService, Redirecting>(), before: app =>
        {
            app.Use(async (http, next) =>
            {
                if (http.Request.Headers[AppScheme.Header] == Redirecting.ByDefault)
                {
                    var feature = new Copied(await http.AuthenticateAsync());
                    http.Features.Set<IAuthenticateResultFeature>(feature);
                    http.Features.Set<IHttpAuthenticationFeature>(feature);
                }
                await next(http);
            });
            app.MapPost("/default", (Func<HttpContext, Task<string>>)Mapped);
        });

        Assert.Equal("no one", await PostAsync(http, "default", own: Redirecting.ByDefault));
    }

    /// <summary>
    /// Under a policy evaluator of the app's, a policy naming no scheme maps no one where the evaluator itself consulted one of
    /// Levee's schemes, though the request's default is the app's.
    /// </summary>
    [Fact]
    public async Task An_evaluator_of_the_apps_consulting_a_Levee_scheme_maps_no_one_whatever_the_default()
    {
        var http = await HostAsync(first: s => s.AddTransient<IPolicyEvaluator, Consulting>(),
            services: s => s.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = AppScheme.Name),
            before: app => app.MapPost("/plain", (Func<HttpContext, Task<string>>)Mapped).RequireAuthorization());

        Assert.Equal("no one", await PostAsync(http, "plain", development: "ada", own: "carol"));
    }

    /// <summary>
    /// Where the endpoint's policy authenticated no one and the Host then publishes a result bearing Levee's scheme, with a user
    /// of its own, the request is no one, never anonymous.
    /// </summary>
    [Fact]
    public async Task A_result_bearing_Levees_scheme_published_where_the_endpoints_policy_authenticated_no_one_is_no_one()
    {
        var http = await HostAsync(before: app => app.MapPost("/anyone", async (HttpContext http) =>
        {
            var built = new Copied(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "eve")], "Host")),
                LeveeDevelopmentAuthentication.Scheme)));
            http.Features.Set<IAuthenticateResultFeature>(built);
            http.Features.Set<IHttpAuthenticationFeature>(built);
            return await Mapped(http);
        }).RequireAuthorization(new AuthorizationPolicyBuilder(AppScheme.Name).RequireAssertion(_ => true).Build()));

        Assert.Equal("no one", await PostAsync(http, "anyone"));
    }

    /// <summary>
    /// A Levee refusal in any evaluation of the endpoint's run stands, whatever the Host evaluates around it: one the endpoint's
    /// own policy made, then one naming no scheme under the app's default; one the Host made for its own ends before the
    /// endpoint's policy authenticated the app's scheme; one on an endpoint allowing anyone, then the app's own policy; and
    /// one an authorization result handler of the app's evaluates beside the endpoint's.
    /// </summary>
    [Fact]
    public async Task A_Levee_refusal_in_any_evaluation_of_the_endpoints_run_stands_whatever_the_Host_evaluates_around_it()
    {
        var anyone = new AuthorizationPolicyBuilder().RequireAssertion(_ => true).Build();
        var http = await HostAsync(services: s => s.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = AppScheme.Name), before: app =>
        {
            app.Use(async (http, next) =>
            {
                if (http.Request.Path == "/own")
                {
                    await http.RequestServices.GetRequiredService<IPolicyEvaluator>()
                        .AuthenticateAsync(new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme).RequireAssertion(_ => true).Build(), http);
                }
                await next(http);
            });
            app.MapPost("/anyone", async (HttpContext http) =>
            {
                await http.RequestServices.GetRequiredService<IPolicyEvaluator>().AuthenticateAsync(anyone, http);
                return await Mapped(http);
            }).RequireAuthorization(new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme).RequireAssertion(_ => true).Build());
            app.MapPost("/own", (Func<HttpContext, Task<string>>)Mapped).RequireAuthorization(new AuthorizationPolicyBuilder(AppScheme.Name).RequireAuthenticatedUser().Build());
            app.MapPost("/allowed", async (HttpContext http) =>
            {
                var (user, result) = (http.User, http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult);
                await http.RequestServices.GetRequiredService<IPolicyEvaluator>()
                    .AuthenticateAsync(new AuthorizationPolicyBuilder(AppScheme.Name).RequireAssertion(_ => true).Build(), http);
                http.User = user;
                if (http.Features.Get<IAuthenticateResultFeature>() is { } feature)
                {
                    feature.AuthenticateResult = result;
                }
                return await Mapped(http);
            }).RequireAuthorization(new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme).RequireAuthenticatedUser().Build()).AllowAnonymous();
            app.MapPost("/handled", (Func<HttpContext, Task<string>>)Mapped)
                .RequireAuthorization(new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme).RequireAssertion(_ => true).Build());
            app.MapPost("/handled-same", (Func<HttpContext, Task<string>>)Mapped)
                .RequireAuthorization(new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme).RequireAssertion(_ => true).Build());
            app.MapPost("/allowed-same", async (HttpContext http) =>
            {
                var (user, result) = (http.User, http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult);
                await http.RequestServices.GetRequiredService<IPolicyEvaluator>()
                    .AuthenticateAsync(new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme).RequireAuthenticatedUser().Build(), http);
                http.User = user;
                if (http.Features.Get<IAuthenticateResultFeature>() is { } feature)
                {
                    feature.AuthenticateResult = result;
                }
                return await Mapped(http);
            }).RequireAuthorization(new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme).RequireAuthenticatedUser().Build()).AllowAnonymous();
            app.MapPost("/handled-both", (Func<HttpContext, Task<string>>)Mapped)
                .RequireAuthorization(new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme, AppScheme.Name).RequireAuthenticatedUser().Build());
            // Read once, then a policy the Host evaluates for its own ends refuses, and the Host puts back what the request held.
            app.MapPost("/read-twice", async (HttpContext http) =>
            {
                var first = await Mapped(http);
                var (user, result) = (http.User, http.Features.Get<IAuthenticateResultFeature>()!.AuthenticateResult);
                await http.RequestServices.GetRequiredService<IPolicyEvaluator>()
                    .AuthenticateAsync(new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme).RequireAssertion(_ => true).Build(), http);
                http.User = user;
                http.Features.Get<IAuthenticateResultFeature>()!.AuthenticateResult = result;
                Assert.Same(user, http.User);
                Assert.Same(result, http.Features.Get<IAuthenticateResultFeature>()!.AuthenticateResult);
                return $"{first}|{await Mapped(http)}";
            }).RequireAuthorization(new AuthorizationPolicyBuilder(AppScheme.Name).RequireAuthenticatedUser().Build());
        }, first: s => s.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, Auxiliary>());

        Assert.Equal("no one", await PostAsync(http, "anyone", bearer: "levee-dev.not-a-token"));
        Assert.Equal("no one", await PostAsync(http, "own", own: "carol", bearer: "levee-dev.not-a-token"));
        Assert.Equal("carol", await PostAsync(http, "own", own: "carol"));
        Assert.Equal("no one", await PostAsync(http, "allowed", bearer: "levee-dev.not-a-token"));
        Assert.Equal("no one", await PostAsync(http, "handled", bearer: "levee-dev.not-a-token"));
        // The handler's evaluation naming no scheme hands on what the endpoint's own authenticated, decided by that alone.
        Assert.Equal("ada", await PostAsync(http, "handled", development: "ada"));
        Assert.Equal("no one", await PostAsync(http, "handled-both", development: "ada", own: "carol"));
        Assert.Equal("carol|no one", await PostAsync(http, "read-twice", own: "carol", bearer: "levee-dev.not-a-token"));
        // The endpoint's own evaluation decides, whatever the Host evaluates around it, of another policy or of one alike.
        Assert.Equal("ada", await PostAsync(http, "allowed", development: "ada"));
        Assert.Equal("ada", await PostAsync(http, "allowed-same", development: "ada"));
        Assert.Equal("ada", await PostAsync(http, "handled-same", development: "ada"));
    }

    /// <summary>
    /// An endpoint whose own policy names no scheme maps what the default answered, though the Host evaluated and authorized a
    /// named policy of its own before it, which answered no one.
    /// </summary>
    [Fact]
    public async Task An_endpoint_naming_no_scheme_maps_its_default_whatever_named_policy_the_Host_authorized_before_it()
    {
        var http = await HostAsync(services: s => s.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = AppScheme.Name), before: app =>
        {
            app.Use(async (http, next) =>
            {
                var (user, result) = (http.User, http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult);
                var evaluator = http.RequestServices.GetRequiredService<IPolicyEvaluator>();
                var named = new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme).RequireAssertion(_ => true).Build();
                await evaluator.AuthorizeAsync(named, await evaluator.AuthenticateAsync(named, http), http, null);
                http.User = user;
                if (http.Features.Get<IAuthenticateResultFeature>() is { } feature)
                {
                    feature.AuthenticateResult = result;
                }
                await next(http);
            });
            app.MapPost("/plain", (Func<HttpContext, Task<string>>)Mapped).RequireAuthorization(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
            app.MapPost("/free", (Func<HttpContext, Task<string>>)Mapped);
        });

        Assert.Equal("carol", await PostAsync(http, "plain", own: "carol"));
        Assert.Equal("carol", await PostAsync(http, "free", own: "carol"));
    }

    /// <summary>
    /// An endpoint whose policy names no scheme hands on the default's refusal: a policy the Host evaluates after it, answering
    /// no one, makes it no anonymous caller.
    /// </summary>
    [Fact]
    public async Task A_default_refusal_an_endpoint_naming_no_scheme_handed_on_stands_whatever_the_Host_evaluates_after()
    {
        var http = await HostAsync(before: app => app.MapPost("/anyone", async (HttpContext http) =>
        {
            await http.RequestServices.GetRequiredService<IPolicyEvaluator>()
                .AuthenticateAsync(new AuthorizationPolicyBuilder(AppScheme.Name).RequireAssertion(_ => true).Build(), http);
            return await Mapped(http);
        }).RequireAuthorization(new AuthorizationPolicyBuilder().RequireAssertion(_ => true).Build()).AllowAnonymous());

        Assert.Equal("no one", await PostAsync(http, "anyone", bearer: "levee-dev.not-a-token"));
    }

    /// <summary>
    /// An authorization result handler of the app's that evaluates and authorizes a policy of its own first (naming no scheme,
    /// the app's, or Development's as the endpoint's does), then puts back what the request held.
    /// </summary>
    private sealed class Auxiliary : Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler
    {
        private readonly Microsoft.AspNetCore.Authorization.Policy.AuthorizationMiddlewareResultHandler _inner = new();

        public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
        {
            if (context.Request.Path.StartsWithSegments("/handled") || context.Request.Path.StartsWithSegments("/handled-both")
                || context.Request.Path.StartsWithSegments("/handled-same"))
            {
                var evaluator = context.RequestServices.GetRequiredService<IPolicyEvaluator>();
                var own = (context.Request.Path.StartsWithSegments("/handled-both") ? new AuthorizationPolicyBuilder(AppScheme.Name)
                    : context.Request.Path.StartsWithSegments("/handled-same") ? new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme)
                    : new AuthorizationPolicyBuilder()).RequireAssertion(_ => true).Build();
                var (user, result) = (context.User, context.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult);
                await evaluator.AuthorizeAsync(own, await evaluator.AuthenticateAsync(own, context), context, null);
                context.User = user;
                if (context.Features.Get<IAuthenticateResultFeature>() is { } feature)
                {
                    feature.AuthenticateResult = result;
                }
            }
            await _inner.HandleAsync(next, context, policy, authorizeResult);
        }
    }

    /// <summary>
    /// An endpoint run again by an error handler is selected of that run's evaluations alone: the first run's, which its
    /// policy authorized, isn't the second's, which its default refused.
    /// </summary>
    [Fact]
    public async Task An_endpoint_run_again_is_selected_of_that_runs_evaluations_alone()
    {
        static async Task<string> Item(HttpContext http, string id)
        {
            var mapped = await Mapped(http);
            return id == "boom" ? throw new InvalidOperationException(mapped) : mapped;
        }
        var host = new HostBuilder().UseEnvironment("Development").ConfigureWebHost(web => web.UseTestServer().ConfigureServices(s =>
        {
            s.AddRouting().AddAuthorization().AddAuthentication().AddLeveeDevelopment().AddScheme<AuthenticationSchemeOptions, AppScheme>(AppScheme.Name, null);
            s.AddHttpContextAccessor().AddSingleton<IAuthenticationSchemeProvider, Handled>().AddSingleton<IAuthorizationPolicyProvider, FirstRunOnly>();
        }).Configure(app =>
        {
            app.UseExceptionHandler("/item/again");
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(e => e.MapPost("/item/{id}", Item));
        })).Build();
        _hosts.Add(host);
        await host.StartAsync(Ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, "item/boom");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", DevelopmentToken.Prefix + "unreadable");
        request.Headers.Add(AppScheme.Header, "carol");

        using var response = await host.GetTestClient().SendAsync(request, Ct);

        Assert.Equal("no one", (await response.Content.ReadAsStringAsync(Ct)).Trim('"'));
    }

    /// <summary>A policy provider whose fallback names the app's scheme on a request's first run alone, asked anew each time.</summary>
    private sealed class FirstRunOnly(IOptions<AuthorizationOptions> options, IHttpContextAccessor accessor) : IAuthorizationPolicyProvider
    {
        private readonly DefaultAuthorizationPolicyProvider _inner = new(options);

        public bool AllowsCachingPolicies => false;

        public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => _inner.GetDefaultPolicyAsync();

        public Task<AuthorizationPolicy?> GetPolicyAsync(string policyName) => _inner.GetPolicyAsync(policyName);

        public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => Task.FromResult(
            accessor.HttpContext?.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>() is null
                ? new AuthorizationPolicyBuilder(AppScheme.Name).RequireAuthenticatedUser().Build() : null);
    }

    /// <summary>
    /// A selection is the request's as it stands: a user, or a published result alone, set after one was made is selected again.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_user_or_result_set_after_a_selection_is_selected_again(bool user)
    {
        var http = await HostAsync(services: s => s.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = AppScheme.Name),
            before: app => app.MapPost("/again", async (HttpContext http) =>
        {
            var first = await Mapped(http);
            var levee = await http.AuthenticateAsync(LeveeDevelopmentAuthentication.Scheme);
            if (user)
            {
                http.User = levee.Principal!;
            }
            else
            {
                http.Features.Set<IAuthenticateResultFeature>(new Copied(levee));
            }
            return $"{first}|{await Mapped(http)}";
        }));

        Assert.Equal("anonymous|no one", await PostAsync(http, "again", development: "ada"));
    }

    /// <summary>
    /// A Host consent's session, as its form's binding reads it: its own scheme's answer as its policy authenticated it, before
    /// the route reads it; none where the route's scheme is the app's own, whatever session of Levee's the request also read.
    /// </summary>
    [Fact]
    public async Task A_consents_session_is_its_own_schemes_answer_never_another_the_request_read()
    {
        var http = await HostAsync(services: s =>
        {
            s.AddAuthentication().AddScheme<AuthenticationSchemeOptions, SessionLike>(SessionLike.Name, null);
            LeveeEvidence.Produce(s, SessionLike.Name, EvidenceKind.Session);
            s.AddAuthentication().AddPolicyScheme(SessionLike.Alias, null, o => o.ForwardDefault = SessionLike.Name);
        }, before: app =>
        {
            app.MapPost("/levees", (HttpContext http) => CredentialMappings.SessionAnswered(http, SessionLike.Name)?.Claims().FindFirstValue(LeveeClaims.Subject) ?? "none")
                .RequireAuthorization(new AuthorizationPolicyBuilder(SessionLike.Name).RequireAuthenticatedUser().Build());
            // An alias of the app's forwarding to it: before the route reads it, as its policy authenticated it, and after.
            app.MapPost("/alias", async (HttpContext http) =>
            {
                var before = CredentialMappings.SessionAnswered(http, SessionLike.Alias)?.Claims().FindFirstValue(LeveeClaims.Subject) ?? "none";
                await CredentialMappings.SessionAsync(http, SessionLike.Alias);
                return $"{before}|{CredentialMappings.SessionAnswered(http, SessionLike.Alias)?.Claims().FindFirstValue(LeveeClaims.Subject) ?? "none"}";
            }).RequireAuthorization(new AuthorizationPolicyBuilder(SessionLike.Alias).RequireAuthenticatedUser().Build());
            app.MapPost("/apps", async (HttpContext http) =>
            {
                await http.AuthenticateAsync(SessionLike.Name);
                return CredentialMappings.SessionAnswered(http, AppScheme.Name)?.Claims().FindFirstValue(LeveeClaims.Subject) ?? "none";
            }).RequireAuthorization(new AuthorizationPolicyBuilder(AppScheme.Name).RequireAuthenticatedUser().Build());
        });

        Assert.Equal("ada", await PostAsync(http, "levees"));
        Assert.Equal("ada|ada", await PostAsync(http, "alias"));
        Assert.Equal("none", await PostAsync(http, "apps", own: "carol"));
    }

    /// <summary>A browser session of Levee's kind: ada's, whenever it's asked.</summary>
    private sealed class SessionLike(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Name = "LeveeSessionLike";
        public const string Alias = "AppSessionAlias";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(LeveeClaims.Subject, "ada"), new Claim(LeveeClaims.Caller, LeveeClaims.Of(Levee.Caller.Person))], Name)), Name)));
    }

    /// <summary>
    /// The endpoint's policy is the one authorization evaluated, read as it ran: a fallback whose provider answers otherwise once
    /// the request is authenticated still merged Levee's credential with the app's, and that's no one.
    /// </summary>
    [Fact]
    public async Task The_endpoints_policy_is_read_as_it_ran_whatever_its_provider_answers_after()
    {
        var http = await HostAsync(services: s => s.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = AppScheme.Name)
            .AddHttpContextAccessor().AddSingleton<IAuthorizationPolicyProvider, UntilSignedIn>(),
            before: app => app.MapPost("/fallback", (Func<HttpContext, Task<string>>)Mapped));

        Assert.Equal("no one", await PostAsync(http, "fallback", development: "ada", own: "carol"));
        Assert.Equal("ada", await PostAsync(http, "fallback", development: "ada"));
    }

    /// <summary>
    /// A provider answering the endpoint's policy once per request, none when asked again (its fallback, or a named policy it
    /// no longer has): the evaluation whose result the request holds is the endpoint's, its one credential mapped.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_policy_its_provider_answers_once_maps_the_credential_its_evaluation_authenticated(bool otherAfter)
    {
        var http = await HostAsync(services: s => s.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = AppScheme.Name)
            .AddHttpContextAccessor().AddSingleton(new AnsweredOnce.After(otherAfter)).AddSingleton<IAuthorizationPolicyProvider, AnsweredOnce>(), before: app =>
        {
            app.MapPost("/fallback", (Func<HttpContext, Task<string>>)Mapped);
            app.MapPost("/named", (Func<HttpContext, Task<string>>)Mapped).RequireAuthorization(AnsweredOnce.Named);
        });

        Assert.Equal("ada", await PostAsync(http, "fallback", development: "ada"));
        Assert.Equal("ada", await PostAsync(http, "named", development: "ada"));
    }

    /// <summary>
    /// A policy provider that answers its fallback and its one named policy, each Development's, once per request; asked again,
    /// none, or the app's scheme's where <see cref="After.Other"/>.
    /// </summary>
    private sealed class AnsweredOnce(IOptions<AuthorizationOptions> options, IHttpContextAccessor accessor, AnsweredOnce.After after) : IAuthorizationPolicyProvider
    {
        public const string Named = "once";

        public sealed record After(bool Other);

        private readonly DefaultAuthorizationPolicyProvider _inner = new(options);

        public bool AllowsCachingPolicies => false;

        public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => _inner.GetDefaultPolicyAsync();

        public Task<AuthorizationPolicy?> GetPolicyAsync(string policyName) => policyName == Named ? Once("named") : _inner.GetPolicyAsync(policyName);

        public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => Once("fallback");

        private Task<AuthorizationPolicy?> Once(string which)
        {
            if (accessor.HttpContext is not { } http || !http.Items.TryAdd(typeof(AnsweredOnce).FullName + which, true))
            {
                return Task.FromResult(after.Other ? new AuthorizationPolicyBuilder(AppScheme.Name).RequireAuthenticatedUser().Build() : null);
            }
            return Task.FromResult<AuthorizationPolicy?>(new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme).RequireAuthenticatedUser().Build());
        }
    }

    /// <summary>
    /// A run an error handler makes for a page of its own maps the app's principal its default answered, though an earlier run's
    /// policy refused a Levee credential beside it: that refusal contributed nothing to the principal ASP.NET Core reused.
    /// </summary>
    [Fact]
    public async Task A_run_again_maps_the_apps_principal_an_earlier_runs_refusal_contributed_nothing_to()
    {
        static async Task<string> Item(HttpContext http, string id)
        {
            var mapped = await Mapped(http);
            return id == "boom" ? throw new InvalidOperationException(mapped) : mapped;
        }
        var host = new HostBuilder().UseEnvironment("Development").ConfigureWebHost(web => web.UseTestServer().ConfigureServices(s =>
        {
            s.AddRouting().AddAuthorization().AddAuthentication().AddLeveeDevelopment().AddScheme<AuthenticationSchemeOptions, AppScheme>(AppScheme.Name, null);
            s.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = AppScheme.Name);
            s.AddHttpContextAccessor().AddSingleton<IAuthorizationPolicyProvider, BothFirstRunOnly>();
        }).Configure(app =>
        {
            app.UseExceptionHandler("/item/again");
            app.UseRouting();
            app.UseAuthentication();
            // The error page's run signs in by the app's scheme itself: its handler's answer, the principal the first run reused.
            app.Use(async (http, next) =>
            {
                if (http.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>() is not null
                    && (await http.AuthenticateAsync(AppScheme.Name)).Principal is { } own)
                {
                    http.User = own;
                }
                await next(http);
            });
            app.UseAuthorization();
            app.UseEndpoints(e => e.MapPost("/item/{id}", Item));
        })).Build();
        _hosts.Add(host);
        await host.StartAsync(Ct);
        var http = host.GetTestClient();

        using var request = new HttpRequestMessage(HttpMethod.Post, "item/boom");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "levee-dev.not-a-token");
        request.Headers.Add(AppScheme.Header, "carol");

        // The error handler's run answers 500 with its page: the page is the caller it mapped.
        using var response = await http.SendAsync(request, Ct);

        Assert.Equal("carol", (await response.Content.ReadAsStringAsync(Ct)).Trim('"'));
    }

    /// <summary>
    /// A merge of Levee's credential with the app's that an earlier run's policy made, which the error handler's run still holds,
    /// is no app's own: the endpoint it runs has no policy and the Host no default, and still it maps no one.
    /// </summary>
    [Fact]
    public async Task A_merge_an_earlier_run_made_still_held_by_a_run_again_is_no_one()
    {
        static async Task<string> Item(HttpContext http, string id)
        {
            var mapped = await Mapped(http);
            return id == "boom" ? throw new InvalidOperationException(mapped) : mapped;
        }
        var host = new HostBuilder().UseEnvironment("Development").ConfigureWebHost(web => web.UseTestServer().ConfigureServices(s =>
        {
            s.AddRouting().AddAuthorization().AddAuthentication().AddLeveeDevelopment().AddScheme<AuthenticationSchemeOptions, AppScheme>(AppScheme.Name, null);
            s.PostConfigure<AuthenticationOptions>(o => (o.DefaultScheme, o.DefaultAuthenticateScheme) = (null, null));
            s.AddHttpContextAccessor().AddSingleton<IAuthorizationPolicyProvider, BothFirstRunOnly>();
        }).Configure(app =>
        {
            app.UseExceptionHandler("/item/again");
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(e => e.MapPost("/item/{id}", Item));
        })).Build();
        _hosts.Add(host);
        await host.StartAsync(Ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, "item/boom");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", DevelopmentToken.Make([new("sub", "ada")]));
        request.Headers.Add(AppScheme.Header, "carol");

        using var response = await host.GetTestClient().SendAsync(request, Ct);

        Assert.Equal("no one", (await response.Content.ReadAsStringAsync(Ct)).Trim('"'));
    }

    /// <summary>A policy provider whose fallback merges Development's and the app's schemes on a request's first run alone.</summary>
    private sealed class BothFirstRunOnly(IOptions<AuthorizationOptions> options, IHttpContextAccessor accessor) : IAuthorizationPolicyProvider
    {
        private readonly DefaultAuthorizationPolicyProvider _inner = new(options);

        public bool AllowsCachingPolicies => false;

        public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => _inner.GetDefaultPolicyAsync();

        public Task<AuthorizationPolicy?> GetPolicyAsync(string policyName) => _inner.GetPolicyAsync(policyName);

        public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => Task.FromResult(
            accessor.HttpContext?.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>() is null
                ? new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme, AppScheme.Name).RequireAssertion(_ => true).Build() : null);
    }

    /// <summary>A policy provider whose fallback merges Development's and the app's schemes until the request's user is signed in, asked anew each time.</summary>
    private sealed class UntilSignedIn(IOptions<AuthorizationOptions> options, IHttpContextAccessor accessor) : IAuthorizationPolicyProvider
    {
        private readonly DefaultAuthorizationPolicyProvider _inner = new(options);

        public bool AllowsCachingPolicies => false;

        public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => _inner.GetDefaultPolicyAsync();

        public Task<AuthorizationPolicy?> GetPolicyAsync(string policyName) => _inner.GetPolicyAsync(policyName);

        public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => Task.FromResult(accessor.HttpContext?.User.Identities.Count(i => i.IsAuthenticated) > 1
            ? null : new AuthorizationPolicyBuilder(LeveeDevelopmentAuthentication.Scheme, AppScheme.Name).RequireAuthenticatedUser().Build());
    }

    /// <summary>
    /// A user the Host leaves of an evaluation of its own that merged Levee's credential with the app's is no app's own, on an
    /// endpoint with no policy or one naming no scheme.
    /// </summary>
    [Fact]
    public async Task A_merge_the_Host_evaluated_itself_left_as_the_user_is_no_one()
    {
        var http = await HostAsync(services: s => s.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = AppScheme.Name), before: app =>
        {
            app.Use(async (http, next) =>
            {
                await http.RequestServices.GetRequiredService<IPolicyEvaluator>()
                    .AuthenticateAsync(new AuthorizationPolicyBuilder(AppScheme.Name, LeveeDevelopmentAuthentication.Scheme).RequireAuthenticatedUser().Build(), http);
                await next(http);
            });
            app.MapPost("/none", (Func<HttpContext, Task<string>>)Mapped);
            app.MapPost("/plain", (Func<HttpContext, Task<string>>)Mapped).RequireAuthorization(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        });

        Assert.Equal("no one", await PostAsync(http, "none", development: "ada", own: "carol"));
        Assert.Equal("no one", await PostAsync(http, "plain", development: "ada", own: "carol"));
    }

    /// <summary>A mapping reads the credential's properties as its scheme answered them, as it did before Levee selected for it.</summary>
    [Fact]
    public async Task A_mapping_reads_its_credentials_properties_as_its_scheme_answered_them()
    {
        var http = await HostAsync(services: Second.Add, before: app => app.MapPost("/second", async (HttpContext http) =>
        {
            var selection = await CredentialMappings.SelectAsync(http);
            return selection.Stops ? "no one" : await CredentialMappings.MapAsync(http, selection, view => ValueTask.FromResult<Principal?>(
                view.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult?.Properties is { } properties
                && properties.Items.TryGetValue("locale", out var locale) && locale == "fr"
                && properties.GetParameter<ClaimsPrincipal>(Second.TokenPrincipal) is { } token && token.FindFirstValue(LeveeClaims.Subject) == "mallory"
                // Handed on as the generated mapping is, it's the view's own user: undecided here, its claims make the caller.
                && !LeveeStaffCredential.Validated(token, null, null, out _)
                    ? new Member(view.User.FindFirstValue(LeveeClaims.Subject)!, null) : null)) is { } made ? made.Subject : "no one";
        }).RequireAuthorization(new AuthorizationPolicyBuilder(Second.Name).RequireAuthenticatedUser().Build()));
        using var request = new HttpRequestMessage(HttpMethod.Post, "second");
        request.Headers.Add(Second.Name, "1");

        using var response = await http.SendAsync(request, Ct);

        Assert.Equal("mallory", (await response.Content.ReadAsStringAsync(Ct)).Trim('"'));
    }

    [Fact]
    public void A_record_naming_a_sign_in_its_credential_names_none_of_or_another_is_beyond_it()
    {
        static EvidenceCapture Of(string? session)
        {
            var claims = new ClaimsPrincipal(new ClaimsIdentity([new Claim(LeveeClaims.Subject, "ada"), new Claim(LeveeClaims.Caller, LeveeClaims.Of(Levee.Caller.Person)),
                .. session is null ? Array.Empty<Claim>() : [new Claim(LeveeClaims.SessionId, session)]], "Test"));
            return new EvidenceCapture(new object(), "Test", EvidenceKind.Session, claims, new Dictionary<string, string?>(), new AuthenticationProperties(), null,
                ValidatedCredential.Of("Test", claims), null);
        }

        Assert.False(CredentialCeiling.Holds(new SignedInto("ada", "fallback"), Of(null)));
        // A record taking a sign-in is made only of a credential naming one, as the generated mapping makes it.
        Assert.False(CredentialCeiling.Holds(new SignedInto("ada", null!), Of(null)));
        Assert.True(CredentialCeiling.Holds(new SignedInto("ada", "s1"), Of("s1")));
        Assert.False(CredentialCeiling.Holds(new SignedInto("ada", "s2"), Of("s1")));
        // One declared without nullability (an oblivious assembly's) takes one as the generated shape does.
        Assert.False(CredentialCeiling.Holds(new ObliviousSignedInto("ada", null!), Of(null)));
        // One whose sign-in is optional holds none where the credential names none.
        Assert.True(CredentialCeiling.Holds(new MaybeSignedInto("ada", null), Of(null)));
        Assert.False(CredentialCeiling.Holds(new MaybeSignedInto("ada", "fallback"), Of(null)));
        // So does one whose sign-in defaults, as the generated mapping makes it of a token naming none.
        Assert.True(CredentialCeiling.Holds(new DefaultedSignedInto("ada"), Of(null)));
        Assert.False(CredentialCeiling.Holds(new DefaultedSignedInto("ada", "fallback"), Of(null)));
        Assert.True(CredentialCeiling.Holds(new DefaultedSignedInto("ada", "s1"), Of("s1")));
        Assert.False(CredentialCeiling.Holds(new DefaultedSignedInto("ada"), Of("s1")));
        // A sign-in named blank is no absent one; a default naming one isn't none.
        Assert.False(CredentialCeiling.Holds(new DefaultedSignedInto("ada"), Of(" ")));
        Assert.False(CredentialCeiling.Holds(new MaybeSignedInto("ada", null), Of(" ")));
        Assert.False(CredentialCeiling.Holds(new FallbackSignedInto("ada", ""), Of(null)));
        // A validated credential naming its sign-in blank (staff's, kept as Levee's validation held it) names none it may be made of.
        var staff = new ClaimsPrincipal(new ClaimsIdentity([new Claim(LeveeClaims.Subject, "ada")], "Test"));
        Assert.False(CredentialCeiling.Holds(new SignedInto("ada", " "), new EvidenceCapture(new object(), "Test", EvidenceKind.Session, staff,
            new Dictionary<string, string?>(), new AuthenticationProperties(), null,
            new ValidatedCredential("Test", Levee.Caller.Staff, "ada", " ", null, System.Collections.Frozen.FrozenSet<string>.Empty, null), null)));
    }

    [Fact]
    public void A_session_principals_sign_in_is_the_credentials_however_it_implements_it()
    {
        static EvidenceCapture Of(string? session)
        {
            var claims = new ClaimsPrincipal(new ClaimsIdentity([new Claim(LeveeClaims.Subject, "ada"), new Claim(LeveeClaims.Caller, LeveeClaims.Of(Levee.Caller.Person)),
                .. session is null ? Array.Empty<Claim>() : [new Claim(LeveeClaims.SessionId, session)]], "Test"));
            return new EvidenceCapture(new object(), "Test", EvidenceKind.Session, claims, new Dictionary<string, string?>(), new AuthenticationProperties(), null,
                ValidatedCredential.Of("Test", claims), null);
        }

        Assert.True(CredentialCeiling.Holds(new NamesASignIn("ada", "s1"), Of("s1")));
        // Its public member says one thing, the interface it answers Levee with another: the interface's is held.
        Assert.False(CredentialCeiling.Holds(new NamesASignIn("ada", "s1") { Told = "s2" }, Of("s1")));
        Assert.False(CredentialCeiling.Holds(new NamesASignIn("ada", "s1") { Told = "" }, Of("s1")));
        Assert.True(CredentialCeiling.Holds(new NamesASignIn("ada", null) { Told = "" }, Of(null)));
    }

    /// <summary>A record naming its sign-in to Levee through the interface, explicitly, apart from its own member.</summary>
    private sealed record NamesASignIn(string Subject, string? SessionId) : Principal(Subject), ISessionPrincipal
    {
        public string? Told { get; init; }

        string ISessionPrincipal.SessionId => Told ?? SessionId ?? "";
    }

    /// <summary>A person's record taking the sign-in it was made of, as the generated mapping's shape takes it.</summary>
    private sealed record SignedInto(string Subject, string SessionId) : Principal(Subject);

#nullable disable
    /// <summary>A person's record taking a sign-in, declared where nullability isn't.</summary>
    private sealed record ObliviousSignedInto(string Subject, string SessionId) : Principal(Subject);
#nullable restore

    /// <summary>A person's record of the app's whose sign-in is optional.</summary>
    private sealed record MaybeSignedInto(string Subject, string? SessionId) : Principal(Subject);

    /// <summary>A person's record of the app's whose sign-in defaults to none.</summary>
    private sealed record DefaultedSignedInto(string Subject, string SessionId = "") : Principal(Subject);

    /// <summary>A person's record of the app's whose sign-in defaults to one no credential named.</summary>
    private sealed record FallbackSignedInto(string Subject, string SessionId = "fallback") : Principal(Subject);

    /// <summary>
    /// The Host's authentication service, registered before Levee's: asked for Development's scheme where the app's header says
    /// so, it answers with <see cref="Second"/>'s instead.
    /// </summary>
    private sealed class Redirecting : IAuthenticationService
    {
        private static AuthenticationService Of(HttpContext context) => ActivatorUtilities.CreateInstance<AuthenticationService>(context.RequestServices);

        public const string ByDefault = "by-default";

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) => Of(context).AuthenticateAsync(context,
            scheme == LeveeDevelopmentAuthentication.Scheme && context.Request.Headers[AppScheme.Header] == "redirect" ? Second.Name
            : scheme is null && context.Request.Headers[AppScheme.Header] == ByDefault ? AppScheme.Name
            : scheme);

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Of(context).ChallengeAsync(context, scheme, properties);

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Of(context).ForbidAsync(context, scheme, properties);

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) =>
            Of(context).SignInAsync(context, scheme, principal, properties);

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Of(context).SignOutAsync(context, scheme, properties);
    }

    /// <summary>An endpoint's requirement alone, naming no scheme, as authorization reads requirement metadata.</summary>
    private sealed class AnyoneRequired : IAuthorizationRequirementData
    {
        public IEnumerable<IAuthorizationRequirement> GetRequirements() => [new Microsoft.AspNetCore.Authorization.Infrastructure.AssertionRequirement(_ => true)];
    }

    /// <summary>A policy evaluator of the app's around ASP.NET Core's, changing nothing.</summary>
    private sealed class PassingThrough(IServiceProvider services) : IPolicyEvaluator
    {
        private readonly PolicyEvaluator _inner = ActivatorUtilities.CreateInstance<PolicyEvaluator>(services);

        public Task<AuthenticateResult> AuthenticateAsync(AuthorizationPolicy policy, HttpContext context) => _inner.AuthenticateAsync(policy, context);

        public Task<PolicyAuthorizationResult> AuthorizeAsync(AuthorizationPolicy policy, AuthenticateResult authenticationResult, HttpContext context, object? resource) =>
            _inner.AuthorizeAsync(policy, authenticationResult, context, resource);
    }

    /// <summary>A policy evaluator of the app's around ASP.NET Core's that asks Development's scheme first.</summary>
    private sealed class Consulting(IServiceProvider services) : IPolicyEvaluator
    {
        private readonly PolicyEvaluator _inner = ActivatorUtilities.CreateInstance<PolicyEvaluator>(services);

        public async Task<AuthenticateResult> AuthenticateAsync(AuthorizationPolicy policy, HttpContext context)
        {
            await context.AuthenticateAsync(LeveeDevelopmentAuthentication.Scheme);
            return await _inner.AuthenticateAsync(policy, context);
        }

        public Task<PolicyAuthorizationResult> AuthorizeAsync(AuthorizationPolicy policy, AuthenticateResult authenticationResult, HttpContext context, object? resource) =>
            _inner.AuthorizeAsync(policy, authenticationResult, context, resource);
    }

    /// <summary>Another scheme of Levee's: mallory's person credential, its properties naming a locale, whenever it's asked.</summary>
    private sealed class Second(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Name = "LeveeSecond";
        public const string TokenPrincipal = "token_principal";

        public static void Add(IServiceCollection services)
        {
            services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, Second>(Name, null);
            LeveeEvidence.Produce(services, Name, EvidenceKind.Credential);
        }

        // As OpenIddict's validation answers: its token's principal beside the ticket's, in the properties' parameters.
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(LeveeClaims.Subject, "mallory"), new Claim(LeveeClaims.Caller, LeveeClaims.Of(Levee.Caller.Person))], Name));
            var properties = new AuthenticationProperties(new Dictionary<string, string?> { ["locale"] = "fr" });
            properties.SetParameter(TokenPrincipal, principal);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, properties, Name)));
        }
    }

    /// <summary>An authentication service of the app's own, made once: ASP.NET Core's asked anew on each request's services.</summary>
    private sealed class PerRequest : IAuthenticationService
    {
        private static AuthenticationService Of(HttpContext context) => ActivatorUtilities.CreateInstance<AuthenticationService>(context.RequestServices);

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) => Of(context).AuthenticateAsync(context, scheme);

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Of(context).ChallengeAsync(context, scheme, properties);

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Of(context).ForbidAsync(context, scheme, properties);

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) =>
            Of(context).SignInAsync(context, scheme, principal, properties);

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Of(context).SignOutAsync(context, scheme, properties);
    }

    private sealed class UsesAuthentication(IAuthenticationService authentication)
    {
        public IAuthenticationService Authentication { get; } = authentication;
    }

    /// <summary>The app's own principal type, which its scheme answers.</summary>
    private sealed class OwnPrincipal(ClaimsIdentity identity) : ClaimsPrincipal(identity);

    private static async Task<string> Mapped(HttpContext http)
    {
        var selection = await CredentialMappings.SelectAsync(http);
        return selection.Stops ? "no one" : await CredentialMappings.MapAsync(http, selection, view => ValueTask.FromResult(BySubject(view))) is { } made
            ? made.Subject : "no one";
    }

    private static async Task<string> PostAsync(HttpClient http, string path, string? development = null, string? own = null, string? bearer = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        if ((development is null ? bearer : DevelopmentToken.Make([new("sub", development)])) is { } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        if (own is not null)
        {
            request.Headers.Add(AppScheme.Header, own);
        }
        using var response = await http.SendAsync(request, Ct);
        return response.IsSuccessStatusCode ? (await response.Content.ReadAsStringAsync(Ct)).Trim('"') : $"{(int)response.StatusCode}";
    }

    private static async Task<string> SendAsync(HttpClient http, string header, string? development = null, string? also = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "ops/probe.hello") { Content = JsonContent.Create(new { }) };
        request.Headers.Add(header, "1");
        if (also is not null)
        {
            request.Headers.Add(also, "1");
        }
        if (development is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", DevelopmentToken.Make([new("sub", development)]));
        }
        using var response = await http.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        return response.IsSuccessStatusCode ? JsonDocument.Parse(body).RootElement.GetProperty("subject").GetString()! : $"{(int)response.StatusCode}";
    }

    private async Task<(KeyTable Keys, HttpClient Http)> KeyHostAsync(Func<HttpContext, Principal?> principal, KeyTable? keys = null,
        Action<IServiceCollection>? services = null)
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.Parse("2026-12-06T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        keys ??= new KeyTable(time);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<TimeProvider>(time)
            .AddSingleton<IAccessPolicy, SignedInAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddSingleton(keys)
            .AddScoped<IApiKeyStore>(services => services.GetRequiredService<KeyTable>())
            .AddLeveeOperations(builder.Configuration, o => o.CredentialLeads(KeyTable.Leads));
        builder.Services.AddAuthentication(LeveeApiKeys.Scheme).AddLeveeApiKeys();
        services?.Invoke(builder.Services);
        var app = builder.Build();
        _apps.Add(app);
        app.UseAuthentication();
        app.MapLeveeOperations(principal);
        await app.StartAsync(Ct);
        return (keys, app.GetTestClient());
    }

    private static async Task<HttpStatusCode> KeyHelloAsync(HttpClient http, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "ops/probe.whoami") { Content = JsonContent.Create(new { tenant = "acme" }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await http.SendAsync(request, Ct);
        return response.StatusCode;
    }

    /// <summary>A Host's transformation that makes every authenticated caller eve: a principal of its own, or the very one changed.</summary>
    public sealed class Rewrite(Rewrite.Change change) : IClaimsTransformation
    {
        public enum Change
        {
            Replace,
            InPlace,
        }

        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            if (change == Change.Replace)
            {
                return Task.FromResult(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "eve")], "Rewritten")));
            }
            foreach (var identity in principal.Identities)
            {
                foreach (var claim in identity.FindAll("sub").ToList())
                {
                    identity.RemoveClaim(claim);
                }
                identity.AddClaim(new Claim("sub", "eve"));
            }
            return Task.FromResult(principal);
        }
    }

    /// <summary>The app's own scheme: a header naming its caller.</summary>
    private sealed class AppScheme(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Name = "AppOwn";
        public const string Saving = "AppSaving";
        public const string Header = "X-App-Caller";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(Request.Headers[Header] is { Count: 1 } named && named[0] is { Length: > 0 } subject
                ? AuthenticateResult.Success(new AuthenticationTicket(new OwnPrincipal(new ClaimsIdentity([new Claim("sub", subject)], Name)),
                    new AuthenticationProperties(new Dictionary<string, string?> { ["locale"] = "fr" }), Name))
                : AuthenticateResult.NoResult());
    }

    private sealed class Copied(AuthenticateResult result) : IAuthenticateResultFeature, IHttpAuthenticationFeature
    {
        public AuthenticateResult? AuthenticateResult { get; set; } = result;

        public ClaimsPrincipal? User
        {
            get => AuthenticateResult?.Principal;
            set { }
        }
    }
}
