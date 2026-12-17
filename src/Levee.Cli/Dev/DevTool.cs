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
        var root = DevDatabase.Root(workingDirectory);
        var app = DevDatabase.Read(root);
        var tool = app.Tools switch
        {
            [var only] => only,
            [] => throw new CliException("The app's solution lists no Tool project (<LeveeRole>Tool</LeveeRole>), the process that runs as the database's owner. "
                + "Fix: dotnet levee new --tool writes one, as src/<YourApp>.Tool; add it to the app's solution."),
            _ => throw new CliException(DevDatabase.SeveralTools(app.Tools)),
        };
        var all = await DevDatabase.EvaluatedAsync(await DevDatabase.SigningAsync(Dev.Find(root), ct), ct);
        Dev.OneKeyPerName(all);
        app = app with { Drains = all.Any(r => r.Drains) };
        var given = DevDatabase.Unset(all, app.Jobs, Environment.GetEnvironmentVariable, app.Drains);
        if (given.Count == 0)
        {
            throw new CliException("No Host of the app runs on dev's database: each names a server of its own (Postgres:Host, or a login's own Host or Port), or none runs in Development. "
                + "Fix: run the Tool with that database's owner settings (Postgres__Logins__owner__Username and __Password, with the server's).");
        }
        var roles = DevDatabase.Named(given.Keys, app.Jobs, Environment.GetEnvironmentVariable, app.Drains);
        var names = DevDatabase.For(root);
        var image = await DevDatabase.ImageAsync(given.Keys, ct);
        var remembered = DevPorts.Remembered(root).TryGetValue(names.Container, out var last) ? last : (int?)null;
        var started = await DevDatabase.StartKeptAsync(new DevDatabase.Cli(), names, image, refused => DevDatabase.Port(remembered, refused, DevPorts.Free), ct);
        DevPorts.Remember(root, names.Container, started.Port);
        var urls = Urls(root, all);
        var owner = DevDatabase.Connection(names, started.Port);
        await DevDatabase.KeptAsync(new DevDatabase.Npgsql(owner), roles, app.ToolDrains, names, ct);

        var name = Path.GetFileNameWithoutExtension(tool);
        // A build within the build's time; the Tool itself runs as long as it likes, stopped with this command (Ctrl+C, a kill).
        var built = await Child.RunAsync(Child.Dotnet(["build", tool, "-nologo", "-v:q", .. Child.NoBuildServers], Path.GetDirectoryName(tool)), Child.Build, ct);
        if (built.Code != 0)
        {
            throw new CliException($"{name}'s build failed (exit {built.Code.ToString(CultureInfo.InvariantCulture)}):\n{built.Said.TrimEnd()}\nFix: correct what it says, then run dotnet levee dev tool again.");
        }
        await output.WriteLineAsync($"{name}, as {names.Container}'s owner ({DevDatabase.Owner}) on 127.0.0.1:{started.Port.ToString(CultureInfo.InvariantCulture)}, "
            + $"in Development, with the Hosts' logins ({string.Join(", ", roles.All)}):");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var signals = Dev.Signals(stop, error);
        // Its output is its own, as it writes it; nothing's kept, and a stop never repeats what it was given (a secret).
        try
        {
            var ran = await Child.RunAsync(DevDatabase.ToolStart(tool, owner, roles, forwarded, build: false, urls), Timeout.InfiniteTimeSpan, stop.Token,
                line => Say(output, line), line => Say(error, line), keep: false, shown: $"dotnet run --project {tool}");
            return ran.Code;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Stopped, with everything it started: as a shell reports an interrupted command.
            return 130;
        }
    }

    /// <summary>Each web's and listening Host's URL, none of them run here: where dev last gave it, which a verb registering a web's redirects must match.</summary>
    internal static IReadOnlyDictionary<string, string> Urls(string root, IReadOnlyList<Dev.Runnable> all) =>
        Dev.Urls(all, [], DevPorts.Remembered(root), DevPorts.RememberedUrls(root), DevPorts.Settings);

    private static void Say(TextWriter writer, string line)
    {
        lock (writer)
        {
            writer.WriteLine(line);
        }
    }
}
