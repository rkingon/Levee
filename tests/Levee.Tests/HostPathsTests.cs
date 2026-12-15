using System.Net;
using Levee.AspNetCore;
using Levee.Client;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>Where a Host maps its operations and its probes: at the paths the app composes, under whatever it's mounted at.</summary>
public sealed class HostPathsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<WebApplication> HostAsync(Action<LeveePaths>? paths = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration, o => paths?.Invoke(o.Paths));
        builder.Services.AddHealthChecks();
        var app = builder.Build();
        app.MapLeveeOperations(http => http.Request.Headers.Authorization.ToString() == "Bearer ada" ? new Member("ada", "acme") : null);
        app.MapLeveeHealth().AllowAnonymous();
        await app.StartAsync(Ct);
        return app;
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
