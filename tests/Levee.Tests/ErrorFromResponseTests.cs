using System.Net;
using System.Text;
using System.Text.Json;
using Levee.AspNetCore;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>A sender of the app's own (a remote MCP server's Send and List) reading the platform's failure back as its error.</summary>
public sealed class ErrorFromResponseTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly WebApplication _app;
    private readonly HttpClient _http;

    public ErrorFromResponseTests()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration);
        _app = builder.Build();
        _app.MapLeveeOperations(http => ValueTask.FromResult<Principal?>(http.Request.Headers.Authorization.ToString() switch
        {
            "Bearer ada" => new Member("ada", "acme"),
            "Bearer nosub" => new Member(" ", "acme"),
            _ => null,
        }));
        _app.StartAsync().GetAwaiter().GetResult();
        _http = _app.GetTestClient();
        _http.DefaultRequestHeaders.Authorization = new("Bearer", "ada");
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    private async Task<(Error Error, JsonElement Problem)> Sent(string operation, string body, string bearer = "ada")
    {
        using var post = new HttpRequestMessage(HttpMethod.Post, new Uri($"/ops/{operation}", UriKind.Relative))
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
            Headers = { Authorization = new("Bearer", bearer) },
        };
        using var response = await _http.SendAsync(post, Ct);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
        return (await Error.FromResponseAsync(response, Ct), problem);
    }

    [Fact]
    public async Task A_hosts_bug_reads_back_as_its_internal_error_with_its_trace()
    {
        var (crashed, problem) = await Sent("probe.crash", "{}");
        var (unsigned, _) = await Sent("probe.remember", """{"tenant":"acme","text":"milk","pin":"1234"}""", bearer: "nosub");

        Assert.Equal((ErrorKind.Internal, LeveeErrors.Internal, problem.GetProperty("trace").GetString(), true),
            (crashed.Kind, crashed.Code, crashed.Trace, crashed.Transient));
        Assert.Equal(problem.GetProperty("detail").GetString(), crashed.Message);
        // A bug the same call meets every time stays one no retry is sent for.
        Assert.Equal((ErrorKind.Internal, false), (unsigned.Kind, unsigned.Transient));
    }

    [Fact]
    public async Task A_refusal_reads_back_with_its_code_and_fields()
    {
        var (refused, _) = await Sent("probe.refuse", "{}");
        var (invalid, _) = await Sent("probe.remember", """{"tenant":"acme","pin":"1234"}""");

        Assert.Equal((ErrorKind.Validation, "probe.refused"), (refused.Kind, refused.Code));
        Assert.Equal((ErrorKind.Validation, LeveeErrors.InvalidInput), (invalid.Kind, invalid.Code));
        Assert.NotEmpty(invalid.Fields!);
    }

    private static HttpResponseMessage Answer(HttpStatusCode status, string body, string mediaType) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    private static string Problem(Error error) => JsonSerializer.Serialize(ProblemView.From(error, "t-1"), LeveeJson.Options);

    [Fact]
    public async Task A_wait_the_answer_asks_for_is_kept_after_a_delay_or_at_a_time()
    {
        using var delta = Answer(HttpStatusCode.ServiceUnavailable, Problem(Error.Unavailable("probe.busy", "Busy.")), "application/problem+json");
        delta.Headers.RetryAfter = new(TimeSpan.FromMinutes(5));
        using var date = Answer(HttpStatusCode.BadGateway, "<html>down</html>", "text/html");
        date.Headers.RetryAfter = new(DateTimeOffset.UtcNow.AddHours(1));

        var busy = await Error.FromResponseAsync(delta, Ct);
        var down = await Error.FromResponseAsync(date, Ct);

        Assert.Equal(("probe.busy", TimeSpan.FromMinutes(5), "t-1"), (busy.Code, busy.RetryAfter, busy.Trace));
        Assert.Equal(LeveeErrors.Unreachable, down.Code);
        Assert.InRange(down.RetryAfter!.Value, TimeSpan.FromMinutes(58), TimeSpan.FromHours(1));
    }

    [Fact]
    public async Task Anything_but_the_platforms_own_problem_is_the_platform_out_of_reach()
    {
        using var page = Answer(HttpStatusCode.BadGateway, "<html>a proxy's page</html>", "text/html");
        using var unread = Answer(HttpStatusCode.InternalServerError, "{not json", "application/problem+json");
        // A not-found problem sent as a 500 isn't one the platform sent.
        using var disagrees = Answer(HttpStatusCode.InternalServerError, Problem(Error.NotFound("note.missing", "No such note.")), "application/problem+json");
        using var broken = new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StreamContent(new BreaksOff()) };
        broken.Content.Headers.ContentType = new("application/problem+json");

        Error[] read = [await Error.FromResponseAsync(page, Ct), await Error.FromResponseAsync(unread, Ct),
            await Error.FromResponseAsync(disagrees, Ct), await Error.FromResponseAsync(broken, Ct)];

        Assert.All(read, e => Assert.Equal((ErrorKind.Unavailable, LeveeErrors.Unreachable), (e.Kind, e.Code)));
        Assert.Contains("broke off", read[3].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_callers_cancellation_isnt_read_as_the_platform_out_of_reach()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        using var broken = new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StreamContent(new BreaksOff()) };
        broken.Content.Headers.ContentType = new("application/problem+json");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Error.FromResponseAsync(broken, cancelled.Token));
    }

    [Fact]
    public async Task A_success_holds_no_failure_to_read()
    {
        using var ok = Answer(HttpStatusCode.OK, "1", "application/json");

        var refused = await Assert.ThrowsAsync<ArgumentException>(() => Error.FromResponseAsync(ok, Ct));

        Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A body cut off as it's read.</summary>
    private sealed class BreaksOff : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            cancellationToken.IsCancellationRequested ? ValueTask.FromCanceled<int>(cancellationToken) : throw new IOException("The connection was reset.");

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("The connection was reset.");
    }
}
