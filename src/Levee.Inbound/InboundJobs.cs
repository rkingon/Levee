using System.Text.Json.Serialization;
using Levee.EntityFrameworkCore;
using Levee.Oxbow;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Oxbow;

namespace Levee.Inbound;

/// <summary>A delivery's processing: the job <c>levee_inbound_accept</c> makes, naming its delivery alone.</summary>
[JobKind("levee_inbound")]
internal sealed record InboundJob([property: JsonPropertyName("receipt")] Guid Receipt) : IJobArgs;

/// <summary>Every so often, a stranded delivery given a job again and a settled one swept, as each source keeps them.</summary>
[JobKind("levee_inbound_settle")]
internal sealed record SettleInbound : IJobArgs;

/// <summary>Every source's <c>every</c>, its connections found and a poll of each that's due enqueued, as the platform.</summary>
[JobKind("levee_inbound_poll")]
internal sealed record PollInbound([property: JsonPropertyName("source")] string Source) : IJobArgs;

/// <summary>
/// One connection's poll, or one of its children's, made by <c>levee_inbound_poll_due</c> alone, never while another is still to
/// run: the root it's a row of by name, and its namespace as the fan-out listed it (none in a job 0.11.0 queued).
/// </summary>
[JobKind("levee_inbound_poll_connection")]
internal sealed record PollInboundConnection([property: JsonPropertyName("source")] string Source, [property: JsonPropertyName("connection")] Guid Connection) : IJobArgs
{
    [JsonPropertyName("root")]
    public string? Root { get; init; }

    [JsonPropertyName("namespace")]
    public string? Namespace { get; init; }

    [JsonPropertyName("child")]
    public string? Child { get; init; }
}

/// <summary>Every source's supervision, its connections given a holder where one is due and its dead claims swept, as the platform.</summary>
[JobKind("levee_inbound_socket")]
internal sealed record SuperviseInboundSockets([property: JsonPropertyName("source")] string Source) : IJobArgs;

/// <summary>One connection's holder for a term, made by <c>levee_inbound_socket_due</c> alone, over the claim it's to take over (null for none).</summary>
[JobKind("levee_inbound_socket_hold")]
internal sealed record HoldInboundSocket([property: JsonPropertyName("source")] string Source, [property: JsonPropertyName("connection")] Guid Connection,
    [property: JsonPropertyName("over")] Guid? Over) : IJobArgs;

/// <summary>Levee's jobs as a source's queue: their job table, and Oxbow's args protector, over the key ring every node shares.</summary>
internal sealed class OxbowInboundQueue(JobTable table, IServiceProvider services) : IInboundQueue
{
    // Its own purposes, apart from a process's kept results, so neither is read as the other.
    private const string Kept = "levee_inbound.kept";

    public string Table => table.Name;

    public ResultSeal? Seal => services.GetService<IJobArgsProtector>() is { } protector
        ? new ResultSeal(r => protector.ProtectStepResult(Kept, r), p => protector.UnprotectStepResult(Kept, p), k => protector.HashUniqueKey(k))
        : null;
}

/// <summary>
/// Processes a delivery as its connection, bound to where it was accepted: its connection read again and required to bind as
/// it did, each write held to this attempt and kept under the delivery, its end settled under the attempt's lock. A failure
/// that may pass is retried while the delivery has attempts left; any other ends it, kept and replayable.
/// </summary>
internal sealed partial class InboundJobWorker(IServiceScopeFactory scopes, Dispatcher dispatcher, IEnumerable<InboundSource> sources, IInboundQueue queue,
    JobTable table, ILogger<InboundJobWorker> log) : IWorker<InboundJob>
{
    private static readonly SystemPrincipal Inbox = new("levee.inbound");

    private readonly Dictionary<string, InboundSource> _sources = sources.ToDictionary(s => s.Name, StringComparer.Ordinal);

    public async Task WorkAsync(Job<InboundJob> job, CancellationToken cancellationToken)
    {
        var link = new JobLink(table.Name, job.Id);
        var attempted = job.Row.AttemptedAt!.Value;
        try
        {
            await ProcessAsync(job.Args.Receipt, link, attempted, Run.Told(job.Errors), cancellationToken);
        }
        catch (AttemptSuperseded)
        {
            // Its rescuer's run is the delivery's now: Oxbow ignores this attempt from here.
            throw new JobAttemptSupersededException(job.Id);
        }
    }

    /// <param name="before">The code the attempt before this one ended with, if it told one.</param>
    private async Task ProcessAsync(Guid named, JobLink job, DateTimeOffset attempted, string? before, CancellationToken ct)
    {
        var seal = queue.Seal ?? throw new OperationUnavailableException(InboundChecks.UnsealedAtStart.Format("here"));
        var receipt = await OwnAsync((inbox, token) => inbox.LoadAsync(job, attempted, token), ct);
        // Made only by Levee's accept, naming its delivery: one that names another, or none, isn't run.
        if (receipt is null || receipt.Id != named || receipt.State != "pending")
        {
            return;
        }
        // Under a dev capture the delivery's attempt is one call, from here to how the worker settles it or hands it back.
        var traced = DevCapture.On ? DevCapture.Run(dispatcher.Dev, DevCallKind.Inbound, receipt.Source, "inbound", principal: null, receipt.Binding.Partition,
            DateTimeOffset.UtcNow) : null;
        var settled = new System.Runtime.CompilerServices.StrongBox<DevOutcome?>();
        Exception? ending = null;
        try
        {
            using (DevCapture.Enter(traced))
            {
                await ProcessPendingAsync(receipt, job, attempted, before, seal, traced, settled, ct);
            }
        }
        catch (Exception e)
        {
            ending = e;
            throw;
        }
        finally
        {
            traced?.EndRun(settled.Value ?? new DevOutcome(ending is null ? DevStatus.Ok : DevStatus.Failed, null, null, null, null));
        }
    }

    private async Task ProcessPendingAsync(InboundReceipt receipt, JobLink job, DateTimeOffset attempted, string? before, ResultSeal seal, DevCapture? traced,
        System.Runtime.CompilerServices.StrongBox<DevOutcome?> settled, CancellationToken ct)
    {
        async Task Settle(string state, string? code, string? reason = null)
        {
            await OwnAsync((inbox, token) => inbox.SettleAsync(job, attempted, state, code, reason, token), ct);
            Telemetry.Delivery(receipt.Source, state, log);
            settled.Value = new DevOutcome(state switch
            {
                "processed" => DevStatus.Ok,
                "failed" => DevStatus.Failed,
                _ => DevStatus.Refused,
            }, LeveesOwn(code), null, null, null);
        }
        if (receipt.Attempts > receipt.MaxAttempts)
        {
            await Settle("failed", LeveeErrors.InboundAttemptsSpent);
            return;
        }
        // A worker from before its source was registered, or after it was removed: tried again, its attempts counting.
        if (!_sources.TryGetValue(receipt.Source, out var source))
        {
            throw new OperationUnavailableException($"No inbound source {receipt.Source} is registered here.");
        }
        if (receipt.KeyKind == "body_hash" && !source.Options.IdentifyByBody)
        {
            await Settle("rejected", LeveeErrors.InboundUnreadable, "The delivery named no event.");
            return;
        }
        await using var services = OwnedScope.Of(scopes, log, source.Name);
        // Read again, as it's processed: one gone, reassigned or moved since it was accepted isn't processed as whoever holds it now.
        // Its keys aren't opened: it was verified as it was accepted.
        var (connection, unrooted) = await source.ConnectKeptAsync(services.ServiceProvider, dispatcher, receipt.Connection, receipt.Namespace, keyed: receipt.Keyed, ct);
        if (unrooted)
        {
            throw new OperationUnavailableException(InboundChecks.KeptUnrooted.Format(source.Name, string.Join(", ", source.Options.Roots.Select(r => r.Name))));
        }
        if (connection is null || !receipt.Binds(connection.Caller, connection.Binding))
        {
            await Settle("refused", LeveeErrors.InboundBindingChanged);
            return;
        }
        // Held to what it was accepted under, never wider: the connection may bind more now than it did then. An earlier
        // attempt's handoff is where this one may write, once it hands the delivery there again.
        var binding = receipt.Binding with { HandedTo = receipt.HandedTo };
        InboundAcceptor.Fits(source, connection.Caller, binding);
        // This attempt's own copy: a Connect that hands every delivery the same principal would otherwise share its holds.
        var caller = connection.Caller with { };
        traced?.As(caller);
        var run = ProcessRun.OfDelivery(receipt.Id, (sent, token) => sent.GetRequiredService<IInbox>().HoldAsync(receipt.Id, job, attempted, token), seal);
        Dispatcher.HoldToAttempt(caller, run);
        Dispatcher.BindToDelivery(caller, binding);
        var send = new InboundSender(dispatcher, caller, run,
            (step, token) => OwnAsync((inbox, t) => inbox.DecisionAsync(receipt.Id, step, t), token),
            (step, result, token) => OwnAsync((inbox, t) => inbox.DecideAsync(receipt.Id, step, result, t), token),
            (partition, token) => OwnAsync((inbox, t) => inbox.HandAsync(receipt.Id, job, attempted, partition, t), token));
        var body = Convert.FromBase64String(seal.Open(receipt.Payload!));
        var delivery = new InboundDelivery(receipt.Id, receipt.Source, receipt.Connection, receipt.EventKey, receipt.Attempts, receipt.ReceivedAt)
        {
            Partition = binding.Partition,
            Root = connection.Root?.Name,
        };
        Result<Unit> delivered;
        // Held across the hook's awaits: a Composition service it calls that sends as its own is refused, as a handler's send is.
        using (AmbientOperation.Deliver(caller, $"{source.Type.Name}.DeliverAsync"))
        {
            var (delivering, unreadable) = source.Deliver(services.ServiceProvider, body, delivery, send, ct);
            if (delivering is null)
            {
                await Settle("rejected", LeveeErrors.InboundUnreadable, $"The delivery didn't read as {source.Record.Name}: {unreadable}.");
                InboundLogs.Unreadable(log, source.Name, receipt.EventKey, source.Record.Name, unreadable!);
                return;
            }
            delivered = await delivering;
        }
        // A refused handoff ends the delivery, whatever the hook made of it: its writes would otherwise split across partitions.
        if (send.HandedElsewhere is { } elsewhere)
        {
            await Settle("refused", elsewhere.Code);
            return;
        }
        if (delivered.IsSuccess)
        {
            await Settle("processed", null);
            return;
        }
        var error = delivered.Error;
        var raced = MayHaveRaced(error, before);
        if (!error.Transient && !raced)
        {
            await Settle("refused", error.Code);
            return;
        }
        if (receipt.Attempts >= receipt.MaxAttempts)
        {
            // A race still lost on the last attempt ends as the refusal it is, its code kept.
            await (raced ? Settle("refused", error.Code) : Settle("failed", LeveeErrors.InboundAttemptsSpent, error.Code));
            return;
        }
        // Handed back to be tried again: this attempt failed, with the code it's retried for.
        settled.Value = new DevOutcome(DevStatus.Failed, LeveesOwn(error.Code), null, null, null);
        throw Run.Ending(raced ? Error.Unavailable(error.Code, error.Message) with { Trace = error.Trace } : error);
    }

    // A code a delivery's trace carries: Levee's own, never one an app's hook made up.
    private static string? LeveesOwn(string? code) => code is not null && LeveeErrors.All.Contains(code) ? code : null;

    /// <summary>
    /// A refusal a fresh run may not repeat, since another delivery of the same aggregate may have committed first: deliveries
    /// run at once (a page's, a webhook's). Both codes are the store's own, never an app's. <c>store.stale</c> means a write
    /// committed between this run's read and its save; racers on one row resolve one a round, so it's retried while attempts
    /// last. <c>conflict</c> is a unique violation, which Postgres raises only once the duplicate's writer has committed, so
    /// the next run reads it and every racer on the key resolves there; refused the same on that run, the duplicate is the
    /// write's own.
    /// </summary>
    private static bool MayHaveRaced(Error error, string? before) => error.Kind == ErrorKind.Conflict && error.Code switch
    {
        LeveeErrors.Stale => true,
        LeveeErrors.Conflict => before != LeveeErrors.Conflict,
        _ => false,
    };

    /// <summary><paramref name="run"/> in a transaction of Levee's own bookkeeping of deliveries, as the platform, committed once it returns.</summary>
    private Task<T> OwnAsync<T>(Func<IInbox, CancellationToken, Task<T>> run, CancellationToken ct) =>
        dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Inbox, "a vendor's delivery", async (unit, token) =>
        {
            var inbox = unit.GetRequiredService<IInbox>();
            await inbox.OwnAsync(token);
            return await run(inbox, token);
        }, ct);

    private Task<bool> OwnAsync(Func<IInbox, CancellationToken, Task> run, CancellationToken ct) =>
        OwnAsync<bool>(async (inbox, token) =>
        {
            await run(inbox, token);
            return true;
        }, ct);

    /// <summary>A stranded delivery given a job again, and a settled one swept, for every source: Levee's own, as the platform.</summary>
    internal static async Task SettleAsync(Dispatcher dispatcher, IEnumerable<InboundSource> sources, JobTable table, ILogger log, CancellationToken ct)
    {
        foreach (var source in sources)
        {
            try
            {
                var stranded = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Inbox, "stranded deliveries", async (unit, token) =>
                {
                    var inbox = unit.GetRequiredService<IInbox>();
                    await inbox.OwnAsync(token);
                    return await inbox.StrandedAsync(table.Name, source.Name, token);
                }, ct);
                foreach (var receipt in stranded)
                {
                    var requeued = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Inbox, "a stranded delivery", async (unit, token) =>
                    {
                        var inbox = unit.GetRequiredService<IInbox>();
                        await inbox.OwnAsync(token);
                        return await inbox.RequeueAsync(receipt, table.Name, source.Options.Queue, token);
                    }, ct);
                    if (requeued == "failed")
                    {
                        Telemetry.Delivery(source.Name, "failed", log);
                    }
                }
                await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Inbox, "settled deliveries", async (unit, token) =>
                {
                    var inbox = unit.GetRequiredService<IInbox>();
                    await inbox.OwnAsync(token);
                    await inbox.SweepAsync(source.Name, source.Options.Retain, source.Options.ReplayFor, token);
                    return true;
                }, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // One source's trouble holds back no other's.
                LogSettleFailed(log, e, source.Name);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s stranded or settled deliveries couldn't be settled; tried again at the next run")]
    private static partial void LogSettleFailed(ILogger logger, Exception exception, string source);
}

internal sealed class SettleInboundWorker(Dispatcher dispatcher, IEnumerable<InboundSource> sources, JobTable table, ILogger<SettleInboundWorker> log)
    : IWorker<SettleInbound>
{
    /// <summary>How often stranded deliveries are given a job again and settled ones swept.</summary>
    internal static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    public Task WorkAsync(Job<SettleInbound> job, CancellationToken cancellationToken) => InboundJobWorker.SettleAsync(dispatcher, sources, table, log, cancellationToken);
}

/// <summary>
/// A polled source's fan-out: its connections found as the platform, and a poll of each that's due enqueued by the inbox, unless
/// one is still to run. Its cursors no root names any longer are swept as it finds them.
/// </summary>
internal sealed class PollInboundWorker(IEnumerable<InboundSource> sources, IEnumerable<InboundPollsHeld> held, IServiceProvider services) : IWorker<PollInbound>
{
    /// <summary>Still to run, a fan-out blocks an equal one; once it has, it doesn't.</summary>
    internal static readonly IReadOnlyList<JobState> LiveStates =
        [JobState.Available, JobState.Pending, JobState.Running, JobState.Scheduled, JobState.Retryable];

    public async Task WorkAsync(Job<PollInbound> job, CancellationToken cancellationToken)
    {
        // A source removed since its periodic job ran last: nothing of it is polled here. Nor where a test drives its polls.
        if (!InboundPollsHeld.Holds(held) && sources.FirstOrDefault(s => s.Name == job.Args.Source && s.Options.Poll is not null) is { } source)
        {
            await services.GetRequiredService<InboundPoller>().DueAsync(source, cancellationToken);
        }
    }
}

/// <summary>One connection's poll: a lease taken, the vendor read in no transaction, and its page kept with its cursor, or nothing.</summary>
internal sealed class PollInboundConnectionWorker(IEnumerable<InboundSource> sources, IEnumerable<InboundPollsHeld> held, IServiceProvider services)
    : IWorker<PollInboundConnection>
{
    public async Task WorkAsync(Job<PollInboundConnection> job, CancellationToken cancellationToken)
    {
        if (!InboundPollsHeld.Holds(held) && sources.FirstOrDefault(s => s.Name == job.Args.Source && s.Options.Poll is not null) is { } source)
        {
            await services.GetRequiredService<InboundPoller>().PollAsync(source, job.Args.Connection, job.Args.Root, job.Args.Namespace, job.Args.Child, cancellationToken);
        }
    }
}

/// <summary>A held source's supervision: a holder for each connection due one, and the claims no root names swept, unless a test drives its holders.</summary>
internal sealed class SuperviseInboundSocketsWorker(IEnumerable<InboundSource> sources, IEnumerable<InboundSocketsHeld> held, IServiceProvider services)
    : IWorker<SuperviseInboundSockets>
{
    public async Task WorkAsync(Job<SuperviseInboundSockets> job, CancellationToken cancellationToken)
    {
        if (!InboundSocketsHeld.Holds(held) && sources.FirstOrDefault(s => s.Name == job.Args.Source && s.Options.Socket is not null) is { } source)
        {
            await services.GetRequiredService<InboundSocketHolder>().SuperviseAsync(source, cancellationToken);
        }
    }
}

/// <summary>One holder's term on a connection's socket, its run's heartbeat keeping it alive and its timeout past the term.</summary>
internal sealed class HoldInboundSocketWorker(IEnumerable<InboundSource> sources, IEnumerable<InboundSocketsHeld> held, IServiceProvider services, JobTable table,
    Microsoft.Extensions.Options.IOptions<OxbowOptions> oxbow) : IWorker<HoldInboundSocket>
{
    public async Task WorkAsync(Job<HoldInboundSocket> job, CancellationToken cancellationToken)
    {
        if (!InboundSocketsHeld.Holds(held) && Source(job) is { } source)
        {
            await services.GetRequiredService<InboundSocketHolder>().HoldAsync(source, job.Args.Connection, job.Args.Over,
                new SocketRun(table.Name, job.Id, job.HeartbeatAsync, Attempt.HeartbeatEvery(oxbow.Value)), cancellationToken);
        }
    }

    public TimeSpan? GetTimeout(Job<HoldInboundSocket> job) => Source(job) is { } source ? InboundSocketHolder.Timeout(source) : null;

    private InboundSource? Source(Job<HoldInboundSocket> job) => sources.FirstOrDefault(s => s.Name == job.Args.Source && s.Options.Socket is not null);
}
