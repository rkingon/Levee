using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// A call of a destructive operation (<see cref="OperationAttribute.Destructive"/>) a person must approve: who sends it (the
/// principal itself, so an approval binds whatever its kind carries: a staff delegate's client and consent, a session), the
/// operation, the scope it runs in, and its whole input as the wire writes it, with the SHA-256 of its canonical form (as a
/// key's repeat is compared: a dictionary's entries in any order are one input): an approval is of this very call, never of
/// the operation alone.
/// </summary>
internal sealed record ApprovalAsked(Principal Principal, OperationDescriptor Operation, WorkScope Scope, string Input, string Hash);

/// <summary>
/// The approval a person gives a destructive call, which the app composes (Levee.Identity's for staff). Asked by the dispatcher
/// for every call of a destructive operation, whoever sends it and from wherever: one sent from inside another call, or by the
/// platform, is approved as its own, since what approved its sender approved another input.
/// </summary>
internal interface IApprovals
{
    /// <summary>
    /// Spends an approval of exactly <paramref name="asked"/> through the call's own open transaction, in the app's database,
    /// before its handler runs: true where one was spent. It commits with the call's write and rolls back with it, so a call
    /// that fails leaves its approval for its retry. A destructive call keeps no answer under an idempotency key: a retry whose
    /// answer was lost is approved again and runs again, harmlessly, as its operation declares (Idempotent or Conflicts).
    /// </summary>
    Task<bool> ConsumeAsync(ApprovalAsked asked, CancellationToken ct);

    /// <summary>
    /// Records <paramref name="asked"/> for a person to approve, once the refused call's unit has rolled back, apart from it; and
    /// answers the receipt the refusal carries, by which they find it in the approval the app serves them. Null where no one
    /// approves a call of its caller, so nothing was recorded and there's no receipt to name.
    /// </summary>
    Task<string?> PendingAsync(ApprovalAsked asked, CancellationToken ct);
}

internal static class Approvals
{
    /// <summary>The call as an approval is asked for, unspent; null where an approval of it was spent.</summary>
    public static async Task<ApprovalAsked?> ConsumedAsync(IServiceProvider services, OperationDescriptor descriptor, IOperation operation, Principal principal,
        WorkScope scope, CancellationToken ct)
    {
        var input = JsonSerializer.SerializeToElement(operation, descriptor.InputType, LeveeJson.Options);
        // As a key's repeat is compared: members in one order, numbers by value, arrays as they are, where it was asked by kind.
        var asked = new ApprovalAsked(principal, descriptor, scope, input.GetRawText(), Convert.ToHexStringLower(Dispatcher.Hash(scope, input, byValue: true)));
        // None composed: no one can approve it, so nothing runs.
        return services.GetService<IApprovals>() is { } approvals && await approvals.ConsumeAsync(asked, ct) ? null : asked;
    }

    /// <summary>
    /// The refusal of an unapproved call, carrying its receipt where the app's approval kept it for a person, and the Fix where it
    /// composes none or none approves its caller.
    /// </summary>
    public static async Task<Result<object?>> PendingAsync(IServiceScopeFactory scopes, ApprovalAsked asked, CancellationToken ct)
    {
        await using var services = scopes.CreateAsyncScope();
        if (services.ServiceProvider.GetService<IApprovals>() is not { } approvals)
        {
            return Error.Forbidden(LeveeErrors.ApprovalRequired, ApprovalChecks.Uncomposed.Format(asked.Operation.Name));
        }
        return await approvals.PendingAsync(asked, ct) is { } receipt
            ? Error.Forbidden(LeveeErrors.ApprovalRequired,
                $"{asked.Operation.Name} needs a person's approval of this very call: nothing was done. Its receipt is {receipt}; once they approve it, send the same call again.")
            : Error.Forbidden(LeveeErrors.ApprovalRequired, ApprovalChecks.NoApprover.Format(asked.Operation.Name));
    }
}

internal static class ApprovalChecks
{
    private const string Area = "Security";

    public static readonly RunTimeCheck Uncomposed = new(Area,
        "{0} is destructive, so a person approves each call of it, and the app composes no approval, so none can be: nothing was done. "
        + "Fix: compose the approval of Levee.Identity's Host side where staff sign in, so a person approves each call.");

    public static readonly RunTimeCheck NoApprover = new(Area,
        "{0} is destructive, so a person approves each call of it, and no one approves a call of this caller's, so none can be: nothing was done. "
        + "Fix: send {0} as a caller the app's approval serves: with Levee.Identity's, a staff member of the platform's staff the app keeps "
        + "(services.AddLeveeOperations(configuration, o => o.Staff()), a live grant matching them), or a client one connected; opened beyond staff (o.BeyondStaff), it's still "
        + "approved for staff alone.");

    public static readonly RunTimeCheck SentOnce = new(Area,
        "{0} is destructive, so a person approves each call of it, and it was sent once by a claim, which a call a person approves keeps none of. "
        + "Fix: send {0} as a call of its own once a person approves it, Idempotent or Conflicts so a retry does it once.");

    public static readonly RunTimeCheck Enqueued = new(Area,
        "{0} is destructive, so a person approves each call of it, and it was enqueued as a job, which runs with no one to approve it. "
        + "Fix: send {0} as a call of its own once a person approves it (its receipt names it to them), never from a job.");
}
