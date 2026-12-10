namespace Levee.IntegrationTests;

/// <summary>A grant of staff, as the platform's operations answer it.</summary>
public sealed record StaffSeen(Guid Id, [property: Personal] string? Address, string? Domain, IReadOnlyList<string> Subjects)
{
    public static StaffSeen Of(StaffGrant grant) => new(grant.Id, grant.Address, grant.Domain, grant.Subjects);
}

/// <summary>The platform's grant of staff, by address or by email domain.</summary>
[Operation("staff.grant", "staff-admin", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GrantStaff([property: Personal] string? Address, string? Domain) : IOperation<StaffSeen>;

internal sealed class GrantStaffHandler(IStaff staff) : IOperationHandler<GrantStaff, StaffSeen>
{
    public async Task<Result<StaffSeen>> HandleAsync(GrantStaff operation, OperationContext context, CancellationToken ct)
    {
        var granted = operation.Address is { } address ? await staff.GrantAsync(address, ct) : await staff.GrantDomainAsync(operation.Domain ?? "", ct);
        return granted.IsSuccess ? StaffSeen.Of(granted.Value) : granted.Error;
    }
}

[Operation("staff.revoke", "staff-admin", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeStaff(Guid Id) : IOperation<bool>;

internal sealed class RevokeStaffHandler(IStaff staff) : IOperationHandler<RevokeStaff, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeStaff operation, OperationContext context, CancellationToken ct) =>
        await staff.RevokeAsync(operation.Id, ct);
}

[Operation("staff.list", "staff-admin", Platform = true)]
public sealed record ListStaff : IOperation<IReadOnlyList<StaffSeen>>;

internal sealed class ListStaffHandler(IStaff staff) : IOperationHandler<ListStaff, IReadOnlyList<StaffSeen>>
{
    public async Task<Result<IReadOnlyList<StaffSeen>>> HandleAsync(ListStaff operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<StaffSeen>>.Success([.. (await staff.ListAsync(ct)).Select(StaffSeen.Of)]);
}

/// <summary>A tenant's write asking to grant staff, which is the platform's alone.</summary>
[Operation("staff.grant_in_tenant", "staff-admin", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GrantStaffInTenant(string Tenant, [property: Personal] string Address) : IOperation<StaffSeen>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class GrantStaffInTenantHandler(IStaff staff) : IOperationHandler<GrantStaffInTenant, StaffSeen>
{
    public async Task<Result<StaffSeen>> HandleAsync(GrantStaffInTenant operation, OperationContext context, CancellationToken ct)
    {
        var granted = await staff.GrantAsync(operation.Address, ct);
        return granted.IsSuccess ? StaffSeen.Of(granted.Value) : granted.Error;
    }
}
