using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.Cli.Tests;

/// <summary>
/// What dev hands each process of the collector, which origin each web is reached at, and how the CLI and a second dev
/// of the checkout find the collector.
/// </summary>
[Collection(nameof(ProcessEnvironmentAlone))]
public sealed class DevHandoffTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-dev-handoff-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Dev.Handoff Collector = new("http://127.0.0.1:5999/", "t0ken", "l1");

    private string Project(string name, string? launchSettings = null)
    {
        var project = Path.Combine(_dir, name, $"{name}.csproj");
        Directory.CreateDirectory(Path.Combine(_dir, name, "Properties"));
        File.WriteAllText(project, "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
        if (launchSettings is not null)
        {
            File.WriteAllText(Path.Combine(_dir, name, "Properties", "launchSettings.json"), launchSettings);
        }
        return project;
    }

    /// <summary>dev's commands for a Host, a web and a Host that doesn't listen, with a shell that already holds a stale collector.</summary>
    private IReadOnlyList<(Dev.Runnable Runnable, System.Diagnostics.ProcessStartInfo Start)> Commands(Func<string, string?>? inherited = null, bool named = false)
    {
        var host = new Dev.Runnable("Host", Project("Host"), Web: false);
        var site = new Dev.Runnable("Site", Project("Site"), Web: true);
        var worker = new Dev.Runnable("Worker", Project("Worker"), Web: false, Listens: false);
        var ports = Dev.Origins(DevPorts.Assign([host, site, worker], new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(), _ => null, new Dictionary<string, int>(), _ => true, _ => null), named);
        var urls = Dev.Urls([host, site, worker], ports, new Dictionary<string, int>(), new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(), _ => null);
        return Dev.Commands([host, site, worker], ports, _dir, inherited ?? (_ => null), urls: urls, collector: Collector);
    }

    [Fact]
    public void Each_host_run_in_development_is_handed_the_collector_and_a_web_is_not()
    {
        var commands = Commands();

        foreach (var host in new[] { commands[0], commands[2] })
        {
            Assert.Equal(Collector.Url, host.Start.Environment[DevShapes.CollectorVariable]);
            Assert.Equal(DevCollector.HostCredential(Collector.Token, Collector.Launch, host.Runnable.Project), host.Start.Environment[DevShapes.TokenVariable]);
        }
        // Each its own, and never the run's token, which reaches every route of the collector.
        Assert.NotEqual(commands[0].Start.Environment[DevShapes.TokenVariable], commands[2].Start.Environment[DevShapes.TokenVariable]);
        Assert.DoesNotContain(commands, c => c.Start.Environment.TryGetValue(DevShapes.TokenVariable, out var token) && token == Collector.Token);
        Assert.False(commands[1].Start.Environment.ContainsKey(DevShapes.CollectorVariable));
        Assert.False(commands[1].Start.Environment.ContainsKey(DevShapes.TokenVariable));
    }

    [Fact]
    public void A_host_run_in_another_environment_is_handed_none_not_even_what_the_shell_holds()
    {
        var before = Environment.GetEnvironmentVariable(DevShapes.TokenVariable);
        Environment.SetEnvironmentVariable(DevShapes.TokenVariable, "stale");
        try
        {
            var commands = Commands(name => name == Dev.AspNetCoreEnvironment ? "Staging" : null);

            Assert.All(commands, c => Assert.False(c.Start.Environment.ContainsKey(DevShapes.TokenVariable)));
            Assert.All(commands, c => Assert.False(c.Start.Environment.ContainsKey(DevShapes.CollectorVariable)));
        }
        finally
        {
            Environment.SetEnvironmentVariable(DevShapes.TokenVariable, before);
        }
    }

    [Fact]
    public void The_build_an_install_and_every_other_process_dev_starts_inherit_none_of_what_the_shell_holds()
    {
        string[] handed = [DevShapes.CollectorVariable, DevShapes.TokenVariable, DevProviders.Variable, DevProviders.RecordingsVariable];
        var before = handed.Select(Environment.GetEnvironmentVariable).ToList();
        foreach (var variable in handed)
        {
            Environment.SetEnvironmentVariable(variable, "stale");
        }
        try
        {
            ProcessStartInfo[] starts = [Child.Dotnet(Dev.BuildArguments("App.slnx"), _dir), Dev.Start(["pnpm", "install"], _dir),
                DevVerbs.Opener("http://x.collector.localhost:1/launch/one")];

            Assert.All(starts, s => Assert.All(handed, v => Assert.False(s.Environment.ContainsKey(v), v)));
        }
        finally
        {
            for (var i = 0; i < handed.Length; i++)
            {
                Environment.SetEnvironmentVariable(handed[i], before[i]);
            }
        }
    }

    [Fact]
    public void The_tool_is_handed_none_of_it()
    {
        var before = Environment.GetEnvironmentVariable(DevShapes.TokenVariable);
        Environment.SetEnvironmentVariable(DevShapes.TokenVariable, "stale");
        try
        {
            var start = DevDatabase.ToolStart(Project("Tool"), "Host=127.0.0.1;Port=5432", new DevDatabase.Roles("app", null, null, null), [], build: false);

            Assert.False(start.Environment.ContainsKey(DevShapes.TokenVariable));
        }
        finally
        {
            Environment.SetEnvironmentVariable(DevShapes.TokenVariable, before);
        }
    }

    [Fact]
    public void A_launch_profile_that_sets_the_collector_refuses_the_run()
    {
        var site = new Dev.Runnable("Site", Project("Site", """
            { "profiles": { "Site": { "commandName": "Project", "environmentVariables": { "LEVEE_DEV_TOKEN": "x" } } } }
            """), Web: true);

        var refused = Assert.Throws<CliException>(() => Dev.NoProfileHandoff([site]));

        Assert.StartsWith("Site's launchSettings.json sets LEVEE_DEV_TOKEN, which dotnet levee dev alone sets", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: remove them from its environmentVariables.", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_named_origins_every_web_is_reached_at_localhost()
    {
        var commands = Commands();

        Assert.Equal("http://localhost:5101", commands[0].Start.Environment[Dev.WebVariable("Site")]);
    }

    [Fact]
    public void With_named_origins_a_web_is_reached_at_its_name_and_still_listens_on_localhost()
    {
        var commands = Commands(named: true);

        Assert.Equal("http://site.localhost:5101", commands[0].Start.Environment[Dev.WebVariable("Site")]);
        Assert.Equal("http://localhost:5100", commands[0].Start.Environment[Dev.HostVariable("Host")]);
        Assert.Equal("http://localhost:5100", commands[1].Start.Environment[Dev.PlatformVariable]);
        // Kestrel binds every interface for a name it doesn't know: the watch is told localhost.
        Assert.Equal("http://localhost:5101", commands[1].Start.ArgumentList[^1]);
    }

    [Fact]
    public void A_webs_https_stays_on_localhost_and_its_http_takes_its_name()
    {
        var site = new Dev.Runnable("Site", Project("Site"), Web: true);
        var assigned = new DevPorts.Assigned(site, 7001, DevPorts.Source.Settings) { Scheme = "https", Also = [new DevPorts.Launched("http", 5001)] };

        var at = Assert.Single(Dev.Origins([assigned], named: true));

        Assert.Equal(["https://localhost:7001", "http://site.localhost:5001"], at.Urls);
        Assert.Equal(["https://localhost:7001", "http://localhost:5001"], at.Binds);
    }

    [Fact]
    public void A_web_whose_name_is_no_dns_label_is_refused_with_named_origins()
    {
        var web = new Dev.Runnable("Site_Admin", Project("Site_Admin"), Web: true);
        var ports = DevPorts.Assign([web], new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(), _ => null, new Dictionary<string, int>(), _ => true, _ => null);

        Assert.Contains("isn't a DNS label", Assert.Throws<CliException>(() => Dev.Origins(ports, named: true)).Message, StringComparison.Ordinal);
        Assert.Single(Dev.Origins(ports, named: false));
    }

    [Fact]
    public void A_named_origin_is_remembered_so_the_tool_registers_the_same_redirect()
    {
        var site = new Dev.Runnable("Site", Project("Site"), Web: true);
        var ports = Dev.Origins(DevPorts.Assign([site], new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(), _ => null, new Dictionary<string, int>(), _ => true, _ => null), named: true);

        DevPorts.Remember(_dir, ports, [site]);

        Assert.Equal("http://site.localhost:5100", DevTool.Urls(_dir, [site])[Dev.WebVariable("Site")]);
    }

    [Fact]
    public void The_cli_without_a_dev_running_says_so_with_the_fix()
    {
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), "<Solution />");

        Assert.Equal(DevClient.NotRunning, Assert.Throws<CliException>(() => DevClient.Open(_dir)).Message);
    }

    [Fact]
    public void A_collector_file_naming_anything_but_loopback_is_never_sent_the_token()
    {
        var file = new DevCollectorFile("http://collector.example.com/", "http://x.collector.localhost:1", "t0ken", DevProcess.Current);

        Assert.Contains("isn't http on a loopback address", Assert.Throws<CliException>(() => DevClient.Http(file, TimeSpan.FromSeconds(1))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_collector_file_is_its_users_alone_and_removed_only_by_the_dev_that_wrote_it()
    {
        DevDiscovery.Publish(_dir, new DevCollectorFile("http://127.0.0.1:1/", "http://x.collector.localhost:1", "first", DevProcess.Current));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(DevDiscovery.File(_dir)));
        }
        DevDiscovery.Publish(_dir, new DevCollectorFile("http://127.0.0.1:2/", "http://x.collector.localhost:2", "second", DevProcess.Current));

        await DevDiscovery.RemoveAsync(_dir, "first", Ct);
        Assert.Equal("second", DevDiscovery.Read(_dir)!.Token);
        await DevDiscovery.RemoveAsync(_dir, "second", Ct);
        Assert.Null(DevDiscovery.Read(_dir));
    }

    [Fact]
    public async Task A_file_left_by_a_dev_that_ended_is_stale_even_where_its_pid_was_reused()
    {
        // This process's id, but a start an hour before it: another process that held the id.
        var gone = new DevProcess(Environment.ProcessId, DevProcess.Current.StartedAt.AddHours(-1));
        DevDiscovery.Publish(_dir, new DevCollectorFile("http://127.0.0.1:1/", "http://x.collector.localhost:1", "t0ken", gone));

        Assert.Null(await DevDiscovery.LiveAsync(_dir, Ct));
    }

    [Fact]
    public async Task A_file_whose_dev_runs_but_whose_collector_does_not_answer_is_refused_never_replaced()
    {
        DevDiscovery.Publish(_dir, new DevCollectorFile("http://127.0.0.1:9/", "http://x.collector.localhost:9", "t0ken", DevProcess.Current));

        Assert.Contains("doesn't answer", (await Assert.ThrowsAsync<CliException>(() => DevDiscovery.LiveAsync(_dir, Ct))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_dev_of_the_checkout_joins_the_first_ones_collector_and_leaves_it()
    {
        File.WriteAllText(Path.Combine(_dir, "App.slnx"), "<Solution />");
        var site = new Dev.Runnable("Site", Project("Site"), Web: true);
        var host = new Dev.Runnable("Host", Project("Host"), Web: false);
        var worker = new Dev.Runnable("Worker", Project("Worker"), Web: false, Listens: false);
        var first = Dev.Launch([host], [], _ => null);
        var second = Dev.Launch([site, worker], [], _ => null);

        await using (var owner = await Dev.Collecting.StartAsync(_dir, first, Ct))
        {
            string? credential;
            await using (var joined = await Dev.Collecting.StartAsync(_dir, second, Ct))
            {
                Assert.Equal((owner.Handoff.Url, owner.Handoff.Token), (joined.Handoff.Url, joined.Handoff.Token));
                using var client = DevClient.Open(_dir);
                var run = await client.GetAsync("/run", Ct);
                Assert.Contains("\"Site\"", run, StringComparison.Ordinal);
                Assert.Contains("\"Host\"", run, StringComparison.Ordinal);
                // What the joined dev hands its Host, from the run's token it read, the collector takes from that Host.
                credential = Handed(worker, joined.Handoff);
                Assert.Equal(HttpStatusCode.Accepted, await IngestAsync(owner.Handoff.Url, credential));
                Assert.Equal(HttpStatusCode.Accepted, await IngestAsync(owner.Handoff.Url, Handed(host, owner.Handoff)));
            }
            using var after = DevClient.Open(_dir);
            Assert.DoesNotContain("\"Site\"", await after.GetAsync("/run", Ct), StringComparison.Ordinal);
            // A launch that left takes its Hosts' credentials with it, and leaves the rest's.
            Assert.Equal(HttpStatusCode.Unauthorized, await IngestAsync(owner.Handoff.Url, credential));
            Assert.Equal(HttpStatusCode.Accepted, await IngestAsync(owner.Handoff.Url, Handed(host, owner.Handoff)));
        }
        Assert.Null(DevDiscovery.Read(_dir));
    }

    [Fact]
    public async Task A_dev_joins_no_collector_of_a_tool_that_takes_the_runs_token_from_its_Hosts_and_leaves_it_at_once()
    {
        // An earlier tool's collector: it takes a launch and says nothing of its Hosts' credentials.
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        await using var earlier = builder.Build();
        List<string> asked = [];
        earlier.MapGet("/health", () => Results.Json(new { ok = true }));
        earlier.MapPost("/run/launches", () =>
        {
            asked.Add("joined");
            return Results.Json(new { id = "x" });
        });
        earlier.MapDelete("/run/launches/{id}", (string id) =>
        {
            asked.Add("left");
            return Results.NoContent();
        });
        await earlier.StartAsync(Ct);
        var url = earlier.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single() + "/";
        DevDiscovery.Publish(_dir, new DevCollectorFile(url, "http://x.collector.localhost:9", "t0ken", DevProcess.Current));

        var refused = await Assert.ThrowsAsync<CliException>(() => Dev.Collecting.StartAsync(_dir, Dev.Launch([new Dev.Runnable("Host", Project("Host"), Web: false)], [], _ => null), Ct));

        Assert.Equal(DevCollector.EarlierTool, refused.Message);
        Assert.Equal(["joined", "left"], asked);
    }

    [Fact]
    public async Task Two_devs_started_together_run_one_collector()
    {
        var host = new Dev.Runnable("Host", Project("Host"), Web: false);

        var both = await Task.WhenAll(Dev.Collecting.StartAsync(_dir, Dev.Launch([host], [], _ => null), Ct), Dev.Collecting.StartAsync(_dir, Dev.Launch([host], [], _ => null), Ct));
        try
        {
            Assert.Equal((both[0].Handoff.Url, both[0].Handoff.Token), (both[1].Handoff.Url, both[1].Handoff.Token));
        }
        finally
        {
            // The one that joined leaves first, as its collector would still be there to leave.
            foreach (var each in both.OrderBy(b => b.Said.StartsWith("Collector: the one", StringComparison.Ordinal) ? 0 : 1))
            {
                await each.DisposeAsync();
            }
        }
    }

    /// <summary>The token dev hands a runnable's process: what its watch starts it with.</summary>
    private static string? Handed(Dev.Runnable runnable, Dev.Handoff handoff)
    {
        var start = new ProcessStartInfo("dotnet");
        Dev.Hand(start, runnable, _ => null, handoff);
        return start.Environment[DevShapes.TokenVariable];
    }

    private static async Task<HttpStatusCode> IngestAsync(string collector, string? credential)
    {
        using var http = new HttpClient { BaseAddress = new Uri(collector) };
        using var request = new HttpRequestMessage(HttpMethod.Post, DevShapes.TracesIngest.TrimStart('/')) { Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", credential);
        using var response = await http.SendAsync(request, Ct);
        return response.StatusCode;
    }
}
