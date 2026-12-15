using System.Net;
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
/// A webhook's route held apart, as routing would choose, from the operations' <c>POST {name}</c>, another webhook's and the
/// app's own endpoints, once the Host has started and every endpoint is mapped under its groups: one that takes a request the
/// other is there to answer, or ties with it, refuses the start naming both fixes; a route routing tells apart starts. Run by
/// the inbound module's runner: this Host composes no unit of work's package that would.
/// </summary>
public sealed class WebhookRoutesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Func<Microsoft.AspNetCore.Http.HttpContext, ValueTask<Principal?>> Nobody = _ => ValueTask.FromResult<Principal?>(null);

    private const string Dashed = "00000000-0000-0000-0000-000000000001";

    /// <summary><c>ProjectHooks</c> connects through the app's own lookup (any string); <c>OrgHooks</c> from its root's rows (a Guid as written).</summary>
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
        builder.Services.AddLeveeInbound<OrgHooks, HookBody>("orgs",
            o => o.ConnectFrom<OrgLine, HookKey>([l => l.KeyA, l => l.KeyB], k => k.Secret, InboundKeyText.Base64, where: l => l.Enabled));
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

    private static void Ordered(IEndpointConventionBuilder endpoint, int order) => endpoint.Add(b => ((RouteEndpointBuilder)b).Order = order);

    public static TheoryData<string, string?, Action<WebApplication>> Tied => new()
    {
        { "/ops/{connection}", null, app =>
            {
                app.MapLeveeOperations(Nobody);
                app.MapLeveeWebhook<ProjectHooks>("/ops/{connection}");
            } },
        { "/ops/{connection}", null, app =>
            {
                app.MapLeveeWebhook<OrgHooks>("/ops/{connection}");
                app.MapLeveeOperations(Nobody);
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
        // Written alike, they take the same tenants, whichever a sample shows.
        { "/{tenant:int:range(60,70)}/ops/{connection}", null, app =>
            {
                app.MapGroup("/{tenant:int:range(60,70)}").MapLeveeOperations(Nobody);
                app.MapGroup("/{tenant:int:range(60,70)}/ops").MapLeveeWebhook<ProjectHooks>("/{connection}");
            } },
        // 32 zeroes are tenant 0 and a Guid both.
        { "/{tenant:guid}/ops/{connection}", null, app =>
            {
                app.MapGroup("/{tenant:int}").MapLeveeOperations(Nobody);
                app.MapGroup("/{tenant:guid}/ops").MapLeveeWebhook<ProjectHooks>("/{connection}");
            } },
        { "/ops/{connection}", null, app =>
            {
                app.MapLeveeOperations(Nobody).RequireHost("a.example.com", "b.example.com");
                app.MapLeveeWebhook<ProjectHooks>("/ops/{connection}").RequireHost("A.example.com");
            } },
        // On its host, an operation's POST is the webhook's: the operations answer every host, the webhook its own first.
        { "/ops/{connection}", null, app =>
            {
                app.MapLeveeOperations(Nobody);
                app.MapLeveeWebhook<ProjectHooks>("/ops/{connection}").RequireHost("hooks.example.com");
            } },
        // Ahead, it takes every operation's POST; behind, the operations take every delivery.
        { "/ops/{connection}", null, app =>
            {
                app.MapLeveeOperations(Nobody);
                Ordered(app.MapLeveeWebhook<ProjectHooks>("/ops/{connection}"), -1);
            } },
        { "/ops/{connection}", null, app =>
            {
                app.MapLeveeOperations(Nobody);
                Ordered(app.MapLeveeWebhook<OrgHooks>("/ops/{connection}"), 1);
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
        { "under a parameter no value of the operations' can be", app =>
            {
                app.MapGroup("/{tenant:int}").MapLeveeOperations(Nobody);
                app.MapGroup("/{tenant:bool}/ops").MapLeveeWebhook<ProjectHooks>("/{connection}");
            } },
        { "on hosts the operations aren't", app =>
            {
                app.MapLeveeOperations(Nobody).RequireHost("api.example.com");
                app.MapLeveeWebhook<ProjectHooks>("/ops/{connection}").RequireHost("hooks.example.com");
            } },
        { "beside an app's literal no row's connection is", app =>
            {
                app.MapLeveeWebhook<OrgHooks>("/hooks/{connection}");
                app.MapPost("/hooks/status", () => "the app's");
                app.MapPost("/hooks/" + Dashed.Replace("-", "", StringComparison.Ordinal), () => "the app's");
                app.MapPost("/hooks/{id:int}", (int id) => id);
            } },
        { "within a segment beside an app's literal no row's connection is", app =>
            {
                app.MapLeveeWebhook<OrgHooks>("/hooks/id-{connection}");
                app.MapPost("/hooks/id-status", () => "the app's");
            } },
        { "beside an app's route on another method", app =>
            {
                app.MapLeveeWebhook<ProjectHooks>("/hooks/{connection}");
                app.MapGet("/hooks/{id}", (string id) => id);
            } },
    };

    [Theory]
    [MemberData(nameof(Tied))]
    public async Task A_webhook_the_operations_post_takes_or_ties_with_refuses_the_start(string webhook, string? operations, Action<WebApplication> map)
    {
        await using var app = App(operations);
        map(app);

        var problem = await StartAsync(app);

        Assert.NotNull(problem);
        Assert.Contains(webhook, problem, StringComparison.Ordinal);
        Assert.Contains("app.MapLeveeWebhook<", problem, StringComparison.Ordinal);
        Assert.Contains("o.Paths.Operations = \"/<your-path>\"", problem, StringComparison.Ordinal);
        Assert.Single(problem.Split("Fix:")[1..]);
    }

    [Theory]
    [MemberData(nameof(Apart))]
    public async Task A_webhook_routing_tells_apart_starts(string why, Action<WebApplication> map)
    {
        await using var app = App();
        map(app);

        Assert.True(await StartAsync(app) is null, why);
    }

    [Theory]
    [InlineData("/hooks/{id}")]
    [InlineData("/hooks/" + Dashed)]
    [InlineData("/hooks/{id:guid}")]
    public async Task An_apps_own_endpoint_that_takes_a_rows_delivery_is_refused_naming_the_webhooks_move(string route)
    {
        await using var app = App();
        app.MapLeveeWebhook<OrgHooks>("/hooks/{connection}");
        app.MapPost(route, () => "the app's");

        var problem = await StartAsync(app);

        Assert.NotNull(problem);
        Assert.StartsWith($"The webhook /hooks/{{connection}} for OrgHooks answers what the app's own endpoint 'HTTP: POST {route}' answers too", problem, StringComparison.Ordinal);
        Assert.Contains("Fix: map the webhook at a route of its own, app.MapLeveeWebhook<OrgHooks>(\"/webhooks/<vendor>/{connection}\"), or move the other.", problem, StringComparison.Ordinal);
    }

    /// <summary>The app's own lookup takes any connection, so a literal beside it may be one.</summary>
    [Fact]
    public async Task An_apps_literal_beside_a_webhook_the_apps_lookup_connects_is_refused()
    {
        await using var app = App();
        app.MapLeveeWebhook<ProjectHooks>("/hooks/{connection}");
        app.MapPost("/hooks/acme-line", () => "the app's");

        Assert.StartsWith("The webhook /hooks/{connection} for ProjectHooks answers what the app's own endpoint 'HTTP: POST /hooks/acme-line'", await StartAsync(app));
    }

    /// <summary>No operations mapped, nor any unit of work's runner: the inbound module's runs the check.</summary>
    [Fact]
    public async Task Two_webhooks_that_tie_refuse_the_start_once()
    {
        await using var app = App();
        app.MapLeveeWebhook<ProjectHooks>("/hooks/{connection}");
        app.MapGroup("/hooks").MapLeveeWebhook<OrgHooks>("/{connection}");

        var problem = await StartAsync(app);

        Assert.NotNull(problem);
        Assert.Contains("app.MapLeveeWebhook<ProjectHooks>(", problem, StringComparison.Ordinal);
        Assert.Contains("app.MapLeveeWebhook<OrgHooks>(", problem, StringComparison.Ordinal);
        Assert.Single(problem.Split("Fix:")[1..]);
    }

    /// <summary>Each branch's own <c>UseEndpoints</c> is a routing table of its own: the same route in each meets no other.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_same_webhook_route_in_two_branches_starts_and_answers_in_each(bool grouped)
    {
        await using var app = App();
        foreach (var branch in new[] { "/east", "/west" })
        {
            app.Map(branch, b =>
            {
                b.UseRouting();
                b.UseEndpoints(e => (grouped ? e.MapGroup("") : e).MapLeveeWebhook<ProjectHooks>("/hooks/{connection}"));
            });
        }

        await app.StartAsync(Ct);
        using var http = app.GetTestClient();
        foreach (var branch in new[] { "/east", "/west" })
        {
            // Routed to the webhook, which takes only a POST.
            var answer = await http.GetAsync(new Uri($"{branch}/hooks/acme", UriKind.Relative), Ct);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, answer.StatusCode);
        }
        await app.StopAsync(Ct);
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
    }
}
