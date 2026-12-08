using System.Collections.Concurrent;
using System.Globalization;

namespace Levee.IntegrationTests;

/// <summary>An event a vendor keeps for a connection, as its API lists it.</summary>
public sealed record VendorEvent(string Id, string Project, string Text);

/// <summary>A page of a connection's events and where the next starts.</summary>
public sealed record VendorEvents(IReadOnlyList<VendorEvent> Events, string? Next);

/// <summary>The vendor's list of a connection's events since a cursor: a read, sent as the connection, in its caller's scope.</summary>
[Operation("probe.vendor_events", "root.hook", CallerScoped = true)]
public sealed record ReadVendorEvents(Guid Connection, string? Cursor) : IOperation<VendorEvents>;

/// <summary>The vendor's list of a connection's events since a cursor, read in the scope it's billed in.</summary>
[Operation("probe.vendor_events_in", "root.hook")]
public sealed record ReadVendorEventsIn(Guid Connection, string? Cursor, string Scope) : IOperation<VendorEvents>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

/// <summary>A vendor's events per connection, read by cursor (an index into the list): what a test holds open, refuses or extends.</summary>
internal sealed class FakeVendor
{
    private static readonly ConcurrentDictionary<Guid, FakeVendor> Connections = new();

    public static FakeVendor Of(Guid connection) => Connections.GetOrAdd(connection, _ => new FakeVendor());

    public List<VendorEvent> Events { get; } = [];

    private int _reads;

    public int Reads => Volatile.Read(ref _reads);

    /// <summary>The scope each read ran in.</summary>
    public ConcurrentQueue<string?> Scopes { get; } = new();

    /// <summary>Set, the next read waits for it, telling <see cref="Waiting"/> once it does.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Error? Refuse { get; set; }

    /// <summary>Set, the scope a partition's poll reads in, in place of its partition's live one.</summary>
    public string? ReadIn { get; set; }

    /// <summary>Set, the poll first turns its own line off through a Composition service that sends as the platform's setup.</summary>
    public bool DisablesAsSetup { get; set; }

    public async Task<Result<VendorEvents>> ReadAsync(string? cursor, string? scope, CancellationToken ct)
    {
        Interlocked.Increment(ref _reads);
        Scopes.Enqueue(scope);
        if (Gate is { } gate)
        {
            Waiting.TrySetResult();
            await gate.Task.WaitAsync(ct);
        }
        if (Refuse is { } refused)
        {
            return refused;
        }
        var from = cursor is null ? 0 : int.Parse(cursor, CultureInfo.InvariantCulture);
        List<VendorEvent> page;
        lock (Events)
        {
            page = [.. Events.Skip(from)];
        }
        return new VendorEvents(page, (from + page.Count).ToString(CultureInfo.InvariantCulture));
    }
}

internal sealed class ReadVendorEventsHandler : IOperationHandler<ReadVendorEvents, VendorEvents>
{
    public Task<Result<VendorEvents>> HandleAsync(ReadVendorEvents operation, OperationContext context, CancellationToken ct) =>
        FakeVendor.Of(operation.Connection).ReadAsync(operation.Cursor, context.Scope.Key, ct);
}

/// <summary>The vendor's events since the cursor, read as the connection: each a project's hook, named by the id its webhook names it by.</summary>
internal sealed class HookPoll(Dispatcher dispatcher) : IInboundPoll<HookBody>
{
    private static readonly SystemPrincipal Setup = new("setup");

    public async Task<Result<InboundPage<HookBody>>> PollAsync(InboundPoll poll, CancellationToken ct)
    {
        if (FakeVendor.Of(poll.Connection).DisablesAsSetup
            && await dispatcher.SendAsync(new ChangeHookLine("project", poll.Connection, "disable"), Setup, ct) is { IsSuccess: false } refused)
        {
            return refused.Error;
        }
        var read = await poll.ReadAsync(new ReadVendorEvents(poll.Connection, poll.Cursor), ct);
        return read.IsSuccess
            ? Result<InboundPage<HookBody>>.Success(new InboundPage<HookBody>(
                [.. read.Value.Events.Select(e => new InboundPolled<HookBody>(e.Id, new HookBody(e.Project, null, e.Text)))], read.Value.Next))
            : read.Error;
    }
}

internal sealed class ReadVendorEventsInHandler : IOperationHandler<ReadVendorEventsIn, VendorEvents>
{
    public Task<Result<VendorEvents>> HandleAsync(ReadVendorEventsIn operation, OperationContext context, CancellationToken ct) =>
        FakeVendor.Of(operation.Connection).ReadAsync(operation.Cursor, context.Scope.Key, ct);
}

/// <summary>A partition's vendor, read as the connection in the scope it bills: the partition's live one, unless a test names another.</summary>
internal sealed class ModePoll : IInboundPoll<HookBody>
{
    public async Task<Result<InboundPage<HookBody>>> PollAsync(InboundPoll poll, CancellationToken ct)
    {
        var scope = FakeVendor.Of(poll.Connection).ReadIn ?? WorkScope.Partitioned(poll.Partition!, "live");
        var read = await poll.ReadAsync(new ReadVendorEventsIn(poll.Connection, poll.Cursor, scope), ct);
        return read.IsSuccess
            ? Result<InboundPage<HookBody>>.Success(new InboundPage<HookBody>(
                [.. read.Value.Events.Select(e => new InboundPolled<HookBody>(e.Id, new HookBody(e.Project, null, e.Text)))], read.Value.Next))
            : read.Error;
    }
}

/// <summary>A vendor with no webhook: its hook alone, its connections polled.</summary>
internal sealed class PolledModeHooks : IInboundHook<HookBody>
{
    public async Task<Result<Unit>> DeliverAsync(HookBody record, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var written = await send.WriteAsync("record", new RecordHook(record.Project!, "modes", delivery.EventId, record.Text), ct);
        return written.IsSuccess ? Unit.Value : written.Error;
    }
}

/// <summary>The projects' deliveries as the platform sees them: each its event and how many times a later copy took its place.</summary>
[Operation("probe.project_deliveries", "root.setup", Platform = true)]
public sealed record ListProjectDeliveries(DateTimeOffset Since) : IOperation<IReadOnlyList<ProjectDelivery>>;

public sealed record ProjectDelivery(string EventId, int Reopened);

internal sealed class ListProjectDeliveriesHandler(IInboundDeliveries deliveries) : IOperationHandler<ListProjectDeliveries, IReadOnlyList<ProjectDelivery>>
{
    public async Task<Result<IReadOnlyList<ProjectDelivery>>> HandleAsync(ListProjectDeliveries operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<ProjectDelivery>>.Success([.. (await deliveries.ListAsync("projects", operation.Since, 100, ct)).Select(d => new ProjectDelivery(d.EventId, d.Reopened))]);
}
