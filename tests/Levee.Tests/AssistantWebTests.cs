using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Levee.AspNetCore;
using Levee.Assistant;
using Levee.Client;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>
/// An assistant in a web: listed and sent over the platform's /ops on the person's session through Levee.Client, each call
/// audited as an HTTP call whose caller reports the assistant sent it.
/// </summary>
public sealed class AssistantWebTests : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly Store _store = new() { Roles = ["editor"] };
    private readonly AssistantRuns _runs = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<HttpRequestMessage> _sent = new();

    public AssistantWebTests()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(_store)
            .AddSingleton(_runs)
            .AddSingleton<IAccessPolicy, ListsAllGrantsAll>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration, o => o.Membership(m => m.Role("editor", "assistant.read", "assistant.write")));
        _app = builder.Build();
        _app.MapLeveeOperations(http => http.Request.Headers["X-Caller"].ToString() is { Length: > 0 } who ? new HerePerson(who) : new AnonymousPrincipal());
        _app.StartAsync().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Http(string? caller)
    {
        var http = new HttpClient(new Watching(_sent) { InnerHandler = _app.GetTestServer().CreateHandler() }) { BaseAddress = new Uri("http://platform") };
        if (caller is not null)
        {
            http.DefaultRequestHeaders.Add("X-Caller", caller);
        }
        return http;
    }

    private LeveeAssistant Assistant(string? caller) => new ServiceCollection()
        .AddSingleton(new LeveeClient(Http(caller), LeveeComposition.Catalog, new LeveeClientOptions { RetryDelay = TimeSpan.Zero }))
        .AddLeveeAssistant(o => o.Include = d => d.Name.StartsWith("assistant_probe.", StringComparison.Ordinal))
        .BuildServiceProvider()
        .GetRequiredService<LeveeAssistant>();

    private static ValueTask<object?> CallAsync(AIFunction tool, object arguments) =>
        tool.InvokeAsync(new AIFunctionArguments(JsonSerializer.SerializeToElement(arguments).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone())), Ct);

    [Fact]
    public async Task A_person_in_a_web_is_given_their_tools_and_each_call_is_audited_as_http_reported_by_the_assistant()
    {
        var tools = await Assistant("pat").ToolsAsync(AssistantPlace.Project("acme"), Ct);
        var write = tools.Value.Single(t => t.Name == "assistant_probe_write");

        var wrote = Assert.IsType<JsonElement>(await CallAsync(write, new { id = Guid.NewGuid(), tenant = "globex", text = "hi" }));

        Assert.Equal("acme", wrote.GetProperty("tenant").GetString());
        var audited = Assert.Single(_store.Audited);
        Assert.Equal((Entry.Http, "pat", "acme", "assistant"), (audited.Entry, audited.Subject, audited.Scope, audited.Http?.Origin));
        using var facts = JsonDocument.Parse(audited.Facts());
        Assert.Equal("http", facts.RootElement.GetProperty("entry").GetString());
        Assert.Equal("assistant", facts.RootElement.GetProperty("http").GetProperty("origin").GetString());
        Assert.Equal("assistant", audited.Http!.Answered(null).Origin);
    }

    [Theory]
    [InlineData("assistant", "assistant")]
    [InlineData("Assistant", null)]
    [InlineData("an agent of mine", null)]
    [InlineData(null, null)]
    public async Task The_origin_is_what_the_caller_reports_from_a_closed_set_and_grants_nothing(string? sent, string? kept)
    {
        using var post = new HttpRequestMessage(HttpMethod.Post, "/ops/assistant_probe.write")
        {
            Content = JsonContent.Create(new { id = Guid.NewGuid(), tenant = "acme", text = "by hand" }),
        };
        if (sent is not null)
        {
            post.Headers.Add("Levee-Origin", sent);
        }

        using var answered = await Http("pat").SendAsync(post, Ct);

        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        var audited = Assert.Single(_store.Audited);
        Assert.Equal((Entry.Http, "pat", kept), (audited.Entry, audited.Subject, audited.Http?.Origin));
        using var facts = JsonDocument.Parse(audited.Facts());
        Assert.Equal(kept is not null, facts.RootElement.GetProperty("http").TryGetProperty("origin", out _));
    }

    [Fact]
    public async Task No_one_signed_in_is_refused_the_assistants_listing_and_its_calls()
    {
        var tools = await Assistant(caller: null).ToolsAsync(AssistantPlace.None, Ct);
        using var post = new HttpRequestMessage(HttpMethod.Post, "/ops/assistant_probe.across") { Content = JsonContent.Create(new { project = "acme" }) };
        post.Headers.Add("Levee-Origin", "assistant");
        using var called = await Http(caller: null).SendAsync(post, Ct);

        Assert.Equal(ErrorKind.Unauthenticated, tools.Error?.Kind);
        Assert.Equal(HttpStatusCode.Unauthorized, called.StatusCode);
    }

    [Fact]
    public async Task A_model_call_takes_a_key_of_its_own_inside_a_form_and_leaves_the_forms_key_to_the_forms_own_send()
    {
        var write = (await Assistant("pat").ToolsAsync(AssistantPlace.Project("acme"), Ct)).Value.Single(t => t.Name == "assistant_probe_write");
        var client = new LeveeClient(Http("pat"), LeveeComposition.Catalog);
        using (FormKey.Use("form-1"))
        {
            await CallAsync(write, new { id = Guid.NewGuid(), text = "one" });
            await CallAsync(write, new { id = Guid.NewGuid(), text = "two" });
            await client.SendAsync(new AssistantWrite(Guid.NewGuid(), "acme", "the form's"), Ct);
        }

        var keys = _sent.Where(r => r.Method == HttpMethod.Post).Select(r => r.Headers.GetValues("Idempotency-Key").Single()).ToList();
        Assert.Equal(3, keys.Distinct().Count());
        Assert.Equal("form-1", keys[2]);
        Assert.All(keys.Take(2), k => Assert.True(Guid.TryParse(k, out _)));
    }

    [Fact]
    public async Task A_listing_is_asked_beneath_the_platforms_mount_with_its_place_escaped()
    {
        var seen = new System.Collections.Concurrent.ConcurrentQueue<HttpRequestMessage>();
        var http = new HttpClient(new Watching(seen) { InnerHandler = new Answering("[]") }) { BaseAddress = new Uri("http://platform/api/") };
        var client = new LeveeClient(http, LeveeComposition.Catalog, new LeveeClientOptions { Prefix = "/v1/ops" });

        var listed = await client.ListedAsync(ListingPlace.InScope("a b/c"), ReportedOrigin.Assistant, Ct);

        Assert.True(listed.IsSuccess);
        var asked = Assert.Single(seen);
        Assert.Equal("http://platform/api/v1/ops?scope=a%20b%2Fc", asked.RequestUri!.AbsoluteUri);
        Assert.Equal("assistant", asked.Headers.GetValues("Levee-Origin").Single());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[{\"title\":\"no name\"}]")]
    [InlineData("not json")]
    public async Task A_listing_answered_with_what_isnt_the_platforms_is_the_platform_out_of_reach(string body)
    {
        var http = new HttpClient(new Answering(body)) { BaseAddress = new Uri("http://platform") };
        var client = new LeveeClient(http, LeveeComposition.Catalog, new LeveeClientOptions { Retries = 0 });

        var listed = await client.ListedAsync(null, ReportedOrigin.Assistant, Ct);

        Assert.Equal(LeveeErrors.Unreachable, listed.Error?.Code);
    }

    private sealed class Watching(System.Collections.Concurrent.ConcurrentQueue<HttpRequestMessage> seen) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            seen.Enqueue(request);
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class Answering(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
    }
}
