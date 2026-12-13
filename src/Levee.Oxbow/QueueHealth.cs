using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Npgsql;
using Oxbow;

namespace Levee.Oxbow;

/// <summary>
/// Readiness of the queue in a process that works it: Unhealthy where this replica's producers can't work it (a grant of
/// Oxbow's worker gone, a producer Oxbow reports isn't fetching), whatever another replica keeps of the queue's rows; Degraded
/// where Oxbow reports the queue's leader absent (scheduled jobs, retries and periodic jobs wait), which every replica is a
/// candidate for, so taking one out of rotation elects nothing.
/// </summary>
internal sealed class QueueHealthChecks : IPostConfigureOptions<HealthCheckServiceOptions>
{
    public void PostConfigure(string? name, HealthCheckServiceOptions options) =>
        options.Registrations.Add(new HealthCheckRegistration(LeveeHealthChecks.Unique(options.Registrations.Select(r => r.Name), "Levee: Oxbow's queue"),
            services => ActivatorUtilities.CreateInstance<QueueCheck>(services), HealthStatus.Unhealthy, tags: null, LeveeHealthChecks.Timeout));
}

internal sealed class QueueCheck([FromKeyedServices(LeveeOxbow.JobsDataSource)] NpgsqlDataSource jobs, IOptions<OxbowOptions> oxbow, IOxbowProcessor processor)
    : IHealthCheck
{
    private const string GrantsFix = "Fix: as the owner, run Levee's grants with the jobs role (dotnet levee db grants <app-role> --jobs-role <jobs-role>).";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var options = oxbow.Value;
        if (options.Queues.Count == 0 && options.PeriodicJobs.Count == 0)
        {
            return HealthCheckResult.Healthy("This process works no queue.");
        }
        OxbowProcessorStatus status;
        try
        {
            // Before Oxbow's status, whose read of the leader a revoked grant would fail without naming the grant.
            if (await RefusedAsync(context, options, cancellationToken) is { } refused)
            {
                return refused;
            }
            status = await processor.GetStatusAsync(cancellationToken);
        }
        // A timeout is ASP.NET's to answer, as it answers every check's.
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, $"Oxbow's queue isn't reached as the jobs role ({e.GetType().Name}).", e);
        }
        if (Named(status, ProducerState.Faulted) is { } faulted)
        {
            var first = status.Producers.First(p => p.State == ProducerState.Faulted);
            return new HealthCheckResult(context.Registration.FailureStatus,
                $"This process's producers for {faulted} have faulted (the first, {first.Queue}, on {first.Fault?.GetType().Name}): they fetch no more until the process restarts.", first.Fault);
        }
        if (Named(status, ProducerState.Stopped) is { } stopped)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, $"Oxbow reports this process's producers for {stopped} stopped: the Host, or Oxbow, has been asked to stop.");
        }
        if (Named(status, ProducerState.Starting) is { } starting)
        {
            return new HealthCheckResult(context.Registration.FailureStatus,
                $"This process's producers for {starting} aren't fetching yet: Oxbow hasn't launched them, or is still recording their queue.");
        }
        if (status.Leader == LeaderPresence.Absent)
        {
            return HealthCheckResult.Degraded("The queue has no leader: scheduled jobs, retries and periodic jobs wait until one is elected.");
        }
        return HealthCheckResult.Healthy();
    }

    private async Task<HealthCheckResult?> RefusedAsync(HealthCheckContext context, OxbowOptions options, CancellationToken cancellationToken)
    {
        var grants = JobsRoleChecks.WorkerGrants(options.TablePrefix);
        await using var command = jobs.CreateCommand($"""
            select
              (select string_agg(format('%s on %s', g.privilege, g.object), ', ' order by g.object, g.privilege)
               from unnest(@kinds::text[], @objects::text[], @privileges::text[]) g(kind, object, privilege)
               where not case g.kind
                 when 'schema' then has_schema_privilege(g.object, g.privilege)
                 when 'sequence' then has_sequence_privilege(g.object, g.privilege)
                 when 'function' then has_function_privilege(g.object, g.privilege)
                 else has_table_privilege(g.object, g.privilege) end),
              exists (select 1 from pg_policy p where p.polrelid = 'public.{options.TablePrefix}job'::regclass and p.polname = 'levee_oxbow_worker'
                and exists (select 1 from unnest(p.polroles) r where r = (select oid from pg_roles where rolname = current_user)))
            """);
        command.Parameters.AddWithValue("kinds", grants.Select(g => g.Kind).ToArray());
        command.Parameters.AddWithValue("objects", grants.Select(g => g.Object).ToArray());
        command.Parameters.AddWithValue("privileges", grants.Select(g => g.Privilege).ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        if (!reader.IsDBNull(0))
        {
            return new HealthCheckResult(context.Registration.FailureStatus,
                $"The jobs role lacks {reader.GetString(0)}, which Oxbow's workers need, so this process's producers can't work the queue. {GrantsFix}");
        }
        return reader.GetBoolean(1) ? null
            : new HealthCheckResult(context.Registration.FailureStatus, $"No levee_oxbow_worker policy names the jobs role, so its producers see no job to claim. {GrantsFix}");
    }

    private static string? Named(OxbowProcessorStatus status, ProducerState state) =>
        status.Producers.Where(p => p.State == state).Select(p => p.Queue).ToArray() is { Length: > 0 } queues ? string.Join(", ", queues) : null;
}
