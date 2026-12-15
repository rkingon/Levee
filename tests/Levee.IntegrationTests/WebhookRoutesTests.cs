using Levee.AspNetCore;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Levee.IntegrationTests;

/// <summary>
/// A webhook's route against the operations' <c>POST {name}</c>, as routing would choose between them once the Host has started
/// and every endpoint is mapped under its groups: a tie refuses the start, naming both fixes; a route routing tells apart starts.
/// </summary>
public sealed class WebhookRoutesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Func<Microsoft.AspNetCore.Http.HttpContext, ValueTask<Principal?>> Nobody = _ => ValueTask.FromResult<Principal?>(null);

    private static WebApplication App(string? operations = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection([new("Sample:BannedWords", "none")]);
        builder.Services.AddLeveeOperations(builder.Configuration, o =>
        {
            if (operations is not null)
            {
                o.Paths.Operations = operations;
            }
        });
        builder.Services.AddSingleton<IAccessPolicy, GrantingEverything>();
        builder.Services.AddLeveeInbound<ProjectHooks, HookBody>("projects", o => o.Connect = (_, _, _) => ValueTask.FromResult<InboundConnection?>(null));
        return builder.Build();
    }

    /// <summary>Why the Host didn't start; null once it has (and stopped again).</summary>
    private static async Task<string?> StartAsync(WebApplication app)
    {
        try
        {
            await app.StartAsync(Ct);
        }
        catch (InvalidOperationException e)
        {
            return e.Message;
        }
        await app.StopAsync(Ct);
        return null;
    }

    public static TheoryData<string, string?, Action<WebApplication>> Tied => new()
    {
        { "/ops/{connection}", null, app =>
            {
                app.MapLeveeOperations(Nobody);
                app.MapLeveeWebhook<ProjectHooks>("/ops/{connection}");
            } },
        { "/ops/{connection}", null, app =>
            {
                app.MapLeveeOperations(Nobody);
                app.MapGroup("/ops").MapLeveeWebhook<ProjectHooks>("/{connection}");
            } },
        { "/hooks/{connection}", "/hooks", app =>
            {
                app.MapLeveeOperations(Nobody);
                app.MapLeveeWebhook<ProjectHooks>("/hooks/{connection}");
            } },
        { "/{tenant:guid}/ops/{connection}", null, app =>
            {
                app.MapGroup("/{tenant:guid}").MapLeveeOperations(Nobody);
                app.MapGroup("/{tenant:guid}/ops").MapLeveeWebhook<ProjectHooks>("/{connection}");
            } },
        { "/v{version:int}/ops/{connection}", null, app =>
            {
                app.MapGroup("/v{version:int}").MapLeveeOperations(Nobody);
                app.MapGroup("/v{version:int}").MapLeveeWebhook<ProjectHooks>("/ops/{connection}");
            } },
        { "/{tenant:long}/ops/{connection}", null, app =>
            {
                app.MapGroup("/{tenant:int}").MapLeveeOperations(Nobody);
                app.MapGroup("/{tenant:long}/ops").MapLeveeWebhook<ProjectHooks>("/{connection}");
            } },
        { "/ops/{connection}", null, app =>
            {
                app.MapLeveeOperations(Nobody).RequireHost("a.example.com", "b.example.com");
                app.MapLeveeWebhook<ProjectHooks>("/ops/{connection}").RequireHost("A.example.com");
            } },
    };

    public static TheoryData<string, Action<WebApplication>> Apart => new()
    {
        { "beneath the operations, a segment deeper", app =>
            {
                app.MapLeveeOperations(Nobody);
                app.MapLeveeWebhook<ProjectHooks>("/ops/vendor/{connection}");
            } },
        { "where no operations are mapped", app => app.MapLeveeWebhook<ProjectHooks>("/ops/{connection}") },
        { "in another group", app =>
            {
                app.MapGroup("/a").MapLeveeOperations(Nobody);
                app.MapGroup("/b/ops").MapLeveeWebhook<ProjectHooks>("/{connection}");
            } },
        { "restricted to a host the operations aren't", app =>
            {
                app.MapLeveeOperations(Nobody);
                app.MapLeveeWebhook<ProjectHooks>("/ops/{connection}").RequireHost("hooks.example.com");
            } },
        { "under a parameter no value of the operations' can be", app =>
            {
                app.MapGroup("/{tenant:int}").MapLeveeOperations(Nobody);
                app.MapGroup("/{tenant:guid}/ops").MapLeveeWebhook<ProjectHooks>("/{connection}");
            } },
        { "on hosts the operations aren't", app =>
            {
                app.MapLeveeOperations(Nobody).RequireHost("api.example.com");
                app.MapLeveeWebhook<ProjectHooks>("/ops/{connection}").RequireHost("hooks.example.com");
            } },
        { "ordered ahead", app =>
            {
                app.MapLeveeOperations(Nobody);
                app.MapLeveeWebhook<ProjectHooks>("/ops/{connection}").Add(b => ((RouteEndpointBuilder)b).Order = -1);
            } },
    };

    [Theory]
    [MemberData(nameof(Tied))]
    public async Task A_webhook_the_operations_post_ties_with_refuses_the_start(string webhook, string? operations, Action<WebApplication> map)
    {
        await using var app = App(operations);
        map(app);

        var problem = await StartAsync(app);

        Assert.NotNull(problem);
        Assert.StartsWith($"The webhook {webhook} for ProjectHooks", problem, StringComparison.Ordinal);
        Assert.Contains("o.Paths.Operations = \"/<your-path>\"", problem, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Apart))]
    public async Task A_webhook_routing_tells_apart_from_the_operations_post_starts(string why, Action<WebApplication> map)
    {
        await using var app = App();
        map(app);

        Assert.True(await StartAsync(app) is null, why);
    }

    /// <summary>A worker composing the module, with no source and no routing, starts: nothing was mapped to check.</summary>
    [Fact]
    public async Task A_worker_composing_the_module_with_no_source_starts()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        builder.Configuration.AddInMemoryCollection([new("Sample:BannedWords", "none")]);
        builder.Services.AddLeveeOperations(builder.Configuration);
        using var host = builder.Build();

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);

        Assert.Contains(host.Services.GetServices<IHostedService>(), s => s.GetType().Name == "WebhookRoutesChecked");
    }
}
