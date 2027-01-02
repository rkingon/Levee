namespace Levee;

/// <summary>
/// The calling person's own account, ended in their own write: Levee.Identity's, answered where the Host activates its Host side,
/// refused at its call in a process that doesn't.
/// </summary>
[Brief("A person deleting their own account, and the tenant of one with it",
    Shape = "ICallerAccount in the handler of the person's own write ([Operation(..., Effects = Effects.Write | Effects.External, EndsPartition = true)] on an IScopedOperation keyed by their tenant, its access granted to the person alone, the policy comparing the key with their subject): await account.JudgeAsync(ct) first, never caught, so a call the ending refuses reaches nothing; then a vendor's act no rollback reaches, one safe to repeat (Acts.Idempotently, its already-gone answer read as done); what the app keeps of them copied while the account answers (ICallerAddresses.MineAsync onto a row of a table its migration declares KeepAfterEnding, the rest RemoveAtEnding); then if (await memberships.EndAsync(ct) is { IsSuccess: false } refused) return refused.Error; then await account.EndAsync(ct), never caught; the web returns LeveeSignIn.SignOut(returnUrl) once it succeeds. Either order; scope.last_owner where they're another partition's or organization's last owner, everything but the vendor's act rolled back; account.person_only for a delegate, staff, a guest, a key, a client, a job or a process, an assistant's or an MCP call, refused by JudgeAsync before the vendor.",
    Index = "`ICallerAccount.JudgeAsync`, then `EndAsync`, in the person's own write",
    Doc = "docs/security.md#An account ended by its person")]
public interface ICallerAccount
{
    /// <summary>
    /// Refuses, changing nothing and holding no lock, everything <see cref="EndAsync"/> would refuse of who sends the operation
    /// and how the deployment stands: outside a handler or a write, anyone but the person themselves
    /// (<see cref="LeveeErrors.AccountPersonOnly"/>), a process without the identity provider's side, a schema, grants or sign-in
    /// store from before. Awaited first in the handler, so nothing no rollback reaches (a vendor's act) is done for a call the
    /// ending refuses. A refusal fails the operation as the ending's would, caught or not. It doesn't promise the ending: what
    /// only ending judges comes after it (<see cref="LeveeErrors.LastOwner"/>, <see cref="LeveeErrors.Contention"/>, the
    /// tenant's own refusals, the provider's proof that it reaches the app's database, and the account being there at all).
    /// </summary>
    Task JudgeAsync(CancellationToken ct);

    /// <summary>
    /// Ends the account of the person sending the operation, in its own transaction, from its handler: their memberships of every
    /// partition and parent removed, their sign-in ended from the commit on, and the rest of the account erased after it. Only
    /// the person themselves, their own token validated by Levee and sending the write themselves; anyone else is refused with
    /// <see cref="LeveeErrors.AccountPersonOnly"/>. Leaving a partition or an organization with no holder of the top role (a
    /// partition this write ends aside) fails the operation with <see cref="LeveeErrors.LastOwner"/>, everything rolled back. A
    /// write it sends after is refused.
    /// </summary>
    Task EndAsync(CancellationToken ct);
}

/// <summary>An account's ending where the process signs no one in: every call refused with where it's answered.</summary>
internal sealed class UnservedCallerAccount(CurrentOperation current) : ICallerAccount
{
    public Task JudgeAsync(CancellationToken ct) => EndAsync(ct);

    public Task EndAsync(CancellationToken ct)
    {
        // Held for the write, so a handler that catches this commits nothing it did before (a tenant's ending) without the account.
        current.Context?.Refuse(Error.Internal(System.Diagnostics.Activity.Current?.TraceId.ToHexString() ?? System.Diagnostics.ActivityTraceId.CreateRandom().ToHexString()));
        throw new InvalidOperationException(AccountChecks.Unserved.Format(current.Context?.Descriptor.Name ?? "An operation"));
    }
}

internal static class AccountChecks
{
    private const string Area = "Security";

    public static readonly RunTimeCheck Unserved = new(Area,
        "{0} asked ICallerAccount to end its caller's account in a process that signs no one in: the account is the identity provider's, ended where the Host "
        + "activates Levee.Identity's Host side. Fix: serve the operation from the Host that serves sign-in, referencing Levee.Identity.Host, " + HostComposition.SignIn + ".");

    public static readonly RunTimeCheck OutsideHandler = new(Area,
        "ICallerAccount was asked to end an account outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds it to a write. "
        + "Fix: end the account in the handler of the person's own write, awaited before it returns.");

    public static readonly RunTimeCheck NotWrite = new(Area,
        "{0} asked ICallerAccount to end its caller's account without declaring a write, and the ending commits with the write it's part of. "
        + "Fix: declare it [Operation(\"{0}\", \"<your-access>\", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)].");

    public static readonly RunTimeCheck EndingSends = new(Area,
        "{0} ended its caller's account, which holds their memberships and their subject until it commits, and it sends {1}, a write, which could wait on them. "
        + "Fix: do what {1} does in {0}'s own handler, before the account is ended; anything after it is sent by someone else once {0} has committed.");
}
