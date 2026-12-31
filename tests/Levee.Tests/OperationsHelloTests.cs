using System.Net;
using System.Text.Json.Nodes;
using Levee.AspNetCore;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>
/// The operations' hello, which dev ui's playground asks before a credential goes to a Host: mapped with the operations,
/// in their group, only where dotnet levee dev handed the Host its collector, answered with the run's token for that
/// challenge and authority, apart from a webhook route's, and reached whatever the app puts on the group or beside it.
/// </summary>
public sealed class OperationsHelloTests : IAsyncDisposable
{
    private const string Token = "run-token";

    private readonly List<WebApplication> _apps = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        foreach (var app in _apps)
        {
            await app.DisposeAsync();
        }
    }

    private async Task<HttpClient> HostAsync(bool handed, Action<WebApplication> map, Action<LeveeOptions>? configure = null, bool signedInOnly = false)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, SignedInAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration, configure);
        builder.Services.AddAuthentication().AddLeveeDevelopment();
        builder.Services.AddAuthorization(o =>
        {
            if (signedInOnly)
            {
                o.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
            }
        });
        if (handed)
        {
            builder.Services.AddSingleton(new DevHandoff(new Uri("http://127.0.0.1:1/"), Token));
        }
        var app = builder.Build();
        _apps.Add(app);
        app.UseAuthentication();
        app.UseAuthorization();
        map(app);
        await app.StartAsync(Ct);
        return app.GetTestClient();
    }

    private static Principal? Anyone(HttpContext http) => new AnonymousPrincipal();

    private static Task<HttpResponseMessage> HelloAsync(HttpClient client, string pathAndQuery) =>
        client.SendAsync(new HttpRequestMessage(new HttpMethod(DevReplay.HelloMethod), pathAndQuery), Ct);

    private static async Task<string?> ProofAsync(HttpClient client, string path = "/ops", string challenge = "ch4llenge")
    {
        using var answer = await HelloAsync(client, $"{path}?c={challenge}");
        if (!answer.IsSuccessStatusCode || answer.Content.Headers.ContentType?.MediaType != "application/json")
        {
            return null;
        }
        return JsonNode.Parse(await answer.Content.ReadAsStringAsync(Ct))?["proof"]?.GetValue<string>();
    }

    [Fact]
    public async Task A_Host_dev_handed_its_collector_proves_it_holds_the_runs_token_apart_from_a_webhooks_hello()
    {
        var client = await HostAsync(handed: true, app => app.MapLeveeOperations(Anyone));

        var proof = await ProofAsync(client);

        Assert.Equal(DevReplay.OperationsHello(Token, "ch4llenge", "localhost", "/ops"), proof);
        Assert.NotEqual(DevReplay.Hello(Token, "ch4llenge", "localhost"), proof);
        Assert.NotEqual(DevReplay.OperationsHello("another", "ch4llenge", "localhost", "/ops"), proof);
        Assert.NotEqual(DevReplay.OperationsHello(Token, "ch4llenge", "localhost", "/api/ops"), proof);
        Assert.Equal(HttpStatusCode.BadRequest, (await HelloAsync(client, "/ops")).StatusCode);
    }

    [Fact]
    public async Task A_Host_deployed_as_it_always_is_has_none()
    {
        var client = await HostAsync(handed: false, app => app.MapLeveeOperations(Anyone));

        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await HelloAsync(client, "/ops?c=x")).StatusCode);
    }

    [Fact]
    public async Task It_answers_in_a_group_the_app_holds_to_its_authorization_and_beside_a_fallback()
    {
        var client = await HostAsync(handed: true, app =>
        {
            app.MapGroup("").MapLeveeOperations(Anyone).RequireAuthorization();
            app.MapFallback(() => Results.Text("the app's"));
        });

        Assert.Equal(DevReplay.OperationsHello(Token, "ch4llenge", "localhost", "/ops"), await ProofAsync(client));
        // The group's own routes are held to what the app put on it.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/ops", Ct)).StatusCode);
    }

    [Fact]
    public async Task In_a_group_under_a_path_it_answers_beneath_it_and_proves_that_path_alone()
    {
        var client = await HostAsync(handed: true, app => app.MapGroup("/v1").MapLeveeOperations(Anyone).RequireAuthorization());

        Assert.Null(await ProofAsync(client));
        Assert.Equal(DevReplay.OperationsHello(Token, "ch4llenge", "localhost", "/v1/ops"), await ProofAsync(client, "/v1/ops"));
    }

    [Fact]
    public async Task Operations_at_another_path_answer_there_and_not_at_ops()
    {
        var client = await HostAsync(handed: true, app =>
        {
            app.MapLeveeOperations(Anyone);
            app.MapGet("/ops/{**rest}", () => Results.Text("the app's own"));
        }, o => o.Paths.Operations = "/api/ops");

        Assert.Null(await ProofAsync(client));
        Assert.Equal(DevReplay.OperationsHello(Token, "ch4llenge", "localhost", "/api/ops"), await ProofAsync(client, "/api/ops"));
    }

    [Fact]
    public async Task Their_catalog_is_beside_them_wherever_they_are()
    {
        var client = await HostAsync(handed: false, app =>
        {
            app.UsePathBase("/base");
            app.UseRouting();
            app.MapLeveeOperations(Anyone);
        }, o => o.Paths.Operations = "/api/ops");

        var listed = JsonNode.Parse(await client.GetStringAsync("/base/api/ops", Ct))!.AsArray().Select(o => o!["name"]!.GetValue<string>()).Order(StringComparer.Ordinal);
        var catalog = JsonNode.Parse(await client.GetStringAsync("/base/api/ops/catalog", Ct))!.AsArray().Select(o => o!["name"]!.GetValue<string>());

        Assert.NotEmpty(listed);
        Assert.Equal(listed, catalog);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/ops/catalog", Ct)).StatusCode);
    }

    private static async Task<(HttpStatusCode Status, string[]? Paths, string? Proof)> PathsAsync(HttpClient client, string challenge = "ch4llenge")
    {
        using var answer = await client.SendAsync(new HttpRequestMessage(new HttpMethod(DevReplay.PathsMethod), $"/?c={challenge}"), Ct);
        if (!answer.IsSuccessStatusCode)
        {
            return (answer.StatusCode, null, null);
        }
        var json = JsonNode.Parse(await answer.Content.ReadAsStringAsync(Ct))!;
        return (answer.StatusCode, [.. json["paths"]!.AsArray().Select(p => p!.GetValue<string>())], json["proof"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_Host_dev_handed_its_collector_says_where_it_maps_its_operations_with_the_runs_token_over_them()
    {
        var moved = await HostAsync(handed: true, app => app.MapLeveeOperations(Anyone), o => o.Paths.Operations = "/api/ops");
        var held = await HostAsync(handed: true, app => app.MapLeveeOperations(Anyone), signedInOnly: true);

        var (status, paths, proof) = await PathsAsync(moved);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["/api/ops"], paths!);
        Assert.Equal(DevReplay.OperationsPaths(Token, "ch4llenge", "localhost", ["/api/ops"]), proof);
        Assert.NotEqual(DevReplay.OperationsPaths(Token, "ch4llenge", "localhost", ["/ops"]), proof);
        Assert.Equal(["/ops"], (await PathsAsync(held)).Paths!);
        Assert.Equal(HttpStatusCode.Unauthorized, (await held.GetAsync("/elsewhere", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await moved.SendAsync(new HttpRequestMessage(new HttpMethod(DevReplay.PathsMethod), "/"), Ct)).StatusCode);
    }

    [Fact]
    public async Task Where_it_maps_them_is_said_only_by_a_Host_dev_handed_its_collector_and_mapping_them_on_the_app()
    {
        var deployed = await HostAsync(handed: false, app => app.MapLeveeOperations(Anyone));
        var grouped = await HostAsync(handed: true, app => app.MapGroup("/v1").MapLeveeOperations(Anyone));

        Assert.False((await PathsAsync(deployed)).Status is HttpStatusCode.OK);
        Assert.False((await PathsAsync(grouped)).Status is HttpStatusCode.OK);
    }
}
