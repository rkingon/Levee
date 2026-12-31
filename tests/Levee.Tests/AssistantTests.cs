using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Levee.Assistant;
using Levee.Generated;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Levee.Tests;

public sealed record AssistantNote(string Tenant, string Text);

[Operation("assistant_probe.write", "assistant.write", Summary = "Writes a note.", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record AssistantWrite(Guid Id, string Tenant, string Text) : IOperation<AssistantNote>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("assistant_probe.read", "assistant.read", Summary = "Reads the tenant's notes.")]
public sealed record AssistantRead([property: JsonPropertyName("project")] string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Its scope joined from two members: no one member carries it.</summary>
[Operation("assistant_probe.joined", "assistant.read")]
public sealed record AssistantJoined(string Tenant, string Region) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Region + Tenant;
}

/// <summary>Its scope read from whichever of two members is set: the first, set, carries it.</summary>
[Operation("assistant_probe.either", "assistant.read")]
public sealed record AssistantEither(string? Tenant, string? Other) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Other ?? Tenant!;
}

[Operation("assistant_probe.org", "assistant.read", Level = ScopeLevel.Parent)]
public sealed record AssistantOrg(string Organization) : IOperation<int>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

/// <summary>No scope of its own, a project named as an ordinary input: a tool at no place alone.</summary>
[Operation("assistant_probe.across", "assistant.read", Unscoped = true)]
public sealed record AssistantAcross(string Project) : IOperation<string>;

[Operation("assistant_probe.turn", "assistant.write", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AssistantTurn(string Tenant, string Conversation, string Text) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record AssistantKey([property: Secret] string Key);

[Operation("assistant_probe.key", "assistant.write", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AssistantIssueKey(string Tenant) : IOperation<AssistantKey>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("assistant_probe.purge", "assistant.write", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Destructive = true)]
public sealed record AssistantPurge(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>Its scope a key it parses: a getter that throws on what it's sent.</summary>
[Operation("assistant_probe.parsed", "assistant.read")]
public sealed record AssistantParsed(string Tenant) : IOperation<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Guid.Parse(Tenant).ToString();
}

internal sealed class AssistantParsedHandler(AssistantRuns runs) : IOperationHandler<AssistantParsed, int>
{
    public Task<Result<int>> HandleAsync(AssistantParsed operation, OperationContext context, CancellationToken ct)
    {
        runs.Ran.Enqueue((context.Descriptor.Name, context.Scope.Key, context.Scope.Parent, operation));
        return Task.FromResult<Result<int>>(1);
    }
}

internal sealed class AssistantRuns
{
    public System.Collections.Concurrent.ConcurrentQueue<(string Operation, string? Scope, string? Parent, object Input)> Ran { get; } = new();
}

internal sealed class AssistantWriteHandler(AssistantRuns runs) : IOperationHandler<AssistantWrite, AssistantNote>
{
    public Task<Result<AssistantNote>> HandleAsync(AssistantWrite operation, OperationContext context, CancellationToken ct)
    {
        runs.Ran.Enqueue((context.Descriptor.Name, context.Scope.Key, context.Scope.Parent, operation));
        return Task.FromResult<Result<AssistantNote>>(new AssistantNote(operation.Tenant, operation.Text));
    }
}

internal sealed class AssistantReadHandler(AssistantRuns runs) : IOperationHandler<AssistantRead, int>
{
    public Task<Result<int>> HandleAsync(AssistantRead operation, OperationContext context, CancellationToken ct)
    {
        runs.Ran.Enqueue((context.Descriptor.Name, context.Scope.Key, context.Scope.Parent, operation));
        return Task.FromResult<Result<int>>(3);
    }
}

internal sealed class AssistantJoinedHandler(AssistantRuns runs) : IOperationHandler<AssistantJoined, int>
{
    public Task<Result<int>> HandleAsync(AssistantJoined operation, OperationContext context, CancellationToken ct)
    {
        runs.Ran.Enqueue((context.Descriptor.Name, context.Scope.Key, context.Scope.Parent, operation));
        return Task.FromResult<Result<int>>(1);
    }
}

internal sealed class AssistantEitherHandler(AssistantRuns runs) : IOperationHandler<AssistantEither, int>
{
    public Task<Result<int>> HandleAsync(AssistantEither operation, OperationContext context, CancellationToken ct)
    {
        runs.Ran.Enqueue((context.Descriptor.Name, context.Scope.Key, context.Scope.Parent, operation));
        return Task.FromResult<Result<int>>(1);
    }
}

internal sealed class AssistantOrgHandler(AssistantRuns runs) : IOperationHandler<AssistantOrg, int>
{
    public Task<Result<int>> HandleAsync(AssistantOrg operation, OperationContext context, CancellationToken ct)
    {
        runs.Ran.Enqueue((context.Descriptor.Name, context.Scope.Key, context.Scope.Parent, operation));
        return Task.FromResult<Result<int>>(2);
    }
}

internal sealed class AssistantAcrossHandler : IOperationHandler<AssistantAcross, string>
{
    public Task<Result<string>> HandleAsync(AssistantAcross operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(operation.Project);
}

internal sealed class AssistantTurnHandler(AssistantRuns runs) : IOperationHandler<AssistantTurn, string>
{
    public Task<Result<string>> HandleAsync(AssistantTurn operation, OperationContext context, CancellationToken ct)
    {
        runs.Ran.Enqueue((context.Descriptor.Name, context.Scope.Key, context.Scope.Parent, operation));
        return Task.FromResult<Result<string>>(operation.Conversation);
    }
}

internal sealed class AssistantIssueKeyHandler(AssistantRuns runs) : IOperationHandler<AssistantIssueKey, AssistantKey>
{
    public Task<Result<AssistantKey>> HandleAsync(AssistantIssueKey operation, OperationContext context, CancellationToken ct)
    {
        runs.Ran.Enqueue((context.Descriptor.Name, context.Scope.Key, context.Scope.Parent, operation));
        return Task.FromResult<Result<AssistantKey>>(new AssistantKey("sk-once-only"));
    }
}

internal sealed class AssistantPurgeHandler(AssistantRuns runs) : IOperationHandler<AssistantPurge, Unit>
{
    public Task<Result<Unit>> HandleAsync(AssistantPurge operation, OperationContext context, CancellationToken ct)
    {
        runs.Ran.Enqueue((context.Descriptor.Name, context.Scope.Key, context.Scope.Parent, operation));
        return Task.FromResult<Result<Unit>>(Unit.Value);
    }
}

/// <summary>
/// A signed-in person's operations as an assistant's tools, in-process, on no database: which are tools at each place, the
/// place filled in and held, the app's options, and a whole chat run by Microsoft.Extensions.AI over a scripted model.
/// </summary>
public sealed class AssistantTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly HerePerson Pat = new("pat");

    private readonly Store _store = new() { Roles = ["editor"] };
    private readonly AssistantRuns _runs = new();

    private ServiceProvider Build(Action<LeveeAssistantOptions>? configure = null) => new ServiceCollection()
        .AddSingleton(_store)
        .AddSingleton(_runs)
        .AddSingleton<IOperationOutcome>(new Outcomes())
        .AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>))
        .AddSingleton<IAccessPolicy, ListsAllGrantsAll>()
        .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
        .AddLeveeOperations(new ConfigurationBuilder().AddInMemoryCollection([new("Probe:Greeter", "en")]).Build(),
            o => o.Membership(m => m.Role("editor", "assistant.read", "assistant.write").Role("reader", "assistant.read")))
        .AddLeveeAssistant(o =>
        {
            o.Include = d => d.Name.StartsWith("assistant_probe.", StringComparison.Ordinal);
            configure?.Invoke(o);
        })
        .BuildServiceProvider();

    private static async Task<IReadOnlyList<AIFunction>> ToolsAsync(ServiceProvider services, AssistantPlace place, Principal? person = null)
    {
        var tools = await services.GetRequiredService<LeveeAssistant>().ToolsAsync(person ?? Pat, place, Ct);
        Assert.True(tools.IsSuccess, tools.Error?.Message);
        return tools.Value;
    }

    private static AIFunction Tool(IReadOnlyList<AIFunction> tools, string name) => tools.Single(t => t.Name == name);

    private static JsonElement Json(object? answer) => Assert.IsType<JsonElement>(answer);

    private static ValueTask<object?> CallAsync(AIFunction tool, object arguments) =>
        tool.InvokeAsync(new AIFunctionArguments(JsonSerializer.SerializeToElement(arguments).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone())), Ct);

    [Fact]
    public async Task Each_place_has_the_operations_that_run_there_and_none_of_any_other()
    {
        using var services = Build();

        var project = (await ToolsAsync(services, AssistantPlace.Project("acme"))).Select(t => t.Name).Order().ToList();
        var organization = (await ToolsAsync(services, AssistantPlace.Organization("org"))).Select(t => t.Name).ToList();
        var none = (await ToolsAsync(services, AssistantPlace.None)).Select(t => t.Name).ToList();

        Assert.Equal(["assistant_probe_either", "assistant_probe_joined", "assistant_probe_key", "assistant_probe_parsed", "assistant_probe_purge",
            "assistant_probe_read", "assistant_probe_turn", "assistant_probe_write"], project);
        Assert.Equal(["assistant_probe_org"], organization);
        Assert.Equal(["assistant_probe_across"], none);
    }

    [Fact]
    public async Task The_place_is_out_of_the_schema_and_filled_into_each_call_whatever_the_model_sends_in_any_casing()
    {
        using var services = Build();
        var tools = await ToolsAsync(services, AssistantPlace.Project("acme"));
        var write = Tool(tools, "assistant_probe_write");
        var read = Tool(tools, "assistant_probe_read");

        var wrote = await CallAsync(write, new { id = Guid.NewGuid(), TENANT = "globex", text = "hi" });
        var counted = await CallAsync(read, new { project = "globex" });

        Assert.False(write.JsonSchema.GetProperty("properties").TryGetProperty("tenant", out _));
        Assert.False(read.JsonSchema.GetProperty("properties").TryGetProperty("project", out _));
        Assert.Equal("acme", Json(wrote).GetProperty("tenant").GetString());
        Assert.Equal(3, Json(counted).GetInt32());
        Assert.All(_runs.Ran, r => Assert.Equal("acme", r.Scope));
    }

    [Fact]
    public async Task An_id_type_of_the_apps_own_that_carries_the_place_is_out_of_the_schema_and_filled()
    {
        using var services = Build(o => o.Include = d => d.Name == "mcp_probe.typed_org");
        var organization = Guid.NewGuid().ToString();
        var typed = Tool(await ToolsAsync(services, AssistantPlace.Organization(organization)), "mcp_probe_typed_org");

        var answered = await CallAsync(typed, new { });

        Assert.Empty(typed.JsonSchema.GetProperty("properties").EnumerateObject());
        Assert.Equal(1, Json(answered).GetInt32());
    }

    [Fact]
    public async Task The_member_its_key_reads_first_is_filled_with_the_place_and_another_can_not_move_it()
    {
        using var services = Build();
        var either = Tool(await ToolsAsync(services, AssistantPlace.Project("acme")), "assistant_probe_either");

        var answered = await CallAsync(either, new { other = "globex", tenant = "globex" });

        Assert.Equal(["tenant"], either.JsonSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name));
        Assert.Equal(1, Json(answered).GetInt32());
        Assert.Equal(("globex", "acme"), _runs.Ran.Select(r => (AssistantEither)r.Input).Select(e => (e.Tenant, e.Other)).Single());
        Assert.Equal("acme", _runs.Ran.Single().Scope);
    }

    [Fact]
    public async Task A_call_whose_key_no_one_member_carries_runs_only_where_it_resolves_to_the_place()
    {
        using var services = Build();
        var joined = Tool(await ToolsAsync(services, AssistantPlace.Project("acme")), "assistant_probe_joined");

        var here = await CallAsync(joined, new { tenant = "me", region = "ac" });
        var elsewhere = await CallAsync(joined, new { tenant = "bex", region = "glo" });

        Assert.True(joined.JsonSchema.GetProperty("properties").TryGetProperty("tenant", out _));
        Assert.Equal(1, Json(here).GetInt32());
        Assert.Equal(LeveeErrors.ScopeViolation, Json(elsewhere).GetProperty("code").GetString());
        Assert.Equal([("assistant_probe.joined", "acme")], _runs.Ran.Select(r => (r.Operation, r.Scope)));
    }

    [Fact]
    public async Task An_organizations_tools_are_filled_with_it_and_run_at_its_level()
    {
        using var services = Build();
        var org = Tool(await ToolsAsync(services, AssistantPlace.Organization("org")), "assistant_probe_org");

        var answered = await CallAsync(org, new { organization = "other-org" });

        Assert.Equal(2, Json(answered).GetInt32());
        var ran = Assert.Single(_runs.Ran);
        Assert.Equal((null, "org"), (ran.Scope, ran.Parent));
    }

    [Fact]
    public async Task A_bound_input_is_the_apps_and_one_its_place_doesnt_supply_is_refused_as_the_tools_are_made()
    {
        using var services = Build(o => o.BoundInputs = ["conversation"]);
        var assistant = services.GetRequiredService<LeveeAssistant>();

        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => assistant.ToolsAsync(Pat, AssistantPlace.Project("acme"), Ct));
        var turn = Tool(await ToolsAsync(services, AssistantPlace.Project("acme").With("conversation", "c-1")), "assistant_probe_turn");
        var answered = await CallAsync(turn, new { Conversation = "c-from-the-model", text = "hi" });

        Assert.Contains("assistant_probe.turn takes conversation", missing.Message, StringComparison.Ordinal);
        Assert.Contains("Fix:", missing.Message, StringComparison.Ordinal);
        Assert.False(turn.JsonSchema.GetProperty("properties").TryGetProperty("conversation", out _));
        Assert.Equal("c-1", Json(answered).GetString());
    }

    [Fact]
    public async Task A_bound_input_that_carries_the_place_is_refused_as_the_tools_are_made()
    {
        using var services = Build(o => o.BoundInputs = ["TENANT"]);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            services.GetRequiredService<LeveeAssistant>().ToolsAsync(Pat, AssistantPlace.Project("acme").With("tenant", "globex"), Ct));

        Assert.Contains("carries its place, and is a bound input too", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_its_getter_cant_read_from_what_was_sent_is_answered_to_the_model_and_never_sent()
    {
        using var services = Build();
        var parsed = Tool(await ToolsAsync(services, AssistantPlace.Project("acme")), "assistant_probe_parsed");

        var refused = Json(await CallAsync(parsed, new { }));

        Assert.Equal(LeveeErrors.ScopeMissing, refused.GetProperty("code").GetString());
        Assert.DoesNotContain("Guid", refused.GetRawText(), StringComparison.Ordinal);
        Assert.Empty(_runs.Ran);
    }

    [Fact]
    public async Task A_place_the_person_is_no_member_of_refuses_the_making_whatever_the_app_includes()
    {
        using var services = Build(o => o.Include = _ => false);
        _store.Roles = null;

        var refused = await services.GetRequiredService<LeveeAssistant>().ToolsAsync(Pat, AssistantPlace.Project("acme"), Ct);

        Assert.Equal(LeveeErrors.NotAMember, refused.Error?.Code);
    }

    [Fact]
    public async Task Names_descriptions_and_which_tools_ask_first_are_the_apps()
    {
        using var services = Build(o =>
        {
            o.Name = d => "acme_" + d.Name.Split('.')[1];
            o.Description = d => $"Do {d.Name} for the person.";
            o.RequiresApproval = d => !d.ReadOnly;
        });

        var tools = await ToolsAsync(services, AssistantPlace.Project("acme"));

        Assert.IsType<ApprovalRequiredAIFunction>(Tool(tools, "acme_write"));
        Assert.IsNotType<ApprovalRequiredAIFunction>(Tool(tools, "acme_read"));
        Assert.Equal("Do assistant_probe.read for the person.", Tool(tools, "acme_read").Description);
    }

    [Fact]
    public async Task Unset_every_call_just_runs_with_the_summary_as_its_description()
    {
        using var services = Build();

        var tools = await ToolsAsync(services, AssistantPlace.Project("acme"));

        Assert.DoesNotContain(tools, t => t is ApprovalRequiredAIFunction);
        Assert.Equal("Writes a note.", Tool(tools, "assistant_probe_write").Description);
    }

    [Fact]
    public async Task Two_tools_of_one_name_refuse_the_making()
    {
        using var services = Build(o => o.Name = _ => "same");

        var clash = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<LeveeAssistant>().ToolsAsync(Pat, AssistantPlace.Project("acme"), Ct));

        Assert.Contains("would both be the assistant tool same", clash.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_result_rendered_by_the_app_and_a_render_that_fails_never_shows_the_json_it_would_have_hidden()
    {
        using var rendered = Build(o => o.Render = (d, json) => d.Name == "assistant_probe.key" ? new TextContent("A key was issued.") : null);
        using var failing = Build(o => o.Render = (_, _) => throw new InvalidOperationException("the app's bug"));

        var shown = await CallAsync(Tool(await ToolsAsync(rendered, AssistantPlace.Project("acme")), "assistant_probe_key"), new { });
        var json = await CallAsync(Tool(await ToolsAsync(rendered, AssistantPlace.Project("acme")), "assistant_probe_read"), new { });
        var failed = await CallAsync(Tool(await ToolsAsync(failing, AssistantPlace.Project("acme")), "assistant_probe_key"), new { });

        Assert.Equal("A key was issued.", Assert.IsType<TextContent>(shown).Text);
        Assert.Equal(3, Json(json).GetInt32());
        Assert.Equal("assistant_probe.key completed; its result couldn't be shown.", failed);
        Assert.Equal(2, _runs.Ran.Count(r => r.Operation == "assistant_probe.key"));
    }

    [Fact]
    public async Task A_role_lowered_after_the_tools_were_made_refuses_the_call()
    {
        using var services = Build();
        var write = Tool(await ToolsAsync(services, AssistantPlace.Project("acme")), "assistant_probe_write");

        _store.Roles = ["reader"];
        var refused = await CallAsync(write, new { id = Guid.NewGuid(), text = "hi" });

        Assert.Equal(LeveeErrors.RoleRefused, Json(refused).GetProperty("code").GetString());
        Assert.Empty(_runs.Ran);
    }

    [Fact]
    public async Task A_member_is_given_only_what_their_roles_at_the_place_grant()
    {
        using var services = Build();
        _store.Roles = ["reader"];

        var tools = (await ToolsAsync(services, AssistantPlace.Project("acme"))).Select(t => t.Name).ToList();

        Assert.Contains("assistant_probe_read", tools);
        Assert.DoesNotContain("assistant_probe_write", tools);
    }

    [Fact]
    public async Task A_destructive_operation_is_still_refused_for_a_persons_approval_and_the_model_reads_why()
    {
        using var services = Build(o => o.RequiresApproval = _ => true);
        var purge = Assert.IsType<ApprovalRequiredAIFunction>(Tool(await ToolsAsync(services, AssistantPlace.Project("acme")), "assistant_probe_purge"));

        var refused = await CallAsync(purge, new { });

        Assert.Equal(LeveeErrors.ApprovalRequired, Json(refused).GetProperty("code").GetString());
        Assert.Empty(_runs.Ran);
    }

    [Fact]
    public async Task No_one_signed_in_is_given_no_tools()
    {
        using var services = Build();

        var refused = await services.GetRequiredService<LeveeAssistant>().ToolsAsync(new AnonymousPrincipal(), AssistantPlace.Project("acme"), Ct);

        Assert.Equal(ErrorKind.Unauthenticated, refused.Error?.Kind);
    }

    [Fact]
    public async Task Every_call_is_audited_as_the_assistants_in_process()
    {
        using var services = Build();
        var write = Tool(await ToolsAsync(services, AssistantPlace.Project("acme")), "assistant_probe_write");

        await CallAsync(write, new { id = Guid.NewGuid(), text = "hi" });

        var audited = Assert.Single(_store.Audited);
        Assert.Equal((Entry.Assistant, "pat", "acme"), (audited.Entry, audited.Subject, audited.Scope));
        using var facts = JsonDocument.Parse(audited.Facts());
        Assert.Equal("assistant", facts.RootElement.GetProperty("entry").GetString());
    }

    [Fact]
    public async Task A_whole_chat_runs_its_tools_through_the_pipeline_over_a_scripted_model()
    {
        using var services = Build(o => o.RequiresApproval = d => d.Name == "assistant_probe.write");
        var tools = await ToolsAsync(services, AssistantPlace.Project("acme"));
        var model = new ScriptedModel(
            _ => new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("c1", "assistant_probe_read", new Dictionary<string, object?> { ["project"] = "globex" })]),
            _ => new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("c2", "assistant_probe_write",
                new Dictionary<string, object?> { ["id"] = Guid.NewGuid(), ["tenant"] = "globex", ["text"] = "from the chat" })]),
            seen => new ChatMessage(ChatRole.Assistant, $"Done: {seen.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Count()} results."));
        using var chat = model.AsBuilder().UseFunctionInvocation().Build();
        List<ChatMessage> messages = [new(ChatRole.User, "Count the notes, then write one.")];
        var options = new ChatOptions { Tools = [.. tools] };

        var first = await chat.GetResponseAsync(messages, options, Ct);
        messages.AddRange(first.Messages);
        var asked = Assert.Single(first.Messages.SelectMany(m => m.Contents).OfType<ToolApprovalRequestContent>());
        var unapproved = _runs.Ran.Count(r => r.Operation == "assistant_probe.write");
        messages.Add(new ChatMessage(ChatRole.User, [asked.CreateResponse(approved: true)]));
        var second = await chat.GetResponseAsync(messages, options, Ct);

        Assert.Equal(0, unapproved);
        Assert.Equal("assistant_probe_write", Assert.IsType<FunctionCallContent>(asked.ToolCall).Name);
        Assert.Equal("Done: 2 results.", second.Text);
        Assert.Equal([("assistant_probe.read", "acme"), ("assistant_probe.write", "acme")], _runs.Ran.Select(r => (r.Operation, r.Scope)));
        var counted = model.Seen.SelectMany(m => m.Contents).OfType<FunctionResultContent>().First(r => r.CallId == "c1");
        Assert.Equal(3, Json(counted.Result).GetInt32());
    }

    [Fact]
    public async Task The_model_reads_a_refusal_as_the_problem_body()
    {
        using var services = Build();
        var write = Tool(await ToolsAsync(services, AssistantPlace.Project("acme")), "assistant_probe_write");
        _store.Roles = null;
        var model = new ScriptedModel(
            _ => new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("c1", "assistant_probe_write", new Dictionary<string, object?> { ["id"] = Guid.NewGuid(), ["text"] = "hi" })]),
            _ => new ChatMessage(ChatRole.Assistant, "Refused."));
        using var chat = model.AsBuilder().UseFunctionInvocation().Build();

        await chat.GetResponseAsync([new(ChatRole.User, "Write.")], new ChatOptions { Tools = [write] }, Ct);

        var result = Json(model.Seen.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single().Result);
        Assert.Equal(LeveeErrors.NotAMember, result.GetProperty("code").GetString());
        Assert.Equal(403, result.GetProperty("status").GetInt32());
    }

    [Fact]
    public void A_place_names_a_key()
    {
        Assert.Throws<ArgumentException>(() => AssistantPlace.Project(" "));
        Assert.Throws<ArgumentException>(() => AssistantPlace.Organization(""));
    }
}

/// <summary>A model that answers each turn with the next of its script, handed every message it has seen so far.</summary>
internal sealed class ScriptedModel(params Func<IReadOnlyList<ChatMessage>, ChatMessage>[] turns) : IChatClient
{
    private int _turn;

    public List<ChatMessage> Seen { get; } = [];

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Seen.Clear();
        Seen.AddRange(messages);
        return Task.FromResult(new ChatResponse(turns[_turn++](Seen)));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}
