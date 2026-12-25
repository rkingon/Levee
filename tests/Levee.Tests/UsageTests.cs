using System.Diagnostics.Metrics;
using System.Text.Json;
using Levee.Generated;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Tests;

/// <summary>An adapter's report of a meter, sent from a handler: the test's own adapter-side class, which declares its meters.</summary>
[Operation("probe.usage", "member")]
public sealed record ReportUsage(string Tenant, string Meter, decimal Quantity) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

/// <summary>A report from a task the handler leaves running, made once it has ended.</summary>
[Operation("probe.usage_left_running", "member")]
public sealed record ReportUsageLater(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// Its recorded meter declared by UsageTests' own services alone: every other test's composition would need a store for it.
[Meter("probe.tokens", "{token}")]
internal sealed class ReportUsageHandler(IUsage usage) : IOperationHandler<ReportUsage, Unit>
{
    public Task<Result<Unit>> HandleAsync(ReportUsage operation, OperationContext context, CancellationToken ct) => usage.RecordAsync(operation.Meter, operation.Quantity, ct);
}

[Meter("probe.tokens", "{token}")]
internal sealed class ReportUsageLaterHandler(IUsage usage) : IOperationHandler<ReportUsageLater, Unit>
{
    public static TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static Task<Exception?>? Later { get; private set; }

    public Task<Result<Unit>> HandleAsync(ReportUsageLater operation, OperationContext context, CancellationToken ct)
    {
        Later = Task.Run(async () =>
        {
            await Ended.Task;
            try
            {
                await usage.RecordAsync("probe.tokens", 1, CancellationToken.None);
                return null;
            }
            catch (InvalidOperationException e)
            {
                return (Exception?)e;
            }
        }, CancellationToken.None);
        return Task.FromResult(Result<Unit>.Success(Unit.Value));
    }
}

/// <summary>
/// An adapter's report, attributed by Levee to the call running as a vendor's send is, observed as a product event and a
/// metric, and recorded through the store where its meter says so; refused outside any call, for a meter no class declares,
/// or a negative quantity.
/// </summary>
public sealed class UsageTests : IDisposable
{
    private readonly ObservedBuffer _buffer = new("test", 100);
    private readonly Ledger _ledger = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Member Ada = new("ada", "acme");

    private readonly Logs _logs = new();

    public void Dispose() => _logs.Dispose();

    private IServiceProvider Services(bool ledger = true) => DispatcherTests.Services(new Store(), new Outcomes(), more: s =>
    {
        s.AddLogging(b => b.AddProvider(_logs));
        s.AddSingleton(new ObservedEvents([_buffer], "9.9.9"));
        s.AddSingleton(new MeterDeclaration("probe.cost", "USD", true, typeof(ReportUsageHandler).FullName!));
        if (ledger)
        {
            s.AddSingleton<IUsageLedger>(_ledger);
        }
    });

    private List<ProductEvent> Reports()
    {
        var reports = new List<ProductEvent>();
        while (_buffer.Reader.TryRead(out var observed))
        {
            if (observed.Kind == "usage")
            {
                reports.Add(observed);
            }
        }
        return reports;
    }

    // The meter handed in, never a constant the build would hold this class to declaring.
    private static Task<Result<Unit>> Report(IServiceProvider services, string meter, decimal quantity) => Report(services.GetRequiredService<IUsage>(), meter, quantity);

    private static Task<Result<Unit>> Report(IUsage usage, string meter, decimal quantity) => usage.RecordAsync(meter, quantity, Ct);

    private static JsonElement Json(object input) => JsonSerializer.SerializeToElement(input, LeveeJson.Options);

    [Fact]
    public async Task A_report_is_an_event_of_its_meter_under_the_call_that_made_it_and_records_nothing()
    {
        var reported = await Services().GetRequiredService<Dispatcher>()
            .SendFromClientAsync(Entry.Http, "probe.usage", Json(new ReportUsage("acme", "probe.tokens", 12_400m)), Ada, Ct);

        Assert.True(reported.IsSuccess);
        var report = Assert.Single(Reports());
        Assert.Equal(("probe.tokens", "probe.usage", "acme", "ada", "user", "http", "observed", "9.9.9"),
            (report.Event, report.Operation, report.Scope, report.Subject, report.SubjectKind, report.Entry, report.Source, report.AppVersion));
        Assert.Equal(new ProductEventUsage("probe.tokens", "{token}", 12_400m), report.Usage);
        Assert.Null(report.Usage!.Record);
        Assert.Empty(_ledger.Recorded);
    }

    [Fact]
    public async Task A_jobs_report_is_entered_as_the_job_its_caller_established_as_its_enqueuer_was()
    {
        var run = new Member("ada", "acme");
        Dispatcher.Credit(run, CredentialKind.ApiKey);

        await Services().GetRequiredService<Dispatcher>().SendJsonAsync(Entry.Job, "probe.usage", Json(new ReportUsage("acme", "probe.tokens", 3m)), run, Ct);

        var report = Assert.Single(Reports());
        Assert.Equal(("job", "api_key", "probe.usage", "acme"), (report.Entry, report.Credential, report.Operation, report.Scope));
    }

    [Fact]
    public async Task A_recorded_meters_report_is_recorded_for_its_call_before_its_observed_by_the_records_id()
    {
        var reported = await Services().GetRequiredService<Dispatcher>().SendAsync(new ReportUsage("acme", "probe.cost", 0.041m), Ada, Ct);

        Assert.True(reported.IsSuccess);
        var (entry, recordedFor) = Assert.Single(_ledger.Recorded);
        Assert.Equal(("probe.cost", "USD", 0.041m, "probe.usage", "acme", "ada"),
            (entry.Meter, entry.Unit, entry.Quantity, recordedFor.Caller.Operation, recordedFor.Scope.Key, recordedFor.Principal.Subject));
        Assert.Equal(entry.Id, Assert.Single(Reports()).Usage!.Record);
    }

    [Fact]
    public async Task A_report_whose_record_couldnt_be_confirmed_answers_the_stores_failure_and_is_observed_by_nothing()
    {
        _ledger.Answer = Error.Unavailable(LeveeErrors.StoreUnavailable, "Lost.");

        var reported = await Services().GetRequiredService<Dispatcher>().SendAsync(new ReportUsage("acme", "probe.cost", 1m), Ada, Ct);

        Assert.Equal(LeveeErrors.StoreUnavailable, reported.Error?.Code);
        Assert.Empty(Reports());
    }

    /// <summary>
    /// A report its store didn't record is the caller's to read, and safe to discard: Levee logs it, counts it and, where the
    /// store failed, says so in readiness until a report is recorded again. A caller's own refusal is counted, never readiness.
    /// </summary>
    [Fact]
    public async Task A_report_not_recorded_is_logged_and_counted_without_whom_and_a_stores_failure_holds_until_one_is_recorded()
    {
        var services = Services();
        var dispatcher = services.GetRequiredService<Dispatcher>();
        var recording = services.GetRequiredService<UsageRecording>();
        using var root = new System.Diagnostics.Activity("usage-unrecorded").Start();
        var counted = Unrecorded(root.TraceId, out var listener);
        using (listener)
        {
            _ledger.Answer = Error.Unavailable(LeveeErrors.StoreUnavailable, "Lost acme's agent:7 for ada.");
            var lost = await dispatcher.SendAsync(new ReportUsage("acme", "probe.cost", 0.0417m), Ada, Ct);
            var failing = recording.Failing;
            _ledger.Answer = Error.Forbidden("scope.forbidden", "ada isn't let into acme.");
            var refused = await dispatcher.SendAsync(new ReportUsage("acme", "probe.cost", 1m), Ada, Ct);
            var stillFailing = recording.Failing;
            _ledger.Answer = null;
            await dispatcher.SendAsync(new ReportUsage("acme", "probe.cost", 2m), Ada, Ct);

            Assert.Equal((LeveeErrors.StoreUnavailable, "scope.forbidden"), (lost.Error?.Code, refused.Error?.Code));
            Assert.Equal("probe.cost", failing?.Meter);
            Assert.Equal(failing, stillFailing);
            Assert.Null(recording.Failing);
            var warnings = _logs.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).ToList();
            Assert.Equal(2, warnings.Count);
            Assert.All(warnings, w => Assert.Contains("The meter probe.cost's report under probe.usage (app) wasn't recorded", w, StringComparison.Ordinal));
            Assert.All(warnings, w => Assert.DoesNotContain("acme", w, StringComparison.Ordinal));
            Assert.All(warnings, w => Assert.DoesNotContain("ada", w, StringComparison.Ordinal));
            Assert.All(warnings, w => Assert.DoesNotContain("0.0417", w, StringComparison.Ordinal));
            Assert.Equal([LeveeErrors.StoreUnavailable, "scope.forbidden"], counted.Select(t => (string?)t["error.type"]));
            Assert.All(counted, t => Assert.Equal(["error.type", "levee.entry", "levee.meter", "levee.meter.unit", "levee.operation"], t.Keys.Order(StringComparer.Ordinal)));
        }
    }

    /// <summary>Readiness goes by when reports began, whatever order they end in.</summary>
    [Fact]
    public void A_stores_failure_is_cleared_only_by_a_report_begun_after_it_and_never_rearmed_by_an_older_one()
    {
        var t = DateTimeOffset.UnixEpoch;
        var newer = new UsageRecording();
        newer.Failed(t.AddSeconds(3), "probe.cost", LeveeErrors.StoreUnavailable);
        newer.Failed(t.AddSeconds(1), "probe.older", LeveeErrors.StoreUnavailable);
        newer.Recorded(t.AddSeconds(2));
        var late = new UsageRecording();
        late.Recorded(t.AddSeconds(2));
        late.Failed(t.AddSeconds(1), "probe.cost", LeveeErrors.StoreUnavailable);
        var cleared = new UsageRecording();
        cleared.Failed(t.AddSeconds(1), "probe.cost", LeveeErrors.StoreUnavailable);
        cleared.Recorded(t.AddSeconds(2));
        cleared.Failed(t.AddSeconds(3), "probe.cost", "scope.forbidden");

        Assert.Equal((t.AddSeconds(3), "probe.cost"), newer.Failing);
        Assert.Null(late.Failing);
        Assert.Null(cleared.Failing);
    }

    [Fact]
    public async Task A_recorded_report_is_neither_logged_nor_counted_as_unrecorded()
    {
        var services = Services();
        using var root = new System.Diagnostics.Activity("usage-unrecorded").Start();
        var counted = Unrecorded(root.TraceId, out var listener);
        using (listener)
        {
            var reported = await services.GetRequiredService<Dispatcher>().SendAsync(new ReportUsage("acme", "probe.cost", 1m), Ada, Ct);

            Assert.True(reported.IsSuccess);
            Assert.Empty(counted);
            Assert.DoesNotContain(_logs.Entries, e => e.Level >= LogLevel.Warning);
            Assert.Null(services.GetRequiredService<UsageRecording>().Failing);
        }
    }

    /// <summary>What <c>levee.usage.unrecorded</c> counts in this test's own trace, each by its tags.</summary>
    private static List<Dictionary<string, object?>> Unrecorded(System.Diagnostics.ActivityTraceId trace, out MeterListener listener)
    {
        var counted = new List<Dictionary<string, object?>>();
        listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == LeveeTelemetry.MeterName && instrument.Name == "levee.usage.unrecorded")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            if (System.Diagnostics.Activity.Current?.TraceId == trace)
            {
                lock (counted)
                {
                    counted.Add(tags.ToArray().ToDictionary(t => t.Key, t => t.Value));
                }
            }
        });
        listener.Start();
        return counted;
    }

    [Fact]
    public async Task A_report_outside_any_call_is_refused_naming_where_it_was_made()
    {
        var usage = Services().GetRequiredService<IUsage>();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Report(usage, "probe.tokens", 1));

        Assert.StartsWith("The meter 'probe.tokens' was reported where no operation's handler, process step or long step runs", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: report it from the adapter an operation's handler", refused.Message, StringComparison.Ordinal);
        Assert.Empty(Reports());
    }

    [Fact]
    public async Task A_report_from_a_task_its_handler_left_running_is_refused_once_the_handler_ended()
    {
        await Services().GetRequiredService<Dispatcher>().SendAsync(new ReportUsageLater("acme"), Ada, Ct);
        ReportUsageLaterHandler.Ended.SetResult();

        var refused = await ReportUsageLaterHandler.Later!;

        Assert.Contains("from a task a handler or a check left running after it ended", refused?.Message, StringComparison.Ordinal);
        Assert.Empty(Reports());
    }

    [Theory]
    [InlineData("probe.unknown", 1, "The meter 'probe.unknown' was reported, and no class declares it (those declared are probe.cost, probe.tokens)")]
    [InlineData("probe.tokens", -1, "The meter 'probe.tokens' was reported -1: a report counts what was used, never a credit")]
    public async Task A_meter_no_class_declares_and_a_negative_quantity_are_refused(string meter, int quantity, string saying)
    {
        var services = Services();
        var context = new OperationContext(Ada, LeveeComposition.Catalog.Find("probe.usage")!, new WorkScope("acme", ReadOnly: true), DateTimeOffset.UtcNow);

        using (AmbientOperation.Enter(context))
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Report(services, meter, quantity));
            Assert.StartsWith(saying, refused.Message, StringComparison.Ordinal);
        }
        Assert.Empty(Reports());
    }

    [Fact]
    public async Task A_recorded_meter_with_no_store_is_refused_as_its_reported_and_stops_the_start()
    {
        var services = Services(ledger: false);
        var context = new OperationContext(Ada, LeveeComposition.Catalog.Find("probe.usage")!, new WorkScope("acme", ReadOnly: true), DateTimeOffset.UtcNow);

        using (AmbientOperation.Enter(context))
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Report(services, "probe.cost", 1));
            Assert.StartsWith("The recorded meter 'probe.cost' (Levee.Tests.ReportUsageHandler) was reported, and nothing records it", refused.Message, StringComparison.Ordinal);
        }
        var problems = await new MetersAtStart().ProblemsAsync(services, Ct);
        Assert.StartsWith("probe.cost (Levee.Tests.ReportUsageHandler) recorded, and the app registers no store of Levee's", Assert.Single(problems), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_recorded_meter_at_a_parents_level_is_refused_before_its_recorded()
    {
        var services = Services();
        var context = new OperationContext(Ada, LeveeComposition.Catalog.Find("probe.usage")!, new WorkScope(null, ReadOnly: true) { Parent = "org" }, DateTimeOffset.UtcNow);

        using (AmbientOperation.Enter(context))
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Report(services, "probe.cost", 1));
            Assert.Contains("runs at a parent's level", refused.Message, StringComparison.Ordinal);
        }
        Assert.Empty(_ledger.Recorded);
    }

    [Fact]
    public void One_meter_declared_unalike_by_two_classes_is_a_problem_naming_both()
    {
        var meters = new Meters([new MeterDeclaration("probe.tokens", "{token}", false, "A"), new MeterDeclaration("probe.tokens", "{token}", false, "B"),
            new MeterDeclaration("probe.tokens", "s", true, "C")]);

        Assert.Equal("The meter 'probe.tokens' is declared by A as \"{token}\" and by C as \"s\", Recorded: one name is one meter downstream, so the Host doesn't start. "
            + "Fix: declare it alike everywhere, or name the second its own meter.", Assert.Single(meters.Problems));
    }

    [Fact]
    public async Task A_report_is_measured_by_its_meter_unit_operation_and_entry_and_nothing_of_whom()
    {
        using var root = new System.Diagnostics.Activity("usage-test").Start();
        var trace = root.TraceId;
        var measured = new List<(double Value, Dictionary<string, object?> Tags)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == LeveeTelemetry.MeterName && instrument.Name == "levee.usage")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<double>((_, value, tags, _) =>
        {
            if (System.Diagnostics.Activity.Current?.TraceId == trace)
            {
                var named = tags.ToArray().ToDictionary(t => t.Key, t => t.Value);
                lock (measured)
                {
                    measured.Add((value, named));
                }
            }
        });
        listener.Start();

        await Services().GetRequiredService<Dispatcher>().SendFromClientAsync(Entry.Mcp, "probe.usage", Json(new ReportUsage("acme", "probe.tokens", 250m)), Ada, Ct);

        var (value, tags) = Assert.Single(measured);
        Assert.Equal(("probe.tokens", "probe.usage", "mcp"), ((string?)tags["levee.meter"], (string?)tags["levee.operation"], (string?)tags["levee.entry"]));
        Assert.Equal(250d, value);
        Assert.Equal(["levee.entry", "levee.meter", "levee.meter.unit", "levee.operation"], tags.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("{token}", tags["levee.meter.unit"]);
    }

    /// <summary>
    /// An ordinary step's callback reports as its process, its caller and its scope, entered as a process; a task it left running
    /// once it returned, and work detached from it, report for no one.
    /// </summary>
    [Fact]
    public async Task A_steps_report_is_its_processes_and_a_task_it_left_running_reports_for_no_one()
    {
        var services = Services();
        var usage = services.GetRequiredService<IUsage>();
        var process = new ProcessContext(Ada, "acme", 1, services.GetRequiredService<Dispatcher>(), (_, run, ct) => run(ct), sealedResults: false,
            new ProcessRun("jobs", 7, (_, _) => Task.CompletedTask, null),
            longSteps: new LongSteps("Probe.DraftDue", services, new WorkScope("acme", ReadOnly: false), TimeSpan.FromMinutes(1),
                Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, Ct));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<Exception?>? left = null;
        Task<Exception?>? detached = null;

        await process.StepAsync("draft", async t =>
        {
            await Report(usage, "probe.tokens", 7);
            left = Refused(async () =>
            {
                await release.Task;
                await Report(usage, "probe.tokens", 1);
            });
            detached = Refused(() => AmbientOperation.Detached(() => Report(usage, "probe.tokens", 1)));
            return Result<int>.Success(1);
        }, Ct);
        release.SetResult();

        var report = Assert.Single(Reports());
        Assert.Equal(("probe.tokens", "Probe.DraftDue", "acme", "ada", "process"), (report.Event, report.Operation, report.Scope, report.Subject, report.Entry));
        Assert.Contains("was reported where no operation's handler, process step or long step runs", (await left!)?.Message, StringComparison.Ordinal);
        Assert.Contains("was reported where no operation's handler, process step or long step runs", (await detached!)?.Message, StringComparison.Ordinal);

        static Task<Exception?> Refused(Func<Task> report) => Task.Run(async () =>
        {
            try
            {
                await report();
                return null;
            }
            catch (InvalidOperationException e)
            {
                return (Exception?)e;
            }
        });
    }

    private sealed class Ledger : IUsageLedger
    {
        public List<(UsageEntry Entry, UsageFor For)> Recorded { get; } = [];

        public Error? Answer { get; set; }

        public Task<Result<Unit>> RecordAsync(UsageEntry entry, UsageFor recordedFor, CancellationToken ct)
        {
            if (Answer is { } refused)
            {
                return Task.FromResult<Result<Unit>>(refused);
            }
            Recorded.Add((entry, recordedFor));
            return Task.FromResult(Result<Unit>.Success(Unit.Value));
        }
    }
}
