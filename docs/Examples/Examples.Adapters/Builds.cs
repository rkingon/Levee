using System.Diagnostics;
using Examples.Application;
using Levee;

namespace Examples.Adapters;

// begin-snippet: long-step-adapter
// The CLI lives as long as the step: cancelled with the run, its whole tree is killed and reaped before the step ends.
[Adapter]
internal sealed class CliBuilds : IBuilds
{
    public async Task<Result<BuildOutcome>> BuildAsync(string repository, string commit, CancellationToken ct)
    {
        using var build = new Process
        {
            StartInfo = new ProcessStartInfo("make", ["release", $"REPOSITORY={repository}", $"COMMIT={commit}"]) { RedirectStandardOutput = true },
        };
        build.Start();
        try
        {
            var artifact = await build.StandardOutput.ReadToEndAsync(ct);
            await build.WaitForExitAsync(ct);
            return build.ExitCode == 0
                ? new BuildOutcome(artifact.Trim())
                : Error.Unavailable("builds.failed", $"make release exited {build.ExitCode}.");
        }
        catch (OperationCanceledException)
        {
            build.Kill(entireProcessTree: true);
            await build.WaitForExitAsync(CancellationToken.None);
            throw;
        }
    }
}
// end-snippet
