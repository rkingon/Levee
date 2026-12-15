using System.Net;
using Levee.AspNetCore;
using Levee.Client;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>Where a Host maps its operations and its probes: at the paths the app composes, under whatever it's mounted at.</summary>
public sealed class HostPathsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<WebApplication> HostAsync(Action<LeveePaths>? paths = null, Action<WebApplication>? apps = null, string? grouped = null,
        Action<RouteGroupBuilder>? health = null, Action<IEndpointRouteBuilder>? beside = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.WebHost.CaptureStartupErrors(true);
        // What the unit of work's package (Levee.EntityFrameworkCore's) runs as a Host starts, in place of its fake here.
        builder.Services.AddHostedService<Started>();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration, o => paths?.Invoke(o.Paths));
        builder.Services.AddHealthChecks();
        var app = builder.Build();
        app.MapLeveeOperations(http => http.Request.Headers.Authorization.ToString() == "Bearer ada" ? new Member("ada", "acme") : null);
        var on = grouped is not null ? app.MapGroup(grouped) : (IEndpointRouteBuilder)app;
        var probes = on.MapLeveeHealth().AllowAnonymous();
        health?.Invoke(probes);
        beside?.Invoke(on);
        apps?.Invoke(app);
        await app.StartAsync(Ct);
        return app;
    }

    private sealed class Started(IServiceProvider services) : IHostedLifecycleService
    {
        public Task StartedAsync(CancellationToken cancellationToken) => StartedChecks.RunAsync(services);

        public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Theory]
    [InlineData(null, "/health/live")]
    [InlineData("/api", "/api/health/live")]
    [InlineData("/tenants/{tenant:int}", "/tenants/{tenant:int}/health/live")]
    public async Task An_apps_own_endpoint_at_a_probe_is_refused_as_the_Host_starts_with_where_to_move_it(string? grouped, string at)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(grouped: grouped, beside: on => on.MapGet("/health/live", () => "the app's")));

        Assert.Contains($"AddLeveeOperations' o.Paths.Live answers {at}, which the app's own endpoint 'HTTP: GET {at}' answers too", refused.Message, StringComparison.Ordinal);
        Assert.Contains("o => o.Paths.Live = \"/<your-path>\"", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("example.test", "example.test:*")]
    [InlineData("*:8081", "probes.test:8081")]
    [InlineData("*.example.test", "a.example.test")]
    public async Task An_apps_own_endpoint_at_a_probe_held_to_a_host_the_probe_answers_too_is_refused(string probes, string apps)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(health: h => h.RequireHost(probes),
            apps: app => app.MapGet("/health/live", () => "the app's").RequireHost(apps)));

        Assert.Contains("o.Paths.Live answers /health/live", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_apps_own_endpoint_that_shares_no_request_with_a_probe_starts_beside_it()
    {
        await using var app = await HostAsync(grouped: "/tenants/{tenant:int}", health: h => h.RequireHost("*:8081"),
            beside: on => on.MapGet("/health/ready", (int tenant) => tenant).RequireHost("*:8080"));
        // A host named over the wildcard: the probe answers its own host, the app's every other on the port.
        await using var named = await HostAsync(health: h => h.RequireHost("probes.test:8081"),
            apps: app => app.Map("/health/live", () => "the app's").RequireHost("*:8081"));
    }

    [Fact]
    public async Task Probes_mapped_in_a_group_are_held_to_the_routing_table_they_are_built_into_alone()
    {
        // Another branch's own UseEndpoints, which ASP.NET never routes the group's requests to.
        await using var app = await HostAsync(grouped: "/api", apps: app => app.Map("/other", other =>
        {
            other.UseRouting();
            other.UseEndpoints(e => e.MapGet("/api/health/live", () => "the other's"));
        }));
    }

    [Fact]
    public async Task A_route_Levee_maps_elsewhere_that_ties_with_the_operations_is_refused_once_naming_both_moves()
    {
        var elsewhere = new LeveeRoute("moved by o.Elsewhere", (path, theirs) => $"Elsewhere answers {path}, which {theirs} answers too. Fix: move it, o.Elsewhere.");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(apps: app => app.MapPost("/ops/{x}", () => "elsewhere").WithMetadata(elsewhere)));

        Assert.Contains("o.Paths.Operations", refused.Message, StringComparison.Ordinal);
        Assert.Contains("o.Elsewhere", refused.Message, StringComparison.Ordinal);
        Assert.Single(refused.Message.Split("Fix:")[1..]);
    }

    [Fact]
    public async Task The_probes_mapped_twice_are_refused()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(apps: app => app.MapLeveeHealth()));

        Assert.Contains("o.Paths.Live answers /health/live, which Levee's endpoint", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    // On api.example.test the app's named host is routed to before the probe's wildcard is.
    [InlineData("*.example.test,admin.other.test:443", "api.example.test")]
    [InlineData("api.example.test:443", "api.example.test:0443")]
    [InlineData("*:443", "api.example.test")]
    public async Task An_apps_own_endpoint_a_request_s_host_routes_to_ahead_of_a_probe_is_refused(string probes, string apps)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(health: h => h.RequireHost(probes.Split(',')),
            apps: app => app.MapGet("/health/live", () => "the app's").RequireHost(apps)));

        Assert.Contains("o.Paths.Live answers /health/live", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_apps_own_endpoint_ordered_ahead_on_a_wildcard_a_probes_named_host_is_routed_to_first_starts()
    {
        await using var app = await HostAsync(health: h => h.RequireHost("probes.example.test"),
            apps: app => app.MapGet("/health/live", () => "the app's").RequireHost("*.example.test").Add(b => ((RouteEndpointBuilder)b).Order = -1));
        using var http = app.GetTestClient();

        var probe = await http.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://probes.example.test/health/live"), Ct);
        var other = await http.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://a.example.test/health/live"), Ct);

        Assert.Equal("Healthy", await probe.Content.ReadAsStringAsync(Ct));
        Assert.Equal("the app's", await other.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>A dynamic endpoint at the node turns host preselection off: the app's, ordered ahead, takes the probe's own host.</summary>
    [Fact]
    public async Task An_apps_own_endpoint_ordered_ahead_on_a_wildcard_beside_a_dynamic_endpoint_is_refused()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(health: h => h.RequireHost("probes.example.test"), apps: app =>
        {
            app.MapGet("/health/live", () => "the app's").RequireHost("*.example.test").Add(b => ((RouteEndpointBuilder)b).Order = -1);
            app.MapPost("/health/live", () => "dynamic").WithMetadata(new Dynamic());
        }));

        Assert.Contains("o.Paths.Live answers /health/live", refused.Message, StringComparison.Ordinal);
    }

    private sealed class Dynamic : IDynamicEndpointMetadata
    {
        public bool IsDynamic => true;
    }

    [Fact]
    public async Task An_apps_own_segment_of_several_parts_ordered_ahead_of_a_grouped_probe_is_refused()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(grouped: "/{tenant:int}",
            apps: app => app.MapGet("/9{tail:int}/health/live", (int tail) => tail).Add(b => ((RouteEndpointBuilder)b).Order = -1)));

        Assert.Contains("o.Paths.Live answers /{tenant:int}/health/live", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Levees_route_check_reads_only_the_public_surface_of_ASP_NET_Core()
    {
        var source = File.ReadAllText(Path.Combine(Repo, "src", "Shared", "RouteClashes.cs"));

        Assert.DoesNotContain("System.Reflection", source, StringComparison.Ordinal);
        Assert.DoesNotContain("BindingFlags", source, StringComparison.Ordinal);
        Assert.DoesNotContain("GetField(", source, StringComparison.Ordinal);
    }

    private static string Repo
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Levee.slnx")))
            {
                dir = dir.Parent;
            }
            return dir!.FullName;
        }
    }

    [Theory]
    [InlineData("/ops/{id}")]
    [InlineData("/ops/{id?}")]
    [InlineData("/ops/probe.echo")]
    public async Task An_apps_own_endpoint_that_would_take_an_operation_is_refused(string route)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(apps: app => app.MapPost(route, () => "the app's")));

        Assert.Matches($@"o\.Paths\.Operations answers /ops/[a-z.]+, which the app's own endpoint 'HTTP: POST {System.Text.RegularExpressions.Regex.Escape(route)}' answers too", refused.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Probes_mapped_in_a_host_that_composes_no_Levee_are_refused_as_they_map_with_the_composition(bool grouped)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddHealthChecks();
        var app = builder.Build();

        var refused = Assert.Throws<InvalidOperationException>(() => (grouped ? app.MapGroup("/api") : (IEndpointRouteBuilder)app).MapLeveeHealth());

        Assert.StartsWith("MapLeveeHealth maps the Host's paths in a host that composes no Levee operations", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: compose them before it builds, builder.Services.AddLeveeOperations(builder.Configuration)", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_apps_own_endpoint_no_request_of_levees_reaches_starts_beside_them()
    {
        await using var app = await HostAsync(apps: app =>
        {
            app.MapGet("/ops/{id}", (string id) => id);
            app.MapPost("/ops/{id:int}", (int id) => id);
            app.MapGet("/health/live/{probe}", (string probe) => probe);
            app.MapFallback("/health/ready", () => "the app's");
        });
        using var http = app.GetTestClient();

        Assert.Equal("7", await http.GetStringAsync(new Uri("/ops/7", UriKind.Relative), Ct));
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(new Uri("/health/ready", UriKind.Relative), Ct)).StatusCode);
    }

    /// <summary>A proxy mounting the Host at <c>/app</c>: what's under it reaches the Host without it, anything else is answered 404 here.</summary>
    private sealed class Mounted(HttpMessageHandler host) : DelegatingHandler(host)
    {
        public List<string> Reached { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (!path.StartsWith("/app/", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            Reached.Add(path);
            request.RequestUri = new UriBuilder(request.RequestUri) { Path = path["/app".Length..] }.Uri;
            request.Headers.Authorization = new("Bearer", "ada");
            return base.SendAsync(request, cancellationToken);
        }
    }

    [Fact]
    public async Task The_operations_and_probes_answer_at_the_paths_composed()
    {
        await using var app = await HostAsync(p => (p.Operations, p.Live, p.Ready) = ("/api/ops", "/probes/live", "/probes"));
        using var http = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(new Uri("/probes/live", UriKind.Relative), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(new Uri("/probes", UriKind.Relative), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(new Uri("/health/live", UriKind.Relative), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsync(new Uri("/ops/probe.echo", UriKind.Relative), new StringContent("{}"), Ct)).StatusCode);
    }

    [Theory]
    [InlineData("http://platform/app")]
    [InlineData("http://platform/app/")]
    public async Task A_client_sends_beneath_the_address_its_platform_is_mounted_at(string address)
    {
        await using var app = await HostAsync(p => p.Operations = "/api/ops");
        var proxy = new Mounted(app.GetTestServer().CreateHandler());
        var services = new ServiceCollection();
        services.AddLeveeClient(LeveeComposition.Catalog, http => http.BaseAddress = new Uri(address), o => o.Prefix = "/api/ops")
            .ConfigurePrimaryHttpMessageHandler(() => proxy);
        await using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<LeveeClient>();

        var echoed = await client.SendAsync(new Echo("hi"), Ct);
        var opened = await client.SubscribeAsync(new Ticks(1), Ct);
        await foreach (var _ in opened.Value.WithCancellation(Ct))
        {
        }

        Assert.Equal("hi", echoed.Value.Said);
        Assert.Equal(["/app/api/ops/probe.echo", "/app/api/ops/probe.ticks/events"], proxy.Reached);
    }

    [Theory]
    [InlineData("ops")]
    [InlineData("ops/")]
    public async Task A_014_client_prefix_relative_to_its_base_address_still_sends_beneath_it(string prefix)
    {
        await using var app = await HostAsync();
        var proxy = new Mounted(app.GetTestServer().CreateHandler());
        var client = new LeveeClient(new HttpClient(proxy) { BaseAddress = new Uri("http://platform/app/") }, LeveeComposition.Catalog,
            new LeveeClientOptions { Prefix = prefix });

        var echoed = await client.SendAsync(new Echo("hi"), Ct);
        var opened = await client.SubscribeAsync(new Ticks(1), Ct);
        await foreach (var _ in opened.Value.WithCancellation(Ct))
        {
        }

        Assert.Equal("hi", echoed.Value.Said);
        Assert.Equal(["/app/ops/probe.echo", "/app/ops/probe.ticks/events"], proxy.Reached);
    }

    [Theory]
    [InlineData("Operations", "ops", "isn't written from the root")]
    [InlineData("Live", "/health/live/", "ends in /")]
    [InlineData("Ready", "/health/{ready}", "a route template")]
    [InlineData("Ready", "/health?ready", "a query")]
    [InlineData("Live", "/", "the root")]
    [InlineData("Operations", "/a/../ops", "segment")]
    [InlineData("Operations", "/a:b", "scheme")]
    public async Task A_path_that_isnt_the_Hosts_own_is_refused_as_it_maps(string name, string path, string why)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(p => typeof(LeveePaths).GetProperty(name)!.SetValue(p, path)));

        Assert.Contains($"o.Paths.{name}", refused.Message, StringComparison.Ordinal);
        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
        Assert.Contains($"o => o.Paths.{name} = \"/<your-path>\"", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/health/live", "/health/live")]
    [InlineData("/ops/live", "/health/ready")]
    public async Task Two_paths_that_would_answer_each_others_requests_are_refused(string live, string ready)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(p => (p.Live, p.Ready) = (live, ready)));

        Assert.Contains("one would answer the other's requests", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Ready", "/health/live", "Live")]
    [InlineData("Operations", "/health", "Live")]
    public async Task Two_paths_that_meet_are_refused_with_the_fix_on_the_one_the_app_moved(string moved, string path, string left)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(p => typeof(LeveePaths).GetProperty(moved)!.SetValue(p, path)));

        Assert.Contains($"o => o.Paths.{moved} = \"/<your-path>\"", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain($"o => o.Paths.{left} = ", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_probe_beneath_another_is_a_route_of_its_own()
    {
        await using var app = await HostAsync(p => (p.Live, p.Ready) = ("/health", "/health/ready"));
        using var http = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(new Uri("/health", UriKind.Relative), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(new Uri("/health/ready", UriKind.Relative), Ct)).StatusCode);
    }

    [Theory]
    [InlineData("http://elsewhere.test/ops")]
    [InlineData("/../ops")]
    [InlineData("../ops")]
    [InlineData("//elsewhere.test/ops")]
    public async Task A_client_prefix_that_would_leave_its_platforms_address_sends_nothing(string prefix)
    {
        await using var app = await HostAsync();
        var proxy = new Mounted(app.GetTestServer().CreateHandler());
        var client = new LeveeClient(new HttpClient(proxy) { BaseAddress = new Uri("http://platform/app/") }, LeveeComposition.Catalog,
            new LeveeClientOptions { Prefix = prefix });

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(new Echo("hi"), Ct));

        Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
        Assert.Empty(proxy.Reached);
    }
}
