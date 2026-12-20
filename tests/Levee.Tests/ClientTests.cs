using System.Net;
using Levee.AspNetCore;
using Levee.Client;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

public sealed partial class ClientTests : IAsyncDisposable
{
    private readonly WebApplication _app;

    public ClientTests()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(new Store())
            .AddSingleton<IAccessPolicy, TestAccess>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration);
        _app = builder.Build();
        _app.MapLeveeOperations(http => http.Request.Headers.Authorization.ToString() == "Bearer ada" ? new Member("ada", "acme") : null);
        _app.StartAsync().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The app's authentication, as a handler on the client; then whatever else stands between it and the platform.</summary>
    private LeveeClient Client(OperationCatalog? catalog = null, int retries = 2, DelegatingHandler? between = null, bool keys = true,
        TimeSpan? window = null, TimeSpan? delay = null, TimeProvider? time = null, TimeSpan? timeout = null)
    {
        HttpMessageHandler handler = _app.GetTestServer().CreateHandler();
        if (between is not null)
        {
            between.InnerHandler = handler;
            handler = between;
        }
        var http = new HttpClient(new Bearer { InnerHandler = handler }) { BaseAddress = new Uri("http://platform"), Timeout = timeout ?? TimeSpan.FromSeconds(100) };
        return new LeveeClient(http, catalog ?? LeveeComposition.Catalog, new LeveeClientOptions
        {
            Retries = retries, RetryDelay = delay ?? TimeSpan.Zero, IdempotencyKeys = keys, RetryWindow = window ?? TimeSpan.FromSeconds(30),
            Time = time ?? TimeProvider.System,
        });
    }

    private sealed class Bearer : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Authorization = new("Bearer", "ada");
            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>The platform did the work, then its answer was lost on the way back: a proxy answered instead.</summary>
    private sealed class LoseFirstAnswer : DelegatingHandler
    {
        public List<string?> Keys { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Keys.Add(request.Headers.TryGetValues("Idempotency-Key", out var key) ? key.Single() : null);
            var answer = await base.SendAsync(request, cancellationToken);
            if (Keys.Count > 1)
            {
                return answer;
            }
            answer.Dispose();
            return new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>bad gateway</html>") };
        }
    }

    [Fact]
    public async Task An_operation_is_sent_and_its_result_read_with_the_contract_wire()
    {
        var said = await Client().SendAsync(new Echo("hi"), Ct);

        Assert.Equal("hi", said.Value.Said);
    }

    [Fact]
    public async Task A_declared_failure_reads_back_as_the_error_the_platform_answered()
    {
        var refused = await Client().SendAsync(new Refuse(), Ct);

        Assert.Equal((ErrorKind.Validation, "probe.refused"), (refused.Error!.Kind, refused.Error.Code));
    }

    [Fact]
    public async Task A_bug_reads_back_as_internal_with_the_trace_to_quote()
    {
        var crashed = await Client(retries: 0).SendAsync(new Crash(), Ct);

        Assert.Equal(ErrorKind.Internal, crashed.Error!.Kind);
        Assert.False(string.IsNullOrEmpty(crashed.Error.Trace));
        Assert.Contains(crashed.Error.Trace!, crashed.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_write_whose_answer_was_lost_is_sent_again_under_its_key_and_written_once()
    {
        var lost = new LoseFirstAnswer();
        var name = $"n{Guid.NewGuid():N}";

        var counted = await Client(between: lost).SendAsync(new Count("acme", name), Ct);

        Assert.Equal(1, counted.Value);
        Assert.Equal(1, Counted.Runs[name]);
        Assert.Equal(2, lost.Keys.Count);
        Assert.NotNull(lost.Keys[0]);
        Assert.Equal(lost.Keys[0], lost.Keys[1]);
    }

    [Fact]
    public async Task A_write_whose_answer_was_lost_sent_again_under_the_callers_key_answers_the_first()
    {
        var lost = new LoseFirstAnswer();
        var client = Client(retries: 0, between: lost);
        var name = $"n{Guid.NewGuid():N}";

        var first = await client.SendAsync(new Count("acme", name), "form-1", Ct);
        var again = await client.SendAsync(new Count("acme", name), "form-1", Ct);

        Assert.Equal(LeveeErrors.Unreachable, first.Error!.Code);
        Assert.Equal(1, again.Value);
        Assert.Equal(1, Counted.Runs[name]);
        Assert.Equal(["form-1", "form-1"], lost.Keys);
    }

    [Fact]
    public async Task A_write_sent_under_another_key_writes_again()
    {
        var client = Client();
        var name = $"n{Guid.NewGuid():N}";

        var first = await client.SendAsync(new Count("acme", name), "form-1", Ct);
        var other = await client.SendAsync(new Count("acme", name), "form-2", Ct);

        Assert.Equal((1, 2), (first.Value, other.Value));
        Assert.Equal(2, Counted.Runs[name]);
    }

    [Fact]
    public async Task Other_input_under_a_key_that_committed_is_refused_not_written()
    {
        var client = Client();
        var name = $"n{Guid.NewGuid():N}";
        await client.SendAsync(new Count("acme", name), "form-1", Ct);

        var edited = await client.SendAsync(new Count("acme", $"{name}-edited"), "form-1", Ct);

        Assert.Equal(LeveeErrors.IdempotencyMismatch, edited.Error!.Code);
        Assert.False(Counted.Runs.ContainsKey($"{name}-edited"));
    }

    [Fact]
    public async Task The_clients_own_retry_keeps_the_callers_key()
    {
        var lost = new LoseFirstAnswer();
        var name = $"n{Guid.NewGuid():N}";

        var counted = await Client(between: lost).SendAsync(new Count("acme", name), "form-1", Ct);

        Assert.Equal(1, counted.Value);
        Assert.Equal(1, Counted.Runs[name]);
        Assert.Equal(["form-1", "form-1"], lost.Keys);
    }

    [Fact]
    public async Task A_read_sends_no_key_however_it_was_given_one()
    {
        var sent = new Recording();

        var said = await Client(between: sent).SendAsync(new Echo("hi"), "form-1", Ct);

        Assert.Equal("hi", said.Value.Said);
        Assert.Equal([null], sent.Keys);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("a\nb", true)]
    [InlineData("café", true)]
    [InlineData(" form-1", true)]
    [InlineData("form-1", false)]
    public async Task A_key_the_platform_would_refuse_is_refused_before_anything_is_sent(string key, bool keys)
    {
        var sent = new Recording();

        var refused = await Client(between: sent, keys: keys).SendAsync(new Count("acme", $"n{Guid.NewGuid():N}"), key, Ct);

        Assert.Equal((ErrorKind.Validation, LeveeErrors.InvalidIdempotencyKey), (refused.Error!.Kind, refused.Error.Code));
        Assert.Empty(sent.Keys);
    }

    /// <summary>Keeps each request's key and passes it on.</summary>
    private sealed class Recording : DelegatingHandler
    {
        public List<string?> Keys { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Keys.Add(request.Headers.TryGetValues("Idempotency-Key", out var key) ? key.Single() : null);
            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>The platform answered, and the body broke off on the way: the status said it was coming.</summary>
    private sealed class CutOffFirstAnswer : DelegatingHandler
    {
        private int _sent;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var answer = await base.SendAsync(request, cancellationToken);
            if (Interlocked.Increment(ref _sent) > 1)
            {
                return answer;
            }
            answer.Dispose();
            var cut = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream()) };
            cut.Content.Headers.ContentType = new("application/json");
            return cut;
        }

        private sealed class BrokenStream : MemoryStream
        {
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
                throw new IOException("The response ended prematurely.");

            public override int Read(byte[] buffer, int offset, int count) => throw new IOException("The response ended prematurely.");
        }
    }

    [Fact]
    public async Task A_write_whose_body_broke_off_is_sent_again_under_its_key()
    {
        var name = $"n{Guid.NewGuid():N}";

        var counted = await Client(between: new CutOffFirstAnswer()).SendAsync(new Count("acme", name), Ct);

        Assert.Equal(1, counted.Value);
        Assert.Equal(1, Counted.Runs[name]);
    }

    /// <summary>A sign-in page in front of the platform, answering 200 for everything.</summary>
    private sealed class SignInPage : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>sign in</html>", System.Text.Encoding.UTF8, "text/html") });
    }

    [Fact]
    public async Task What_isnt_the_platform_answering_is_the_platform_out_of_reach()
    {
        var client = Client(retries: 0, between: new SignInPage());

        var sent = await client.SendAsync(new Echo("hi"), Ct);
        var opened = await client.SubscribeAsync(new Ticks(1), Ct);

        Assert.Equal(LeveeErrors.Unreachable, sent.Error!.Code);
        Assert.Equal(LeveeErrors.Unreachable, opened.Error!.Code);
    }

    [Fact]
    public async Task A_client_that_holds_no_keys_sends_a_write_once()
    {
        var lost = new LoseFirstAnswer();

        var counted = await Client(between: lost, keys: false).SendAsync(new Count("acme", $"n{Guid.NewGuid():N}"), Ct);

        Assert.Equal(LeveeErrors.Unreachable, counted.Error!.Code);
        Assert.Equal([null], lost.Keys);
    }

    /// <summary>Rewrites what every answer says it is: a media type in another case, or a stream whose item isn't the contract's.</summary>
    private sealed class Rewrite(Func<HttpResponseMessage, HttpResponseMessage> answer) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            answer(await base.SendAsync(request, cancellationToken));
    }

    [Fact]
    public async Task A_media_type_is_read_whatever_its_case()
    {
        var shouted = new Rewrite(answer =>
        {
            answer.Content.Headers.ContentType = new("Application/JSON");
            return answer;
        });

        var said = await Client(between: shouted).SendAsync(new Echo("hi"), Ct);

        Assert.Equal("hi", said.Value.Said);
    }

    [Fact]
    public async Task A_stream_item_the_contract_doesnt_read_ends_the_stream_as_a_failure()
    {
        var garbled = new Rewrite(answer =>
        {
            answer.Dispose();
            var stream = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: {\"number\":\n\n") };
            stream.Content.Headers.ContentType = new("text/event-stream");
            return stream;
        });
        var opened = await Client(between: garbled).SubscribeAsync(new Ticks(1), Ct);

        var failed = await Assert.ThrowsAsync<OperationFailedException>(async () =>
        {
            await foreach (var _ in opened.Value.WithCancellation(Ct))
            {
            }
        });

        Assert.Equal(LeveeErrors.Unreachable, failed.Error.Code);
    }

    /// <summary>The platform answered with a body of a later contract's: each answer rewritten to it, and each send counted.</summary>
    private sealed class LaterContract(string body, string mediaType = "application/json") : DelegatingHandler
    {
        public int Sent { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent++;
            var answer = await base.SendAsync(request, cancellationToken);
            answer.Content = new StringContent(body, System.Text.Encoding.UTF8, mediaType);
            return answer;
        }
    }

    [Fact]
    public async Task An_answers_member_the_client_doesnt_know_is_skipped_not_retried()
    {
        var later = new LaterContract("""{"said":"hi","mood":"glad"}""");

        var said = await Client(between: later).SendAsync(new Echo("hi"), Ct);

        Assert.Equal("hi", said.Value.Said);
        Assert.Equal(1, later.Sent);
    }

    [Fact]
    public async Task An_answer_without_a_member_the_client_requires_is_still_refused()
    {
        var renamed = await Client(between: new LaterContract("""{"spoken":"hi"}"""), retries: 0).SendAsync(new Echo("hi"), Ct);
        var nulled = await Client(between: new LaterContract("""{"said":null}"""), retries: 0).SendAsync(new Echo("hi"), Ct);

        Assert.Equal(LeveeErrors.Unreachable, renamed.Error!.Code);
        Assert.Equal(LeveeErrors.Unreachable, nulled.Error!.Code);
    }

    [Fact]
    public async Task A_stream_items_member_the_client_doesnt_know_is_skipped()
    {
        var opened = await Client(between: new LaterContract("data: {\"number\":1,\"late\":true}\n\n", "text/event-stream")).SubscribeAsync(new Ticks(1), Ct);

        List<int> numbers = [];
        await foreach (var tick in opened.Value.WithCancellation(Ct))
        {
            numbers.Add(tick.Number);
        }

        Assert.Equal([1], numbers);
    }

    [Fact]
    public async Task A_problems_member_the_client_doesnt_know_is_skipped()
    {
        var problem = """{"title":"Refused","status":400,"detail":"No.","code":"probe.refused","kind":"validation","transient":false,"trace":"t","errors":null,"hint":"later"}""";
        var later = new Rewrite(answer =>
        {
            answer.StatusCode = HttpStatusCode.BadRequest;
            answer.Content = new StringContent(problem, System.Text.Encoding.UTF8, "application/problem+json");
            return answer;
        });

        var refused = await Client(between: later).SendAsync(new Echo("hi"), Ct);

        Assert.Equal((ErrorKind.Validation, "probe.refused"), (refused.Error!.Kind, refused.Error.Code));
    }

    [Fact]
    public async Task A_problem_led_by_a_byte_order_mark_is_still_the_platforms_own()
    {
        var problem = """{"title":"Not Found","status":404,"detail":"No.","code":"probe.missing","kind":"notFound","transient":false,"trace":"t-bom","errors":null}""";
        var sent = 0;
        var marked = new Rewrite(answer =>
        {
            Interlocked.Increment(ref sent);
            answer.StatusCode = HttpStatusCode.NotFound;
            answer.Content = new ByteArrayContent([.. System.Text.Encoding.UTF8.GetPreamble(), .. System.Text.Encoding.UTF8.GetBytes(problem)]);
            answer.Content.Headers.ContentType = new("application/problem+json");
            return answer;
        });

        var missing = await Client(between: marked).SendAsync(new Echo("hi"), Ct);

        Assert.Equal(("probe.missing", "t-bom", 1), (missing.Error!.Code, missing.Error.Trace, sent));
    }

    [Theory]
    [InlineData(500, "conflict, unavailable", false)]
    [InlineData(503, "notFound, forbidden", true)]
    public async Task A_problem_of_a_kind_the_platform_doesnt_name_isnt_the_platforms(int status, string kind, bool transient)
    {
        var problem = $$"""{"title":"x","status":{{status}},"detail":"x","code":"x.y","kind":"{{kind}}","transient":{{(transient ? "true" : "false")}},"trace":"t","errors":null}""";

        var read = await Client(retries: 0, between: Answering((HttpStatusCode)status, "application/problem+json", problem)).SendAsync(new Echo("hi"), Ct);

        Assert.Equal(LeveeErrors.Unreachable, read.Error!.Code);
    }

    /// <summary>A code with a status of its own reads at it, or at its kind's as a platform from before answered it; nothing else does.</summary>
    [Theory]
    [InlineData(429, "quota.exceeded", "quota.exceeded")]
    [InlineData(503, "quota.exceeded", "quota.exceeded")]
    [InlineData(429, "probe.slow", "platform.unreachable")]
    public async Task A_code_with_a_status_of_its_own_is_read_at_it_or_its_kinds(int status, string code, string read)
    {
        var problem = $$"""{"title":"x","status":{{status}},"detail":"x","code":"{{code}}","kind":"unavailable","transient":true,"trace":"t","errors":null}""";

        var answered = await Client(retries: 0, between: Answering((HttpStatusCode)status, "application/problem+json", problem)).SendAsync(new Echo("hi"), Ct);

        Assert.Equal(read, answered.Error!.Code);
    }

    [Theory]
    [InlineData("data: {\"number\":1}\n\nevent: completed\ndata: \n\ndata: {\"number\":2}\n\n", true)]
    [InlineData("data: {\"number\":1}\n\n", false)]
    public async Task A_stream_the_platform_says_is_done_ends_there_and_one_that_just_stops_isnt_done(string body, bool completed)
    {
        var events = Answering(HttpStatusCode.OK, "text/event-stream", body);

        await using var opened = (await Client(retries: 0, between: events).SubscribeAsync(new Ticks(1), Ct)).Value;
        var read = new List<int>();
        await foreach (var tick in opened.WithCancellation(Ct))
        {
            read.Add(tick.Number);
        }

        Assert.Equal([1], read);
        Assert.Equal(completed, opened.Completed);
    }

    [Fact]
    public async Task Only_a_message_event_is_an_item()
    {
        var events = Answering(HttpStatusCode.OK, "text/event-stream", "event: monitoring\ndata: {\"number\":7}\n\ndata: {\"number\":1}\n\n");

        await using var opened = (await Client(retries: 0, between: events).SubscribeAsync(new Ticks(1), Ct)).Value;
        var read = new List<int>();
        await foreach (var tick in opened.WithCancellation(Ct))
        {
            read.Add(tick.Number);
        }

        Assert.Equal([1], read);
    }

    [Fact]
    public async Task An_input_its_own_type_refuses_is_refused_before_anything_is_sent()
    {
        var lost = new LoseFirstAnswer();

        var refused = await Client(between: lost).SendAsync(new Echo(null!), Ct);

        Assert.Equal((ErrorKind.Validation, LeveeErrors.InvalidInput), (refused.Error!.Kind, refused.Error.Code));
        Assert.Empty(lost.Keys);
    }

    [Fact]
    public async Task An_error_event_that_isnt_a_problem_ends_the_stream_as_a_failure()
    {
        var garbled = new Rewrite(answer =>
        {
            answer.Dispose();
            var stream = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("event: error\ndata: null\n\n") };
            stream.Content.Headers.ContentType = new("text/event-stream");
            return stream;
        });
        var opened = await Client(between: garbled).SubscribeAsync(new Ticks(1), Ct);

        var failed = await Assert.ThrowsAsync<OperationFailedException>(async () =>
        {
            await foreach (var _ in opened.Value.WithCancellation(Ct))
            {
            }
        });

        Assert.Equal(LeveeErrors.Unreachable, failed.Error.Code);
    }

    [Fact]
    public async Task An_input_is_refused_as_the_platform_would_refuse_it()
    {
        var lost = new LoseFirstAnswer();
        var client = Client(between: lost);

        var empty = await client.SendAsync(new Strict(new RequiredText("")), Ct);
        var unwritable = await client.SendAsync(new Computed(new Mailbox("local")), Ct);

        Assert.Equal(LeveeErrors.InvalidInput, empty.Error!.Code);
        Assert.Equal(LeveeErrors.InvalidInput, unwritable.Error!.Code);
        Assert.Empty(lost.Keys);
    }

    private static Rewrite Answering(HttpStatusCode status, string mediaType, string body) => new(answer =>
    {
        answer.Dispose();
        var rewritten = new HttpResponseMessage(status) { Content = new StringContent(body) };
        rewritten.Content.Headers.ContentType = new(mediaType);
        return rewritten;
    });

    [Theory]
    [InlineData("""{"text":""}""")]
    [InlineData("null")]
    public async Task An_answer_its_contract_doesnt_read_is_the_platform_out_of_reach(string body)
    {
        var read = await Client(retries: 0, between: Answering(HttpStatusCode.OK, "application/json", body)).SendAsync(new SayRequired(), Ct);

        Assert.Equal(LeveeErrors.Unreachable, read.Error!.Code);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ErrorKind.Unauthenticated)]
    [InlineData(HttpStatusCode.Forbidden, ErrorKind.Forbidden)]
    public async Task A_call_the_platform_refuses_by_its_status_alone_is_the_callers_to_fix(HttpStatusCode status, ErrorKind kind)
    {
        var bare = new Rewrite(answer =>
        {
            answer.Dispose();
            var rewritten = new HttpResponseMessage(status) { Content = new ByteArrayContent([]) };
            rewritten.Headers.RetryAfter = new(TimeSpan.FromSeconds(30));
            return rewritten;
        });

        var refused = (await Client(retries: 0, between: bare).SendAsync(new Echo("hi"), Ct)).Error!;

        Assert.Equal((kind, TimeSpan.FromSeconds(30)), (refused.Kind, refused.RetryAfter));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failures_body_is_read_no_further_than_a_failure_is_read(bool subscribing)
    {
        var body = new CountedBody(4L * ProblemResponse.MaxBody);
        var huge = new Rewrite(answer =>
        {
            answer.Dispose();
            var rewritten = new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StreamContent(body) };
            rewritten.Content.Headers.ContentType = new("application/problem+json");
            return rewritten;
        });
        var client = Client(retries: 0, between: huge);

        var read = subscribing ? (await client.SubscribeAsync(new Ticks(1), Ct)).Error : (await client.SendAsync(new Echo("hi"), Ct)).Error;

        Assert.Equal(LeveeErrors.Unreachable, read!.Code);
        Assert.InRange(body.Taken, ProblemResponse.MaxBody, ProblemResponse.MaxBody + 128L * 1024);
    }

    [Fact]
    public async Task A_problem_that_disagrees_with_its_status_isnt_the_platforms()
    {
        var problem = """{"title":"Conflict","status":409,"detail":"x","code":"x.y","kind":"validation","transient":true,"trace":"t","errors":null}""";

        var read = await Client(retries: 0, between: Answering(HttpStatusCode.BadGateway, "application/problem+json", problem)).SendAsync(new Echo("hi"), Ct);

        Assert.Equal(LeveeErrors.Unreachable, read.Error!.Code);
    }

    /// <summary>Tells whether the body it holds was let go of.</summary>
    private sealed class Watched : MemoryStream
    {
        public bool Closed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Closed = true;
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task A_stream_disposed_unread_is_closed()
    {
        var body = new Watched();
        var watched = new Rewrite(answer =>
        {
            answer.Dispose();
            var stream = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) };
            stream.Content.Headers.ContentType = new("text/event-stream");
            return stream;
        });

        var opened = await Client(between: watched).SubscribeAsync(new Ticks(1), Ct);
        await opened.Value.DisposeAsync();

        Assert.True(body.Closed);
    }

    [Fact]
    public async Task A_platform_out_of_reach_is_unavailable_once_its_retries_run_out()
    {
        var gone = await Client(retries: 1, between: new Unreachable()).SendAsync(new Echo("hi"), Ct);

        Assert.Equal((ErrorKind.Unavailable, LeveeErrors.Unreachable), (gone.Error!.Kind, gone.Error.Code));
    }

    private sealed class Unreachable : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("connection refused");
    }

    [Fact]
    public async Task A_stream_delivers_its_items_and_ends_with_the_platforms_failure()
    {
        var client = Client();

        var ticks = await client.SubscribeAsync(new Ticks(3), Ct);
        var crashing = await client.SubscribeAsync(new CrashingTicks(), Ct);
        var read = new List<int>();
        var failed = await Assert.ThrowsAsync<OperationFailedException>(async () =>
        {
            await foreach (var tick in crashing.Value.WithCancellation(Ct))
            {
                read.Add(tick.Number);
            }
        });

        Assert.Equal([1, 2, 3], await ticks.Value.Select(t => t.Number).ToListAsync(Ct));
        Assert.Equal([1], read);
        Assert.Equal(ErrorKind.Internal, failed.Error.Kind);
    }

    [Fact]
    public async Task An_operation_outside_the_clients_catalog_is_refused_before_anything_is_sent()
    {
        var lost = new LoseFirstAnswer();
        var echoOnly = new OperationCatalog([LeveeComposition.Catalog.Find("probe.echo")!]);

        var refused = await Client(echoOnly, between: lost).SendAsync(new Count("acme", "x"), Ct);

        Assert.Equal(LeveeErrors.UnknownOperation, refused.Error!.Code);
        Assert.Empty(lost.Keys);
    }
}

/// <summary>Charges a card, then fails: what it did outside the platform isn't rolled back with it, so a repeat is harmless only as it declares.</summary>
[Operation("probe.charge", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record Charge(string Tenant, string Reference) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ChargeHandler : IOperationHandler<Charge, Unit>
{
    public Task<Result<Unit>> HandleAsync(Charge operation, OperationContext context, CancellationToken ct)
    {
        Counted.Runs.AddOrUpdate(operation.Reference, 1, (_, n) => n + 1);
        throw new InvalidOperationException("the charge went through, and then this broke");
    }
}

public sealed record RequiredView(RequiredText Text);

[Operation("probe.say_required", "member", Platform = true)]
public sealed record SayRequired : IOperation<RequiredView>;

internal sealed class SayRequiredHandler : IOperationHandler<SayRequired, RequiredView>
{
    public Task<Result<RequiredView>> HandleAsync(SayRequired operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<RequiredView>>(new RequiredView(new RequiredText("said")));
}
