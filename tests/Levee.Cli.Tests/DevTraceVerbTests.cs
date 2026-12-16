using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Levee.Cli.Tests;

/// <summary><c>dotnet levee dev trace</c>: the collector's filters, the verb against a running collector, and what a person reads.</summary>
public sealed class DevTraceVerbTests : IAsyncLifetime
{
    private static readonly DateTimeOffset At = new(2026, 12, 13, 9, 30, 0, TimeSpan.Zero);

    private const string Outer = "0190a3c4d5e6f708192a3b4c5d6e7f80";
    private const string Attempt = "0190a3c4d5e6f708192a3b4c5d6e7f81";
    private const string Refused = "0190a3c4d5e6f708192a3b4c5d6e7f82";

    private readonly string _root = Directory.CreateTempSubdirectory("levee-dev-trace-").FullName;
    private DevCollector _collector = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        File.WriteAllText(Path.Combine(_root, "App.slnx"), "<Solution />");
        _collector = await DevCollector.StartAsync(_root, new DevRun(_root), Ct, traces: 10, sends: 3);
        DevDiscovery.Publish(_root, new DevCollectorFile(_collector.Url.ToString(), $"http://{_collector.BrowserHost}:{_collector.Port}", _collector.Token,
            DevProcess.Current));
        foreach (var trace in new[] { Write(), JobAttempt(), Refusal() })
        {
            _collector.Traces.Add(trace);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _collector.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private static DevTrace Write() => new(Outer, null, null, null, "notes.create", DevCallKind.Operation, "http", new DevPrincipal("ada", DevPrincipalKind.Member, "acme"),
        At, 12,
        [
            new DevStep(DevStepName.Scope, At, 0, "scoped acme", null),
            new DevStep(DevStepName.Authorize, At.AddMilliseconds(0.2), 0.4, "Acme.Policy", null),
            new DevStep(DevStepName.Handler, At.AddMilliseconds(1), 8, null, null),
            new DevStep(DevStepName.Provider, At.AddMilliseconds(2), 1, null, new DevProviderCall("Zips", "lookup", DevDisposition.Captured, 200) { Replayed = true }),
            new DevStep(DevStepName.Provider, At.AddMilliseconds(3), 1, null, new DevProviderCall("Mail", "send", DevDisposition.Captured, 200)),
            new DevStep(DevStepName.Commit, At.AddMilliseconds(0.5), 11, "committed", null),
        ],
        [new DevSql("insert into notes (id, text) values ($1, $2)", 1.2, 1) { Role = "notes_app" }],
        [new DevEnqueued("job", "notes.remind")],
        new DevOutcome(DevStatus.Ok, null, null, null, null));

    private static DevTrace JobAttempt() => new(Attempt, null, null, Outer, "notes.remind", DevCallKind.Job, "job",
        new DevPrincipal("agent-1", DevPrincipalKind.Client, "acme") { Holder = "agent:1" },
        At.AddSeconds(1), 3, [], [new DevSql(null, 0.8, null)], [], new DevOutcome(DevStatus.Ok, null, null, null, null));

    private static DevTrace Refusal() => new(Refused, null, null, null, "notes.create", DevCallKind.Operation, "http", new DevPrincipal("bo", DevPrincipalKind.Member, "globex"),
        At.AddSeconds(2), 1, [], [], [],
        new DevOutcome(DevStatus.Refused, "access.tenant", "access policy Acme.Policy", null, null));

    private async Task<string> Run(params string[] args)
    {
        using var output = new StringWriter();
        Assert.Equal(0, await DevVerbs.TraceAsync(Args.Parse(args), _root, output, Ct, TimeZoneInfo.Utc));
        return output.ToString();
    }

    [Fact]
    public async Task The_collector_filters_before_it_takes_the_last()
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = _collector.Url };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _collector.Token);

        async Task<IReadOnlyList<string>> Ids(string query) =>
            [.. JsonDocument.Parse(await http.GetStringAsync($"traces?{query}", Ct)).RootElement.EnumerateArray().Select(t => t.GetProperty("callId").GetString()!)];

        Assert.Equal([Refused, Outer], await Ids("operation=notes.create"));
        Assert.Equal([Refused], await Ids("operation=notes.create&last=1"));
        Assert.Equal([Refused], await Ids("status=refused,failed"));
        Assert.Equal([Attempt], await Ids($"linked={Outer}"));
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync("traces?status=1", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync("traces?status=maybe", Ct)).StatusCode);
    }

    [Fact]
    public async Task The_list_is_a_line_a_call_newest_first_a_refusal_said_beneath_it()
    {
        var listed = await Run("trace");

        var lines = listed.Split('\n');
        Assert.StartsWith($"09:30:02.000  {Refused}  refused", lines[0], StringComparison.Ordinal);
        Assert.Contains("notes.create  (http, member bo in globex)", lines[0], StringComparison.Ordinal);
        Assert.Equal("    access.tenant · access policy Acme.Policy", lines[1].TrimEnd());
        Assert.Contains($"linked to {Outer}", lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refused_lists_only_what_didnt_end_ok()
    {
        var listed = await Run("trace", "--refused");

        Assert.Contains(Refused, listed, StringComparison.Ordinal);
        Assert.DoesNotContain(Outer, listed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_call_is_shown_whole_with_the_attempts_linked_to_it()
    {
        var one = await Run("trace", Outer);

        Assert.StartsWith("notes.create  ok  12ms", one, StringComparison.Ordinal);
        Assert.Contains("caller   member ada in acme", one, StringComparison.Ordinal);
        Assert.Contains("authorize", one, StringComparison.Ordinal);
        Assert.Contains("insert into notes (id, text) values ($1, $2)", one, StringComparison.Ordinal);
        Assert.Contains("  job notes.remind", one, StringComparison.Ordinal);
        Assert.Contains("linked to it", one, StringComparison.Ordinal);
        Assert.Contains(Attempt, one, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_statement_names_the_role_it_ran_as_and_one_whose_role_is_unknown_names_none()
    {
        Assert.Contains("as notes_app  insert into notes (id, text) values ($1, $2)", await Run("trace", Outer), StringComparison.Ordinal);
        Assert.DoesNotContain(" as ", await Run("trace", Attempt), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_provider_call_answered_from_a_recording_reads_replayed_and_a_delivery_captured()
    {
        var one = await Run("trace", Outer);

        Assert.Contains("Zips.lookup replayed 200", one, StringComparison.Ordinal);
        Assert.Contains("Mail.send captured 200", one, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_statement_whose_text_was_left_out_says_so()
    {
        Assert.Contains("(text left out", await Run("trace", Attempt), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_held_call_names_its_caller_a_client_and_the_holder_it_ran_as()
    {
        Assert.Contains("caller   client agent-1 in acme holding agent:1", await Run("trace", Attempt), StringComparison.Ordinal);
        Assert.Contains("(job, client agent-1 in acme holding agent:1)", await Run("trace"), StringComparison.Ordinal);
        var principal = JsonDocument.Parse(await Run("trace", "--json", "--operation", "notes.remind")).RootElement[0].GetProperty("principal");
        Assert.Equal(("client", "agent:1"), (principal.GetProperty("kind").GetString(), principal.GetProperty("holder").GetString()));
    }

    [Fact]
    public async Task Json_is_the_collectors_records_as_served()
    {
        var listed = JsonDocument.Parse(await Run("trace", "--json", "--operation", "notes.create")).RootElement;

        Assert.Equal([Refused, Outer], listed.EnumerateArray().Select(t => t.GetProperty("callId").GetString()));
    }

    [Theory]
    [InlineData("not-an-id")]
    [InlineData("0190A3C4D5E6F708192A3B4C5D6E7F80")]
    [InlineData("../health")]
    public async Task A_call_id_that_isnt_one_is_refused_before_anything_is_asked(string id)
    {
        using var output = new StringWriter();

        var refused = await Assert.ThrowsAsync<CliException>(() => DevVerbs.TraceAsync(Args.Parse(["trace", id]), _root, output, Ct));

        Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void With_no_calls_the_list_says_so() =>
        Assert.StartsWith("No calls yet", DevTraceText.List([], TimeZoneInfo.Utc), StringComparison.Ordinal);
}
