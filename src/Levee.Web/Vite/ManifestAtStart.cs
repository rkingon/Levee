using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;

namespace Levee.Web.Vite;

/// <summary>
/// Outside Development, the web starts only with the build its pages link: Vite's manifest, the entries every page loads, and
/// each file they name. A web that would serve pages without their scripts and styles refuses to start instead.
/// </summary>
internal sealed class ManifestAtStart(IWebHostEnvironment environment) : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken)
    {
        if (environment.IsDevelopment())
        {
            return Task.CompletedTask;
        }
        var problems = ViteManifest.Problems(environment);
        return problems.Count > 0 ? throw new InvalidOperationException(string.Join(" ", problems)) : Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
