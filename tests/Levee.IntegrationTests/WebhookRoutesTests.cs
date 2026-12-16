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
/// A webhook's route names its connection, a parameter, so the startup check of Levee's routes never compares it: routing
/// chooses between it and what's beside it, the app's to get right.
/// </summary>
public sealed class WebhookRoutesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Func<Microsoft.AspNetCore.Http.HttpContext, ValueTask<Principal?>> Nobody = _ => ValueTask.FromResult<Principal?>(null);

    /// <summary><c>ProjectHooks</c> connects through the app's own lookup (any string); <c>OrgHooks</c> from its root's rows (a Guid as written).</summary>
    private static WebApplication App()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection([new("Sample:BannedWords", "none")]);
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddSingleton<IAccessPolicy, GrantingEverything>();
        builder.Services.AddHealthChecks();
        builder.Services.AddLeveeInbound<ProjectHooks, HookBody>("projects", o => o.Connect = (_, _, _) => ValueTask.FromResult<InboundConnection?>(null));
        builder.Services.AddLeveeInbound<OrgHooks, HookBody>("orgs",
            o => o.ConnectFrom<OrgLine, HookKey>([l => l.KeyA, l => l.KeyB], k => k.Secret, InboundKeyText.Base64, where: l => l.Enabled));
        return builder.Build();
    }

    [Fact]
    public async Task A_webhook_beside_an_apps_own_literal_starts_and_the_literal_answers_its_path()
    {
        await using var app = App();
        app.MapLeveeOperations(Nobody);
        app.MapLeveeWebhook<ProjectHooks>("/hooks/{connection}");
        app.MapPost("/hooks/status", () => "the app's");

        await app.StartAsync(Ct);
        using var http = app.GetTestClient();
        var answer = await http.PostAsync(new Uri("/hooks/status", UriKind.Relative), null, Ct);

        Assert.Equal("the app's", await answer.Content.ReadAsStringAsync(Ct));
        await app.StopAsync(Ct);
    }

    /// <summary>Both parameterised: routing answers a delivery there ambiguous, the app's to map apart.</summary>
    [Fact]
    public async Task A_webhook_beneath_the_operations_path_starts()
    {
        await using var app = App();
        app.MapLeveeOperations(Nobody);
        app.MapLeveeWebhook<ProjectHooks>("/ops/{connection}");

        await app.StartAsync(Ct);
        await app.StopAsync(Ct);
    }

    /// <summary>No unit of work's package runs the started checks here: the inbound module's runner does.</summary>
    [Fact]
    public async Task An_apps_own_endpoint_at_a_probes_path_in_a_Host_with_a_webhook_refuses_the_start()
    {
        await using var app = App();
        app.MapLeveeHealth();
        app.MapLeveeWebhook<ProjectHooks>("/hooks/{connection}");
        app.MapGet("/health/live", () => "the app's");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync(Ct));

        Assert.StartsWith("AddLeveeOperations' o.Paths.Live answers /health/live, and the app's own endpoint", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/hooks")]
    [InlineData("/hooks/{{connection}}")]
    public void A_webhook_whose_route_takes_no_connection_is_refused_as_it_maps(string route)
    {
        using var app = App();

        var refused = Assert.Throws<ArgumentException>(() => app.MapLeveeWebhook<ProjectHooks>(route));

        Assert.StartsWith($"The webhook {route} for ProjectHooks names no {{connection}}", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_webhook_where_no_operations_are_mapped_starts()
    {
        await using var app = App();
        app.MapLeveeWebhook<OrgHooks>("/ops/{connection}");

        await app.StartAsync(Ct);
        await app.StopAsync(Ct);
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
