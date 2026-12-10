using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// LEVEE142: a port marked to run long is called only from a process's long step, with its token, and held nowhere. LEVEE143:
/// a long step calls such a port, through an adapter of its own, from its process's own type. LEVEE144: what a long step
/// answers carries no secret. And the catalog publishes a long step's result as it does a step's.
/// </summary>
public sealed class LongStepTests
{
    private const string Port = """
        [Port(RunsLong = true)]
        public interface IBuilds
        {
            Task<Result<string>> BuildAsync(string repository, CancellationToken ct);
        }

        public sealed record Due(string Repository);
        """;

    /// <summary>The port, extending an interface that isn't marked.</summary>
    private const string Runs = """
        public interface IRuns
        {
            Task<Result<string>> RunAsync(string repository, CancellationToken ct);
        }

        [Port(RunsLong = true)]
        public interface IBuilds : IRuns
        {
            Task<Result<string>> BuildAsync(string repository, CancellationToken ct);
        }

        public sealed record Due(string Repository);
        """;

    private const string Starts = """
        public sealed record Pending(Task<Result<string>> Started);
        public static class Pendings
        {
            public static System.Runtime.CompilerServices.TaskAwaiter<Result<string>> GetAwaiter(this Pending pending) => pending.Started.GetAwaiter();
        }
        public sealed class Lookalike
        {
            public Lookalike GetAwaiter() => this;
        }
        public abstract class Completion : System.Runtime.CompilerServices.INotifyCompletion
        {
            public bool IsCompleted => true;
            public void GetResult() { }
            public void OnCompleted(Action continuation) => continuation();
        }
        public sealed class Resumed : Completion
        {
            public Resumed GetAwaiter() => this;
        }
        public sealed class Hidden : System.Runtime.CompilerServices.INotifyCompletion
        {
            public Hidden GetAwaiter() => this;
            private bool IsCompleted => true;
            private void GetResult() { }
            public void OnCompleted(Action continuation) => continuation();
        }

        [Port(RunsLong = true)]
        public interface IStarts
        {
            Pending this[CancellationToken ct] { get; }

            Lookalike this[int peek, CancellationToken ct] { get; }

            Resumed this[string resume, CancellationToken ct] { get; }

            Hidden this[long hide, CancellationToken ct] { get; }
        }

        public sealed record Due(string Repository);
        """;

    /// <summary>The port with an indexer that takes the step's token, and a base's that's the port's all the same.</summary>
    private const string Indexed = """
        public interface IRuns
        {
            Task<Result<string>> this[string repository, CancellationToken ct] { get; }
        }

        [Port(RunsLong = true)]
        public interface IBuilds : IRuns
        {
            Task<Result<string>> this[int attempt, CancellationToken ct] { get; }
        }

        public sealed record Due(string Repository);
        """;

    private static Task<Probe.Output> Application(string source, string assembly = "App.Application", params MetadataReference[] more) =>
        Probe.CompileAsync("Application", "using System;\nusing System.Threading;\nusing System.Threading.Tasks;\nusing Levee;\nnamespace App;\n" + source,
            assembly, [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, .. more]);

    private static string Process(string body, string declaration = "public sealed class Ship : IProcess<Due>") => $$"""
        {{declaration}}
        {
            public async Task RunAsync(Due due, ProcessContext context, CancellationToken ct)
            {
                {{body}}
            }
        }
        """;

    private static void Holds(Probe.Output output, string? id, string? saying)
    {
        if (id is null)
        {
            Assert.Empty(output.Errors);
            return;
        }
        // Levee's rules alone, the code otherwise sound; another may say so too (a handler holding the port calls it too).
        Assert.All(output.Errors, e => Assert.StartsWith("LEVEE14", e.Id, StringComparison.Ordinal));
        Assert.Contains(output.Errors, e => e.Id == id && e.GetMessage(CultureInfo.InvariantCulture).Contains(saying!, StringComparison.Ordinal));
    }

    public static TheoryData<string, string?, string?> Applications => new()
    {
        // The shape: the port called in the step's lambda, or in a helper the lambda hands it to, with the step's token.
        { Port + Process("""var built = await context.LongStepAsync<IBuilds, string>("build", (builds, t) => builds.BuildAsync(due.Repository, t), ct);"""), null, null },
        { Port + Process("""var built = await context.LongStepAsync<IBuilds, string>("build", (builds, t) => Build(builds, due.Repository, t), ct);""")
            .Replace("    public async Task RunAsync", "    private static Task<Result<string>> Build(IBuilds builds, string repository, CancellationToken ct) => builds.BuildAsync(repository, ct);\n    public async Task RunAsync", StringComparison.Ordinal),
            null, null },
        // A lambda in the step that captures nothing of the port.
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", async (builds, t) => { Func<string, string> trim = r => r.Trim(); return await builds.BuildAsync(trim(due.Repository), t); }, ct);"""), null, null },
        // nameof runs nothing it names.
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", async (builds, t) => { Func<string> named = () => nameof(builds) + nameof(builds.BuildAsync); return await builds.BuildAsync(named(), t); }, ct);"""), null, null },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", async (builds, t) => await builds.BuildAsync(due.Repository, t).ConfigureAwait(false), ct);"""), null, null },
        // A method handed as the step's run takes the port as itself.
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", Build, ct);""")
            .Replace("    public async Task RunAsync", "    private static Task<Result<string>> Build(IBuilds builds, CancellationToken ct) => builds.BuildAsync(\"x\", ct);\n    public async Task RunAsync", StringComparison.Ordinal),
            null, null },
        // A member the port inherits, called on it as that base, or the port tested for a type it's never kept as.
        { Runs + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => ((IRuns)builds).RunAsync(due.Repository, t), ct);"""), null, null },
        { Runs + Process("""await context.LongStepAsync<IBuilds, string>("build", async (builds, t) => builds is IRuns ? await builds.BuildAsync(due.Repository, t) : Error.Validation("builds.none", "none"), ct);"""), null, null },
        { Port + """
            internal sealed class ShipInternal : IProcess<Due>
            {
                public async Task RunAsync(Due due, ProcessContext context, CancellationToken ct) =>
                    await context.LongStepAsync<IBuilds, string>("build", (builds, t) => builds.BuildAsync(due.Repository, t), ct);
            }
            """, null, null },

        // LEVEE142: held, made a delegate, called outside the step, or handed a token that never fires.
        { Port + """
            [Operation("builds.run", "member", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Platform = true, Internal = true)]
            public sealed record RunBuild(string Repository) : IOperation<string>;
            internal sealed class RunBuildHandler(IBuilds builds) : IOperationHandler<RunBuild, string>
            {
                public Task<Result<string>> HandleAsync(RunBuild operation, OperationContext context, CancellationToken ct) => builds.BuildAsync(operation.Repository, ct);
            }
            """, "LEVEE142", "RunBuildHandler holds IBuilds as a constructor's parameter, builds" },
        { Port + Process("await Task.CompletedTask;", "public sealed class Ship(IBuilds builds) : IProcess<Due>"), "LEVEE142", "Ship holds IBuilds as a constructor's parameter, builds" },
        { Port + "internal sealed class Router(IAdapters<IBuilds> builds) { }", "LEVEE142", "Router holds IBuilds" },
        { Port + "internal sealed class Holder { private IBuilds? _builds; }", "LEVEE142", "Holder holds IBuilds as a field, _builds" },
        { Port + "[Port] public interface IBuildMaker { IBuilds Make(); }", "LEVEE142", "what Make answers" },
        { Port + Process("""
            IBuilds? kept = null;
            await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { kept = builds; return builds.BuildAsync(due.Repository, t); }, ct);
            """), "LEVEE142", "a local, kept" },
        // Captured, the port outlives the step that handed it: the delegate runs once the step has ended and been recorded.
        { Port + Process("""
            Func<Task<Result<string>>>? later = null;
            await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { later = () => builds.BuildAsync(due.Repository, t); return Task.FromResult(Result<string>.Success("")); }, ct);
            await later!();
            """), "LEVEE142", "Ship holds IBuilds as a lambda's capture, builds" },
        { Port + Process("""
            Func<Task<Result<string>>>? later = null;
            await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { later = Later(builds, due.Repository, t); return Task.FromResult(Result<string>.Success("")); }, ct);
            await later!();
            """).Replace("    public async Task RunAsync", "    private static Func<Task<Result<string>>> Later(IBuilds builds, string repository, CancellationToken ct) { return Build; Task<Result<string>> Build() => builds.BuildAsync(repository, ct); }\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "Ship holds IBuilds as Build's capture, builds" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => Later(builds.BuildAsync)(due.Repository, t), ct);""")
            .Replace("    public async Task RunAsync", "    private static Func<string, CancellationToken, Task<Result<string>>> Later(Func<string, CancellationToken, Task<Result<string>>> build) => build;\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "makes IBuilds.BuildAsync a delegate" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => builds.BuildAsync(due.Repository, CancellationToken.None), ct);"""),
            "LEVEE142", "passes CancellationToken.None as IBuilds.BuildAsync's token" },
        { Port + Process("""
            await context.LongStepAsync<IBuilds, string>("build", async (builds, t) =>
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                return await builds.BuildAsync(due.Repository, deadline.Token);
            }, ct);
            """), "LEVEE142", "passes deadline.Token as IBuilds.BuildAsync's token, not the one it was handed" },
        // Handed to a helper, the port goes with the step's token: the helper passes on the one it's handed.
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => Build(builds, due.Repository, CancellationToken.None), ct);""")
            .Replace("    public async Task RunAsync", "    private static Task<Result<string>> Build(IBuilds builds, string repository, CancellationToken ct) => builds.BuildAsync(repository, ct);\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "passes CancellationToken.None as Build's token, not the one it was handed" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => Build(builds, due.Repository), ct);""")
            .Replace("    public async Task RunAsync", "    private static Task<Result<string>> Build(IBuilds builds, string repository, CancellationToken ct = default) => builds.BuildAsync(repository, ct);\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "passes nothing as Build's token" },
        { "[Port(RunsLong = true)] public interface IBuilds { Task<Result<string>> BuildAsync(string repository); }", "LEVEE142", "IBuilds.BuildAsync takes no CancellationToken" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => builds.BuildAsync(due.Repository, ct), ct);"""),
            "LEVEE142", "passes ct as IBuilds.BuildAsync's token, not the one it was handed" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { t = CancellationToken.None; return builds.BuildAsync(due.Repository, t); }, ct);"""),
            "LEVEE142", "passes t as IBuilds.BuildAsync's token, not the one it was handed" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { int n; (t, n) = (CancellationToken.None, 1); return builds.BuildAsync(due.Repository, t); }, ct);"""),
            "LEVEE142", "passes t as IBuilds.BuildAsync's token, not the one it was handed" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { ref var alias = ref t; alias = CancellationToken.None; return builds.BuildAsync(due.Repository, t); }, ct);"""),
            "LEVEE142", "passes t as IBuilds.BuildAsync's token, not the one it was handed" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { Replace(out t); return builds.BuildAsync(due.Repository, t); }, ct);""")
            .Replace("    public async Task RunAsync", "    private static void Replace(out CancellationToken ct) => ct = CancellationToken.None;\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "passes t as IBuilds.BuildAsync's token, not the one it was handed" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => Build(builds, due.Repository, t), ct);""")
            .Replace("    public async Task RunAsync", "    private static Task<Result<string>> Build(IBuilds builds, string repository, CancellationToken ct) { int n; (ct, n) = (CancellationToken.None, 1); return builds.BuildAsync(repository, ct); }\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "passes ct as IBuilds.BuildAsync's token, not the one it was handed" },
        // Read, it's passed on as handed.
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { var (kept, n) = (t, 1); return builds.BuildAsync(due.Repository + n, t); }, ct);"""), null, null },

        // Handed on as anything but itself, nothing follows it: a base, object, a type parameter, another interface its adapter may have.
        { Runs + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => Run(builds, due.Repository, t), ct);""")
            .Replace("    public async Task RunAsync", "    private static Task<Result<string>> Run(IRuns runs, string repository, CancellationToken ct) => runs.RunAsync(repository, ct);\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "Ship hands IBuilds on as IRuns" },
        { Runs + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { IRuns runs = builds; return runs.RunAsync(due.Repository, t); }, ct);"""),
            "LEVEE142", "Ship hands IBuilds on as IRuns" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { GC.KeepAlive(builds); return builds.BuildAsync(due.Repository, t); }, ct);"""),
            "LEVEE142", "Ship hands IBuilds on as object" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { Keep(builds); return builds.BuildAsync(due.Repository, t); }, ct);""")
            .Replace("    public async Task RunAsync", "    private static void Keep<T>(T kept) { }\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "Ship hands IBuilds on as T" },
        { Port + "public interface IExtra { void Keep(); }\n" + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { ((IExtra)builds).Keep(); return builds.BuildAsync(due.Repository, t); }, ct);"""),
            "LEVEE142", "Ship hands IBuilds on as IExtra" },
        { Runs + Process("""await context.LongStepAsync<IBuilds, string>("build", Run, ct);""")
            .Replace("    public async Task RunAsync", "    private static Task<Result<string>> Run(IRuns runs, CancellationToken ct) => runs.RunAsync(\"x\", ct);\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "Ship hands IBuilds on as IRuns" },
        { Runs + Process("""
            Func<IRuns, CancellationToken, Task<Result<string>>> run = (runs, t) => runs.RunAsync(due.Repository, t);
            await context.LongStepAsync<IBuilds, string>("build", run, ct);
            """), "LEVEE142", "Ship hands IBuilds on as IRuns" },
        { Port + Process("""
            Func<Task<Result<string>>>? later = null;
            await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { if (builds is { } alias) { later = () => alias.BuildAsync(due.Repository, t); } return builds.BuildAsync(due.Repository, t); }, ct);
            """), "LEVEE142", "Ship holds IBuilds as a local, alias" },

        // Its task left running past the step: not awaited where it's called, nor the completion of what returns it.
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { _ = builds.BuildAsync(due.Repository, t); return Task.FromResult(Result<string>.Success("")); }, ct);"""),
            "LEVEE142", "Ship neither awaits IBuilds.BuildAsync's task where it calls it nor returns it" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", async (builds, t) => { var pending = builds.BuildAsync(due.Repository, t); return await pending; }, ct);"""),
            "LEVEE142", "Ship neither awaits IBuilds.BuildAsync's task" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", async (builds, t) => { await Task.WhenAll(builds.BuildAsync("a", t), builds.BuildAsync("b", t)); return Result<string>.Success(""); }, ct);"""),
            "LEVEE142", "Ship neither awaits IBuilds.BuildAsync's task" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => builds.BuildAsync(due.Repository, t).ContinueWith(r => r.Result, t), ct);"""),
            "LEVEE142", "Ship neither awaits IBuilds.BuildAsync's task" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", async (builds, t) => await builds.BuildAsync(due.Repository, t).ConfigureAwait(due.Repository.Length > 0), ct);"""),
            "LEVEE142", "Ship neither awaits IBuilds.BuildAsync's task" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", async (builds, t) => await await Later(builds, due.Repository, t), ct);""")
            .Replace("    public async Task RunAsync", "    private static async Task<Task<Result<string>>> Later(IBuilds builds, string repository, CancellationToken ct) { await Task.Yield(); return builds.BuildAsync(repository, ct); }\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "Ship neither awaits IBuilds.BuildAsync's task" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => Build(builds, due.Repository, t), ct);""")
            .Replace("    public async Task RunAsync", "    private static Task<Result<string>> Build(IBuilds builds, string repository, CancellationToken ct) { try { return builds.BuildAsync(repository, ct); } finally { GC.KeepAlive(repository); } }\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "Ship neither awaits IBuilds.BuildAsync's task" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => Build(builds, due.Repository, t), ct);""")
            .Replace("    public async Task RunAsync", "    private static Task<Result<string>> Build(IBuilds builds, string repository, CancellationToken ct) { try { throw new InvalidOperationException(); } catch (InvalidOperationException) { return builds.BuildAsync(repository, ct); } finally { GC.KeepAlive(repository); } }\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "Ship neither awaits IBuilds.BuildAsync's task" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => Build(builds, due.Repository, t), ct);""")
            .Replace("    public async Task RunAsync", "    private static Task<Result<string>> Build(IBuilds builds, string repository, CancellationToken ct) { using (var held = new System.IO.MemoryStream()) { return builds.BuildAsync(repository, ct); } }\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "Ship neither awaits IBuilds.BuildAsync's task" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => Build(builds, due.Repository, t), ct);""")
            .Replace("    public async Task RunAsync", "    private static Task<Result<string>> Build(IBuilds builds, string repository, CancellationToken ct) { using var held = new System.IO.MemoryStream(); return builds.BuildAsync(repository, ct); }\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "Ship neither awaits IBuilds.BuildAsync's task" },
        // A foreach disposes its enumerator as it's left; over an array C# walks by index, with nothing to dispose.
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => Build(builds, [due.Repository], t), ct);""")
            .Replace("    public async Task RunAsync", "    private static Task<Result<string>> Build(IBuilds builds, System.Collections.Generic.IEnumerable<string> repositories, CancellationToken ct) { foreach (var repository in repositories) { return builds.BuildAsync(repository, ct); } return Task.FromResult(Result<string>.Success(\"\")); }\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "Ship neither awaits IBuilds.BuildAsync's task" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => Build(builds, [due.Repository], t), ct);""")
            .Replace("    public async Task RunAsync", "    private static Task<Result<string>> Build(IBuilds builds, string[] repositories, CancellationToken ct) { foreach (var repository in repositories) { return builds.BuildAsync(repository, ct); } return Task.FromResult(Result<string>.Success(\"\")); }\n    public async Task RunAsync", StringComparison.Ordinal),
            null, null },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { Fire(builds, t); return Task.FromResult(Result<string>.Success("")); }, ct);""")
            .Replace("    public async Task RunAsync", "    private static async void Fire(IBuilds builds, CancellationToken ct) => await builds.BuildAsync(\"x\", ct);\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "Fire is async void, and it's handed IBuilds" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { var built = Stream(builds, t); return Task.FromResult(Result<string>.Success("")); }, ct);""")
            .Replace("    public async Task RunAsync", "    private static async System.Collections.Generic.IAsyncEnumerable<string> Stream(IBuilds builds, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) { var built = await builds.BuildAsync(\"x\", ct); yield return built.Value; }\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "Stream is an iterator, run only as it's enumerated, and it's handed IBuilds" },

        // Awaitable is what C# awaits: an extension's GetAwaiter counts, a lookalike that isn't an awaiter doesn't.
        { Starts + Process("""await context.LongStepAsync<IStarts, string>("start", (starts, t) => { _ = starts[t]; return Task.FromResult(Result<string>.Success("")); }, ct);"""),
            "LEVEE142", "Ship neither awaits IStarts.this[]'s task" },
        { Starts + Process("""await context.LongStepAsync<IStarts, string>("start", (starts, t) => { _ = starts[1, t]; return Task.FromResult(Result<string>.Success("")); }, ct);"""),
            null, null },

        { Starts + Process("""await context.LongStepAsync<IStarts, string>("start", (starts, t) => { _ = starts["r", t]; return Task.FromResult(Result<string>.Success("")); }, ct);"""),
            "LEVEE142", "Ship neither awaits IStarts.this[]'s task" },
        { Starts + Process("""await context.LongStepAsync<IStarts, string>("start", (starts, t) => { _ = starts[1L, t]; return Task.FromResult(Result<string>.Success("")); }, ct);"""),
            null, null },

        // Each instance method answers a task the step awaits, declared or inherited, so no adapter's is async void; a static member is no adapter's.
        { "[Port(RunsLong = true)] public interface IBuilds { void Build(CancellationToken ct); }", "LEVEE142", "IBuilds.Build returns void" },
        { "public interface IRuns { void Build(CancellationToken ct); }\n[Port(RunsLong = true)] public interface IBuilds : IRuns;", "LEVEE142", "IBuilds.Build returns void" },
        { "[Port(RunsLong = true)] public interface IBuilds { Result<string> Build(CancellationToken ct); }", "LEVEE142",
            "IBuilds.Build returns Result<string>, and IBuilds runs for minutes outside the platform: the long step waits only for a task" },
        { "[Port(RunsLong = true)] public interface IBuilds { System.Collections.Generic.IAsyncEnumerable<string> Build(CancellationToken ct); }", "LEVEE142", "IBuilds.Build returns IAsyncEnumerable<string>" },
        { "[Port(RunsLong = true)] public interface IBuilds { Task Build(CancellationToken ct); Task<Result<string>> Built(CancellationToken ct); ValueTask Run(CancellationToken ct); ValueTask<Result<string>> Ran(CancellationToken ct); }",
            null, null },
        { Port.Replace("Task<Result<string>> BuildAsync(string repository, CancellationToken ct);", "Task<Result<string>> BuildAsync(string repository, CancellationToken ct);\n    static void Log(string line) { }", StringComparison.Ordinal)
            + Process("""IBuilds.Log("due"); await context.LongStepAsync<IBuilds, string>("build", (builds, t) => builds.BuildAsync(due.Repository, t), ct);"""), null, null },

        // It declares methods and indexers, which take the token: a property's or an event's accessors can't, declared or inherited.
        { "[Port(RunsLong = true)] public interface IStarts { Task<Result<string>> Started { get; } }", "LEVEE142",
            "IStarts.Started is a property, whose accessors take no CancellationToken" },
        { "public interface IRuns { Task<Result<string>> Started { get; } }\n[Port(RunsLong = true)] public interface IStarts : IRuns;", "LEVEE142",
            "IStarts.Started is a property, whose accessors take no CancellationToken" },
        { "[Port(RunsLong = true)] public interface IStarts { event EventHandler Started; }", "LEVEE142",
            "IStarts.Started is an event, whose accessors take no CancellationToken" },
        { "public interface IRuns { event EventHandler Started; }\n[Port(RunsLong = true)] public interface IStarts : IRuns;", "LEVEE142",
            "Fix: declare a method that takes the step's token, last, and answers what the step waits for: Task<Result<<YourResult>>> StartedAsync(<YourArguments>, CancellationToken ct);" },
        { "[Port(RunsLong = true)] public interface IStarts { Task<Result<string>> StartAsync(CancellationToken ct); event EventHandler Started; }\npublic sealed record Due(string Repository);\n"
            + Process("""await context.LongStepAsync<IStarts, string>("start", (starts, t) => { starts.Started += (_, _) => { }; return starts.StartAsync(t); }, ct);"""),
            "LEVEE142", "IStarts.Started is an event" },
        { "[Port] public interface IQuotes { event EventHandler Quoted; Task<Result<string>> QuoteAsync(); }", null, null },
        // An indexer is called as a method is: its accessor takes the token, and its task is awaited where it's read.
        { "[Port(RunsLong = true)] public interface IBuilds { Task<Result<string>> this[string repository] { get; } }", "LEVEE142", "IBuilds's indexer takes no CancellationToken" },
        { "[Port(RunsLong = true)] public interface IStarts { Task<Result<string>> Started { get; } }\npublic sealed record Due(string Repository);\n"
            + Process("""await context.LongStepAsync<IStarts, string>("start", (starts, t) => { _ = starts.Started; return Task.FromResult(Result<string>.Success("")); }, ct);"""),
            "LEVEE142", "Ship neither awaits IStarts.Started's task where it calls it nor returns it" },
        { Indexed + Process("""await context.LongStepAsync<IBuilds, string>("build", async (builds, t) => await builds[1, t], ct);"""), null, null },
        { Indexed + Process("""await context.LongStepAsync<IBuilds, string>("build", async (builds, t) => await builds[due.Repository, t], ct);"""), null, null },
        { Indexed + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { _ = builds[1, t]; return Task.FromResult(Result<string>.Success("")); }, ct);"""),
            "LEVEE142", "Ship neither awaits IBuilds.this[]'s task" },
        { Indexed + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => { _ = builds[due.Repository, t]; return Task.FromResult(Result<string>.Success("")); }, ct);"""),
            "LEVEE142", "Ship neither awaits IBuilds.this[]'s task" },
        { Indexed + Process("""await context.LongStepAsync<IBuilds, string>("build", async (builds, t) => await builds[due.Repository, CancellationToken.None], ct);"""),
            "LEVEE142", "passes CancellationToken.None as IBuilds.this[]'s token" },
        { Indexed + Process("""await context.LongStepAsync<IBuilds, string>("build", async (builds, t) => { int n; (t, n) = (CancellationToken.None, 1); return await builds[n, t]; }, ct);"""),
            "LEVEE142", "passes t as IBuilds.this[]'s token, not the one it was handed" },
        { Indexed + """
            internal sealed class Peek(IBuilds builds)
            {
                public Task<Result<string>> Run(CancellationToken ct) => builds[1, ct];
            }
            """, "LEVEE142", "Peek calls IBuilds.this[] outside a long step" },

        // A member the port inherits from an interface that isn't marked is the port's all the same.
        { "public interface IRuns { Task<Result<string>> BuildAsync(string repository); }\n[Port(RunsLong = true)] public interface IBuilds : IRuns;", "LEVEE142", "IBuilds.BuildAsync takes no CancellationToken" },
        { "public interface IRuns { Task<Result<string>> BuildAsync(string repository, CancellationToken ct); }\n[Port(RunsLong = true)] public interface IBuilds : IRuns;\npublic sealed record Due(string Repository);\n"
            + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => Later(builds.BuildAsync)(due.Repository, t), ct);""")
                .Replace("    public async Task RunAsync", "    private static Func<string, CancellationToken, Task<Result<string>>> Later(Func<string, CancellationToken, Task<Result<string>>> build) => build;\n    public async Task RunAsync", StringComparison.Ordinal),
            "LEVEE142", "makes IBuilds.BuildAsync a delegate" },

        // A held socket's base is held as its marked port is; its port is the app's, marked, and only Levee's holder calls it.
        { "[Port(RunsLong = true)] public interface IChatSocket : IInboundSocket;", null, null },
        { "internal sealed class Holder { private IInboundSocket? _socket; }", "LEVEE142", "Holder holds IInboundSocket as a field, _socket" },
        { "[Port(RunsLong = true)] public interface IChatSocket : IInboundSocket;\n"
            + "internal sealed class Holder(IChatSocket socket) { }", "LEVEE142", "Holder holds IChatSocket as a constructor's parameter, socket" },

        // LEVEE143: what a long step calls, and where it's called from.
        { "[Port] public interface IQuotes { Task<Result<string>> QuoteAsync(CancellationToken ct); }\npublic sealed record Due(string Repository);\n"
            + Process("""await context.LongStepAsync<IQuotes, string>("quote", (quotes, t) => quotes.QuoteAsync(t), ct);"""),
            "LEVEE143", "Long step quote calls IQuotes, which isn't marked to run long" },
        { "[Port(RunsLong = true, Many = true)] public interface IBuilds { Task<Result<string>> BuildAsync(CancellationToken ct); }", "LEVEE143", "IBuilds is a set of adapters (Many)" },
        { Port + Process("""Func<string, Func<IBuilds, CancellationToken, Task<Result<string>>>, CancellationToken, Task<Result<string>>> step = context.LongStepAsync; await Task.CompletedTask;"""),
            "LEVEE143", "makes ProcessContext.LongStepAsync a delegate" },
        { Port + """
            internal static class Steps
            {
                public static Task<Result<string>> BuildAsync(ProcessContext context, string repository, CancellationToken ct) =>
                    context.LongStepAsync<IBuilds, string>("build", (builds, t) => builds.BuildAsync(repository, t), ct);
            }
            """, "LEVEE143", "Steps isn't a process" },
        { Port + """
            internal sealed class Ship<TPort> : IProcess<Due> where TPort : class, IBuilds
            {
                public async Task RunAsync(Due due, ProcessContext context, CancellationToken ct) =>
                    await context.LongStepAsync<TPort, string>("build", (builds, t) => builds.BuildAsync(due.Repository, t), ct);
            }
            """, "LEVEE143", "Long step build calls TPort, a type parameter" },
        { Port + Process("""await context.LongStepAsync<IBuilds, string>("build", (builds, t) => builds.BuildAsync(due.Repository, t), ct);""", "public class Ship : IProcess<Due>"),
            "LEVEE143", "Ship is a public process another project may derive from" },

        { "public sealed record Due(string Repository);\n"
            + Process("""await context.LongStepAsync<IInboundSocket, Unit>("hold", (socket, t) => Task.FromResult(Result<Unit>.Success(Unit.Value)), ct);"""),
            "LEVEE143", "Long step hold calls IInboundSocket, which isn't marked to run long" },

        // LEVEE144: a secret answered, sealed process or not.
        { Port + "public sealed record Built(string Artifact, [property: Secret] string Token);\n"
            + Process("""await context.LongStepAsync<IBuilds, Built>("build", async (builds, t) => { var built = await builds.BuildAsync(due.Repository, t); if (!built.IsSuccess) { return built.Error; } return new Built(built.Value, "b"); }, ct);"""),
            "LEVEE144", "Long step build answers Built, which carries a secret" },
    };

    [Theory]
    [MemberData(nameof(Applications))]
    public async Task A_port_that_runs_long_is_called_from_a_long_step(string source, string? id, string? saying) =>
        Holds(await Application(source), id, saying);

    [Theory]
    [InlineData("[Adapter] internal sealed class CliBuilds : IBuilds { public Task<Result<string>> BuildAsync(string repository, CancellationToken ct) => Task.FromResult(Result<string>.Success(repository)); }", null, null)]
    [InlineData("[Adapter(Lifetime = AdapterLifetime.Singleton)] internal sealed class CliBuilds : IBuilds { public Task<Result<string>> BuildAsync(string repository, CancellationToken ct) => Task.FromResult(Result<string>.Success(repository)); }",
        "LEVEE143", "CliBuilds serves IBuilds, which runs long, as a singleton")]
    [InlineData("[Adapter] internal sealed class CliBuilds : IBuilds, IMachines { public Task<Result<string>> BuildAsync(string repository, CancellationToken ct) => Task.FromResult(Result<string>.Success(repository)); public Task<Result<string>> StartAsync(CancellationToken ct) => Task.FromResult(Result<string>.Success(\"\")); }",
        "LEVEE143", "CliBuilds serves IBuilds, which runs long, and IMachines too")]
    [InlineData("[Adapter] internal sealed class CliBuilds : IBuilds, IQuotes { public Task<Result<string>> BuildAsync(string repository, CancellationToken ct) => Task.FromResult(Result<string>.Success(repository)); public Task<Result<string>> QuoteAsync(CancellationToken ct) => Task.FromResult(Result<string>.Success(\"\")); }",
        "LEVEE143", "CliBuilds serves IBuilds, which runs long, and IQuotes too")]
    [InlineData("[Adapter] internal sealed class CliBuilds : IBuilds { public Task<Result<string>> BuildAsync(string repository, CancellationToken ct) => Task.FromResult(Result<string>.Success(repository)); }\n"
        + "[Adapter] internal sealed class EfQuotes : IQuotes { public Task<Result<string>> QuoteAsync(CancellationToken ct) => new CliBuilds().BuildAsync(\"\", ct); }",
        "LEVEE142", "EfQuotes holds IBuilds as a CliBuilds it makes")]
    [InlineData("[Adapter] internal sealed class CliBuilds : IBuilds { public Task<Result<string>> BuildAsync(string repository, CancellationToken ct) => Task.FromResult(Result<string>.Success(repository)); }\n"
        + "internal static class Setup { [AdapterSetup] internal static void AddBuilds(IServiceCollection services, IConfiguration configuration) => services.AddSingleton<CliBuilds>(); }",
        "LEVEE143", "Setup registers CliBuilds by hand")]
    [InlineData("[Adapter] internal sealed class CliBuilds : IBuilds { public Task<Result<string>> BuildAsync(string repository, CancellationToken ct) => Task.FromResult(Result<string>.Success(repository)); }\n"
        + "internal static class Setup { [AdapterSetup] internal static void AddBuilds(IServiceCollection services, IConfiguration configuration) => services.Replace(ServiceDescriptor.Singleton<CliBuilds, CliBuilds>()); }",
        "LEVEE143", "Setup registers CliBuilds by hand")]
    public async Task A_port_that_runs_long_has_an_adapter_of_each_steps_own(string adapter, string? id, string? saying)
    {
        var application = await Application(Port + "\n[Port] public interface IQuotes { Task<Result<string>> QuoteAsync(CancellationToken ct); }"
            + "\n[Port(RunsLong = true)] public interface IMachines { Task<Result<string>> StartAsync(CancellationToken ct); }");
        Assert.Empty(application.Errors);

        var adapters = await Probe.CompileAsync("Adapter", """
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            using App;
            using Microsoft.Extensions.Configuration;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.DependencyInjection.Extensions;
            namespace App.Adapters;

            """ + adapter, "App.Adapters", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, application.Reference()]);

        Holds(adapters, id, saying);
    }

    [Fact]
    public async Task A_held_sockets_adapter_serves_the_apps_own_port_over_levees()
    {
        var application = await Application("[Port(RunsLong = true)] public interface IChatSocket : IInboundSocket;\n"
            + "[Port(RunsLong = true)] public interface IGatewaySocket : IInboundSocket;");
        Assert.Empty(application.Errors);

        var adapters = await Probe.CompileAsync("Adapter", """
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            using App;
            namespace App.Adapters;

            [Adapter(TakesCredentials = true)]
            internal sealed class ChatSocket : IChatSocket
            {
                public Task<Result<Unit>> HoldAsync(InboundSocket socket, CancellationToken ct) => Task.FromResult(Result<Unit>.Success(Unit.Value));
            }

            [Adapter]
            internal sealed class GatewaySocket : IGatewaySocket
            {
                public Task<Result<Unit>> HoldAsync(InboundSocket socket, CancellationToken ct) => Task.FromResult(Result<Unit>.Success(Unit.Value));
            }
            """, "App.Adapters", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, application.Reference()]);

        Holds(adapters, null, null);
    }

    [Fact]
    public async Task A_repository_marked_to_run_long_is_refused_where_its_declared()
    {
        var domain = await Probe.CompileAsync("Domain", "using System;\nusing Levee;\nnamespace App.Domain;\npublic sealed class Build : IAggregateRoot { public Guid Id { get; private set; } }",
            "App.Domain", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);
        Assert.Empty(domain.Errors);

        var output = await Application("[Port(RunsLong = true)] public interface IBuilds : IRepository<App.Domain.Build>;", "App.Application", domain.Reference());

        Holds(output, "LEVEE143", "IBuilds is a repository marked to run long");
    }

    [Fact]
    public async Task The_catalog_publishes_what_a_long_step_answers()
    {
        var output = await Application(Port + "public sealed record Built(string Artifact);\n" + Process(
            """await context.LongStepAsync<IBuilds, Built>("build", async (builds, t) => { var built = await builds.BuildAsync(due.Repository, t); if (!built.IsSuccess) { return built.Error; } return new Built(built.Value); }, ct);"""));

        Assert.Empty(output.Errors);
        var published = output.Generated("Levee.Assembly.g.cs");
        Assert.Contains("LeveeProcess(typeof(global::App.Due)", published, StringComparison.Ordinal);
        Assert.Contains("build", published, StringComparison.Ordinal);
        Assert.Contains("artifact", published, StringComparison.Ordinal);
    }

    /// <summary>A step's name is read by its parameter, so one passed by name, in any order, is the step <c>levee diff</c> holds.</summary>
    [Theory]
    [InlineData("""await context.LongStepAsync<IBuilds, string>(run: (builds, t) => builds.BuildAsync(due.Repository, t), name: "build", ct: ct);""")]
    [InlineData("""await context.StepAsync<string>(ct: ct, run: t => Task.FromResult(Result<string>.Success(due.Repository)), name: "build");""")]
    public async Task The_catalog_reads_a_steps_name_passed_by_name(string step)
    {
        var output = await Application(Port + Process(step));

        Assert.Empty(output.Errors);
        Assert.Contains("""\"steps\":[{\"name\":\"build\",""", output.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
    }
}
