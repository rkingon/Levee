using System.Collections.Concurrent;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>A context mapping nothing of the app's: the probes write and read by SQL, so the policies alone hold what they reach.</summary>
internal sealed class EndingDb(DbContextOptions<EndingDb> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => configurationBuilder.AddLeveeConventions();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddLeveeAudit();
}

[Port]
public interface IEndingRows
{
    Task AddNoteAsync(Guid id, string account, string text, CancellationToken ct);

    Task DeleteNotesAsync(CancellationToken ct);

    Task<long> NotesAsync(CancellationToken ct);

    Task<int> BackendAsync(CancellationToken ct);
}

[Adapter]
internal sealed class EfEndingRows(EndingDb db) : IEndingRows
{
    public Task AddNoteAsync(Guid id, string account, string text, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"insert into ending_notes (id, account, text) values ({id}, {account}, {text})", ct);

    // No filter of its own: the policy is the filter.
    public Task DeleteNotesAsync(CancellationToken ct) => db.Database.ExecuteSqlAsync($"delete from ending_notes", ct);

    public Task<long> NotesAsync(CancellationToken ct) => db.Database.SqlQuery<long>($"select count(*) as \"Value\" from ending_notes").SingleAsync(ct);

    public Task<int> BackendAsync(CancellationToken ct) => db.Database.SqlQuery<int>($"select pg_backend_pid() as \"Value\"").SingleAsync(ct);
}

/// <summary>Where a probe's handler stops, its unit of work open, until the test lets it go: the backend it's on said.</summary>
internal sealed class EndingGate
{
    private static readonly ConcurrentDictionary<string, EndingGate> All = new(StringComparer.Ordinal);

    public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Backend { get; private set; }

    public static EndingGate For(string name) => All.GetOrAdd(name, _ => new EndingGate());

    public async Task PassAsync(IEndingRows rows, CancellationToken ct)
    {
        Backend = await rows.BackendAsync(ct);
        Reached.TrySetResult();
        await Released.Task.WaitAsync(ct);
    }
}

[Refuses("access.denied")]
internal sealed class EndingAccess : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult((request.Operation.Access, request.Principal) switch
        {
            (_, Person) => null,
            ("ending.read" or "ending.close", Integration) => null,
            _ => Error.Forbidden("access.denied", "No."),
        });
}

/// <summary>
/// An account closed by its own write: its notes deleted by the handler, then Levee's ending; at a gate after the ending where
/// asked, then a grant after it where asked, which the ended partition refuses.
/// </summary>
[Operation("ending.close", "ending.close", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, EndsPartition = true)]
public sealed record CloseAccount(string Account, bool DeleteNotes = true, string? Gate = null, string? GrantAfter = null) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}

internal sealed class CloseAccountHandler(IMemberships memberships, IEndingRows rows) : IOperationHandler<CloseAccount, Unit>
{
    public async Task<Result<Unit>> HandleAsync(CloseAccount operation, OperationContext context, CancellationToken ct)
    {
        if (operation.DeleteNotes)
        {
            await rows.DeleteNotesAsync(ct);
        }
        var ended = await memberships.EndAsync(ct);
        if (!ended.IsSuccess)
        {
            return ended.Error;
        }
        if (operation.Gate is { } gate)
        {
            await EndingGate.For(gate).PassAsync(rows, ct);
        }
        if (operation.GrantAfter is { } subject)
        {
            await memberships.GrantAsync(subject, ["reader"], ct);
        }
        return Unit.Value;
    }
}

/// <summary>An ending that acts at a vendor too (disconnecting the account there first): at a gate before the ending and one after.</summary>
[Operation("ending.close_external", "ending.close", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, EndsPartition = true)]
public sealed record CloseAccountAtVendor(string Account, string? Before = null, string? After = null) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}

internal sealed class CloseAccountAtVendorHandler(IMemberships memberships, IEndingRows rows) : IOperationHandler<CloseAccountAtVendor, Unit>
{
    public async Task<Result<Unit>> HandleAsync(CloseAccountAtVendor operation, OperationContext context, CancellationToken ct)
    {
        await rows.DeleteNotesAsync(ct);
        if (operation.Before is { } before)
        {
            await EndingGate.For(before).PassAsync(rows, ct);
        }
        var ended = await memberships.EndAsync(ct);
        if (!ended.IsSuccess)
        {
            return ended.Error;
        }
        if (operation.After is { } after)
        {
            await EndingGate.For(after).PassAsync(rows, ct);
        }
        return Unit.Value;
    }
}

/// <summary>A partition's write that doesn't declare the ending, and asks for it.</summary>
[Operation("ending.close_undeclared", "ending.close", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record CloseUndeclared(string Account) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}

internal sealed class CloseUndeclaredHandler(IMemberships memberships) : IOperationHandler<CloseUndeclared, string>
{
    public Task<Result<string>> HandleAsync(CloseUndeclared operation, OperationContext context, CancellationToken ct) => Misuse.RefusalAsync(() => memberships.EndAsync(ct));
}

/// <summary>The declared ending, at whatever key it's sent, answering Levee's refusal of where or by whom.</summary>
[Operation("ending.close_misused", "ending.close", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, EndsPartition = true)]
public sealed record CloseMisused(string Key) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Key;
}

internal sealed class CloseMisusedHandler(IMemberships memberships) : IOperationHandler<CloseMisused, string>
{
    public Task<Result<string>> HandleAsync(CloseMisused operation, OperationContext context, CancellationToken ct) => Misuse.RefusalAsync(() => memberships.EndAsync(ct));
}

/// <summary>A write that sends the ending from inside its own handler.</summary>
[Operation("ending.sends_close", "ending.write", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record SendsClose(string Account) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}

internal sealed class SendsCloseHandler(Dispatcher dispatcher) : IOperationHandler<SendsClose, string>
{
    public async Task<Result<string>> HandleAsync(SendsClose operation, OperationContext context, CancellationToken ct) =>
        (await dispatcher.SendAsync(new CloseAccount(operation.Account), context.Principal, ct)) is { IsSuccess: false } refused ? refused.Error.Code : "allowed";
}

/// <summary>The ending, sending a write from inside its own handler once it has ended, failing where that's refused.</summary>
[Operation("ending.close_sends", "ending.close", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, EndsPartition = true, Errors = ["probe.refused"])]
public sealed record CloseSends(string Account) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}

internal sealed class CloseSendsHandler(IMemberships memberships, IEndingRows rows, Dispatcher dispatcher) : IOperationHandler<CloseSends, string>
{
    public async Task<Result<string>> HandleAsync(CloseSends operation, OperationContext context, CancellationToken ct)
    {
        await rows.DeleteNotesAsync(ct);
        var ended = await memberships.EndAsync(ct);
        if (!ended.IsSuccess)
        {
            return ended.Error;
        }
        // A refusal fails the ending too, as a handler answering for what it sent does.
        return (await dispatcher.SendAsync(new AddEndingNote(operation.Account, "after"), context.Principal, ct)) is { IsSuccess: false } refused
            ? Error.Conflict("probe.refused", refused.Error.Code)
            : "allowed";
    }
}

/// <summary>A note added to an account, at a gate after it where asked, its unit of work open.</summary>
[Operation("ending.note", "ending.write", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record AddEndingNote(string Account, string Text, string? Gate = null) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}

internal sealed class AddEndingNoteHandler(IEndingRows rows) : IOperationHandler<AddEndingNote, Unit>
{
    public async Task<Result<Unit>> HandleAsync(AddEndingNote operation, OperationContext context, CancellationToken ct)
    {
        await rows.AddNoteAsync(context.NewId(), operation.Account, operation.Text, ct);
        if (operation.Gate is { } gate)
        {
            await EndingGate.For(gate).PassAsync(rows, ct);
        }
        return Unit.Value;
    }
}

/// <summary>
/// A write that, at a gate with its unit of work open, sends a second write to the same account from inside its handler, in that
/// write's own transaction (a vendor's access given once, kept at once), answering how the second ended.
/// </summary>
[Operation("ending.outer", "ending.write", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EndingOuter(string Account, string Gate) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}

internal sealed class EndingOuterHandler(IEndingRows rows, Dispatcher dispatcher) : IOperationHandler<EndingOuter, string>
{
    public async Task<Result<string>> HandleAsync(EndingOuter operation, OperationContext context, CancellationToken ct)
    {
        await rows.AddNoteAsync(context.NewId(), operation.Account, "outer", ct);
        await EndingGate.For(operation.Gate).PassAsync(rows, ct);
        var nested = await dispatcher.SendAsync(new AddEndingNote(operation.Account, "nested"), context.Principal, ct);
        return nested.IsSuccess ? "kept" : nested.Error.Code;
    }
}

[Operation("ending.notes", "ending.read")]
public sealed record EndingNotes(string Account) : IOperation<long>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}

internal sealed class EndingNotesHandler(IEndingRows rows) : IOperationHandler<EndingNotes, long>
{
    public async Task<Result<long>> HandleAsync(EndingNotes operation, OperationContext context, CancellationToken ct) => await rows.NotesAsync(ct);
}

/// <summary>An account opened by its person, as its founding write.</summary>
[Operation("ending.open", "ending.open", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Found)]
public sealed record OpenEndingAccount(string Account) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}

internal sealed class OpenEndingAccountHandler : IOperationHandler<OpenEndingAccount, Unit>
{
    public Task<Result<Unit>> HandleAsync(OpenEndingAccount operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

/// <summary>A stream of an account that reads nothing of it: held by its opening and its rechecks alone.</summary>
[Operation("ending.watch", "ending.read")]
public sealed record WatchEnding(string Account) : ISubscription<int>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}

internal sealed class WatchEndingHandler : ISubscriptionHandler<WatchEnding, int>
{
    public async IAsyncEnumerable<int> SubscribeAsync(WatchEnding subscription, SubscriptionContext context,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        yield return 1;
        await Task.Delay(Timeout.Infinite, ct);
    }
}

/// <summary>An account closed with the account's ending where no sign-in serves it, its refusal caught: the tenant's ending is refused with it.</summary>
[Operation("ending.close_with_account", "ending.close", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, EndsPartition = true)]
public sealed record CloseWithAccount(string Account) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}

internal sealed class CloseWithAccountHandler(IEndingRows rows, IMemberships memberships, ICallerAccount account) : IOperationHandler<CloseWithAccount, Unit>
{
    public async Task<Result<Unit>> HandleAsync(CloseWithAccount operation, OperationContext context, CancellationToken ct)
    {
        await rows.DeleteNotesAsync(ct);
        if (await memberships.EndAsync(ct) is { IsSuccess: false } refused)
        {
            return refused.Error;
        }
        try
        {
            await account.EndAsync(ct);
        }
        catch (InvalidOperationException)
        {
            // Swallowed, as a handler shouldn't: the write commits nothing all the same.
        }
        return Unit.Value;
    }
}
