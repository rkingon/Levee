using System.Collections.Concurrent;
using Sample.Contracts;

namespace Levee.IntegrationTests;

/// <summary>A vendor's note whose <c>Filter</c> says what the source's filter does with it.</summary>
public sealed record ScreenedNote(string Id, string Tenant, string Text, string Filter = "keep");

/// <summary>A Standard Webhooks source that filters what it keeps, each note's <c>Filter</c> its filter's way.</summary>
internal sealed class ScreenedNoteSource(IJobs jobs) : IInboundSource<ScreenedNote>, IInboundFilter<ScreenedNote>
{
    /// <summary>Each note's filter's runs, by its id.</summary>
    public static readonly ConcurrentDictionary<string, int> Asked = new();

    /// <summary>What a filter that blocks, or a lookup that waits, waits for: released by the test that started it.</summary>
    public static readonly ConcurrentDictionary<string, TaskCompletionSource> Gates = new();

    public string? EventId(InboundEnvelope envelope) => InboundSignatures.StandardWebhooksId(envelope);

    public bool Verify(InboundEnvelope envelope, InboundMaterial material, DateTimeOffset now) => InboundSignatures.StandardWebhooks(envelope, material, now);

    public async Task<Result<Unit>> DeliverAsync(ScreenedNote note, InboundDelivery delivery, InboundSender send, CancellationToken ct)
    {
        var created = await send.WriteAsync("note", new CreateNote(Guid.Parse(note.Id), note.Tenant, note.Text), ct);
        return created.IsSuccess ? Unit.Value : created.Error;
    }

    public async Task<bool> KeepsAsync(ScreenedNote note, InboundArrival arrival, CancellationToken ct)
    {
        Asked.AddOrUpdate(note.Id, 1, (_, n) => n + 1);
        var id = Guid.Parse(note.Id);
        switch (note.Filter)
        {
            case "keep":
                return true;
            case "decline":
                return false;
            case "throw":
                throw new InvalidOperationException($"The filter broke on {note.Text}.");
            case "block":
                // Ignores its token: only the gate ends it.
                await Gates[note.Id].Task;
                return false;
            case "late-false":
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                }
                return false;
            case "tenant-has-notes":
                return (await arrival.ReadAsync(new CountNotes(note.Tenant), ct)) is { IsSuccess: true, Value: > 0 };
            case "failed-read":
                await arrival.ReadAsync(new ScreenFails(note.Tenant), ct);
                return false;
            case "failed-read-true":
                await arrival.ReadAsync(new ScreenFails(note.Tenant), ct);
                return true;
            case "enqueue-caught":
                try
                {
                    await jobs.EnqueueAsync(new CreateNote(id, note.Tenant, "from the filter's job"), null, ct);
                }
                catch (InvalidOperationException)
                {
                }
                return false;
            case "write":
                await arrival.ReadAsync(new CreateNote(id, note.Tenant, "from the filter"), ct);
                return false;
            case "write-caught":
                try
                {
                    await arrival.ReadAsync(new CreateNote(id, note.Tenant, "from the filter"), ct);
                }
                catch (InvalidOperationException)
                {
                }
                return false;
            case "nested-write":
                return (await arrival.ReadAsync(new ScreenWrites(note.Tenant, id), ct)).Value;
            case "nested-enqueue":
                return (await arrival.ReadAsync(new ScreenEnqueues(note.Tenant, id), ct)).Value;
            case "nested-throw":
                await arrival.ReadAsync(new ScreenThrows(note.Tenant, note.Text), ct);
                return false;
            case "unfinished":
                _ = arrival.ReadAsync(new ScreenWaits(note.Tenant, note.Id), CancellationToken.None);
                return false;
            case "unfinished-token":
                _ = arrival.ReadAsync(new ScreenWaitsOnToken(note.Tenant), ct);
                return false;
            case "bound":
                // Declines only what's bound where the payload says, read from the arrival alone.
                return !(arrival.Binding.Scope == note.Tenant && arrival.Envelope.Header("x-account") == "elsewhere");
            default:
                throw new InvalidOperationException($"No filter {note.Filter}.");
        }
    }
}

/// <summary>A lookup that fails.</summary>
[Operation("probe.screen_fails", "member", Errors = ["probe.screen_failed"])]
public sealed record ScreenFails(string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ScreenFailsHandler : IOperationHandler<ScreenFails, bool>
{
    public Task<Result<bool>> HandleAsync(ScreenFails operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<bool>>(Error.Unavailable("probe.screen_failed", "The lookup's store is down."));
}

/// <summary>A lookup whose handler tries a write as its caller, ignores how it ended, and answers false.</summary>
[Operation("probe.screen_writes", "member")]
public sealed record ScreenWrites(string Tenant, Guid Note) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ScreenWritesHandler(Dispatcher dispatcher) : IOperationHandler<ScreenWrites, bool>
{
    public async Task<Result<bool>> HandleAsync(ScreenWrites operation, OperationContext context, CancellationToken ct)
    {
        try
        {
            await dispatcher.SendAsync(new CreateNote(operation.Note, operation.Tenant, "from a lookup"), context.Principal, ct);
        }
        catch (InvalidOperationException)
        {
        }
        return false;
    }
}

/// <summary>A lookup whose handler tries to enqueue a job, ignores how it ended, and answers false.</summary>
[Operation("probe.screen_enqueues", "member")]
public sealed record ScreenEnqueues(string Tenant, Guid Note) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ScreenEnqueuesHandler(IJobs jobs) : IOperationHandler<ScreenEnqueues, bool>
{
    public async Task<Result<bool>> HandleAsync(ScreenEnqueues operation, OperationContext context, CancellationToken ct)
    {
        try
        {
            await jobs.EnqueueAsync(new CreateNote(operation.Note, operation.Tenant, "from a lookup's job"), null, ct);
        }
        catch (InvalidOperationException)
        {
        }
        return false;
    }
}

/// <summary>A lookup whose handler throws, its message carrying what the delivery said.</summary>
[Operation("probe.screen_throws", "member")]
public sealed record ScreenThrows(string Tenant, string Said) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ScreenThrowsHandler : IOperationHandler<ScreenThrows, bool>
{
    public Task<Result<bool>> HandleAsync(ScreenThrows operation, OperationContext context, CancellationToken ct) =>
        throw new InvalidOperationException($"No line holds {operation.Said}.");
}

/// <summary>A lookup that waits on its gate (<see cref="ScreenedNoteSource.Gates"/>), then answers false.</summary>
[Operation("probe.screen_waits", "member")]
public sealed record ScreenWaits(string Tenant, string Gate) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ScreenWaitsHandler : IOperationHandler<ScreenWaits, bool>
{
    public async Task<Result<bool>> HandleAsync(ScreenWaits operation, OperationContext context, CancellationToken ct)
    {
        await ScreenedNoteSource.Gates[operation.Gate].Task;
        return false;
    }
}

/// <summary>A lookup that runs until its token is cancelled.</summary>
[Operation("probe.screen_waits_on_token", "member")]
public sealed record ScreenWaitsOnToken(string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class ScreenWaitsOnTokenHandler : IOperationHandler<ScreenWaitsOnToken, bool>
{
    public async Task<Result<bool>> HandleAsync(ScreenWaitsOnToken operation, OperationContext context, CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        return false;
    }
}
