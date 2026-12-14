using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;

namespace Levee.LoadTests;

internal static class Program
{
    private static readonly IReadOnlyDictionary<string, (bool Identity, Func<LoadDatabase, CancellationToken, Task> Run)> Scenarios =
        new Dictionary<string, (bool, Func<LoadDatabase, CancellationToken, Task>)>(StringComparer.Ordinal)
        {
            ["isolation"] = (false, Isolation.RunAsync),
            ["pool"] = (false, Pool.RunAsync),
            ["rls"] = (false, Rls.RunAsync),
            ["hot"] = (false, Hot.RunAsync),
            ["signin"] = (true, SignIn.RunAsync),
            ["sustained"] = (false, Sustained.RunAsync),
        };

    public static async Task<int> Main(string[] argv)
    {
        var (args, error) = Arguments.Parse(argv);
        if (args is null)
        {
            await Console.Error.WriteLineAsync($"{error}\n\n{Arguments.Usage}");
            return 2;
        }
        using var stopping = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stopping.Cancel();
        };
        // Development, as the microbenchmarks run: compose's Postgres speaks no TLS, and the handshake isn't what's measured.
        var environment = new HostingEnvironment
        {
            EnvironmentName = Environments.Development,
            ApplicationName = "Levee.LoadTests",
            ContentRootPath = AppContext.BaseDirectory,
        };
        var names = args.Scenario == "all" ? Scenarios.Keys.ToList() : [args.Scenario];
        try
        {
            foreach (var name in names)
            {
                var (identity, run) = Scenarios[name];
                // A database of its own for each: one scenario's rows never weigh on the next's.
                await using var database = await LoadDatabase.MakeAsync(args, environment, identity, stopping.Token);
                await run(database, stopping.Token);
            }
            return 0;
        }
        catch (IsolationFailed failed)
        {
            await Console.Error.WriteLineAsync(failed.Message);
            return 1;
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            await Console.Error.WriteLineAsync(e.Message);
            return 1;
        }
    }

    /// <summary>Where reports go: <c>--out</c>, or the project's results folder, read from the repository's root as the docs run it.</summary>
    public static string Out(Arguments args) => args.Out ?? Path.Combine("benchmarks", "Levee.LoadTests", "results");
}
