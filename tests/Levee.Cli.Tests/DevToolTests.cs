namespace Levee.Cli.Tests;

/// <summary>
/// <c>dotnet levee dev tool -- &lt;args&gt;</c>: what's the Tool's to read and what's the CLI's, the Tool run as dev runs it, and
/// the database it refuses to run against, over a Docker and a Postgres that are fakes.
/// </summary>
public sealed class DevToolTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-dev-tool-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DevDatabase.Names Names = DevDatabase.For("Acme.Desk", "/work/acme-desk", "this-machine");

    [Fact]
    public void What_follows_its_dashes_is_the_Tools_as_given_and_no_other_commands_dashes_are_split()
    {
        var (own, forwarded) = Cli.Forwarding(["dev", "tool", "--", "integration", "--help", "a b", "--"]);
        Assert.Equal(["dev", "tool"], own);
        Assert.Equal(["integration", "--help", "a b", "--"], forwarded);
        // A summary of "--" is the summary's.
        string[] summary = ["generate", "operation", "notes.add", "AddNote", "--summary", "--"];
        Assert.Equal(summary, Cli.Forwarding(summary).Own);
        Assert.Empty(Cli.Forwarding(summary).Forwarded);
        Assert.Empty(Cli.Forwarding(["dev", "--", "x"]).Forwarded);
    }

    [Fact]
    public async Task Help_before_the_dashes_is_dev_tools_and_after_them_the_Tools()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var help = await Cli.RunAsync(["dev", "tool", "--help"], output, error, _dir, ct: Ct);
        var forwarded = await Cli.RunAsync(["dev", "tool", "--", "--help"], output, error, _dir, ct: Ct);

        Assert.Equal((0, 1), (help, forwarded));
        Assert.Contains("dotnet levee dev tool [-- ARG...]", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet levee dev [NAME...]", output.ToString(), StringComparison.Ordinal);
        // Run, not helped: outside an app it's refused as dev tool is.
        Assert.Contains("No solution at or above", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_comes_before_the_dashes_is_refused_with_where_it_goes()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await Cli.RunAsync(["dev", "tool", "integration", "acme"], output, error, _dir, ct: Ct);

        Assert.Equal(1, code);
        Assert.Contains("Fix: dotnet levee dev tool -- integration acme.", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_Tool_is_built_and_run_from_its_directory_as_the_owner_with_the_Hosts_logins_and_what_it_was_given()
    {
        const string tool = "/app/src/Acme.Desk.Tool/Acme.Desk.Tool.csproj";
        var connection = DevDatabase.Connection(Names, 5433);

        var start = DevDatabase.ToolStart(tool, connection, new DevDatabase.Roles("desk_app", "desk_jobs"), ["integration", "a b"], build: true);

        Assert.Equal(["run", "--project", tool, "--no-launch-profile", "--", "integration", "a b"], start.ArgumentList);
        Assert.Equal("/app/src/Acme.Desk.Tool", start.WorkingDirectory);
        Assert.Equal(("postgres", "levee", "desk_app", "desk_jobs", "Development"),
            (start.Environment["Postgres__Logins__owner__Username"], start.Environment["Postgres__Logins__owner__Password"],
                start.Environment["Postgres__Logins__app__Username"], start.Environment["Postgres__Logins__jobs__Username"], start.Environment["DOTNET_ENVIRONMENT"]));
    }

    [Fact]
    public void The_Tool_runs_in_Development_whatever_spelling_of_its_environment_it_would_inherit()
    {
        var start = DevDatabase.ToolStart("/app/src/Acme.Desk.Tool/Acme.Desk.Tool.csproj", DevDatabase.Connection(Names, 5433), new DevDatabase.Roles("app", null), [],
            build: false, inherits: new Dictionary<string, string> { ["DOTNET_environment"] = "Production", ["dotnet_environment"] = "Staging", ["HOME"] = "/home/dev" });

        Assert.Equal([(Dev.DotnetEnvironment, (string?)Dev.Development)],
            start.Environment.Where(v => string.Equals(v.Key, Dev.DotnetEnvironment, StringComparison.OrdinalIgnoreCase)).Select(v => (v.Key, v.Value)));
        Assert.Equal("/home/dev", start.Environment["HOME"]);
    }

    [Fact]
    public async Task By_hand_the_Tool_is_given_each_webs_and_Hosts_url_where_dev_last_ran_it_over_its_launch_settings()
    {
        Assert.Equal(0, await Cli.RunAsync(["new", "Acme.Billing", "--web", "Site", "--no-build"], new StringWriter(), new StringWriter(), _dir, ct: Ct));
        var root = Path.Combine(_dir, "Acme.Billing");
        var settings = Directory.GetFiles(root, "launchSettings.json", SearchOption.AllDirectories).Single(f => f.Contains("Acme.Billing.Site", StringComparison.Ordinal));
        File.WriteAllText(settings, File.ReadAllText(settings).Replace("http://127.0.0.1:0", "http://127.0.0.1:5101", StringComparison.Ordinal));
        var all = Dev.Find(root);

        Assert.Equal("http://localhost:5101", DevTool.Urls(root, all)[Dev.WebVariable("Site")]);
        // Run last with --port Site=5300: a verb registering its redirects matches the web dev still runs.
        var site = all.Single(r => r.Web);
        DevPorts.Remember(root, [new DevPorts.Assigned(site, 5300, DevPorts.Source.Flag), new DevPorts.Assigned(all.Single(r => !r.Web), 5200, DevPorts.Source.Chosen)]);
        var start = DevDatabase.ToolStart("/app/src/Acme.Billing.Tool/Acme.Billing.Tool.csproj", DevDatabase.Connection(Names, 5433), new DevDatabase.Roles("app", "jobs"), [],
            build: false, DevTool.Urls(root, all));

        Assert.Equal(("http://localhost:5300", "http://localhost:5200"), (start.Environment["Levee__Webs__Site"], start.Environment["Levee__Hosts__Host"]));
    }

    [Fact]
    public async Task A_database_dev_hasnt_made_is_refused_never_made_and_a_stopped_one_is_started()
    {
        var none = new FakeDocker();
        var stopped = new FakeDocker();
        await DevDatabase.StartAsync(stopped, Names, DevDatabase.DefaultImage, reset: false, _ => 5440, Ct);
        stopped.Containers[Names.Container].Running = false;

        var refused = await Assert.ThrowsAsync<CliException>(() => DevDatabase.StartKeptAsync(none, Names, DevDatabase.DefaultImage, _ => 5433, Ct));
        var started = await DevDatabase.StartKeptAsync(stopped, Names, DevDatabase.DefaultImage, _ => 5433, Ct);

        Assert.Equal($"There's no {Names.Container}: dotnet levee dev hasn't made this checkout's database yet. Fix: run dotnet levee dev first, which makes it and runs the Tool's owner setup.",
            refused.Message);
        Assert.DoesNotContain(none.Ran, r => r.StartsWith("run ", StringComparison.Ordinal) || r.StartsWith("volume create", StringComparison.Ordinal));
        Assert.Equal(new DevDatabase.Started(5440, "started"), started);
    }

    private sealed class Owner(OwnerState state) : DevDatabase.IOwner
    {
        public Task ReadyAsync(CancellationToken ct) => Task.CompletedTask;

        public Task<OwnerState> StateAsync(CancellationToken ct) => Task.FromResult(state);

        public Task ExecuteAsync(string sql, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<string>> UnheldAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private static readonly DevDatabase.Roles Custom = new("desk_app", "desk_jobs");

    [Fact]
    public async Task A_database_dev_hasnt_set_up_or_granted_to_the_Hosts_roles_is_refused_with_dev_first()
    {
        var empty = OwnerState.Empty;
        var ungranted = OwnerState.Empty with { LeveeSchema = true };
        var elsewhere = OwnerState.Empty with { LeveeSchema = true, Runtime = "app", Worker = "jobs", Enqueues = true };
        var ready = OwnerState.Empty with { LeveeSchema = true, Runtime = "desk_app", Worker = "desk_jobs", Enqueues = true };

        var refusedEmpty = await Assert.ThrowsAsync<CliException>(() => DevDatabase.KeptAsync(new Owner(empty), Custom, DevDatabase.ToolDrains.None, Names, Ct));
        var refusedUngranted = await Assert.ThrowsAsync<CliException>(() => DevDatabase.KeptAsync(new Owner(ungranted), Custom, DevDatabase.ToolDrains.None, Names, Ct));
        var refusedElsewhere = await Assert.ThrowsAsync<CliException>(() => DevDatabase.KeptAsync(new Owner(elsewhere), Custom, DevDatabase.ToolDrains.None, Names, Ct));
        await DevDatabase.KeptAsync(new Owner(ready), Custom, DevDatabase.ToolDrains.None, Names, Ct);

        Assert.Equal($"{Names.Container} isn't set up for the roles the Hosts name (desk_app, desk_jobs): Levee's schema isn't there. "
            + "Fix: run dotnet levee dev first, which sets it up as the owner and grants them.", refusedEmpty.Message);
        Assert.Contains(": they aren't granted it. Fix: run dotnet levee dev first", refusedUngranted.Message, StringComparison.Ordinal);
        Assert.StartsWith("The database dev keeps is granted to app as the app's role and jobs as the jobs role", refusedElsewhere.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Under_dev_the_Tools_lines_are_shown_as_it_runs_and_its_failure_points_at_them()
    {
        var app = new DevDatabase.App("Acme.Desk", Jobs: false, ["/app/src/Acme.Desk.Tool/Acme.Desk.Tool.csproj"], [], DotnetEf: false, ToolMakesLeveeSchema: true);
        var shown = new List<string>();

        var refused = await Assert.ThrowsAsync<CliException>(() => DevDatabase.ProvisionAsync(app, new DevDatabase.Roles("app", null), new Owner(OwnerState.Empty),
            DevDatabase.Connection(Names, 5433), "/app", (start, said, _) =>
            {
                said?.Invoke("Registered portal.");
                return Task.FromResult((1, "Registered portal.\nUnhandled exception."));
            }, Ct, shown.Add));

        Assert.Equal(["Registered portal."], shown);
        Assert.StartsWith("Acme.Desk.Tool, run as the database's owner to migrate it, failed (exit 1): what it said is above.", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled exception.", refused.Message, StringComparison.Ordinal);
    }
}
