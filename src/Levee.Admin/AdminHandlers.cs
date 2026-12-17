using Levee.Oxbow;
using Queue = Levee.Oxbow;

namespace Levee.Admin;

internal sealed class ListJobsHandler(IEnumerable<JobsAdmin> queue) : IOperationHandler<ListJobs, AdminJobsPage>
{
    public async Task<Result<AdminJobsPage>> HandleAsync(ListJobs operation, OperationContext context, CancellationToken ct)
    {
        var take = StaffAdmin.Taken(operation.Take);
        if (!take.IsSuccess)
        {
            return take.Error;
        }
        if (operation.States?.Contains(AdminJobState.Unknown) == true)
        {
            return Error.Validation(LeveeErrors.InvalidInput, "States are the states a job is in; Unknown is only what a state this release doesn't know reads as.");
        }
        var rows = await AdminChecks.Jobs(queue, context).ListAsync(operation.States?.Select(JobsShown.Asked).ToList(), operation.Queue, operation.Scope, operation.Before,
            take.Value, ct);
        return new AdminJobsPage([.. rows.Select(JobsShown.Of)], rows.Count == take.Value ? rows[^1].Id : null);
    }
}

internal sealed class InspectJobHandler(IEnumerable<JobsAdmin> queue) : IOperationHandler<InspectJob, AdminJobInspected>
{
    public async Task<Result<AdminJobInspected>> HandleAsync(InspectJob operation, OperationContext context, CancellationToken ct) =>
        new AdminJobInspected(await AdminChecks.Jobs(queue, context).InspectAsync(operation.Job, ct) is { } row ? JobsShown.Of(row) : null);
}

internal sealed class RetryJobHandler(IEnumerable<JobsAdmin> queue) : IOperationHandler<RetryJob, JobRetryOutcome>
{
    public async Task<Result<JobRetryOutcome>> HandleAsync(RetryJob operation, OperationContext context, CancellationToken ct) =>
        await AdminChecks.Jobs(queue, context).RetryAsync(operation.Job, operation.AttemptedAt, ct) switch
        {
            JobRetried.Retried => JobRetryOutcome.Retried,
            JobRetried.Moved => JobRetryOutcome.Moved,
            JobRetried.Running => JobRetryOutcome.Running,
            JobRetried.Waiting => JobRetryOutcome.Waiting,
            JobRetried.Completed => JobRetryOutcome.Completed,
            JobRetried.Ended => JobRetryOutcome.Ended,
            JobRetried.Spent => JobRetryOutcome.Spent,
            JobRetried.Duplicate => JobRetryOutcome.Duplicate,
            _ => JobRetryOutcome.NotFound,
        };
}

internal sealed class CancelJobHandler(IEnumerable<JobsAdmin> queue) : IOperationHandler<CancelJob, JobCancelOutcome>
{
    public async Task<Result<JobCancelOutcome>> HandleAsync(CancelJob operation, OperationContext context, CancellationToken ct) =>
        await AdminChecks.Jobs(queue, context).CancelAsync(operation.Job, operation.AttemptedAt, ct) switch
        {
            JobAdminCancelled.Waiting => JobCancelOutcome.Waiting,
            JobAdminCancelled.Running => JobCancelOutcome.Running,
            JobAdminCancelled.Moved => JobCancelOutcome.Moved,
            JobAdminCancelled.Finished => JobCancelOutcome.Finished,
            _ => JobCancelOutcome.NotFound,
        };
}

internal sealed class QueryAuditHandler(IEnumerable<IAuditAdmin> store) : IOperationHandler<QueryAudit, AdminAuditPage>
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
        var audit = AdminChecks.Answering(store, context, "the audit", "Levee's store", "builder.Services.AddLeveePostgres<YourDbContext>()");
        var rows = await audit.QueryAsync(bucket, key, operation.From, to, operation.Operation, operation.Subject, below.Value?.At,
            below.Value is { } at ? Guid.Parse(at.Id) : null, take.Value, ct);
        return new AdminAuditPage([.. rows.Select(r => new AdminAuditRecord(r.Id, r.At, r.Scope, r.Parent, r.Holder, r.Subject, r.SubjectKind, r.Operation,
                r.Entry, r.Client, r.CredentialKind, r.TraceId, r.AppVersion, r.Events))],
            rows.Count == take.Value ? StaffAdmin.Cursor(rows[^1].At, rows[^1].Id.ToString()) : null);
    }
}

/// <summary>A job as the queue's port reads it, as staff are shown it, each value named, never by its place in an enum.</summary>
internal static class JobsShown
{
    public static AdminJob Of(AdminJobRow row) => new(row.Id, row.Kind, row.Name, row.Queue, State(row.State), row.Attempt, row.MaxAttempts,
        row.CreatedAt, row.ScheduledAt, row.AttemptedAt, row.FinalizedAt, row.Target switch
        {
            Queue.AdminJobTarget.Platform => AdminJobTarget.Platform,
            Queue.AdminJobTarget.NoOne => AdminJobTarget.NoOne,
            Queue.AdminJobTarget.Scope => AdminJobTarget.Scope,
            _ => AdminJobTarget.Unrecorded,
        }, row.Scope, row.EnqueuedBy, row.EnqueuedBySystem, row.CancelRequested, row.Ended switch
        {
            null => null,
            Queue.AdminJobEnd.Succeeded => AdminJobEnd.Succeeded,
            Queue.AdminJobEnd.DiscardPending => AdminJobEnd.DiscardPending,
            Queue.AdminJobEnd.Discarded => AdminJobEnd.Discarded,
            Queue.AdminJobEnd.DiscardRefused => AdminJobEnd.DiscardRefused,
            _ => AdminJobEnd.Unknown,
        }, [.. row.Errors.Select(Of)], row.LastError is { } last ? Of(last) : null);

    public static Queue.AdminJobState Asked(AdminJobState state) => state switch
    {
        AdminJobState.Available => Queue.AdminJobState.Available,
        AdminJobState.Scheduled => Queue.AdminJobState.Scheduled,
        AdminJobState.Pending => Queue.AdminJobState.Pending,
        AdminJobState.Running => Queue.AdminJobState.Running,
        AdminJobState.Retryable => Queue.AdminJobState.Retryable,
        AdminJobState.Completed => Queue.AdminJobState.Completed,
        AdminJobState.Cancelled => Queue.AdminJobState.Cancelled,
        AdminJobState.Discarded => Queue.AdminJobState.Discarded,
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    private static AdminJobState State(Queue.AdminJobState state) => state switch
    {
        Queue.AdminJobState.Available => AdminJobState.Available,
        Queue.AdminJobState.Scheduled => AdminJobState.Scheduled,
        Queue.AdminJobState.Pending => AdminJobState.Pending,
        Queue.AdminJobState.Running => AdminJobState.Running,
        Queue.AdminJobState.Retryable => AdminJobState.Retryable,
        Queue.AdminJobState.Completed => AdminJobState.Completed,
        Queue.AdminJobState.Cancelled => AdminJobState.Cancelled,
        Queue.AdminJobState.Discarded => AdminJobState.Discarded,
        _ => AdminJobState.Unknown,
    };

    private static AdminJobError Of(Queue.AdminJobError error) => new(error.Attempt, error.At, error.Ended switch
    {
        Queue.AdminJobEnded.Rescued => AdminJobEnded.Rescued,
        Queue.AdminJobEnded.TimedOut => AdminJobEnded.TimedOut,
        Queue.AdminJobEnded.Cancelled => AdminJobEnded.Cancelled,
        _ => AdminJobEnded.Threw,
    }, error.Exception, error.Code, error.Trace);
}
