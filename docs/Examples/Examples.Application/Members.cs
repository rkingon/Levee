using Examples.Contracts;
using Levee;

namespace Examples.Application;

// begin-snippet: membership-handler
internal sealed class InviteMemberHandler(IMemberships memberships) : IOperationHandler<InviteMember, Unit>
{
    // In the invite's own transaction: the membership commits with it, or not at all.
    public async Task<Result<Unit>> HandleAsync(InviteMember operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Subject, operation.Role == MemberRole.Owner ? "owner" : "member", ct);
        return Unit.Value;
    }
}

internal sealed class MyTenantsHandler(IMemberships memberships) : IOperationHandler<MyTenants, IReadOnlyList<MyTenant>>
{
    // Only the caller's own: Levee reads their subject's memberships, never another's.
    public async Task<Result<IReadOnlyList<MyTenant>>> HandleAsync(MyTenants operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<MyTenant>>.Success([.. (await memberships.MineAsync(ct)).Select(m => new MyTenant(m.Partition, m.Role))]);
}
// end-snippet
