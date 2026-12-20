using System.Net;
using System.Text;
using System.Text.Json;
using Levee.AspNetCore;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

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
    public async Task A_wait_given_as_a_time_is_measured_from_when_the_body_finished_arriving()
    {
        var time = new FakeTimeProvider();
        using var slow = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = new StreamContent(new Slow(time, Encoding.UTF8.GetBytes(Problem(Error.Unavailable("probe.busy", "Busy."))))),
        };
        slow.Content.Headers.ContentType = new("application/problem+json");
        slow.Headers.RetryAfter = new(time.GetUtcNow().AddSeconds(30));

        var busy = await ProblemResponse.ReadAsync(slow, time, Ct);

        Assert.Equal(("probe.busy", TimeSpan.FromSeconds(10)), (busy.Code, busy.RetryAfter));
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
    public async Task The_callers_cancellation_is_thrown_whether_or_not_the_body_is_held()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        using var held = Answer(HttpStatusCode.NotFound, Problem(Error.NotFound("note.missing", "No such note.")), "application/problem+json");
        await held.Content.LoadIntoBufferAsync(Ct);
        using var streamed = new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StreamContent(new Stalls()) };
        streamed.Content.Headers.ContentType = new("application/problem+json");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Error.FromResponseAsync(held, cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Error.FromResponseAsync(streamed, cancelled.Token));
    }

    [Fact]
    public async Task A_body_that_stops_arriving_while_the_caller_waits_on_is_the_platform_out_of_reach()
    {
        using var timedOut = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StreamContent(new TimesOut()) };
        timedOut.Content.Headers.ContentType = new("application/problem+json");
        timedOut.Headers.RetryAfter = new(TimeSpan.FromSeconds(30));

        var down = await Error.FromResponseAsync(timedOut, Ct);

        Assert.Equal((LeveeErrors.Unreachable, TimeSpan.FromSeconds(30)), (down.Code, down.RetryAfter));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ErrorKind.Unauthenticated, LeveeErrors.Unauthenticated)]
    [InlineData(HttpStatusCode.Forbidden, ErrorKind.Forbidden, LeveeErrors.AccessNotGranted)]
    public async Task A_refusal_answered_by_its_status_alone_is_the_callers_not_the_platform_out_of_reach(HttpStatusCode status, ErrorKind kind, string code)
    {
        using var bare = new HttpResponseMessage(status) { Content = new ByteArrayContent([]) };
        bare.Headers.RetryAfter = new(TimeSpan.FromSeconds(30));
        using var paged = Answer(status, "<html>sign in</html>", "text/html");

        var refused = await Error.FromResponseAsync(bare, Ct);
        var page = await Error.FromResponseAsync(paged, Ct);

        Assert.Equal((kind, code, TimeSpan.FromSeconds(30)), (refused.Kind, refused.Code, refused.RetryAfter));
        Assert.Equal(LeveeErrors.Unreachable, page.Code);
    }

    [Fact]
    public async Task A_body_written_a_byte_at_a_time_is_taken_to_a_problems_size_and_no_further()
    {
        using var exact = new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new ByteAtATime(ProblemResponse.MaxBody) };
        using var over = new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new ByteAtATime(ProblemResponse.MaxBody + 1) };

        var atCap = await Error.FromResponseAsync(exact, Ct);
        var pastCap = await Error.FromResponseAsync(over, Ct);

        Assert.Contains("with no problem of its own", atCap.Message, StringComparison.Ordinal);
        Assert.Contains("more than a failure is read to", pastCap.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_callers_cancellation_as_the_body_ends_is_thrown()
    {
        using var cancelled = new CancellationTokenSource();
        using var bare = new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StreamContent(new CancelsAtItsEnd(cancelled)) };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Error.FromResponseAsync(bare, cancelled.Token));
    }

    [Fact]
    public async Task A_body_broken_off_as_the_caller_cancels_is_the_callers_cancellation()
    {
        using var cancelled = new CancellationTokenSource();
        using var broken = new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StreamContent(new BreaksOffCancelling(cancelled)) };
        broken.Content.Headers.ContentType = new("application/problem+json");

        var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Error.FromResponseAsync(broken, cancelled.Token));

        Assert.Equal(cancelled.Token, thrown.CancellationToken);
        Assert.True(thrown.InnerException is IOException or HttpRequestException, thrown.InnerException?.ToString());
    }

    [Fact]
    public async Task A_body_that_finishes_past_the_senders_deadline_is_the_platform_out_of_reach_not_its_refusal()
    {
        using var deadline = new CancellationTokenSource();
        using var bare = new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new EndsPastItsDeadline(deadline) };

        var late = await ProblemResponse.ReadAsync(bare, TimeProvider.System, deadline.Token, Ct);

        Assert.Equal(LeveeErrors.Unreachable, late.Code);
    }

    [Fact]
    public async Task A_body_declared_past_a_problems_size_is_refused_unread()
    {
        using var declared = new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StreamContent(new BreaksOff()) };
        declared.Content.Headers.ContentType = new("application/problem+json");
        declared.Content.Headers.ContentLength = ProblemResponse.MaxBody + 1L;
        declared.Headers.RetryAfter = new(TimeSpan.FromSeconds(30));

        var down = await Error.FromResponseAsync(declared, Ct);

        Assert.Equal((LeveeErrors.Unreachable, TimeSpan.FromSeconds(30)), (down.Code, down.RetryAfter));
        Assert.Contains("more than a failure is read to", down.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_body_of_no_declared_length_is_read_no_further_than_a_problems_size()
    {
        var body = new CountedBody(4L * ProblemResponse.MaxBody);
        using var streamed = new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StreamContent(body) };
        streamed.Content.Headers.ContentType = new("application/problem+json");
        streamed.Headers.RetryAfter = new(TimeSpan.FromSeconds(30));

        var down = await Error.FromResponseAsync(streamed, Ct);

        Assert.Equal((LeveeErrors.Unreachable, TimeSpan.FromSeconds(30)), (down.Code, down.RetryAfter));
        Assert.Contains("more than a failure is read to", down.Message, StringComparison.Ordinal);
        // No further than the copy's one read past it.
        Assert.InRange(body.Taken, ProblemResponse.MaxBody, ProblemResponse.MaxBody + 128L * 1024);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData(10L, true)]
    public async Task A_body_already_held_past_a_problems_size_is_refused_whatever_its_length_says(long? declared, bool says)
    {
        using var held = Answer(HttpStatusCode.NotFound, new string(' ', ProblemResponse.MaxBody) + Problem(Error.NotFound("note.missing", "No such note.")),
            "application/problem+json");
        held.Headers.RetryAfter = new(TimeSpan.FromSeconds(30));
        await held.Content.LoadIntoBufferAsync(Ct);
        if (says)
        {
            held.Content.Headers.ContentLength = declared;
        }

        var down = await Error.FromResponseAsync(held, Ct);

        Assert.Equal((LeveeErrors.Unreachable, TimeSpan.FromSeconds(30)), (down.Code, down.RetryAfter));
    }

    [Fact]
    public async Task A_problem_led_by_a_byte_order_mark_is_read()
    {
        using var marked = new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new ByteArrayContent([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Problem(Error.NotFound("note.missing", "No such note.")))]),
        };
        marked.Content.Headers.ContentType = new("application/problem+json");

        var missing = await Error.FromResponseAsync(marked, Ct);

        Assert.Equal(("note.missing", "t-1"), (missing.Code, missing.Trace));
    }

    [Fact]
    public async Task A_success_holds_no_failure_to_read()
    {
        using var ok = Answer(HttpStatusCode.OK, "1", "application/json");

        var refused = await Assert.ThrowsAsync<ArgumentException>(() => Error.FromResponseAsync(ok, Ct));

        Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A body that takes 20 seconds to arrive.</summary>
    private sealed class Slow(FakeTimeProvider time, byte[] body) : MemoryStream(body)
    {
        private bool _arriving = true;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_arriving)
            {
                _arriving = false;
                time.Advance(TimeSpan.FromSeconds(20));
            }
            return base.ReadAsync(buffer, cancellationToken);
        }
    }

    /// <summary>A body that waits on its reader's cancellation.</summary>
    private sealed class Stalls : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }

    /// <summary>A body whose own read times out (the transport's deadline), the caller still waiting.</summary>
    private sealed class TimesOut : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new TaskCanceledException("The read timed out."));
    }

    /// <summary>A body of <paramref name="length"/> spaces, of no declared length, written to its reader a byte at a time.</summary>
    private sealed class ByteAtATime(int length) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
        {
            for (var i = 0; i < length; i++)
            {
                stream.WriteByte((byte)' ');
            }
            return Task.CompletedTask;
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    /// <summary>An empty body whose end cancels the caller as it's read.</summary>
    private sealed class CancelsAtItsEnd(CancellationTokenSource caller) : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            caller.Cancel();
            return ValueTask.FromResult(0);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            caller.Cancel();
            return 0;
        }
    }

    /// <summary>An empty body whose serializer sees the sender's deadline pass, and ends without a write.</summary>
    private sealed class EndsPastItsDeadline(CancellationTokenSource deadline) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
        {
            deadline.Cancel();
            return Task.CompletedTask;
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    /// <summary>A body cut off as it's read.</summary>
    private sealed class BreaksOff : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("The connection was reset."));

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("The connection was reset.");
    }

    /// <summary>A body cut off as it's read, its transport aborted by the caller's cancellation.</summary>
    private sealed class BreaksOffCancelling(CancellationTokenSource caller) : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            caller.Cancel();
            return ValueTask.FromException<int>(new IOException("The connection was aborted."));
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            caller.Cancel();
            throw new IOException("The connection was aborted.");
        }
    }
}

/// <summary>A body of <paramref name="length"/> spaces that doesn't say its length, counting what was read of it.</summary>
internal sealed class CountedBody(long length) : Stream
{
    public long Taken { get; private set; }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var taken = (int)Math.Min(buffer.Length, length - Taken);
        buffer[..taken].Fill((byte)' ');
        Taken += taken;
        return taken;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
