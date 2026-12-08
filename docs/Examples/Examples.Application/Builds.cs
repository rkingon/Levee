using System.Diagnostics.CodeAnalysis;
using Examples.Contracts;
using Levee;

namespace Examples.Application;

// begin-snippet: long-step-port
// A build runs for minutes on a CLI, outside the platform: called only from a process's long step, with its token.
[Port(RunsLong = true)]
public interface IBuilds
{
    Task<Result<BuildOutcome>> BuildAsync(string repository, string commit, CancellationToken ct);
}

public sealed record BuildOutcome(string Artifact);
// end-snippet

// begin-snippet: long-step
internal sealed record ReleaseDue(string Tenant, string Repository, string Commit, Guid Note);

internal sealed class ShipRelease : IProcess<ReleaseDue>
{
    public async Task RunAsync(ReleaseDue due, ProcessContext context, CancellationToken ct)
    {
        // Outside any transaction, its adapter the step's own, the run kept alive as it goes and the CLI cancelled with it.
        // Recorded once it succeeds: a later run (a snooze, a rescue) gets the artifact back without building again.
        var built = await context.LongStepAsync<IBuilds, BuildOutcome>("build",
            (builds, t) => builds.BuildAsync(due.Repository, due.Commit, t), ct);
        if (!built.IsSuccess)
        {
            Fail(built.Error, context);
        }
        // What it changes in the platform is still an operation it sends.
        var noted = await context.StepAsync("note the release",
            t => context.SendAsync(new PostNote(due.Note, due.Tenant, $"Released {built.Value.Artifact}"), t), ct);
        if (!noted.IsSuccess)
        {
            Fail(noted.Error, context);
        }
    }

    [DoesNotReturn]
    private static void Fail(Error error, ProcessContext context)
    {
        if (error.Kind == ErrorKind.Unavailable)
        {
            context.Snooze(error.RetryAfter ?? TimeSpan.FromMinutes(5));
        }
        throw new InvalidOperationException($"{error.Code}: {error.Message}");
    }
}
// end-snippet
