using Examples.Contracts;
using Levee;

namespace Examples.Application;

internal sealed class ExportNotesHandler : IOperationHandler<ExportNotes, string>
{
    public Task<Result<string>> HandleAsync(ExportNotes operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<string>>("id,title");
}

// begin-snippet: plan-reads
// What the platform decided for the tenant, read in this operation's own transaction: its plan, a flag, its settings.
internal sealed class TenantPlanHandler(IPlans plans, IFlags flags) : IOperationHandler<TenantPlan, TenantPlanView>
{
    public async Task<Result<TenantPlanView>> HandleAsync(TenantPlan operation, OperationContext context, CancellationToken ct) =>
        new TenantPlanView(await plans.PlanAsync(ct), await flags.IsOnAsync<CsvExports>(ct), (await plans.SettingsAsync<Retention>(ct)).Days);
}
// end-snippet

// begin-snippet: set-plan-handler
// From the platform's write alone: a plan no [Plan] declares is input.invalid, and it commits with the write.
internal sealed class SetTenantPlanHandler(IPlans plans) : IOperationHandler<SetTenantPlan, Unit>
{
    public Task<Result<Unit>> HandleAsync(SetTenantPlan operation, OperationContext context, CancellationToken ct) =>
        plans.SetPlanAsync(operation.Tenant, operation.Plan, ct);
}
// end-snippet

internal sealed class SetTenantFlagHandler(IPlans plans) : IOperationHandler<SetTenantFlag, Unit>
{
    public Task<Result<Unit>> HandleAsync(SetTenantFlag operation, OperationContext context, CancellationToken ct) =>
        plans.SetFlagAsync(operation.Tenant, operation.Flag, operation.On, ct);
}

internal sealed class SetRetentionHandler(IPlans plans) : IOperationHandler<SetRetention, Unit>
{
    public async Task<Result<Unit>> HandleAsync(SetRetention operation, OperationContext context, CancellationToken ct)
    {
        await plans.SetSettingsAsync(operation.Tenant, operation.Retention, ct);
        return Unit.Value;
    }
}
