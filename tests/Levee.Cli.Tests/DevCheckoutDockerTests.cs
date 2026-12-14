using Npgsql;

namespace Levee.Cli.Tests;

/// <summary>
/// Two checkouts of one app, on the machine's Docker: each its own database, side by side, one stopped and started again
/// with its data, one reset, and one pruned once its directory is gone, the other's data kept through all of it.
/// </summary>
public sealed class DevCheckoutDockerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-dev-checkouts-").FullName;

    // Its own app name, so its containers and volumes are no other run's.
    private readonly string _app = $"Acme.Checkouts{Guid.NewGuid().ToString("N")[..8]}";

    private readonly List<DevDatabase.Names> _made = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var names in _made)
        {
            foreach (var args in new[] { new[] { "rm", "--force", "--volumes", names.Container }, ["volume", "rm", "--force", names.Volume] })
            {
                using var docker = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("docker", args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
                docker.WaitForExit(TimeSpan.FromMinutes(1));
            }
        }
        Directory.Delete(_dir, recursive: true);
    }

    private DevDatabase.Names Checkout(string name)
    {
        var root = Path.Combine(_dir, name);
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, $"{_app}.slnx"), "<Solution />");
        var names = DevDatabase.For(DevDatabase.Root(root));
        _made.Add(names);
        return names;
    }

    private static Task<DevDatabase.Started> Start(DevDatabase.Names names, bool reset = false) =>
        DevDatabase.StartAsync(new DevDatabase.Cli(), names, DevDatabase.DefaultImage, reset, refused => DevDatabase.Port(null, refused, DevPorts.Free), Ct);

    private static async Task<string?> Marker(DevDatabase.Names names, int port, string? write = null)
    {
        var owner = DevDatabase.Connection(names, port);
        await new DevDatabase.Npgsql(owner).ReadyAsync(Ct);
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var exists = new NpgsqlCommand("select to_regclass('checkout_marker') is not null", connection);
        if (write is null && !(bool)(await exists.ExecuteScalarAsync(Ct))!)
        {
            return null;
        }
        await using var command = new NpgsqlCommand(write is null ? "select marker from checkout_marker"
            : $"create table checkout_marker (marker text); insert into checkout_marker values ('{write}')", connection);
        return await command.ExecuteScalarAsync(Ct) as string;
    }

    [Fact(Timeout = 10 * 60_000)]
    public async Task Two_checkouts_of_one_app_keep_their_own_databases_through_down_reset_and_prune()
    {
        if (ScaffoldDevTests.Docker() is { } why)
        {
            Assert.Skip($"dev makes each checkout's database in Docker: {why}.");
        }
        var a = Checkout("main");
        var b = Checkout("feature");
        Assert.NotEqual(a.Container, b.Container);

        var started = await Task.WhenAll(Start(a), Start(b));
        Assert.NotEqual(started[0].Port, started[1].Port);
        await Marker(a, started[0].Port, write: "a");
        await Marker(b, started[1].Port, write: "b");
        Assert.Equal(("a", "b"), (await Marker(a, started[0].Port), await Marker(b, started[1].Port)));

        Assert.EndsWith("stopped, its data kept: dotnet levee dev starts it again.", await DevDatabase.DownAsync(new DevDatabase.Cli(), b, Ct), StringComparison.Ordinal);
        Assert.StartsWith("Nothing to prune", (await DevDatabase.PruneAsync(new DevDatabase.Cli(), a, DevDatabase.Gone, Ct))[0], StringComparison.Ordinal);
        var again = await Start(b);
        // Started on its port, or made again on another where anything on this machine took that port meanwhile: its data kept either way.
        Assert.Matches("^(started|made again on [0-9]+, its data kept, since [0-9]+ was taken)$", again.Did);
        Assert.NotEqual(started[0].Port, again.Port);
        Assert.Equal("b", await Marker(b, again.Port));

        var reset = await Start(a, reset: true);
        Assert.Equal("made afresh", reset.Did);
        Assert.Null(await Marker(a, reset.Port));
        Assert.Equal("b", await Marker(b, again.Port));

        Directory.Delete(a.Checkout, recursive: true);
        var pruned = await DevDatabase.PruneAsync(new DevDatabase.Cli(), b, DevDatabase.Gone, Ct);
        Assert.Equal([$"Removed {a.Container}, the container of {a.Checkout}, which is gone.", $"Removed {a.Volume}, the data of {a.Checkout}, which is gone."], pruned);
        Assert.Equal("b", await Marker(b, again.Port));
    }
}
