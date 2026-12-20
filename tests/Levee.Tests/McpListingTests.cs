using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Levee.Generated;
using Levee.Mcp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Levee.Tests;

/// <summary>A caller granted operations by name, as an app grants a client its scopes.</summary>
public sealed record Granted(string Subject, params string[] Operations) : Principal(Subject);

/// <summary>Grants each caller its own operations, and lists them alone.</summary>
[Refuses("access.unknown")]
internal sealed class ListingAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request.Principal is Granted g && g.Operations.Contains(request.Operation.Name) ? null : Error.Forbidden("access.unknown", "Not granted."));

    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) =>
        ValueTask.FromResult(principal is Granted g && g.Operations.Contains(operation.Name));
}

/// <summary>The same grants, listing nothing of its own.</summary>
[Refuses("access.unknown")]
internal sealed class GrantingAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult(request.Principal is Granted g && g.Operations.Contains(request.Operation.Name) ? null : Error.Forbidden("access.unknown", "Not granted."));
}

[Refuses("access.unknown")]
internal sealed class BrokenListing : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>(null);

    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) =>
        throw new InvalidOperationException("The policy's bug.");
}

/// <summary>Lists every operation and grants none: a listing can't grant a call.</summary>
[Refuses("access.unknown")]
internal sealed class ListsAllGrantsNone : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>(Error.Forbidden("access.unknown", "Not granted."));

    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) => ValueTask.FromResult(true);
}

[Refuses("access.unknown")]
internal sealed class ExplicitListing : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>(null);

    ValueTask<bool> IAccessPolicy.ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) => ValueTask.FromResult(false);
}

[Refuses("access.unknown")]
internal class ListingBase : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>(null);

    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) => ValueTask.FromResult(false);
}

internal sealed class InheritedListing : ListingBase;

/// <summary>A scoped service the caller is made from, as a host's identity lookup is.</summary>
internal sealed record Grant(string Operation);

/// <summary>A credential the request presented, which its scheme refused or took.</summary>
internal sealed record PresentedCredential(bool Refused) : IRequestCredential
{
    public Task<EvidenceSelection?> SelectAsync(IServiceProvider services, bool carriesUser) =>
        Task.FromResult(Refused ? EvidenceSelection.Refused("The credential presented isn't one the platform accepts.") : null);
}

/// <summary>The app's own authentication, its user signed in.</summary>
internal sealed class AppsCredential : IRequestCredential
{
    public Task<EvidenceSelection?> SelectAsync(IServiceProvider services, bool carriesUser) =>
        Task.FromResult<EvidenceSelection?>(EvidenceSelection.App(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new("sub", "someone")], "app"))));
}

/// <summary>tools/list over a real MCP session: what the caller's grants list, and nothing a listing could leak to another.</summary>
public sealed class McpListingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Ours = ["probe_echo", "probe_remember", "probe_refuse", "probe_sneak", "platform_reset"];

    [Fact]
    public async Task A_caller_with_a_narrow_grant_lists_only_what_it_may_call()
    {
        var answers = await Exchange(new ListingAccess(), _ => ValueTask.FromResult<Principal?>(new Granted("agent", "probe.echo")), List());

        var listed = answers[0].GetProperty("result");
        Assert.Equal(["probe_echo"], Names(listed).Where(Ours.Contains));
        Assert.Equal("private", listed.GetProperty("cacheScope").GetString());
    }

    [Fact]
    public async Task A_hidden_tool_called_anyway_is_refused_as_it_is_where_nothing_is_hidden()
    {
        static ValueTask<Principal?> Agent(RequestContext<CallToolRequestParams> _) => ValueTask.FromResult<Principal?>(new Granted("agent", "probe.echo"));

        var hidden = await Exchange(new ListingAccess(), Agent, Call("platform_reset"));
        var listed = await Exchange(new GrantingAccess(), Agent, Call("platform_reset"));

        Assert.Equal(Problem(listed[0]), Problem(hidden[0]));
        Assert.Equal("access.unknown", Problem(hidden[0]));
    }

    [Fact]
    public async Task Each_listing_is_its_callers_own_in_one_session()
    {
        var callers = new Queue<Principal?>([new Granted("a", "probe.echo"), new Granted("b", "probe.sneak"), null]);

        var answers = await Exchange(new ListingAccess(), _ => ValueTask.FromResult(callers.Dequeue()), List(), List(), List());

        Assert.Equal(["probe_echo"], Names(answers[0].GetProperty("result")).Where(Ours.Contains));
        Assert.Equal(["probe_sneak"], Names(answers[1].GetProperty("result")).Where(Ours.Contains));
        Assert.DoesNotContain(Names(answers[2].GetProperty("result")), Ours.Contains);
    }

    [Fact]
    public async Task A_listing_whose_caller_or_policy_fails_answers_an_error_never_every_tool()
    {
        var lookup = await Exchange(new ListingAccess(), _ => throw new TimeoutException("The identity store."), List());
        var policy = await Exchange(new BrokenListing(), _ => ValueTask.FromResult<Principal?>(new Granted("agent")), List());

        Assert.Contains(LeveeErrors.CallerUnconfirmed, lookup[0].GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("\"code\":\"internal\"", policy[0].GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal((-32603, -32603), (lookup[0].GetProperty("error").GetProperty("code").GetInt32(), policy[0].GetProperty("error").GetProperty("code").GetInt32()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_refused_credential_is_refused_its_listing_never_listed_as_the_anonymous_caller(bool policyLists)
    {
        IAccessPolicy policy = policyLists ? new ListsAllGrantsNone() : new GrantingAccess();
        await using var provider = Provider(policy, _ => throw new InvalidOperationException("No caller is made for a refused credential."),
            more: services => services.AddScoped<IRequestCredential>(_ => new PresentedCredential(Refused: true)));

        var (answers, _) = await Session(provider, "client", List());

        Assert.Contains("\"code\":\"unauthenticated\"", answers[0].GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        // The caller's own refusal, never the server's internal error.
        Assert.Equal(401, answers[0].GetProperty("error").GetProperty("code").GetInt32());
    }

    /// <summary>
    /// A refused credential calling a tool that takes a bound input is refused as any call is, before anything is bound; and a
    /// remote projection refuses its listing alike.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_refused_credential_is_refused_its_bound_tools_and_a_remote_projections_listing(bool remote)
    {
        var services = new ServiceCollection();
        services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy>(new GrantingAccess())
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(new ConfigurationBuilder().AddInMemoryCollection([new("Probe:Greeter", "en")]).Build());
        services.AddLogging();
        services.AddScoped<IRequestCredential>(_ => new PresentedCredential(Refused: true));
        services.AddMcpServer().WithLeveeOperations(o =>
        {
            if (remote)
            {
                o.Catalog = LeveeComposition.Catalog;
                o.Send = (_, _, _, _) => throw new InvalidOperationException("Nothing is sent for a refused credential.");
                o.List = (_, _) => throw new InvalidOperationException("Nothing is listed for a refused credential.");
            }
            else
            {
                o.Principal = _ => throw new InvalidOperationException("No caller is made for a refused credential.");
            }
            o.BoundInputs = ["text"];
            o.Bind = (_, _) => throw new InvalidOperationException("Nothing is bound for a refused credential.");
        });
        await using var provider = services.BuildServiceProvider();

        var (answers, _) = await Session(provider, "client", Call("probe_echo"), List());

        Assert.True(answers[0].GetProperty("result").GetProperty("isError").GetBoolean(), answers[0].ToString());
        Assert.Contains("\"code\":\"unauthenticated\"", answers[0].GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Contains("\"code\":\"unauthenticated\"", answers[1].GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(401, answers[1].GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task A_credential_that_holds_is_listed_as_its_caller()
    {
        await using var provider = Provider(new ListingAccess(), _ => ValueTask.FromResult<Principal?>(new Granted("agent", "probe.echo")),
            more: services => services.AddScoped<IRequestCredential>(_ => new PresentedCredential(Refused: false)));

        var (answers, _) = await Session(provider, "client", List());

        Assert.Equal(["probe_echo"], Names(answers[0].GetProperty("result")).Where(Ours.Contains));
    }

    /// <summary>
    /// Where the app's policy lists no one by caller, a caller's credential's access words still narrow its listing, as GET /ops'
    /// do, over stdio as over HTTP; a caller of no limited credential, or no one who presented nothing, is listed every tool as
    /// before, and a credential or a signed-in user that maps to no one none.
    /// </summary>
    [Fact]
    public async Task A_credentials_access_words_narrow_its_listing_whatever_the_policy_lists()
    {
        var limited = await Exchange(new GrantingAccess(), _ => ValueTask.FromResult<Principal?>(new BackOffice("ops", new HashSet<string> { "platform" })), List());
        var whole = await Exchange(new GrantingAccess(), _ => ValueTask.FromResult<Principal?>(new Granted("agent", "probe.echo")), List());
        var anonymous = await Exchange(new GrantingAccess(), _ => ValueTask.FromResult<Principal?>(null), List());
        await using var unmapped = Provider(new GrantingAccess(), _ => ValueTask.FromResult<Principal?>(null),
            more: services => services.AddScoped<IRequestCredential>(_ => new AppsCredential()));
        var (noOne, _) = await Session(unmapped, "client", List());
        await using var signedIn = Provider(new GrantingAccess(), _ => ValueTask.FromResult<Principal?>(null),
            options => options.Filters.Message.IncomingFilters.Add(next => async (context, ct) =>
            {
                // Signed in by an identity that isn't the first.
                context.User = new System.Security.Claims.ClaimsPrincipal([new System.Security.Claims.ClaimsIdentity(),
                    new System.Security.Claims.ClaimsIdentity([new("sub", "someone")], "test")]);
                await next(context, ct);
            }));
        var (userOfNoOne, _) = await Session(signedIn, "client", List());

        var narrowed = limited[0].GetProperty("result");
        Assert.Equal(["platform_reset"], Names(narrowed).Where(Ours.Contains));
        Assert.Equal("private", narrowed.GetProperty("cacheScope").GetString());
        Assert.Equal(Ours.Order(), Names(whole[0].GetProperty("result")).Where(Ours.Contains).Order());
        Assert.Equal(Ours.Order(), Names(anonymous[0].GetProperty("result")).Where(Ours.Contains).Order());
        Assert.DoesNotContain(Names(noOne[0].GetProperty("result")), Ours.Contains);
        Assert.DoesNotContain(Names(userOfNoOne[0].GetProperty("result")), Ours.Contains);
    }

    [Fact]
    public async Task A_tool_listed_is_still_refused_by_the_policys_decision_on_the_call()
    {
        var answers = await Exchange(new ListsAllGrantsNone(), _ => ValueTask.FromResult<Principal?>(new Granted("agent")), List(), Call("platform_reset"));

        Assert.Contains("platform_reset", Names(answers[0].GetProperty("result")));
        Assert.Equal("access.unknown", Problem(answers[1]));
    }

    [Fact]
    public async Task The_caller_is_made_from_the_requests_user_items_and_scoped_services_as_a_call_is()
    {
        await using var provider = Provider(new ListingAccess(), request => ValueTask.FromResult<Principal?>(
                new Granted(request.User!.FindFirst("sub")!.Value, (string)request.Items["grant"]!, request.Services!.GetRequiredService<Grant>().Operation)),
            options => options.Filters.Message.IncomingFilters.Add(next => async (context, ct) =>
            {
                context.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new("sub", "agent")], "test"));
                context.Items["grant"] = "probe.echo";
                await next(context, ct);
            }),
            services => services.AddScoped(_ => new Grant("probe.sneak")));

        var (answers, _) = await Session(provider, "client", List());

        Assert.Equal(["probe_echo", "probe_sneak"], Names(answers[0].GetProperty("result")).Where(Ours.Contains).Order());
    }

    [Fact]
    public async Task Sessions_sharing_one_server_are_each_listed_their_own_and_none_is_told_the_list_changed()
    {
        Dictionary<string, Granted> callers = new() { ["a"] = new("a", "probe.echo"), ["b"] = new("b", "probe.sneak") };
        await using var provider = Provider(new ListingAccess(), request => ValueTask.FromResult<Principal?>(callers[request.Server.ClientInfo!.Name]),
            options => options.ToolCollection = [McpServerTool.Create(() => "the app's own", new McpServerToolCreateOptions { Name = "app_own" })]);

        var sessions = await Task.WhenAll(Session(provider, "a", List(), List(), Ping()), Session(provider, "b", List(), List(), Ping()));

        foreach (var (name, (answers, lines)) in new[] { ("probe_echo", sessions[0]), ("probe_sneak", sessions[1]) })
        {
            Assert.All(answers.Take(2), listed => Assert.Equal([name], Names(listed.GetProperty("result")).Where(Ours.Contains)));
            Assert.All(answers.Take(2), listed => Assert.Contains("app_own", Names(listed.GetProperty("result"))));
            Assert.DoesNotContain(lines, line => line.Contains("list_changed", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_caller_the_apps_admission_refuses_is_listed_no_tool_and_one_it_admits_what_the_policy_lists()
    {
        static ServiceProvider Admitting(string subject) => Provider(new ListingAccess(), _ => ValueTask.FromResult<Principal?>(new Granted(subject, "probe.echo")),
            more: s => s.AddSingleton<ListingLog>().AddScoped<IAdmission, SuspendedAdmission>());
        await using var suspended = Admitting("suspended-1");
        await using var standing = Admitting("agent");

        var (refused, _) = await Session(suspended, "client", List(), EchoCall);
        var (admitted, _) = await Session(standing, "client", List());

        Assert.DoesNotContain(Names(refused[0].GetProperty("result")), Ours.Contains);
        Assert.Equal("private", refused[0].GetProperty("result").GetProperty("cacheScope").GetString());
        Assert.Equal("admission.closed", Problem(refused[1]));
        Assert.Equal(["probe_echo"], Names(admitted[0].GetProperty("result")).Where(Ours.Contains));
    }

    [Fact]
    public async Task A_tool_only_an_admission_hides_is_listed_to_no_one_and_still_runs_when_called()
    {
        await using var provider = Provider(new GrantingAccess(), _ => ValueTask.FromResult<Principal?>(new Granted("agent", "probe.echo", "probe.sneak")),
            more: s => s.AddSingleton<ListingLog>().AddScoped<IAdmission, HidesEcho>());

        var (answers, _) = await Session(provider, "client", List(), EchoCall);

        Assert.Equal(Ours.Where(t => t != "probe_echo").Order(), Names(answers[0].GetProperty("result")).Where(Ours.Contains).Order());
        Assert.False(answers[1].GetProperty("result").TryGetProperty("isError", out var error) && error.GetBoolean());
    }

    [Fact]
    public async Task A_policy_answers_listing_whether_it_implements_it_explicitly_or_inherits_it()
    {
        static async Task<bool> ListsByCaller(IAccessPolicy policy)
        {
            await using var listing = DispatcherTests.Services(new Store(), new Outcomes(), more: s => s.AddSingleton(policy)).GetRequiredService<Dispatcher>().Listing();
            return listing.ByCaller;
        }

        Assert.True(await ListsByCaller(new ListingAccess()));
        Assert.True(await ListsByCaller(new ExplicitListing()));
        Assert.True(await ListsByCaller(new InheritedListing()));
        Assert.False(await ListsByCaller(new GrantingAccess()));
    }

    private const string EchoCall = """{"method":"tools/call","params":{"name":"probe_echo","arguments":{"text":"hi"}}}""";

    internal static string List() => """{"method":"tools/list","params":{}}""";

    private static string Ping() => """{"method":"ping","params":{}}""";

    private static string Call(string tool) => """{"method":"tools/call","params":{"name":""" + JsonSerializer.Serialize(tool) + ""","arguments":{}}}""";

    internal static IEnumerable<string> Names(JsonElement listed) => listed.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!);

    internal static string? Problem(JsonElement answer)
    {
        var result = answer.GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean());
        return JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!).RootElement.GetProperty("code").GetString();
    }

    private static async Task<List<JsonElement>> Exchange(IAccessPolicy policy, Func<RequestContext<CallToolRequestParams>, ValueTask<Principal?>> principal,
        params string[] requests)
    {
        await using var provider = Provider(policy, principal);
        return (await Session(provider, "client", requests)).Answers;
    }

    private static ServiceProvider Provider(IAccessPolicy policy, Func<RequestContext<CallToolRequestParams>, ValueTask<Principal?>> principal,
        Action<McpServerOptions>? options = null, Action<IServiceCollection>? more = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(new Store())
            .AddSingleton(policy)
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(new ConfigurationBuilder().AddInMemoryCollection([new("Probe:Greeter", "en")]).Build());
        services.AddLogging();
        more?.Invoke(services);
        services.AddMcpServer(o => options?.Invoke(o)).WithLeveeOperations(principal);
        return services.BuildServiceProvider();
    }

    /// <summary>Each request in one session of the provider's server, answered in order after the handshake, and every line it sent.</summary>
    internal static async Task<(List<JsonElement> Answers, List<string> Lines)> Session(IServiceProvider provider, string client, params string[] requests)
    {
        var toServer = new Pipe();
        var toClient = new Pipe();
        await using var server = McpServer.Create(new StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream()),
            provider.GetRequiredService<IOptions<McpServerOptions>>().Value, NullLoggerFactory.Instance, provider);
        var running = server.RunAsync(Ct);
        var send = toServer.Writer.AsStream();
        var answers = new StreamReader(toClient.Reader.AsStream(), Encoding.UTF8);
        List<string> lines = [];

        await Line(send, """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":""" +
            JsonSerializer.Serialize(client) + ""","version":"1"}}}""");
        await Answer(answers, 0, lines);
        await Line(send, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        List<JsonElement> answered = [];
        for (var i = 0; i < requests.Length; i++)
        {
            await Line(send, $$"""{"jsonrpc":"2.0","id":{{i + 1}},{{requests[i][1..]}}""");
            answered.Add(await Answer(answers, i + 1, lines));
        }
        await toServer.Writer.CompleteAsync();
        await running;
        return (answered, lines);
    }

    private static async Task Line(Stream to, string json)
    {
        await to.WriteAsync(Encoding.UTF8.GetBytes(json + "\n"), Ct);
        await to.FlushAsync(Ct);
    }

    private static async Task<JsonElement> Answer(StreamReader from, int id, List<string> lines)
    {
        while (await from.ReadLineAsync(Ct) is { } line)
        {
            lines.Add(line);
            var message = JsonDocument.Parse(line).RootElement;
            if (message.TryGetProperty("id", out var answered) && answered.GetInt32() == id)
            {
                return message.Clone();
            }
        }
        throw new InvalidOperationException($"The server closed before answering {id}.");
    }
}
