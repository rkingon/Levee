// fires: LEVEE142
// role: Application
using Levee;

namespace Examples.Wrong.Levee142;

[Port(RunsLong = true)]
public interface IBuilds
{
    Task<Result<string>> BuildAsync(string repository, CancellationToken ct);
}

[Operation("builds.run", "member", Summary = "Builds a repository.", Platform = true, Internal = true, Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record RunBuild(string Repository) : IOperation<string>;

// begin-snippet: levee142-wrong
// Wrong: the build runs inside the handler, its transaction and connection held open for the minutes it takes.
internal sealed class RunBuildHandler(IBuilds builds) : IOperationHandler<RunBuild, string>
{
    public Task<Result<string>> HandleAsync(RunBuild operation, OperationContext context, CancellationToken ct) =>
        builds.BuildAsync(operation.Repository, ct);
}
// end-snippet
