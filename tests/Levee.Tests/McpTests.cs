using System.Text.Json;
using Levee.Generated;
using Levee.Mcp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Levee.Tests;

public sealed class McpTests
{
    private static readonly Member Ada = new("ada", "acme", Admin: true);

    private static (Func<string, JsonElement, CancellationToken, Task<Result<JsonElement>>> Send, List<OperationTool> Tools) Build(
        LeveeMcpOptions? mcp = null, Principal? caller = null)
    {
        var services = DispatcherTests.Services(new Store(), new Outcomes());
        var dispatcher = services.GetRequiredService<Dispatcher>();
        var tools = OperationTool.For(services.GetRequiredService<OperationCatalog>(),
            mcp ?? new LeveeMcpOptions { Principal = _ => ValueTask.FromResult<Principal?>(Ada) });
        return ((name, input, ct) => dispatcher.SendFromClientAsync(Entry.Http, name, input, caller ?? Ada, ct), tools);
    }

    [Fact]
    public void A_tools_input_carries_each_numbers_unit()
    {
        var (_, tools) = Build();
        var input = tools.Single(t => t.ProtocolTool.Name == "probe_price_quote").ProtocolTool.InputSchema.GetProperty("properties");

        Assert.Equal("USD", input.GetProperty("amount").GetProperty(LeveeJson.UnitKeyword).GetString());
        Assert.Equal("day", input.GetProperty("grace").GetProperty("items").GetProperty(LeveeJson.UnitKeyword).GetString());
        Assert.Equal("cent", input.GetProperty("tip").GetProperty(LeveeJson.UnitKeyword).GetString());
    }

    [Fact]
    public void A_tool_per_operation_a_client_may_call_named_by_a_fixed_rule()
    {
        var (_, tools) = Build();
        var names = tools.Select(t => t.ProtocolTool.Name).ToList();
        var remember = tools.Single(t => t.ProtocolTool.Name == "probe_remember").ProtocolTool;

        Assert.Contains("probe_echo", names);
        Assert.DoesNotContain("auth_sign_in", names);
        Assert.DoesNotContain("probe_ticks", names);
        Assert.Equal((false, false, true), (remember.Annotations!.ReadOnlyHint, remember.Annotations.IdempotentHint, remember.Annotations.DestructiveHint));
        Assert.True(remember.InputSchema.GetProperty("properties").GetProperty("pin").GetProperty("writeOnly").GetBoolean());
    }

    [Fact]
    public async Task A_call_goes_through_the_dispatcher_and_answers_its_result_or_its_problem()
    {
        var (send, tools) = Build();
        var echo = tools.Single(t => t.ProtocolTool.Name == "probe_echo");
        var refuse = tools.Single(t => t.ProtocolTool.Name == "probe_refuse");

        var said = await echo.CallAsync(send, new Dictionary<string, JsonElement> { ["text"] = JsonSerializer.SerializeToElement("hi") }, null, CancellationToken.None);
        var refused = await refuse.CallAsync(send, null, null, CancellationToken.None);
        var anonymous = await echo.CallAsync((_, _, _) => Task.FromResult<Result<JsonElement>>(Error.Unauthenticated("Sign in first.")), null, null,
            CancellationToken.None);

        Assert.Equal("""{"said":"hi"}""", Assert.IsType<TextContentBlock>(Assert.Single(said.Content)).Text);
        Assert.NotEqual(true, said.IsError);
        Assert.True(refused.IsError);
        Assert.Contains("\"code\":\"probe.refused\"", Assert.IsType<TextContentBlock>(Assert.Single(refused.Content)).Text, StringComparison.Ordinal);
        Assert.Contains("\"code\":\"unauthenticated\"", Assert.IsType<TextContentBlock>(Assert.Single(anonymous.Content)).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_principal_the_host_made_without_a_subject_is_answered_internal_and_not_to_retry()
    {
        var (_, tools) = Build(new LeveeMcpOptions { Principal = _ => ValueTask.FromResult<Principal?>(new Member(" ", "acme")) });
        var echo = tools.Single(t => t.ProtocolTool.Name == "probe_echo");
        await using var server = McpServer.Create(new StreamServerTransport(Stream.Null, Stream.Null), new McpServerOptions());
        var request = new RequestContext<CallToolRequestParams>(server, new JsonRpcRequest { Method = "tools/call" }, new CallToolRequestParams { Name = "probe_echo" });

        var answered = await echo.InvokeAsync(request, CancellationToken.None);
        var problem = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(answered.Content)).Text).RootElement;

        Assert.True(answered.IsError);
        Assert.Equal(LeveeErrors.Internal, problem.GetProperty("code").GetString());
        Assert.False(problem.GetProperty("transient").GetBoolean());
    }

    [Fact]
    public void Two_operations_one_tool_name_fail_as_the_catalog_is_made_naming_where_each_is_declared()
    {
        var clash = Assert.Throws<InvalidOperationException>(() => new OperationCatalog(
        [
            OperationDescriptor.Create<Echo, EchoView>("a.b_c", "", "member", Effects.Read, Idempotency.Safe, platform: true),
            OperationDescriptor.Create<Crash, Unit>("a_b.c", "", "member", Effects.Read, Idempotency.Safe, platform: true),
        ]));

        Assert.Contains("MCP tool a_b_c", clash.Message, StringComparison.Ordinal);
        Assert.Contains($"{typeof(Echo).FullName} in Levee.Tests", clash.Message, StringComparison.Ordinal);
        Assert.Contains($"{typeof(Crash).FullName} in Levee.Tests", clash.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_server_offers_the_catalogs_tools()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .AddInMemoryCollection([new("Probe:Greeter", "en")]).Build());
        services.AddLogging();
        services.AddMcpServer().WithLeveeOperations(_ => ValueTask.FromResult<Principal?>(Ada), d => d.Name.StartsWith("probe.", StringComparison.Ordinal));
        using var provider = services.BuildServiceProvider();

        var tools = provider.GetRequiredService<IOptions<McpServerOptions>>().Value.ToolCollection!;

        Assert.Contains(tools, t => t.ProtocolTool.Name == "probe_echo");
        Assert.DoesNotContain(tools, t => t.ProtocolTool.Name == "platform_reset");
    }

    [Theory]
    [InlineData("text")]
    [InlineData("TEXT")]
    [InlineData("Text")]
    public async Task A_bound_input_is_the_servers_not_the_models(string spelling)
    {
        var (send, tools) = Build(new LeveeMcpOptions { BoundInputs = ["text"], Bind = (_, _) => ValueTask.FromResult<IReadOnlyDictionary<string, JsonElement>>(new Dictionary<string, JsonElement>()) });
        var echo = tools.Single(t => t.ProtocolTool.Name == "probe_echo");

        var said = await echo.CallAsync(send, new Dictionary<string, JsonElement> { [spelling] = JsonSerializer.SerializeToElement("from the model") },
            new Dictionary<string, JsonElement> { ["text"] = JsonSerializer.SerializeToElement("from the server") }, CancellationToken.None);

        Assert.False(echo.ProtocolTool.InputSchema.GetProperty("properties").TryGetProperty("text", out _));
        Assert.Equal("""{"said":"from the server"}""", Assert.IsType<TextContentBlock>(Assert.Single(said.Content)).Text);
    }

    [Fact]
    public async Task A_result_can_be_rendered_as_other_content()
    {
        var (send, tools) = Build(new LeveeMcpOptions
        {
            Render = (d, result) => d.Name == "probe.echo" ? [new ImageContentBlock { Data = System.Text.Encoding.UTF8.GetBytes(result.GetProperty("said").GetString()!), MimeType = "image/png" }] : null,
        });

        var shown = await tools.Single(t => t.ProtocolTool.Name == "probe_echo")
            .CallAsync(send, new Dictionary<string, JsonElement> { ["text"] = JsonSerializer.SerializeToElement("aGk=") }, null, CancellationToken.None);

        Assert.Equal("image/png", Assert.IsType<ImageContentBlock>(Assert.Single(shown.Content)).MimeType);
    }

    [Fact]
    public async Task A_render_that_fails_answers_the_result_as_json()
    {
        var (send, tools) = Build(new LeveeMcpOptions { Render = (_, _) => throw new InvalidOperationException("The renderer's bug.") });

        var said = await tools.Single(t => t.ProtocolTool.Name == "probe_echo")
            .CallAsync(send, new Dictionary<string, JsonElement> { ["text"] = JsonSerializer.SerializeToElement("hi") }, null, CancellationToken.None);

        Assert.Equal("""{"said":"hi"}""", Assert.IsType<TextContentBlock>(Assert.Single(said.Content)).Text);
    }

    [Fact]
    public async Task A_binding_reaches_only_the_tools_that_take_it()
    {
        var (send, tools) = Build(new LeveeMcpOptions
        {
            BoundInputs = ["text"],
            Bind = (_, _) => ValueTask.FromResult<IReadOnlyDictionary<string, JsonElement>>(new Dictionary<string, JsonElement> { ["text"] = JsonSerializer.SerializeToElement("bound") }),
        });

        var now = await tools.Single(t => t.ProtocolTool.Name == "probe_now").CallAsync(send, new Dictionary<string, JsonElement>(),
            new Dictionary<string, JsonElement> { ["text"] = JsonSerializer.SerializeToElement("bound") }, CancellationToken.None);

        Assert.NotEqual(true, now.IsError);
    }

    [Fact]
    public void A_bound_input_leaves_the_schema_in_any_casing()
    {
        var (_, tools) = Build(new LeveeMcpOptions { BoundInputs = ["Text"], Bind = (_, _) => default });

        Assert.False(tools.Single(t => t.ProtocolTool.Name == "probe_echo").ProtocolTool.InputSchema.GetProperty("properties").TryGetProperty("text", out _));
    }

    [Fact]
    public void A_server_with_no_dispatcher_projects_a_catalog_it_sends_over_the_wire()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMcpServer().WithLeveeOperations(o =>
        {
            o.Catalog = LeveeComposition.Catalog;
            o.Send = (_, name, _, _) => Task.FromResult<Result<JsonElement>>(JsonSerializer.SerializeToElement(new { sent = name }));
            o.List = (_, _) => Task.FromResult<Result<JsonElement>>(JsonSerializer.SerializeToElement(Array.Empty<object>()));
        });
        using var provider = services.BuildServiceProvider();

        Assert.Contains(provider.GetRequiredService<IOptions<McpServerOptions>>().Value.ToolCollection!, t => t.ProtocolTool.Name == "probe_echo");
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddMcpServer().WithLeveeOperations(_ => { }));
    }

    [Fact]
    public void Identity_finds_a_tool_by_its_mcp_name_with_the_words_the_model_hands_out_and_not_those_bound()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .AddInMemoryCollection([new("Probe:Greeter", "en")]).Build());
        services.AddMcpServer().WithLeveeOperations(o =>
        {
            o.Principal = _ => ValueTask.FromResult<Principal?>(Ada);
            o.BoundInputs = ["word"];
            o.Bind = (_, _) => ValueTask.FromResult<IReadOnlyDictionary<string, JsonElement>>(new Dictionary<string, JsonElement>());
        });
        using var provider = services.BuildServiceProvider();

        var tool = provider.GetRequiredService<IProjectedTools>().Find("mcp_probe_grant");

        Assert.Equal("mcp_probe.grant", tool?.Descriptor.Name);
        Assert.Equal([new HandedOut("access", Collection: true)], tool!.HandsOut);
        Assert.Null(provider.GetRequiredService<IProjectedTools>().Find("mcp_probe.grant"));
    }

    [Fact]
    public async Task A_bound_input_Bind_omits_is_refused_though_the_model_sent_it()
    {
        var (send, tools) = Build(new LeveeMcpOptions { BoundInputs = ["text"], Bind = (_, _) => default });
        var echo = tools.Single(t => t.ProtocolTool.Name == "probe_echo");
        var fromModel = new Dictionary<string, JsonElement> { ["text"] = JsonSerializer.SerializeToElement("from the model") };

        await Assert.ThrowsAsync<InvalidOperationException>(() => echo.CallAsync(send, fromModel, new Dictionary<string, JsonElement>(), CancellationToken.None));
    }
}

[Operation("mcp_probe.grant", "platform", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true)]
public sealed record McpGrant([property: HandsOutAccess] IReadOnlyList<string> Access, [property: HandsOutAccess] string Word, string Note) : IOperation<Unit>;

internal sealed class McpGrantHandler : IOperationHandler<McpGrant, Unit>
{
    public Task<Result<Unit>> HandleAsync(McpGrant operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

internal sealed record HandsOutProbe([property: HandsOutAccess] IReadOnlyList<string> Access,
    [property: HandsOutAccess, System.Text.Json.Serialization.JsonPropertyName("one_word")] string Word, string Other);

internal sealed record HandsOutWrongly([property: HandsOutAccess] int Count);

public sealed class HandedOutTests
{
    [Fact]
    public void A_marked_input_is_read_by_its_wire_name_a_list_or_one_word_and_one_the_server_binds_never()
    {
        Assert.Equal([new HandedOut("access", Collection: true), new HandedOut("one_word", Collection: false)], HandedOut.Of(typeof(HandsOutProbe), []));
        Assert.Equal([new HandedOut("one_word", Collection: false)], HandedOut.Of(typeof(HandsOutProbe), ["ACCESS"]));
        Assert.Empty(HandedOut.Of(typeof(HandsOutProbe), ["access", "One_Word"]));
    }

    [Fact]
    public void A_mark_on_anything_but_access_words_fails_as_the_tool_is_made()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => HandedOut.Of(typeof(HandsOutWrongly), []));

        Assert.StartsWith("[HandsOutAccess] marks HandsOutWrongly.Count, a Int32", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
    }
}
