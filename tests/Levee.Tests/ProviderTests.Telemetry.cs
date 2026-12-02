using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Levee.Generated;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Tests;

public sealed partial class ProviderTests
{
    [Fact]
    public async Task A_failed_calls_span_says_its_kind_and_code_as_the_dispatchers_do_and_isnt_an_error_since_its_no_bug()
    {
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Levee",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);
        _transport.Then(HttpStatusCode.InternalServerError);

        await Charging(() => Vendor(o => o.Retries = 0).OrderAsync(Ordered, "k1", Ct));

        var call = Assert.Single(spans, s => s.DisplayName == "vendor order");
        Assert.Equal(("unavailable", LeveeErrors.ProviderUnavailable, ActivityStatusCode.Unset),
            ((string?)call.GetTagItem("levee.error.kind"), (string?)call.GetTagItem("levee.error.code"), call.Status));
    }

    [Fact]
    public async Task Each_attempt_is_an_event_of_its_calls_span_linked_to_the_operation_its_made_in()
    {
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Levee",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);
        _transport.Then(HttpStatusCode.ServiceUnavailable).Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        var vendor = Vendor();
        var context = new OperationContext(new Member("ada", "acme"), LeveeComposition.Catalog.Find("probe.echo")!, new WorkScope(null, ReadOnly: true),
            DateTimeOffset.UnixEpoch);

        using (AmbientOperation.Enter(context))
        {
            await vendor.LookupAsync("p", Ct);
        }

        var call = Assert.Single(spans, s => s.DisplayName == "vendor lookup");
        Assert.Equal(new object?[] { "vendor", "lookup", "probe.echo", 2, null },
            new[] { "levee.provider", "levee.provider.action", "levee.operation", "levee.provider.attempts", "levee.error.code" }.Select(call.GetTagItem));
        Assert.Equal(ActivityStatusCode.Unset, call.Status);
        Assert.Equal([(1, 503), (2, 200)], call.Events.Select(e => ((int)e.Tags.Single(t => t.Key == "levee.provider.attempt").Value!,
            (int)e.Tags.Single(t => t.Key == "http.response.status_code").Value!)));
        var attempts = _logs.Entries.Where(e => e.Message.Contains("attempt", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, attempts.Count);
        Assert.All(attempts, e => Assert.Contains($"call {call.GetTagItem("levee.provider.call")}, operation probe.echo", e.Message, StringComparison.Ordinal));
        Assert.Contains("answered 200 (29 bytes)", attempts[1].Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Every way a body passes through a call (sent, read, refused, unread, cut off) at every level: what a log keeps of a call is
    /// its shape, never its body, so nothing a body holds can reach a log whatever its record marks or fails to model.
    /// </summary>
    [Fact]
    public async Task No_body_sent_or_read_reaches_a_log_at_any_level()
    {
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":"read-mark@example.com","eta":3}""")
            .Then(HttpStatusCode.OK, """{"id":"o-1","email":null}""")
            .Then(HttpStatusCode.UnprocessableEntity, """{"message":"refusal-mark"}""")
            .Then(HttpStatusCode.OK, """{"by_email":{"key-mark@example.com":"not a number"}}""")
            .Then(HttpStatusCode.OK, """{"value":"ctor-mark"}""")
            .Then(HttpStatusCode.InternalServerError, """{"error":"failure-mark"}""");
        var vendor = Vendor(o => o.Retries = 0);
        var sent = new OrderRequest("p-1", 2, "sent-mark@example.com", "4242424242424242");

        await Charging(() => vendor.OrderAsync(sent, "k1", Ct));
        await Charging(() => vendor.OrderAsync(sent, "k2", Ct));
        await vendor.FindAsync("p", Ct);
        await vendor.PricesAsync(Ct);
        await vendor.TokenAsync(Ct);
        await vendor.LookupAsync("p", Ct);

        Assert.Equal(6, _transport.Sent.Count);
        Assert.NotEmpty(_logs.Entries);
        foreach (var mark in new[] { "sent-mark", "4242", "read-mark", "refusal-mark", "key-mark", "ctor-mark", "failure-mark", "vendor.test", "k1", "k2" })
        {
            Assert.All(_logs.Written, w => Assert.DoesNotContain(mark, w, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_failure_is_logged_with_its_code()
    {
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":null}""");

        var order = await Charging(() => Vendor().OrderAsync(Ordered, "k1", Ct));

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, order.Error!.Code);
        var warning = Assert.Single(_logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("failed with", StringComparison.Ordinal));
        Assert.Contains(LeveeErrors.ProviderUnexpectedResponse, warning.Message, StringComparison.Ordinal);
    }

    /// <summary>A span listener that throws as a call starts or ends is the exporter's failure, never the vendor's answer.</summary>
    [Fact]
    public async Task A_listener_that_throws_on_a_provider_span_never_changes_the_vendors_answer()
    {
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");
        using var root = new Activity("test").SetIdFormat(ActivityIdFormat.W3C).Start();
        using var throwing = new ThrowingListener(root.TraceId);

        var quote = await Vendor().LookupAsync("p", Ct);

        Assert.Equal(2, quote.Value.Price);
        Assert.Same(root, Activity.Current);
    }

    [Fact]
    public async Task A_log_sink_that_fails_never_changes_how_a_call_ended()
    {
        _transport.Then(HttpStatusCode.OK, """{"id":"o-1","email":"ada@example.com","eta":null}""");

        var order = await Charging(() => Vendor(more: s => s.AddLogging(l => l.AddProvider(new FailingLogs()))).OrderAsync(Ordered, "k1", Ct));

        Assert.Equal("o-1", order.Value.Id);
    }

    [Fact]
    public async Task A_call_whose_read_throws_ends_its_span_as_a_bug_and_the_bug_goes_on()
    {
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Levee",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);
        _transport.Then(HttpStatusCode.OK, """{"part_number":"p","price":2}""");

        await Assert.ThrowsAsync<IOException>(() => Vendor().FaultyAsync(Ct));

        var call = Assert.Single(spans, s => s.DisplayName == "vendor faulty");
        Assert.Equal((ActivityStatusCode.Error, "internal", "internal", 1),
            (call.Status, (string?)call.GetTagItem("error.type"), (string?)call.GetTagItem("levee.error.kind"), (int?)call.GetTagItem("levee.provider.attempts")));
    }
}
