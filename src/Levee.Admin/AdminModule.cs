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
/// declares the app's context; each is answered where the Host runs Levee's jobs and its store, and refused with the fix where it doesn't.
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
    }
}

/// <summary>An admin operation sent to a Host that doesn't register what answers it: Levee's jobs, or its store.</summary>
internal static class AdminChecks
{
    public static readonly RunTimeCheck Unanswered = new("Admin",
        "{0} reads {1}, and this Host doesn't register {2}. Fix: {3} where the Host composes, so staff's operation is answered here.");

    public static T Answering<T>(IEnumerable<T> registered, OperationContext context, string what, string missing, string fix) =>
        registered.FirstOrDefault() ?? throw new InvalidOperationException(AdminChecks.Unanswered.Format(context.Descriptor.Name, what, missing, fix));

    public static T Jobs<T>(IEnumerable<T> registered, OperationContext context) =>
        Answering(registered, context, "every tenant's jobs", "Levee's jobs", "builder.Services.AddLeveeOxbow(<jobs data source>).AddLeveeJobs()");
}
