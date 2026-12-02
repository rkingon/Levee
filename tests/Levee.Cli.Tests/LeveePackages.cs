namespace Levee.Cli.Tests;

/// <summary>
/// Levee's packages packed from this build once per run, at a version no restore has seen (valid beside any release's, so
/// no cache holds a stale build of it), for every scaffold test to restore from. Each restores into its own folder, so they
/// share the feed and run side by side; a pack per test, one after another, was most of the suite's time on a runner.
/// </summary>
internal static class LeveePackages
{
#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    // Not the first caller's token: its cancellation would fail every test waiting on the same pack.
    private static readonly Lazy<Task<(string Feed, string Version)>> Packed = new(() => PackAsync(CancellationToken.None));

    /// <summary>
    /// The feed and its version, packed by the first test to ask. The pack reads Levee's projects' outputs, so a test that
    /// builds those projects waits on it first.
    /// </summary>
    public static Task<(string Feed, string Version)> PackedAsync(TimeSpan limit, CancellationToken ct) => Packed.Value.WaitAsync(limit, ct);

    private static async Task<(string Feed, string Version)> PackAsync(CancellationToken ct)
    {
        var dir = Directory.CreateTempSubdirectory("levee-packages-").FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Directory.Delete(dir, recursive: true);
        var version = $"0.0.0-scaffold-{Guid.NewGuid():N}";
        var feed = Path.Combine(dir, "feed");
        // Under the waiters' own limit, so a stall fails with what the pack said rather than a bare timeout.
        var pack = await Processes.DotnetAsync(Repo(), ["pack", "Levee.slnx", "-c", Configuration, "--no-build", $"-p:Version={version}", "-o", feed,
            "-nologo", "-v:q", "-nodeReuse:false", "--disable-build-servers"], TimeSpan.FromMinutes(3), ct);
        Assert.True(pack.Code == 0, pack.Output);
        return (feed, version);
    }

    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Levee.slnx")))
        {
            dir = dir.Parent;
        }
        return dir.FullName;
    }
}
