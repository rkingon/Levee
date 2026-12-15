using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Levee.Web.Vite;

/// <summary>Where Vite's dev server listens: the configured port, or a free one picked once.</summary>
internal sealed class ViteEndpoint(IOptions<LeveeWebOptions> options)
{
    private readonly Lazy<int> _port = new(() => options.Value.VitePort > 0 ? options.Value.VitePort : FreePort());

    public int Port => _port.Value;

    public Uri Url => new($"http://127.0.0.1:{Port.ToString(CultureInfo.InvariantCulture)}");

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

/// <summary>
/// Development only: runs the web's Vite for as long as the host runs, so <c>dotnet watch</c> is the one command. When the
/// web has no Vite installed it installs with its lockfile's manager, where the lockfile is (a workspace's root);
/// it logs Vite's output as the host's, and kills its whole tree on stop. Vite also exits when the host's pid does
/// (levee()), so a host killed hard leaves none behind. Never under a test server.
/// </summary>
internal sealed partial class ViteDevServer(IOptions<LeveeWebOptions> options, IWebHostEnvironment environment, IServer server, ViteEndpoint endpoint,
    ILogger<ViteDevServer> log) : IHostedService, IDisposable
{
    private Process? _vite;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!environment.IsDevelopment() || !settings.RunVite || IsTestServer(server))
        {
            return;
        }
        // A host dotnet watch restarted may still be letting go of the port its Vite had.
        for (var i = 0; i < 20 && await ListeningAsync(endpoint.Port, cancellationToken); i++)
        {
            await Task.Delay(100, cancellationToken);
        }
        if (await ListeningAsync(endpoint.Port, cancellationToken))
        {
            LogReusing(log, endpoint.Url);
            return;
        }
        var ui = Path.GetFullPath(Path.Combine(environment.ContentRootPath, settings.Ui));
        if (!File.Exists(Path.Combine(ui, "package.json")))
        {
            throw new InvalidOperationException(WebChecks.UiMissing.Format(ui));
        }
        var (_, problem) = await Node.VersionAsync(cancellationToken);
        if (problem is not null)
        {
            throw new InvalidOperationException(problem);
        }
        var manager = PackageManager.Of(ui);
        if (manager.Vite(ui) is null)
        {
            var command = manager.Command(PackageManager.Runs) ?? throw new InvalidOperationException(WebChecks.PnpmMissing.Format(Path.Combine(manager.Root, manager.Lockfile)));
            LogInstalling(log, ui, manager.Name, manager.Root);
            using var install = Run(command[0], [.. command.Skip(1), .. PackageManager.Install], manager.Root, PackageManager.Variables);
            await install.WaitForExitAsync(cancellationToken);
            if (install.ExitCode != 0)
            {
                throw new InvalidOperationException(WebChecks.InstallFailed.Format($"{string.Join(' ', command)} {string.Join(' ', PackageManager.Install)}", manager.Root,
                    Node.Describe(install.ExitCode), manager.Lockfile));
            }
        }
        var vite = manager.Vite(ui) ?? throw new InvalidOperationException(WebChecks.ViteNotInstalled.Format(ui, manager.Name));
        _vite = Run("node", [vite, "--port", endpoint.Port.ToString(CultureInfo.InvariantCulture), "--strictPort"], ui, new Dictionary<string, string>
        {
            ["LEVEE_VITE_PORT"] = endpoint.Port.ToString(CultureInfo.InvariantCulture),
            ["LEVEE_HOST_PID"] = Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
            ["LEVEE_VITE_BASE"] = settings.Paths.DevelopmentAssets + "/",
        });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.ViteStartTimeout);
        try
        {
            while (!await ListeningAsync(endpoint.Port, timeout.Token))
            {
                if (_vite.HasExited)
                {
                    throw new InvalidOperationException(WebChecks.ViteExited.Format(Node.Describe(_vite.ExitCode), endpoint.Url, ui, Path.GetRelativePath(ui, vite)));
                }
                await Task.Delay(100, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Kill();
            throw new InvalidOperationException(WebChecks.ViteSlow.Format(endpoint.Url, settings.ViteStartTimeout));
        }
        LogReady(log, endpoint.Url);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Kill();
        return Task.CompletedTask;
    }

    public void Dispose() => Kill();

    /// <summary>A test's in-memory server: its pages still link Vite's, which nothing serves.</summary>
    internal static bool IsTestServer(IServer server) => server.GetType().FullName == "Microsoft.AspNetCore.TestHost.TestServer";

    private void Kill()
    {
        var vite = Interlocked.Exchange(ref _vite, null);
        if (vite is null)
        {
            return;
        }
        try
        {
            if (!vite.HasExited)
            {
                vite.Kill(entireProcessTree: true);
                vite.WaitForExit(TimeSpan.FromSeconds(5));
            }
        }
        catch (InvalidOperationException)
        {
        }
        vite.Dispose();
    }

    private Process Run(string file, IEnumerable<string> arguments, string directory, IReadOnlyDictionary<string, string> environmentVariables)
    {
        var info = Node.Command(file, arguments, directory);
        foreach (var (key, value) in environmentVariables)
        {
            info.Environment[key] = value;
        }
        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => Forward(e.Data, LogLevel.Information);
        process.ErrorDataReceived += (_, e) => Forward(e.Data, LogLevel.Warning);
        process.Start();
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private void Forward(string? line, LogLevel level)
    {
        var text = line is null ? "" : Ansi().Replace(line, "").Trim();
        if (text.Length > 0)
        {
            LogVite(log, level, text);
        }
    }

    private static async Task<bool> ListeningAsync(int port, CancellationToken ct)
    {
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, port, ct);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]")]
    private static partial Regex Ansi();

    [LoggerMessage(1, LogLevel.Information, "Vite is already listening on {Url}; the host proxies it")]
    private static partial void LogReusing(ILogger log, Uri url);

    [LoggerMessage(2, LogLevel.Information, "{Ui} has no Vite installed: installing with {Manager} in {Root}")]
    private static partial void LogInstalling(ILogger log, string ui, string manager, string root);

    [LoggerMessage(3, LogLevel.Information, "Vite is listening on {Url}, proxied at the host's own origin")]
    private static partial void LogReady(ILogger log, Uri url);

    [LoggerMessage(EventId = 4, Message = "{Vite}")]
    private static partial void LogVite(ILogger log, LogLevel level, string vite);
}
