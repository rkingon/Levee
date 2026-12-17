using Levee.Oxbow;
using Queue = Levee.Oxbow;

namespace Levee.Admin;

internal sealed class ListJobsHandler(JobsAdmin jobs) : IOperationHandler<ListJobs, AdminJobsPage>
{
    public async Task<Result<AdminJobsPage>> HandleAsync(ListJobs operation, OperationContext context, CancellationToken ct)
    {
        var take = StaffAdmin.Taken(operation.Take);
        if (!take.IsSuccess)
        {
            return take.Error;
        }
        var rows = await jobs.ListAsync(operation.States?.Select(s => (Queue.AdminJobState)(int)s).ToList(), operation.Queue, operation.Scope, operation.Before,
            take.Value, context.Descriptor.Name, ct);
        return new AdminJobsPage([.. rows.Select(JobsShown.Of)], rows.Count == take.Value ? rows[^1].Id : null);
    }
}

internal sealed class InspectJobHandler(JobsAdmin jobs) : IOperationHandler<InspectJob, AdminJobInspected>
{
    public async Task<Result<AdminJobInspected>> HandleAsync(InspectJob operation, OperationContext context, CancellationToken ct) =>
        new AdminJobInspected(await jobs.InspectAsync(operation.Job, context.Descriptor.Name, ct) is { } row ? JobsShown.Of(row) : null);
}

internal sealed class RetryJobHandler(JobsAdmin jobs) : IOperationHandler<RetryJob, JobRetryOutcome>
{
    public async Task<Result<JobRetryOutcome>> HandleAsync(RetryJob operation, OperationContext context, CancellationToken ct) =>
        (JobRetryOutcome)(int)await jobs.RetryAsync(operation.Job, operation.AttemptedAt, context.Descriptor.Name, ct);
}

internal sealed class CancelJobHandler(JobsAdmin jobs) : IOperationHandler<CancelJob, JobCancelOutcome>
{
    public async Task<Result<JobCancelOutcome>> HandleAsync(CancelJob operation, OperationContext context, CancellationToken ct) =>
        (JobCancelOutcome)(int)await jobs.CancelAsync(operation.Job, operation.AttemptedAt, context.Descriptor.Name, ct);
}

internal sealed class QueryAuditHandler(IAuditAdmin audit) : IOperationHandler<QueryAudit, AdminAuditPage>
{
    /// <summary>The longest window one query reads: the audit keeps every write, and a read of all of it is the owner's.</summary>
    internal static readonly TimeSpan LongestWindow = TimeSpan.FromDays(31);

    public async Task<Result<AdminAuditPage>> HandleAsync(QueryAudit operation, OperationContext context, CancellationToken ct)
    {
        if (operation.Scope is not null && operation.Parent is not null)
        {
            return Error.Validation(LeveeErrors.InvalidInput, "Name a tenant's Scope or a Parent, not both: a parent's level is no tenant's scope.");
        }
        if (operation.To <= operation.From || operation.To - operation.From > LongestWindow)
        {
            return Error.Validation(LeveeErrors.InvalidInput, $"From is before To, and the window is {LongestWindow.TotalDays} days at most.");
        }
        var take = StaffAdmin.Taken(operation.Take);
        if (!take.IsSuccess)
        {
            return take.Error;
        }
        var below = StaffAdmin.Below(operation.Before);
        if (!below.IsSuccess || (below.Value is { } b && !Guid.TryParse(b.Id, out _)))
        {
            return below.IsSuccess ? StaffAdmin.NotACursor : below.Error;
        }
        var (bucket, key) = operation.Scope is { } scope ? (AuditBucket.Scope, scope)
            : operation.Parent is { } parent ? (AuditBucket.Parent, parent)
            : (AuditBucket.Platform, (string?)null);
        var to = operation.To < context.Now ? operation.To : context.Now;
        var rows = await audit.QueryAsync(bucket, key, operation.From, to, operation.Operation, operation.Subject, below.Value?.At,
            below.Value is { } at ? Guid.Parse(at.Id) : null, take.Value, context.Descriptor.Name, ct);
        return new AdminAuditPage([.. rows.Select(r => new AdminAuditRecord(r.Id, r.At, r.Scope, r.Parent, r.Holder, r.Subject, r.SubjectKind, r.Operation,
                r.Entry, r.Client, r.CredentialKind, r.TraceId, r.AppVersion, r.Events))],
            rows.Count == take.Value ? StaffAdmin.Cursor(rows[^1].At, rows[^1].Id.ToString()) : null);
    }
}

/// <summary>A job as the queue's port reads it, as staff are shown it.</summary>
internal static class JobsShown
{
    public static AdminJob Of(AdminJobRow row) => new(row.Id, row.Kind, row.Name, row.Queue, (AdminJobState)(int)row.State, row.Attempt, row.MaxAttempts,
        row.CreatedAt, row.ScheduledAt, row.AttemptedAt, row.FinalizedAt, (AdminJobTarget)(int)row.Target, row.Scope, row.EnqueuedBy, row.EnqueuedBySystem,
        row.CancelRequested, row.Ended is { } ended ? (AdminJobEnd)(int)ended : null, [.. row.Errors.Select(Of)], row.LastError is { } last ? Of(last) : null);

    private static AdminJobError Of(Queue.AdminJobError error) =>
        new(error.Attempt, error.At, (AdminJobEnded)(int)error.Ended, error.Exception, error.Code, error.Trace);
}
