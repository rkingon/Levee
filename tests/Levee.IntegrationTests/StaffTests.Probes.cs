namespace Levee.IntegrationTests;

/// <summary>A grant of staff, as the platform's operations answer it.</summary>
public sealed record StaffSeen(Guid Id, StaffTarget Target, [property: Personal] string To, IReadOnlyList<string> Subjects)
{
    public static StaffSeen Of(StaffGrant grant) => new(grant.Id, grant.Target, grant.To, grant.Subjects);
}

/// <summary>The platform's grant of staff to an address.</summary>
[Operation("staff.grant", "staff-admin", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GrantStaff([property: Personal] string Address) : IOperation<StaffSeen>;

internal sealed class GrantStaffHandler(IStaff staff) : IOperationHandler<GrantStaff, StaffSeen>
{
    public async Task<Result<StaffSeen>> HandleAsync(GrantStaff operation, OperationContext context, CancellationToken ct)
    {
        var granted = await staff.GrantAsync(operation.Address, ct);
        return granted.IsSuccess ? StaffSeen.Of(granted.Value) : granted.Error;
    }
}

/// <summary>The platform's grant of staff to every verified email at a domain.</summary>
[Operation("staff.grant_domain", "staff-admin", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GrantStaffDomain(string Domain) : IOperation<StaffSeen>;

internal sealed class GrantStaffDomainHandler(IStaff staff) : IOperationHandler<GrantStaffDomain, StaffSeen>
{
    public async Task<Result<StaffSeen>> HandleAsync(GrantStaffDomain operation, OperationContext context, CancellationToken ct)
    {
        var granted = await staff.GrantDomainAsync(operation.Domain, ct);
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

/// <summary>The platform's operation declaring only a vendor's effect asking to grant staff: writable, and declaring no write.</summary>
[Operation("staff.grant_outside", "staff-admin", Platform = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record GrantStaffOutside([property: Personal] string Address) : IOperation<string>;

internal sealed class GrantStaffOutsideHandler(IStaff staff) : IOperationHandler<GrantStaffOutside, string>
{
    public Task<Result<string>> HandleAsync(GrantStaffOutside operation, OperationContext context, CancellationToken ct) =>
        Misuse.RefusalAsync(() => staff.GrantAsync(operation.Address, ct));
}

/// <summary>A tenant's kept read that reaches the platform's staff list through a read in between.</summary>
[Operation("staff.kept_list", "staff-admin")]
[Cached(Seconds = 600)]
public sealed record KeptStaff(string Tenant) : IOperation<IReadOnlyList<string>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class KeptStaffHandler(Dispatcher dispatcher) : IOperationHandler<KeptStaff, IReadOnlyList<string>>
{
    public Task<Result<IReadOnlyList<string>>> HandleAsync(KeptStaff operation, OperationContext context, CancellationToken ct) =>
        dispatcher.SendAsync(new StaffBetween(operation.Tenant), context.Principal, ct);
}

[Operation("staff.between", "staff-admin")]
public sealed record StaffBetween(string Tenant) : IOperation<IReadOnlyList<string>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class StaffBetweenHandler(Dispatcher dispatcher) : IOperationHandler<StaffBetween, IReadOnlyList<string>>
{
    public async Task<Result<IReadOnlyList<string>>> HandleAsync(StaffBetween operation, OperationContext context, CancellationToken ct)
    {
        var listed = await dispatcher.SendAsync(new ListStaff(), new SystemPrincipal("platform-admin"), ct);
        return listed.IsSuccess ? Result<IReadOnlyList<string>>.Success([.. listed.Value.SelectMany(g => g.Subjects)]) : listed.Error;
    }
}
