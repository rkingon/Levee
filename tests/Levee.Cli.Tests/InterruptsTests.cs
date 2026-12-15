using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Levee.Cli.Tests;

/// <summary>
/// The tool started in the background by a shell without job control, which hands it SIGINT ignored: SIGINT still stops
/// it, as it does a run at a terminal, so <c>dotnet levee dev &amp;</c> isn't left for SIGTERM alone.
/// </summary>
public sealed class InterruptsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("levee-interrupts-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact(Timeout = 60_000)]
    public async Task A_tool_handed_sigint_ignored_still_stops_on_it()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "SIGINT is Unix's.");
        var ct = TestContext.Current.CancellationToken;
        // A collector that takes the connection and never answers: the tool waits on it until its own 10 seconds pass.
        using var collector = new TcpListener(IPAddress.Loopback, 0);
        collector.Start();
        var port = ((IPEndPoint)collector.LocalEndpoint).Port;
        File.WriteAllText(Path.Combine(_root, "App.slnx"), "<Solution />");
        DevDiscovery.Publish(_root, new DevCollectorFile($"http://127.0.0.1:{port}/", $"http://x.collector.localhost:{port}", "t0ken", DevProcess.Current));
        var accepting = collector.AcceptSocketAsync(ct).AsTask();
        var pid = 0;

        var running = Processes.RunAsync(new ProcessStartInfo("sh", ["-c", $"trap '' INT; exec dotnet exec '{typeof(Cli).Assembly.Location}' dev ui"]) { WorkingDirectory = _root },
            TimeSpan.FromSeconds(50), ct, started: p => pid = p);
        using var waiting = await accepting;
        using (var kill = Process.Start("kill", ["-INT", pid.ToString(System.Globalization.CultureInfo.InvariantCulture)]))
        {
            await kill.WaitForExitAsync(ct);
        }
        var (code, said) = await running;

        // 128 + SIGINT: ended by the signal, not by its own timeout's exit 1, so a handler dev registers for it is reached too.
        Assert.True(code == 130, $"exit {code}: {said}");
    }
}
