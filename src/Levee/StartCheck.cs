namespace Levee;

/// <summary>
/// A check of the app's own, or a module's, made as a Host starts: a Host set up so that the code it composes can't work (a
/// module composed without what it needs) refuses to start, saying what's wrong and the fix, as Levee's own checks do.
/// Composed with its project in Application or Adapters, by its generated registration; elsewhere registered as any service
/// (<c>services.AddScoped&lt;IStartCheck, YourCheck&gt;()</c>). Taken by constructor; run, after
/// Levee's checks that gate the rest, by the start-check runner <c>AddLeveePostgres</c> installs, once, before any hosted
/// service starts. A Tool runs none, nor does a Host that's built but never started.
/// </summary>
[Brief("A Host set up wrong refusing to start, with the fix (a module composed without what it needs)",
    Shape = "An IStartCheck, composed with its Application or Adapters project (elsewhere, services.AddScoped<IStartCheck, <YourCheck>>()), answering a new StartProblem(\"<YourProblem>\", \"<YourFix>\") per problem, none when the Host holds; run as the Host starts.",
    Index = "an `IStartCheck` answering `StartProblem`s",
    Doc = "docs/deploying.md#A start check of the app's own")]
public interface IStartCheck
{
    /// <summary>What's wrong, each with its fix; none when the Host holds. Runs in a DI scope the app's checks share.</summary>
    Task<IReadOnlyList<StartProblem>> ProblemsAsync(CancellationToken ct);
}

/// <summary>
/// A problem an <see cref="IStartCheck"/> found, said as Levee says its own: what's wrong, then <c>Fix:</c> and what to
/// write. Both are required, so a refusal without its fix can't be made.
/// </summary>
public sealed class StartProblem
{
    private readonly string _message;

    /// <param name="wrong">What's wrong, as a sentence naming what the check found: "SingleSignOn is composed without its scheme store."</param>
    /// <param name="fix">What to write, where: "services.AddSingleSignOnSchemes() in the Composition, before AddSingleSignOn()."</param>
    public StartProblem(string wrong, string fix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(wrong);
        ArgumentException.ThrowIfNullOrWhiteSpace(fix);
        _message = $"{wrong.Trim()} Fix: {fix.Trim()}";
    }

    /// <summary>The refusal as the start says it: what's wrong, then <c>Fix:</c> and what to write.</summary>
    public override string ToString() => _message;
}
