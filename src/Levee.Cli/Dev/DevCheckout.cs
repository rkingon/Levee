namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee dev down</c> and <c>dotnet levee dev prune</c>: what dev made for a checkout, stopped or removed, by the
/// checkout's identity dev and dev tool use (<see cref="DevDatabase.For(string)"/>).
/// </summary>
internal static class DevCheckout
{
    public static async Task<int> DownAsync(Args args, string workingDirectory, TextWriter output, CancellationToken ct)
    {
        Alone(args, "down");
        await output.WriteLineAsync(await DevDatabase.DownAsync(new DevDatabase.Cli(), DevDatabase.For(DevDatabase.Root(workingDirectory)), ct));
        return 0;
    }

    public static async Task<int> PruneAsync(Args args, string workingDirectory, TextWriter output, CancellationToken ct)
    {
        Alone(args, "prune");
        foreach (var line in await DevDatabase.PruneAsync(new DevDatabase.Cli(), DevDatabase.For(DevDatabase.Root(workingDirectory)), DevDatabase.Gone, ct))
        {
            await output.WriteLineAsync(line);
        }
        return 0;
    }

    private static void Alone(Args args, string verb)
    {
        if (args.Positionals(1) is { Count: > 0 } stray)
        {
            throw new CliException($"dotnet levee dev {verb} takes no argument, and was given {string.Join(' ', stray)}: it acts on the checkout it's run in. "
                + $"Fix: run dotnet levee dev {verb} in that checkout.");
        }
    }
}
