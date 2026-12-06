using System.Globalization;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee dev tool -- &lt;args&gt;</c>: the app's Tool run as <c>dev</c> runs it, against the database dev made, as its
/// owner with the Hosts' logins, in Development, from its own directory, so a verb of the Tool's (registering a client,
/// a seed of a developer's own) runs by hand with the settings it runs with under dev, none of them typed.
/// </summary>
internal static class DevTool
{
    public static async Task<int> RunAsync(Args args, IReadOnlyList<string> forwarded, string workingDirectory, TextWriter output, TextWriter error, CancellationToken ct)
    {
        if (args.Positionals(1) is { Count: > 0 } stray)
        {
            throw new CliException($"dotnet levee dev tool passes the Tool what follows --, and {string.Join(' ', stray)} came before it. "
                + $"Fix: dotnet levee dev tool -- {string.Join(' ', stray)}.");
        }
        var root = Check.RealPath(Files.AppRoot(workingDirectory));
        var app = DevDatabase.Read(root);
        var tool = app.Tools switch
        {
            [var only] => only,
            [] => throw new CliException("The app's solution lists no Tool project (<LeveeRole>Tool</LeveeRole>), the process that runs as the database's owner. "
                + "Fix: dotnet levee new --tool writes one, as src/<YourApp>.Tool; add it to the app's solution."),
            _ => throw new CliException(DevDatabase.SeveralTools(app.Tools)),
        };
        var given = DevDatabase.Unset(Dev.Find(root), app.Jobs, Environment.GetEnvironmentVariable);
        if (given.Count == 0)
        {
            throw new CliException("No Host of the app runs on dev's database: each names a Postgres:Host of its own, or none runs in Development. "
                + "Fix: run the Tool with that database's owner settings (Postgres__Logins__owner__Username and __Password, with the server's).");
        }
        var roles = DevDatabase.Named(given.Keys, app.Jobs, Environment.GetEnvironmentVariable);
        var names = DevDatabase.For(app.Name);
        var remembered = DevPorts.Remembered(root).TryGetValue(names.Container, out var last) ? last : (int?)null;
        var started = await DevDatabase.StartKeptAsync(new DevDatabase.Cli(), names, moved => DevDatabase.Port(moved ?? remembered, [], DevPorts.Free), ct);
        DevPorts.Remember(root, names.Container, started.Port);
        var owner = DevDatabase.Connection(names, started.Port);
        await DevDatabase.KeptAsync(new DevDatabase.Npgsql(owner), roles, names, ct);

        var name = Path.GetFileNameWithoutExtension(tool);
        await output.WriteLineAsync($"{name}, as {names.Container}'s owner ({DevDatabase.Owner}) on 127.0.0.1:{started.Port.ToString(CultureInfo.InvariantCulture)}, "
            + $"in Development, with the Hosts' logins ({string.Join(", ", roles.All)}):");
        // Its output is its own, as it writes it; nothing's kept, and a stop never repeats what it was given (a secret).
        var ran = await Child.RunAsync(DevDatabase.ToolStart(tool, owner, roles, forwarded, build: true), Timeout.InfiniteTimeSpan, ct,
            line => Say(output, line), line => Say(error, line), keep: false, shown: $"dotnet run --project {tool}");
        return ran.Code;
    }

    private static void Say(TextWriter writer, string line)
    {
        lock (writer)
        {
            writer.WriteLine(line);
        }
    }
}
