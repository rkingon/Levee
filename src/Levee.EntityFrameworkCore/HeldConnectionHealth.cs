using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// Readiness for each connection the Host holds (<see cref="HeldConnection"/>: the app's context, a separate context, Oxbow's,
/// a drain's), each its role's login: one check apiece among the app's own, so whatever maps ASP.NET's health checks runs them.
/// Named after the app's checks are, so no name of the app's is taken.
/// </summary>
internal sealed class HeldConnectionChecks(IEnumerable<HeldConnection> held) : IPostConfigureOptions<HealthCheckServiceOptions>
{
    public void PostConfigure(string? name, HealthCheckServiceOptions options)
    {
        foreach (var connection in held)
        {
            options.Registrations.Add(new HealthCheckRegistration(
                LeveeHealthChecks.Unique(options.Registrations.Select(r => r.Name), $"Levee: {connection.Name}"),
                services => new HeldConnectionCheck(connection, services), HealthStatus.Unhealthy, tags: null, LeveeHealthChecks.Timeout));
        }
    }
}

/// <summary>
/// One held connection's role reaches the database now: a statement run as it, on the connection it opens, judged (verified
/// TLS, its login's ceiling) as an operation's is before it opens. Resolved as each probe runs, in its scope.
/// </summary>
internal sealed class HeldConnectionCheck(HeldConnection held, IServiceProvider services) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            if (held.Identity is Type type && typeof(DbContext).IsAssignableFrom(type))
            {
                var db = (DbContext)services.GetRequiredService(type);
                services.GetService<TlsChecked>()?.Verify(db, held.Name);
                services.GetService<CeilingChecked>()?.Verify(DatabaseTls.Of(db).Source, held.Name);
                // Outside every transaction and taking no parameter: the probe the app's context's guard lets through.
                await db.Database.ExecuteSqlRawAsync("SELECT 1", cancellationToken);
            }
            else if (held.Resolve(services) is { Source: { } source } database)
            {
                services.GetService<TlsChecked>()?.Verify(database, held.Name);
                services.GetService<CeilingChecked>()?.Verify(source, held.Name);
                await using var command = source.CreateCommand("SELECT 1");
                await command.ExecuteScalarAsync(cancellationToken);
            }
            return HealthCheckResult.Healthy();
        }
        // A timeout is ASP.NET's to answer, as it answers every check's.
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, $"{held.Name} doesn't reach the database ({e.GetType().Name}).", e);
        }
    }
}

/// <summary>Marks when the Host has started, which a readiness check's grace is counted from.</summary>
internal sealed class HostStartedMark(HostStarted started, IHostApplicationLifetime lifetime, IServiceProvider services) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        lifetime.ApplicationStarted.Register(() => started.Mark(time.GetUtcNow()));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Readiness of the recorded meters' reports, where the composition declares one: Degraded while the last report the store was
/// asked to record couldn't be recorded or confirmed and none has been since. Degraded, never Unhealthy: the calls go on, and an
/// operator reads why where the warning and <c>levee.usage.unrecorded</c> say it.
/// </summary>
internal sealed class RecordedUsageChecks(IEnumerable<MeterDeclaration> meters) : IPostConfigureOptions<HealthCheckServiceOptions>
{
    public void PostConfigure(string? name, HealthCheckServiceOptions options)
    {
        if (meters.Any(m => m.Recorded))
        {
            options.Registrations.Add(new HealthCheckRegistration(LeveeHealthChecks.Unique(options.Registrations.Select(r => r.Name), "Levee: recorded usage"),
                services => new RecordedUsageCheck(services.GetRequiredService<UsageRecording>()), HealthStatus.Unhealthy, tags: null, LeveeHealthChecks.Timeout));
        }
    }
}

internal sealed class RecordedUsageCheck(UsageRecording recording) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(recording.Failing is { } failing
            ? HealthCheckResult.Degraded($"The meter {failing.Meter}'s report couldn't be recorded at {failing.At:u} (store.unavailable), and none has been recorded since.")
            : HealthCheckResult.Healthy());
}
