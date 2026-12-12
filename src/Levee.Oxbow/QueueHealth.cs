using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Npgsql;
using Oxbow;

namespace Levee.Oxbow;

/// <summary>
/// Readiness of the queue in a process that works it, as the jobs role finds it now: Unhealthy where this replica's producers
/// can't work it (a grant of Oxbow's worker gone, a queue it works that nothing has refreshed), Degraded where the queue's
/// leader has lapsed (scheduled jobs, retries and periodic jobs wait), which every replica is a candidate for, so taking one
/// out of rotation elects nothing.
/// </summary>
internal sealed class QueueHealthChecks : IPostConfigureOptions<HealthCheckServiceOptions>
{
    public void PostConfigure(string? name, HealthCheckServiceOptions options) =>
        options.Registrations.Add(new HealthCheckRegistration(LeveeHealthChecks.Unique(options.Registrations.Select(r => r.Name), "Levee: Oxbow's queue"),
            services => ActivatorUtilities.CreateInstance<QueueCheck>(services), HealthStatus.Unhealthy, tags: null, LeveeHealthChecks.Timeout));
}

/// <summary>
/// When this process's probes last saw a leader's lease held: a leader that resigns deletes its row, so an empty table is a
/// handoff until a lease's grace has passed since one was last seen.
/// </summary>
internal sealed class LeaseSeen
{
    private long _ticks = long.MinValue;

    public DateTimeOffset? At => Interlocked.Read(ref _ticks) is var ticks && ticks == long.MinValue ? null : new DateTimeOffset(ticks, TimeSpan.Zero);

    public void Mark(DateTimeOffset now) => Interlocked.Exchange(ref _ticks, now.UtcTicks);
}

internal sealed class QueueCheck([FromKeyedServices(LeveeOxbow.JobsDataSource)] NpgsqlDataSource jobs, IOptions<OxbowOptions> oxbow, HostStarted started,
    LeaseSeen seen, IServiceProvider services) : IHealthCheck
{
    // Oxbow's lease: its ElectInterval (internal, 5 s, which Levee never changes) and the 10 s it adds. A leader re-elects
    // within it, and a lapsed one is replaced by the next candidate's attempt, within an interval.
    internal static readonly TimeSpan Lease = TimeSpan.FromSeconds(15);

    // Each producer upserts its queue's row as it starts and every 10 minutes (Oxbow's QueueRefreshInterval, internal):
    // a row older than two of them has missed this replica's own refreshes, whoever else's it has.
    internal static readonly TimeSpan Refreshed = TimeSpan.FromMinutes(25);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var options = oxbow.Value;
        if (options.Queues.Count == 0 && options.PeriodicJobs.Count == 0)
        {
            return HealthCheckResult.Healthy("This process works no queue.");
        }
        var grants = JobsRoleChecks.WorkerGrants(options.TablePrefix);
        var queues = options.Queues.Keys.Order(StringComparer.Ordinal).ToArray();
        string? missing;
        bool policed;
        bool? led;
        string[] stale;
        try
        {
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
                    and exists (select 1 from unnest(p.polroles) r where r = (select oid from pg_roles where rolname = current_user))),
                  (select max(expires_at) > now() - make_interval(secs => @lease) from public.{options.TablePrefix}leader),
                  array(select q from unnest(@queues::text[]) q
                        where not exists (select 1 from public.{options.TablePrefix}queue r where r.name = q and r.updated_at > now() - make_interval(secs => @refreshed))
                        order by q)
                """);
            command.Parameters.AddWithValue("kinds", grants.Select(g => g.Kind).ToArray());
            command.Parameters.AddWithValue("objects", grants.Select(g => g.Object).ToArray());
            command.Parameters.AddWithValue("privileges", grants.Select(g => g.Privilege).ToArray());
            command.Parameters.AddWithValue("lease", Lease.TotalSeconds);
            command.Parameters.AddWithValue("queues", queues);
            command.Parameters.AddWithValue("refreshed", Refreshed.TotalSeconds);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            missing = reader.IsDBNull(0) ? null : reader.GetString(0);
            policed = reader.GetBoolean(1);
            led = reader.IsDBNull(2) ? null : reader.GetBoolean(2);
            stale = reader.GetFieldValue<string[]>(3);
        }
        // A timeout is ASP.NET's to answer, as it answers every check's.
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, $"Oxbow's queue isn't reached as the jobs role ({e.GetType().Name}).", e);
        }
        var now = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        if (missing is not null)
        {
            return new HealthCheckResult(context.Registration.FailureStatus,
                $"The jobs role lacks {missing}, which Oxbow's workers need, so this process's producers can't work the queue. "
                + "Fix: as the owner, run Levee's grants with the jobs role (dotnet levee db grants <app-role> --jobs-role <jobs-role>).");
        }
        if (!policed)
        {
            return new HealthCheckResult(context.Registration.FailureStatus,
                "No levee_oxbow_worker policy names the jobs role, so its producers see no job to claim. Fix: as the owner, run Levee's grants with the jobs role (dotnet levee db grants <app-role> --jobs-role <jobs-role>).");
        }
        if (stale.Length > 0 && started.Past(Refreshed, now))
        {
            return new HealthCheckResult(context.Registration.FailureStatus,
                $"No producer has refreshed {string.Join(", ", stale)} in {Refreshed.TotalMinutes:0} minutes, and this process works {(stale.Length == 1 ? "it" : "them")}: its producers have stopped.");
        }
        if (led == true)
        {
            seen.Mark(now);
        }
        if (led == false || led is null && started.Past(2 * Lease, now) && !(seen.At is { } held && now - held < 2 * Lease))
        {
            return HealthCheckResult.Degraded(
                $"The queue has had no leader for over {Lease.TotalSeconds:0} seconds: scheduled jobs, retries and periodic jobs wait until one is elected.");
        }
        return HealthCheckResult.Healthy();
    }
}
