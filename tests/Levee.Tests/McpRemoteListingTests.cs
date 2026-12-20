using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Fixture = Levee.Fixtures.Flags;
using Levee.AspNetCore;
using Levee.Generated;
using Levee.Mcp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Levee.Tests;

/// <summary>Authorizes every call; lists a caller the operations it names, or every one where it names none.</summary>
[Refuses("access.unknown")]
internal sealed class NamedListing : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>(null);

    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) =>
        ValueTask.FromResult(principal is ScopedGranted g && (g.Operations.Length == 0 || g.Operations.Contains(operation.Name)));
}

/// <summary>
/// An MCP server with no dispatcher of its own, sending to the platform's <c>/ops</c> and listing each caller what its
/// <c>GET /ops</c> lists them, a partition's gate and the app's policy among it.
/// </summary>
public sealed class McpRemoteListingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly OperationCatalog Contracts = new([.. LeveeComposition.Catalog.All, .. FlagSourceTests.Part]);

    private static readonly string[] Flagged = ["flags_report", "flags_export", "flags_search", "flags_read"];

    /// <summary>The platform: its bearer is the caller, held to a partition, as a member's key is.</summary>
    private static async Task<WebApplication> Platform()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, NamedListing>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePart(FlagSourceTests.Part);
        builder.Services.AddScoped<Fixture.ReportHandler>()
            .AddScoped<IOperationHandler<Fixture.Report, int>>(p => p.GetRequiredService<Fixture.ReportHandler>())
            .AddScoped<IOperationHandler<Fixture.Export, int>>(p => p.GetRequiredService<Fixture.ReportHandler>())
            .AddScoped<IOperationHandler<Fixture.Search, int>>(p => p.GetRequiredService<Fixture.ReportHandler>())
            .AddScoped<IOperationHandler<Fixture.ReadBeta, bool>, Fixture.ReadBetaHandler>()
            .AddScoped<ISubscriptionHandler<Fixture.Feed, int>, Fixture.FeedHandler>()
            .AddSingleton(new FlagAsks()).AddScoped<IFlagSource, RecordingFlagSource>();
        var app = builder.Build();
        app.MapLeveeOperations(http => http.Request.Headers.Authorization.ToString() switch
        {
            "Bearer acme" => new ScopedGranted("ada", "acme"),
            "Bearer globex" => new ScopedGranted("ada", "globex"),
            "Bearer narrow" => new ScopedGranted("ada", "acme", "probe.echo"),
            _ => null,
        });
        await app.StartAsync(Ct);
        return app;
    }

    /// <summary>The server beside the client: each session's client name is the key it holds, as a stdio server's configuration is.</summary>
    private static ServiceProvider Beside(HttpClient platform, List<ProblemView>? refusals = null)
    {
        static HttpRequestMessage As(RequestContext<CallToolRequestParams> request, HttpMethod method, string path) =>
            new(method, new Uri(path, UriKind.Relative)) { Headers = { Authorization = new("Bearer", request.Server.ClientInfo!.Name) } };

        async Task<Result<JsonElement>> Read(HttpResponseMessage response, CancellationToken ct)
        {
            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            }
            var problem = (await response.Content.ReadFromJsonAsync<ProblemView>(LeveeJson.Options, ct))!;
            refusals?.Add(problem);
            return await Error.FromResponseAsync(response, ct);
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMcpServer(o => o.ToolCollection = [McpServerTool.Create(() => "the app's own", new McpServerToolCreateOptions { Name = "app_own" })])
            .WithLeveeOperations(o =>
        {
            o.Catalog = Contracts;
            o.Send = async (request, name, input, ct) =>
            {
                using var post = As(request, HttpMethod.Post, $"/ops/{name}");
                post.Content = JsonContent.Create(input);
                using var response = await platform.SendAsync(post, ct);
                return await Read(response, ct);
            };
            o.List = async (request, ct) =>
            {
                using var get = As(request, HttpMethod.Get, "/ops");
                using var response = await platform.SendAsync(get, ct);
                return await Read(response, ct);
            };
        });
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task A_partition_bound_caller_is_listed_what_its_partitions_gate_leaves_and_a_hidden_tool_is_still_refused()
    {
        await using var platform = await Platform();
        using var http = platform.GetTestClient();
        await using var beside = Beside(http);

        var (acme, _) = await McpListingTests.Session(beside, "acme", McpListingTests.List());
        var (globex, _) = await McpListingTests.Session(beside, "globex", McpListingTests.List(),
            """{"method":"tools/call","params":{"name":"flags_report","arguments":{"tenant":"globex"}}}""");

        Assert.Equal(["flags_export", "flags_read", "flags_report"], McpListingTests.Names(acme[0].GetProperty("result")).Where(Flagged.Contains).Order(StringComparer.Ordinal));
        Assert.Equal(["flags_read"], McpListingTests.Names(globex[0].GetProperty("result")).Where(Flagged.Contains));
        Assert.All([acme[0], globex[0]], listed => Assert.Equal("private", listed.GetProperty("result").GetProperty("cacheScope").GetString()));
        Assert.All([acme[0], globex[0]], listed => Assert.Contains("app_own", McpListingTests.Names(listed.GetProperty("result"))));
        Assert.Equal(LeveeErrors.FlagOff, McpListingTests.Problem(globex[1]));
    }

    [Fact]
    public async Task GET_ops_lists_a_gated_operation_its_flag_by_its_types_name()
    {
        await using var platform = await Platform();
        using var http = platform.GetTestClient();
        using var get = new HttpRequestMessage(HttpMethod.Get, new Uri("/ops", UriKind.Relative)) { Headers = { Authorization = new("Bearer", "acme") } };

        using var response = await http.SendAsync(get, Ct);
        var listed = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.True(response.IsSuccessStatusCode, listed.ToString());
        var report = listed.EnumerateArray().Single(o => o.GetProperty("name").GetString() == "flags.report");
        Assert.Equal(typeof(Fixture.BetaReports).FullName, report.GetProperty("metadata").GetProperty("Gated").GetProperty("flag").GetString());
    }

    [Fact]
    public async Task A_caller_the_platform_doesnt_know_is_refused_its_listing_as_GET_ops_refuses_it()
    {
        await using var platform = await Platform();
        using var http = platform.GetTestClient();
        List<ProblemView> refusals = [];
        await using var beside = Beside(http, refusals);

        var (answers, _) = await McpListingTests.Session(beside, "stranger", McpListingTests.List());

        var problem = JsonDocument.Parse(answers[0].GetProperty("error").GetProperty("message").GetString()!).RootElement;
        var platforms = Assert.Single(refusals);
        Assert.Equal((401, "unauthenticated"), (problem.GetProperty("status").GetInt32(), problem.GetProperty("code").GetString()));
        Assert.Equal((platforms.Detail, platforms.Trace), (problem.GetProperty("detail").GetString(), problem.GetProperty("trace").GetString()));
    }

    [Fact]
    public async Task What_the_platforms_policy_lists_is_all_a_caller_is_listed()
    {
        await using var platform = await Platform();
        using var http = platform.GetTestClient();
        await using var beside = Beside(http);

        var (narrow, _) = await McpListingTests.Session(beside, "narrow", McpListingTests.List());

        Assert.Equal(["app_own", "probe_echo"], McpListingTests.Names(narrow[0].GetProperty("result")).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task List_is_handed_the_view_a_call_is_its_user_the_credentials_and_a_refused_one_is_never_listed()
    {
        List<RequestContext<CallToolRequestParams>> asked = [];
        List<(Grant Selected, Grant Listed)> scopes = [];
        List<Grant> selectedIn = [];
        async Task<JsonElement> Listed(EvidenceSelection selection)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddScoped<Grant>(_ => new Grant(Guid.NewGuid().ToString()));
            services.AddScoped<IRequestCredential>(scoped => new SelectingCredential(selection, scoped.GetRequiredService<Grant>(), selectedIn));
            services.AddMcpServer(o => o.Filters.Message.IncomingFilters.Add(next => async (context, ct) =>
                {
                    context.User = new ClaimsPrincipal(new ClaimsIdentity([new("sub", "handed")], "test"));
                    await next(context, ct);
                }))
                .WithLeveeOperations(o =>
                {
                    o.Catalog = Contracts;
                    o.Send = (_, _, _, _) => throw new InvalidOperationException("Nothing is called.");
                    o.List = (request, _) =>
                    {
                        asked.Add(request);
                        scopes.Add((selectedIn.Last(), request.Services!.GetRequiredService<Grant>()));
                        return Task.FromResult<Result<JsonElement>>(JsonSerializer.SerializeToElement(new[] { new { name = "probe.echo" } }));
                    };
                });
            await using var provider = services.BuildServiceProvider();
            return (await McpListingTests.Session(provider, "client", McpListingTests.List())).Answers[0];
        }

        var selected = await Listed(EvidenceSelection.App(new ClaimsPrincipal(new ClaimsIdentity([new("sub", "selected")], "test"))));
        var view = Assert.Single(asked);
        var refused = await Listed(EvidenceSelection.Refused("The credential presented isn't one the platform accepts."));
        var noOne = await Listed(EvidenceSelection.NoOne("The credential can't be attributed."));

        Assert.Equal(["probe_echo"], McpListingTests.Names(selected.GetProperty("result")));
        Assert.Equal("selected", view.User?.FindFirst("sub")?.Value);
        var (selectedScope, listedScope) = Assert.Single(scopes);
        Assert.Same(selectedScope, listedScope);
        Assert.Null(view.Params);
        Assert.Single(asked);
        Assert.All([refused, noOne], answer =>
            Assert.Contains("\"code\":\"unauthenticated\"", answer.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_listing_the_platform_refuses_or_answers_otherwise_fails_never_every_tool()
    {
        static async Task<JsonElement> Listed(Func<Task<Result<JsonElement>>> list)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddMcpServer().WithLeveeOperations(o =>
            {
                o.Catalog = Contracts;
                o.Send = (_, _, _, _) => throw new InvalidOperationException("Nothing is called.");
                o.List = (_, _) => list();
            });
            await using var provider = services.BuildServiceProvider();
            return (await McpListingTests.Session(provider, "client", McpListingTests.List())).Answers[0];
        }

        var refused = await Listed(() => Task.FromResult<Result<JsonElement>>(Error.Unavailable("platform.down", "Try again.")));
        var unauthenticated = await Listed(() => Task.FromResult<Result<JsonElement>>(Error.Unauthenticated("The key has expired.")));
        var forbidden = await Listed(() => Task.FromResult<Result<JsonElement>>(Error.Forbidden("access.tenant", "Not this tenant's.")));
        var quota = await Listed(() => Task.FromResult<Result<JsonElement>>(Error.Unavailable(LeveeErrors.QuotaExceeded, "Try again later.")));
        var other = await Listed(() => Task.FromResult<Result<JsonElement>>(JsonSerializer.SerializeToElement(new { name = "probe.echo" })));
        var nameless = await Listed(() => Task.FromResult<Result<JsonElement>>(JsonSerializer.SerializeToElement(new object[] { new { name = "probe.echo" }, new { title = "x" } })));
        var unreached = await Listed(() => throw new HttpRequestException("The platform is unreachable."));
        var empty = await Listed(() => Task.FromResult<Result<JsonElement>>(JsonSerializer.SerializeToElement(Array.Empty<object>())));

        Assert.Contains("\"code\":\"platform.down\"", refused.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(-32603, refused.GetProperty("error").GetProperty("code").GetInt32());
        // The platform's refusal of the caller is the caller's, as the platform answered it.
        Assert.Contains("\"code\":\"unauthenticated\"", unauthenticated.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("\"code\":\"access.tenant\"", forbidden.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal((401, 403, 429), (unauthenticated.GetProperty("error").GetProperty("code").GetInt32(), forbidden.GetProperty("error").GetProperty("code").GetInt32(),
            quota.GetProperty("error").GetProperty("code").GetInt32()));
        Assert.True(other.TryGetProperty("error", out _), other.ToString());
        Assert.True(nameless.TryGetProperty("error", out _), nameless.ToString());
        Assert.True(unreached.TryGetProperty("error", out _), unreached.ToString());
        Assert.Empty(McpListingTests.Names(empty.GetProperty("result")));
        Assert.Equal("private", empty.GetProperty("result").GetProperty("cacheScope").GetString());
        Assert.DoesNotContain(LeveeErrors.CallerUnconfirmed, unreached.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    /// <summary>A 0.19.1 Host's GET /ops answer, every member its OperationView serves, so a 0.20 server beside it lists by it.</summary>
    private const string AnsweredByAnEarlierHost = """
        [{"name":"probe.echo","summary":"Echoes.","access":"member","effects":"read","idempotency":"safe","readOnly":true,"streams":false,
          "input":{"type":"object","properties":{"text":{"type":"string"}}},"result":{"type":"string"},"errors":[],"refusals":["access.unknown"],"metadata":{}},
         {"name":"some.operation_this_server_has_never_heard_of","summary":"","access":"member","effects":"write","idempotency":"none","readOnly":false,
          "streams":false,"input":{},"result":{},"errors":[],"refusals":[],"metadata":{}}]
        """;

    [Fact]
    public async Task An_earlier_platforms_listing_is_read_by_its_names_alone()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMcpServer().WithLeveeOperations(o =>
        {
            o.Catalog = Contracts;
            o.Send = (_, _, _, _) => throw new InvalidOperationException("Nothing is called.");
            o.List = (_, _) => Task.FromResult<Result<JsonElement>>(JsonDocument.Parse(AnsweredByAnEarlierHost).RootElement.Clone());
        });
        await using var provider = services.BuildServiceProvider();

        var (answers, _) = await McpListingTests.Session(provider, "client", McpListingTests.List());

        Assert.Equal(["probe_echo"], McpListingTests.Names(answers[0].GetProperty("result")));
    }

    [Fact]
    public void Send_and_List_are_composed_together()
    {
        var unlisted = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddMcpServer().WithLeveeOperations(o =>
        {
            o.Catalog = Contracts;
            o.Send = (_, _, _, _) => throw new InvalidOperationException();
        }));
        var unsent = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddMcpServer().WithLeveeOperations(o =>
        {
            o.Principal = _ => ValueTask.FromResult<Principal?>(null);
            o.List = (_, _) => throw new InvalidOperationException();
        }));

        Assert.Contains("Fix: o.List = (request, ct) =>", unlisted.Message, StringComparison.Ordinal);
        Assert.StartsWith("List asks the app over the wire Send sends on, and there's no Send. Fix:", unsent.Message, StringComparison.Ordinal);
    }
}

/// <summary>A credential the request presented, selected as the platform's evidence selects it, in the request's own scope.</summary>
internal sealed record SelectingCredential(EvidenceSelection Selection, Grant Scoped, List<Grant> SelectedIn) : IRequestCredential
{
    public Task<EvidenceSelection?> SelectAsync(IServiceProvider services, bool carriesUser)
    {
        SelectedIn.Add(Scoped);
        return Task.FromResult<EvidenceSelection?>(Selection);
    }
}
