using System.ComponentModel;
using Levee.Oxbow;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

[assembly: Levee.LeveeModule(typeof(Levee.Admin.AdminModule), "admin")]
[assembly: Levee.LeveeHandles(typeof(Levee.Admin.ListJobs))]
[assembly: Levee.LeveeHandles(typeof(Levee.Admin.InspectJob))]
[assembly: Levee.LeveeHandles(typeof(Levee.Admin.RetryJob))]
[assembly: Levee.LeveeHandles(typeof(Levee.Admin.CancelJob))]
[assembly: Levee.LeveeHandles(typeof(Levee.Admin.QueryAudit))]

namespace Levee.Admin;

/// <summary>
/// Levee's module of the platform's staff's admin over what its core and its jobs run: every tenant's jobs, and the audit. Its
/// operations are staff's alone, in the catalog of every root that composes it, by referencing it from the project that
/// declares the app's context; a Host composing it runs Levee's jobs and its store, or doesn't start.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class AdminModule : LeveeModule
{
    internal override void Register(IServiceCollection services, IConfiguration? configuration, LeveeOptions options)
    {
        services.AddScoped<IOperationHandler<ListJobs, AdminJobsPage>, ListJobsHandler>();
        services.AddScoped<IOperationHandler<InspectJob, AdminJobInspected>, InspectJobHandler>();
        services.AddScoped<IOperationHandler<RetryJob, JobRetryOutcome>, RetryJobHandler>();
        services.AddScoped<IOperationHandler<CancelJob, JobCancelOutcome>, CancelJobHandler>();
        services.AddScoped<IOperationHandler<QueryAudit, AdminAuditPage>, QueryAuditHandler>();
        StartChecks.Add(services, AdminComposedAtStart.Instance);
    }
}

/// <summary>A Host composing the admin module without what answers its operations: Levee's jobs, or its store.</summary>
internal sealed class AdminComposedAtStart : ILeveeStartCheck
{
    public static readonly AdminComposedAtStart Instance = new();

    public static readonly StartupCheck Unanswered = new("Admin",
        "The app composes Levee.Admin, whose staff operations read {0}, and this Host doesn't register {1}. Fix: {2}, where the Host composes, "
        + "or don't reference Levee.Admin from the project that declares the app's context.");

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var problems = new List<string>();
        if (services.GetService<JobsAdmin>() is null)
        {
            problems.Add(AdminComposedAtStart.Unanswered.Format("every tenant's jobs", "Levee's jobs", "builder.Services.AddLeveeOxbow(<jobs data source>).AddLeveeJobs()"));
        }
        if (services.GetService<IAuditAdmin>() is null)
        {
            problems.Add(AdminComposedAtStart.Unanswered.Format("the audit", "Levee's store", "builder.Services.AddLeveePostgres<YourDbContext>()"));
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }
}
