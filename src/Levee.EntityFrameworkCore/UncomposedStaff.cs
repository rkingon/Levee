namespace Levee.EntityFrameworkCore;

/// <summary>Levee.Identity's staff where the app doesn't compose it: every call refused with the reference that composes it.</summary>
internal sealed class UncomposedStaff(CurrentOperation current) : IStaff
{
    private string Who => current.Context?.Descriptor.Name ?? "An operation";

    private InvalidOperationException Refused(string what) => new(StaffChecks.Uncomposed.Format(Who, what));

    public Task<Result<StaffGrant>> GrantAsync(string address, CancellationToken ct) => throw Refused("grant staff");

    public Task<Result<StaffGrant>> GrantDomainAsync(string domain, CancellationToken ct) => throw Refused("grant staff");

    public Task<bool> RevokeAsync(Guid id, CancellationToken ct) => throw Refused("revoke staff");

    public Task<IReadOnlyList<StaffGrant>> ListAsync(CancellationToken ct) => throw Refused("list staff");
}
