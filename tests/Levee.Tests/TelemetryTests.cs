using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

public sealed class TelemetryTests
{
    private static readonly Member Ada = new("ada", "acme");
    private readonly Store _store = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dispatcher Build(Action<IServiceCollection>? more = null) =>
        DispatcherTests.Services(_store, new Outcomes(), more: more).GetRequiredService<Dispatcher>();

    private static object? Tag(Activity span, string name) => span.GetTagItem(name);

    [Fact]
    public async Task A_committed_write_says_its_handler_ran_and_its_transaction_committed_and_names_no_one()
    {
        using var traced = Traced.Start();

        await Build().SendAsync(new Remember("acme", "milk", "1234"), Ada, Ct);

        var span = traced.Span("probe.remember");
        Assert.Equal(ActivityKind.Internal, span.Kind);
        Assert.Equal(("probe.remember", "send", "scoped", true, "committed"),
            (Tag(span, "levee.operation"), Tag(span, "levee.call"), Tag(span, "levee.scope.kind"), Tag(span, "levee.handler.ran"),
                Tag(span, "levee.transaction.outcome")));
        Assert.Null(Tag(span, "levee.error.code"));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        var measured = Assert.Single(traced.Measurements);
        Assert.Equal(("levee.operation.duration", "s"), (measured.Instrument, measured.Unit));
        Assert.True(measured.Value >= 0);
        Assert.Equal(new Dictionary<string, object?>
        {
            ["levee.operation"] = "probe.remember",
            ["levee.call"] = "send",
            ["levee.transaction.outcome"] = "committed",
        }, measured.Tags);
        // Neither the caller nor the scope they acted in is ever an attribute: a trace isn't where personal data goes.
        Assert.DoesNotContain(span.TagObjects, t => t.Value is "ada" or "acme");
    }

    [Fact]
    public async Task A_refusal_by_the_access_policy_is_no_error_and_names_the_policy_that_refused()
    {
        using var traced = Traced.Start();

        var refused = await Build().SendAsync(new Remember("globex", "milk", "1234"), Ada, Ct);

        Assert.Equal("access.tenant", refused.Error!.Code);
        var span = traced.Span("probe.remember");
        Assert.Equal(("access_policy", "Levee.Tests.TestAccess", false, "forbidden", "access.tenant"),
            (Tag(span, "levee.refused_by"), Tag(span, "levee.access_policy"), Tag(span, "levee.handler.ran"), Tag(span, "levee.error.kind"),
                Tag(span, "levee.error.code")));
        // Refused before the unit of work opens: there was no transaction.
        Assert.Null(Tag(span, "levee.transaction.outcome"));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Null(Tag(span, "error.type"));
        var refusal = Assert.Single(span.Events);
        Assert.Equal("levee.access.refused", refusal.Name);
        Assert.Contains(refusal.Tags, t => t is { Key: "levee.error.code", Value: "access.tenant" });
        Assert.DoesNotContain("error.type", Assert.Single(traced.Measurements).Tags.Keys);
    }

    [Fact]
    public async Task A_refusal_by_an_admission_names_which_one_and_says_the_handler_never_ran()
    {
        using var traced = Traced.Start();

        await Build(s => s.AddScoped<IAdmission, RefuseEverything>()).SendAsync(new Remember("acme", "milk", "1234"), Ada, Ct);

        var span = traced.Span("probe.remember");
        Assert.Equal(("admission", "Levee.Tests.RefuseEverything", false, "rolled_back", "admission.closed"),
            (Tag(span, "levee.refused_by"), Tag(span, "levee.admission"), Tag(span, "levee.handler.ran"), Tag(span, "levee.transaction.outcome"),
                Tag(span, "levee.error.code")));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Equal("levee.admission.refused", Assert.Single(span.Events).Name);
    }

    [Fact]
    public async Task A_handlers_own_failure_is_an_outcome_of_the_domain_not_an_error()
    {
        using var traced = Traced.Start();

        await Build().SendAsync(new Refuse(), Ada, Ct);

        var span = traced.Span("probe.refuse");
        Assert.Equal((true, "rolled_back", "validation", "probe.refused"),
            (Tag(span, "levee.handler.ran"), Tag(span, "levee.transaction.outcome"), Tag(span, "levee.error.kind"), Tag(span, "levee.error.code")));
        Assert.Null(Tag(span, "levee.refused_by"));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
    }

    [Fact]
    public async Task Only_a_bug_is_an_error()
    {
        using var traced = Traced.Start();

        var failed = await Build().SendAsync(new Crash(), Ada, Ct);

        var span = traced.Span("probe.crash");
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal(("internal", "internal", true, "rolled_back"),
            (Tag(span, "error.type"), Tag(span, "levee.error.kind"), Tag(span, "levee.handler.ran"), Tag(span, "levee.transaction.outcome")));
        // The trace a caller quotes is the span's.
        Assert.Equal(span.TraceId.ToHexString(), failed.Error!.Trace);
        Assert.Equal("internal", Assert.Single(traced.Measurements).Tags["error.type"]);
    }

    [Fact]
    public async Task A_commit_whose_answer_was_lost_is_left_unknown_not_guessed()
    {
        _store.LoseCommits = true;
        using var traced = Traced.Start();

        var lost = await Build().SendAsync(new Remember("acme", "milk", "1234"), Ada, Ct);

        Assert.Equal(LeveeErrors.StoreUnavailable, lost.Error!.Code);
        var span = traced.Span("probe.remember");
        Assert.Equal((true, "unknown"), (Tag(span, "levee.handler.ran"), Tag(span, "levee.transaction.outcome")));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Equal("unknown", Assert.Single(traced.Measurements).Tags["levee.transaction.outcome"]);
    }

    [Fact]
    public async Task A_repeat_answered_from_its_key_says_its_handler_never_ran_again()
    {
        var dispatcher = Build();
        var name = $"n{Guid.NewGuid():N}";
        using var traced = Traced.Start();

        await dispatcher.SendAsync(new Count("acme", name), Ada, "key-1", Ct);
        await dispatcher.SendAsync(new Count("acme", name), Ada, "key-1", Ct);

        var (first, again) = (traced.Spans[0], traced.Spans[1]);
        Assert.Equal(("claimed", true, "committed"), (Tag(first, "levee.idempotency.claim"), Tag(first, "levee.handler.ran"), Tag(first, "levee.transaction.outcome")));
        // Nothing written the second time, so nothing committed.
        Assert.Equal(("kept", false, "rolled_back"), (Tag(again, "levee.idempotency.claim"), Tag(again, "levee.handler.ran"), Tag(again, "levee.transaction.outcome")));
    }

    [Fact]
    public async Task A_metric_is_tagged_only_with_codes_the_catalog_declares()
    {
        using var traced = Traced.Start();

        await Build().SendAsync(new Odd(), Ada, Ct);

        Assert.Equal("probe.odd", Tag(traced.Span("probe.odd"), "levee.error.code"));
        Assert.Equal("_OTHER", Assert.Single(traced.Measurements).Tags["levee.error.code"]);
    }

    [Fact]
    public async Task A_subscription_opening_is_a_call_of_its_own_refused_as_an_operation_is()
    {
        using var traced = Traced.Start();

        var opened = await Build().SubscribeAsync(new Ticks(1), Ada, Ct);
        var refused = await Build(s => s.AddScoped<IAdmission, RefuseEverything>()).SubscribeAsync(new Ticks(1), Ada, Ct);

        Assert.True(opened.IsSuccess);
        Assert.False(refused.IsSuccess);
        var (open, closed) = (traced.Spans[0], traced.Spans[1]);
        Assert.Equal(("probe.ticks", "open", "platform"), (open.DisplayName, Tag(open, "levee.call"), Tag(open, "levee.scope.kind")));
        Assert.Null(Tag(open, "levee.error.code"));
        // A subscription runs no handler as it opens, and holds no transaction.
        Assert.Null(Tag(open, "levee.handler.ran"));
        Assert.Null(Tag(open, "levee.transaction.outcome"));
        Assert.Equal(("admission", "Levee.Tests.RefuseEverything", "admission.closed"),
            (Tag(closed, "levee.refused_by"), Tag(closed, "levee.admission"), Tag(closed, "levee.error.code")));
        Assert.All(traced.Measurements, m => Assert.Equal("open", m.Tags["levee.call"]));
    }

    [Fact]
    public async Task A_recheck_is_a_span_of_its_own_that_names_what_ended_the_stream()
    {
        var dispatcher = Build();
        var opened = (await dispatcher.OpenFromClientAsync("probe.ticks", JsonSerializer.SerializeToElement(new { count = 1 }), Ada, Ct)).Value;
        using var traced = Traced.Start();

        var held = await dispatcher.RecheckAsync(opened, Ada, Ct);
        // The same subject, now holding credentials the policy refuses.
        var ended = await dispatcher.RecheckAsync(opened, new Key("ada", "acme"), Ct);

        Assert.Null(held);
        Assert.Equal("access.unknown", ended!.Code);
        Assert.All(traced.Spans, s => Assert.Equal(("probe.ticks recheck", "recheck"), (s.DisplayName, Tag(s, "levee.call"))));
        Assert.Null(Tag(traced.Spans[0], "levee.error.code"));
        Assert.Equal(("access_policy", "access.unknown"), (Tag(traced.Spans[1], "levee.refused_by"), Tag(traced.Spans[1], "levee.error.code")));
    }

    [Fact]
    public async Task An_app_subscribes_by_the_names_Levee_publishes()
    {
        Assert.Equal(LeveeTelemetry.ActivitySourceName, Dispatcher.Source.Name);
        using var traced = Traced.Start();

        await Build().SendAsync(new Echo("hi"), Ada, Ct);

        // The listeners subscribed by LeveeTelemetry's names alone, and heard both.
        Assert.Equal("probe.echo", traced.Span("probe.echo").DisplayName);
        Assert.Equal("levee.operation.duration", Assert.Single(traced.Measurements).Instrument);
    }
}
