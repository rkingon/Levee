using System.Collections.Concurrent;

namespace Levee.IntegrationTests;

/// <summary>The tenants' policy, and the module's grant to the platform's staff kept: what an app with staff's admin writes.</summary>
internal sealed class StaffAdminAccess : IAccessPolicy
{
    private readonly TenantAccess _tenants = new();

    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        request.ModuleGranted ? ValueTask.FromResult<Error?>(null) : _tenants.AuthorizeAsync(request, ct);
}

/// <summary>A person who approved every call staff make: what each was asked, kept.</summary>
internal sealed class ApproveAll : IApprovals
{
    public static readonly ConcurrentQueue<ApprovalAsked> Asked = new();

    public Task<ApprovalSpend> ConsumeAsync(ApprovalAsked asked, CancellationToken ct)
    {
        Asked.Enqueue(asked);
        return Task.FromResult(ApprovalSpend.Spent);
    }

    public bool Stands(ApprovalAsked asked) => true;

    public Task<ApprovalPending> PendingAsync(ApprovalAsked asked, CancellationToken ct) => Task.FromResult<ApprovalPending>(new ApprovalPending.Kept(asked.Hash));
}
