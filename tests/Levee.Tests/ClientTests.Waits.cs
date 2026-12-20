using System.Net;
using Microsoft.Extensions.Time.Testing;

namespace Levee.Tests;

public sealed partial class ClientTests
{
    [Fact]
    public async Task No_retry_is_sent_past_the_window_a_key_is_kept_for()
    {
        var lost = new LoseFirstAnswer();

        var counted = await Client(between: lost, window: TimeSpan.FromMilliseconds(50), delay: TimeSpan.FromMilliseconds(100))
            .SendAsync(new Count("acme", $"n{Guid.NewGuid():N}"), Ct);

        Assert.Equal(LeveeErrors.Unreachable, counted.Error!.Code);
        Assert.Single(lost.Keys);
    }

    [Fact]
    public async Task A_retry_the_platform_asks_for_past_the_window_isnt_waited_for()
    {
        var busy = new Rewrite(answer =>
        {
            answer.Headers.RetryAfter = new(TimeSpan.FromDays(60));
            return answer;
        });
        // A clock that never moves: a wait for the retry would never end.
        var answered = await Client(between: busy, time: new FakeTimeProvider()).SendAsync(new Busy(), Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal("probe.busy", answered.Error!.Code);
    }

    [Fact]
    public async Task A_retry_whose_wait_ended_past_the_window_isnt_sent()
    {
        var lost = new LoseFirstAnswer();

        // The wait fits the window, but ends a minute late: the next send would be past it.
        var counted = await Client(between: lost, window: TimeSpan.FromSeconds(1), delay: TimeSpan.FromMilliseconds(500), time: new Late(TimeSpan.FromMinutes(1)))
            .SendAsync(new Count("acme", $"n{Guid.NewGuid():N}"), Ct);

        Assert.Equal(LeveeErrors.Unreachable, counted.Error!.Code);
        Assert.Single(lost.Keys);
    }

    /// <summary>A clock whose every wait ends at once, but <paramref name="late"/> past its due time.</summary>
    private sealed class Late(TimeSpan late) : TimeProvider
    {
        private long _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref _now);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != Timeout.InfiniteTimeSpan)
            {
                Interlocked.Add(ref _now, (dueTime + late).Ticks);
                ThreadPool.QueueUserWorkItem(_ => callback(state));
            }
            return new Fired();
        }

        private sealed class Fired : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task A_retry_the_platform_asks_for_at_a_time_past_the_window_isnt_sent()
    {
        var sent = 0;
        var busy = new Rewrite(answer =>
        {
            Interlocked.Increment(ref sent);
            answer.Headers.RetryAfter = new(DateTimeOffset.UtcNow.AddDays(1));
            return answer;
        });

        var answered = await Client(between: busy).SendAsync(new Busy(), Ct);

        Assert.Equal(("probe.busy", 1), (answered.Error!.Code, sent));
    }

    [Fact]
    public async Task A_retry_the_platform_asks_for_at_a_time_is_a_wait_by_the_clients_own_clock()
    {
        var time = new FakeTimeProvider();
        var busy = new Rewrite(answer =>
        {
            answer.Headers.RetryAfter = new(time.GetUtcNow().AddHours(3));
            return answer;
        });

        var answered = await Client(between: busy, time: time).SendAsync(new Busy(), Ct);

        Assert.Equal(("probe.busy", TimeSpan.FromHours(3)), (answered.Error!.Code, answered.Error.RetryAfter));
    }

    [Fact]
    public async Task An_answer_whose_body_stalls_is_the_platform_out_of_reach_within_the_timeout()
    {
        var stalled = new Rewrite(answer =>
        {
            answer.Content = new StreamContent(new Stalled());
            answer.Content.Headers.ContentType = new("application/json");
            return answer;
        });

        var said = await Client(retries: 0, between: stalled, timeout: TimeSpan.FromMilliseconds(500)).SendAsync(new Echo("hi"), Ct)
            .WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(LeveeErrors.Unreachable, said.Error!.Code);
    }

    [Fact]
    public async Task A_stream_whose_refusal_stalls_is_the_platform_out_of_reach_within_the_timeout()
    {
        var stalled = new Rewrite(answer =>
        {
            answer.Dispose();
            var refused = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StreamContent(new Stalled()) };
            refused.Content.Headers.ContentType = new("application/problem+json");
            return refused;
        });

        var opened = await Client(retries: 0, between: stalled, timeout: TimeSpan.FromMilliseconds(500)).SubscribeAsync(new Ticks(1), Ct)
            .WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(LeveeErrors.Unreachable, opened.Error!.Code);
    }

    [Fact]
    public async Task A_gateways_retry_after_is_kept_as_the_platform_out_of_reach()
    {
        var sent = 0;
        var maintenance = new Rewrite(answer =>
        {
            Interlocked.Increment(ref sent);
            answer.Dispose();
            var down = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("down for maintenance") };
            down.Headers.RetryAfter = new(TimeSpan.FromHours(1));
            return down;
        });

        var said = await Client(between: maintenance).SendAsync(new Echo("hi"), Ct);

        Assert.Equal((LeveeErrors.Unreachable, TimeSpan.FromHours(1), 1), (said.Error!.Code, said.Error.RetryAfter, sent));
    }

    [Fact]
    public async Task A_gateway_that_says_when_to_come_back_then_stalls_is_waited_for_as_it_said()
    {
        var sent = 0;
        var stalled = new Rewrite(answer =>
        {
            Interlocked.Increment(ref sent);
            answer.Dispose();
            var down = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StreamContent(new Stalled()) };
            down.Headers.RetryAfter = new(TimeSpan.FromHours(1));
            return down;
        });

        var said = await Client(between: stalled, timeout: TimeSpan.FromMilliseconds(500)).SendAsync(new Echo("hi"), Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal((LeveeErrors.Unreachable, TimeSpan.FromHours(1), 1), (said.Error!.Code, said.Error.RetryAfter, sent));
    }

    [Fact]
    public async Task A_gateway_that_says_when_to_come_back_then_breaks_off_is_waited_for_as_it_said()
    {
        var sent = 0;
        var broken = new Rewrite(answer =>
        {
            Interlocked.Increment(ref sent);
            answer.Dispose();
            var down = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StreamContent(new Broken()) };
            down.Headers.RetryAfter = new(TimeSpan.FromHours(1));
            return down;
        });

        var said = await Client(between: broken).SendAsync(new Echo("hi"), Ct);

        Assert.Equal((LeveeErrors.Unreachable, TimeSpan.FromHours(1), 1), (said.Error!.Code, said.Error.RetryAfter, sent));
    }

    [Fact]
    public async Task A_gateway_whose_body_wont_decode_is_waited_for_as_it_said()
    {
        var sent = 0;
        var mislabelled = new Rewrite(answer =>
        {
            Interlocked.Increment(ref sent);
            answer.Dispose();
            var down = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StreamContent(new Undecodable()) };
            down.Headers.RetryAfter = new(TimeSpan.FromHours(1));
            return down;
        });

        var said = await Client(between: mislabelled).SendAsync(new Echo("hi"), Ct);

        Assert.Equal((LeveeErrors.Unreachable, TimeSpan.FromHours(1), 1), (said.Error!.Code, said.Error.RetryAfter, sent));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("application/json", "")]
    [InlineData("application/json", """{"status":"queued"}""")]
    public async Task A_gateways_accepted_answer_is_waited_for_as_it_said(string? mediaType, string body)
    {
        var sent = 0;
        var accepted = new Rewrite(answer =>
        {
            Interlocked.Increment(ref sent);
            answer.Dispose();
            var later = new HttpResponseMessage(HttpStatusCode.Accepted) { Content = new StringContent(body) };
            later.Content.Headers.ContentType = mediaType is null ? null : new(mediaType);
            later.Headers.RetryAfter = new(TimeSpan.FromHours(1));
            return later;
        });

        var said = await Client(between: accepted).SendAsync(new Echo("hi"), Ct);

        Assert.Equal((LeveeErrors.Unreachable, TimeSpan.FromHours(1), 1), (said.Error!.Code, said.Error.RetryAfter, sent));
    }

    /// <summary>A body that won't decode as its encoding says, as decompression finds it.</summary>
    private sealed class Undecodable : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new InvalidDataException("The archive entry was compressed using an unsupported compression method.");

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            throw new InvalidDataException("The archive entry was compressed using an unsupported compression method.");
    }

    /// <summary>A body cut off as it's read.</summary>
    private sealed class Broken : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new IOException("the connection was reset");

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            throw new IOException("the connection was reset");
    }

    [Fact]
    public async Task A_streams_refusal_is_read_within_one_timeout_from_before_it_was_sent()
    {
        var slow = new Slowly(TimeSpan.FromMilliseconds(650));

        var opened = await Client(retries: 0, between: slow, timeout: TimeSpan.FromSeconds(1)).SubscribeAsync(new Ticks(-1), Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(LeveeErrors.Unreachable, opened.Error!.Code);
    }

    /// <summary>Answers late, then sends its body late: each within the timeout alone, not both.</summary>
    private sealed class Slowly(TimeSpan each) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(each, cancellationToken);
            var answer = await base.SendAsync(request, cancellationToken);
            var refused = new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StreamContent(new Delayed(each, """{"title":"Conflict","status":409,"detail":"x","code":"x.y","kind":"conflict","transient":false,"trace":"t","errors":null}""")) };
            refused.Content.Headers.ContentType = new("application/problem+json");
            answer.Dispose();
            return refused;
        }
    }

    /// <summary>A body that arrives whole, after a while.</summary>
    private sealed class Delayed(TimeSpan after, string body) : MemoryStream(System.Text.Encoding.UTF8.GetBytes(body))
    {
        private bool _waited;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_waited)
            {
                _waited = true;
                await Task.Delay(after, cancellationToken);
            }
            return await base.ReadAsync(buffer, cancellationToken);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <summary>A body that never sends a byte.</summary>
    private sealed class Stalled : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }
}
