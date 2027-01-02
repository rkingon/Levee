using System.Collections.Concurrent;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Microsoft.EntityFrameworkCore;

namespace Levee.IntegrationTests;

/// <summary>Where a probe's handler stops, its unit of work open, until the test lets it go.</summary>
internal sealed class ClosingGate
{
    private static readonly ConcurrentDictionary<string, ClosingGate> All = new(StringComparer.Ordinal);

    public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static ClosingGate For(string name) => All.GetOrAdd(name, _ => new ClosingGate());

    public static async Task PassAsync(string? name, CancellationToken ct)
    {
        if (name is null)
        {
            return;
        }
        var gate = For(name);
        gate.Reached.TrySetResult();
        await gate.Released.Task.WaitAsync(ct);
    }
}

/// <summary>The vendors a closing handler disconnected the account from, by account: its external effect, before anything ends.</summary>
internal static class ClosedVendors
{
    public static ConcurrentBag<string> Disconnected { get; } = [];
}

/// <summary>
/// A person's own account and the tenant of one with it, closed in one write: a vendor disconnected, the phone they proved copied
/// onto a row kept after the ending, the account's own rows removed, then the partition's ending and the account's, in the order
/// asked; a failure of either returned; a refusal of the account's caught where asked.
/// </summary>
[Operation("accounts.close_all", "integration", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, EndsPartition = true)]
public sealed record CloseAll(string Account, bool AccountFirst = false, bool Catch = false, string? Gate = null, string? GateBefore = null) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}

internal sealed class CloseAllHandler(IMemberships memberships, ICallerAccount account, ICallerAddresses addresses, Sample.Adapters.SampleDbContext db)
    : IOperationHandler<CloseAll, Unit>
{
    public async Task<Result<Unit>> HandleAsync(CloseAll operation, OperationContext context, CancellationToken ct)
    {
        await ClosingGate.PassAsync(operation.GateBefore, ct);
        var phone = (await addresses.MineAsync(ct)).FirstOrDefault(a => a.Kind == AddressKind.Phone)?.Address ?? "none";
        ClosedVendors.Disconnected.Add(operation.Account);
        await db.Database.ExecuteSqlAsync($"insert into close_kept (id, account, phone) values ({Guid.NewGuid()}, {operation.Account}, {phone})", ct);
        await db.Database.ExecuteSqlAsync($"delete from close_rows", ct);
        if (operation.AccountFirst)
        {
            await EndAccountAsync(operation, ct);
        }
        if (await memberships.EndAsync(ct) is { IsSuccess: false } refused)
        {
            return refused.Error;
        }
        if (!operation.AccountFirst)
        {
            await EndAccountAsync(operation, ct);
        }
        await ClosingGate.PassAsync(operation.Gate, ct);
        return Unit.Value;
    }

    private async Task EndAccountAsync(CloseAll operation, CancellationToken ct)
    {
        try
        {
            await account.EndAsync(ct);
        }
        catch (Exception) when (operation.Catch)
        {
            // What a handler that swallows the refusal answers: it commits nothing of the write all the same.
        }
    }
}

/// <summary>A person's own account ended alone, from a write in no partition: one with no tenant of their own.</summary>
[Operation("accounts.end_mine", "signed-in", Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EndMine(bool Catch = false, bool SendAfter = false, string? Gate = null) : IOperation<Unit>;

internal sealed class EndMineHandler(ICallerAccount account, Dispatcher dispatcher) : IOperationHandler<EndMine, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EndMine operation, OperationContext context, CancellationToken ct)
    {
        try
        {
            await account.EndAsync(ct);
        }
        catch (Exception) when (operation.Catch)
        {
            return Unit.Value;
        }
        await ClosingGate.PassAsync(operation.Gate, ct);
        if (operation.SendAfter)
        {
            var sent = await dispatcher.SendAsync(new EndMine(), context.Principal, ct);
            return sent.IsSuccess ? Unit.Value : sent.Error;
        }
        return Unit.Value;
    }
}

/// <summary>A caller's account ended from a write in a partition, by whoever the partition's key lets in (a client, a guest, a delegate).</summary>
[Operation("accounts.end_mine_in", "integration", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EndMineIn(string Scope) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class EndMineInHandler(ICallerAccount account) : IOperationHandler<EndMineIn, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EndMineIn operation, OperationContext context, CancellationToken ct)
    {
        await account.EndAsync(ct);
        return Unit.Value;
    }
}

/// <summary>A person's write that sends the account's ending from inside it.</summary>
[Operation("accounts.end_mine_sent", "signed-in", Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EndMineSent : IOperation<Unit>;

internal sealed class EndMineSentHandler(Dispatcher dispatcher) : IOperationHandler<EndMineSent, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EndMineSent operation, OperationContext context, CancellationToken ct)
    {
        var sent = await dispatcher.SendAsync(new EndMine(), context.Principal, ct);
        return sent.IsSuccess ? Unit.Value : sent.Error;
    }
}

/// <summary>A subject's memberships ended by core's part alone, no identity provider's ending beside it: refused as it commits.</summary>
[Operation("accounts.end_memberships_alone", "signed-in", Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EndMembershipsAlone : IOperation<Unit>;

internal sealed class EndMembershipsAloneHandler(Sample.Adapters.SampleDbContext db) : IOperationHandler<EndMembershipsAlone, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EndMembershipsAlone operation, OperationContext context, CancellationToken ct)
    {
        await SubjectEndings.EndAsync(db, "owner", ct);
        return Unit.Value;
    }
}

/// <summary>A member granting <see cref="Subject"/> in a partition, its unit held open at a gate after the grant.</summary>
[Operation("accounts.grant_in", "integration", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GrantIn(string Scope, string Subject, string Role, string? Gate = null) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class GrantInHandler(IMemberships memberships) : IOperationHandler<GrantIn, Unit>
{
    public async Task<Result<Unit>> HandleAsync(GrantIn operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Subject, [operation.Role], ct);
        await ClosingGate.PassAsync(operation.Gate, ct);
        return Unit.Value;
    }
}

/// <summary>A member of an organization granting <see cref="Subject"/> at its level, held open at a gate after.</summary>
[Operation("accounts.grant_at_org", "integration", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GrantAtOrg(string Organization, string Subject, string Role, string? Gate = null) : IOperation<Unit>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class GrantAtOrgHandler(IMemberships memberships) : IOperationHandler<GrantAtOrg, Unit>
{
    public async Task<Result<Unit>> HandleAsync(GrantAtOrg operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Subject, [operation.Role], ct);
        await ClosingGate.PassAsync(operation.Gate, ct);
        return Unit.Value;
    }
}

/// <summary>A person's own account ended from a write at an organization's level, held at a gate before it's ended.</summary>
[Operation("accounts.end_mine_at_org", "member.read", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record EndMineAtOrg(string Organization, string? Gate = null) : IOperation<Unit>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class EndMineAtOrgHandler(ICallerAccount account) : IOperationHandler<EndMineAtOrg, Unit>
{
    public async Task<Result<Unit>> HandleAsync(EndMineAtOrg operation, OperationContext context, CancellationToken ct)
    {
        await ClosingGate.PassAsync(operation.Gate, ct);
        await account.EndAsync(ct);
        return Unit.Value;
    }
}

/// <summary>
/// The platform naming an organization: its first owner founded, or a member granted, held open at a gate after; a second owner
/// granted in the same write where asked.
/// </summary>
[Operation("accounts.platform_org", "account-close-platform", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record PlatformOrg(string Organization, string Subject, string Role, bool Found, string? Gate = null, string? SecondOwner = null) : IOperation<Unit>;

internal sealed class PlatformOrgHandler(IMemberships memberships) : IOperationHandler<PlatformOrg, Unit>
{
    public async Task<Result<Unit>> HandleAsync(PlatformOrg operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Found)
        {
            await memberships.FoundParentAsync(operation.Organization, operation.Subject, ct);
        }
        else if (await memberships.GrantAsync(operation.Organization, operation.Subject, [operation.Role], ct) is { IsSuccess: false } refused)
        {
            return refused.Error;
        }
        if (operation.SecondOwner is { } second && await memberships.GrantAsync(operation.Organization, second, ["owner"], ct) is { IsSuccess: false } not)
        {
            return not.Error;
        }
        await ClosingGate.PassAsync(operation.Gate, ct);
        return Unit.Value;
    }
}

/// <summary>A person founding a partition, held open at a gate after; a second owner granted in the same write where asked.</summary>
[Operation("accounts.found", "integration", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Found)]
public sealed record FoundAccount(string Account, string? Gate = null, string? SecondOwner = null) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Account;
}

internal sealed class FoundAccountHandler(IMemberships memberships) : IOperationHandler<FoundAccount, Unit>
{
    public async Task<Result<Unit>> HandleAsync(FoundAccount operation, OperationContext context, CancellationToken ct)
    {
        if (operation.SecondOwner is { } second)
        {
            await memberships.GrantAsync(second, ["owner"], ct);
        }
        await ClosingGate.PassAsync(operation.Gate, ct);
        return Unit.Value;
    }
}

/// <summary>A person accepting their invitation to a partition, held open at a gate after.</summary>
[Operation("accounts.accept", "member.read", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
public sealed record ClosingAccept(string Partition, string? Gate = null) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}

internal sealed class ClosingAcceptHandler : IOperationHandler<ClosingAccept, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ClosingAccept operation, OperationContext context, CancellationToken ct)
    {
        await ClosingGate.PassAsync(operation.Gate, ct);
        return Unit.Value;
    }
}

/// <summary>A person accepting their invitation to an organization, held open at a gate after.</summary>
[Operation("accounts.accept_org", "member.read", Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
public sealed record ClosingAcceptOrg(string Organization, string? Gate = null) : IOperation<Unit>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

internal sealed class ClosingAcceptOrgHandler : IOperationHandler<ClosingAcceptOrg, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ClosingAcceptOrg operation, OperationContext context, CancellationToken ct)
    {
        await ClosingGate.PassAsync(operation.Gate, ct);
        return Unit.Value;
    }
}

/// <summary>The provider's side with each step recorded, and a failure of a step's where asked: what the port's ordering is seen by.</summary>
internal sealed class RecordingProviderEndings(AccountEndings inner) : IProviderEndings
{
    public static ConcurrentQueue<string> Steps { get; } = new();

    public static bool FailProof { get; set; }

    public static bool FailFinish { get; set; }

    public Task<Guid> ProveAsync(string subject, CancellationToken ct) =>
        FailProof ? throw new InvalidOperationException("The provider's connection broke as it proved.") : inner.ProveAsync(subject, ct);

    public async Task FinishAsync(string subject, CancellationToken ct)
    {
        Steps.Enqueue($"finish:{subject}:ended={await inner.EndedAsync(subject, ct)}");
        if (FailFinish)
        {
            throw new InvalidOperationException("The finisher's connection broke.");
        }
        await inner.FinishAsync(subject, ct);
    }

    public Task<string?> MissingAsync(CancellationToken ct) => inner.MissingAsync(ct);
}
