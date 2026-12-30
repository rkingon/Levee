using System.Diagnostics;

namespace Levee.Cli.Tests;

/// <summary>
/// The database dev provisions, over a Docker and a Postgres that are fakes: which Hosts it's for, the container's name,
/// port and the commands that make and start it, and the owner's steps on a database fresh and on one provisioned before.
/// </summary>
public sealed class DevDatabaseTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-dev-db-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DevDatabase.Names Names = DevDatabase.For("Acme.Desk", "/work/acme-desk", "this-machine");

    private Dev.Runnable Host(string? appsettings = null, string? development = null, string name = "Host", bool listens = true, string? profile = null)
    {
        var dir = Path.Combine(_dir, "src", $"Acme.Desk.{name}");
        Directory.CreateDirectory(dir);
        var project = Path.Combine(dir, $"Acme.Desk.{name}.csproj");
        File.WriteAllText(project, $"<Project Sdk=\"Microsoft.NET.Sdk.{(listens ? "Web" : "Worker")}\"><PropertyGroup><LeveeRole>Host</LeveeRole></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(dir, "appsettings.json"), appsettings ?? """{ "Postgres": { "Host": "", "Database": "" } }""");
        if (development is not null)
        {
            File.WriteAllText(Path.Combine(dir, "appsettings.Development.json"), development);
        }
        if (profile is not null)
        {
            Directory.CreateDirectory(Path.Combine(dir, "Properties"));
            File.WriteAllText(Path.Combine(dir, "Properties", "launchSettings.json"),
                $$"""{ "profiles": { "{{name}}": { "commandName": "Project", "environmentVariables": {{profile}} } } }""");
        }
        return new(name, project, Web: false, listens);
    }

    private static (string Names, string? Variable, string? Value, bool Development) Resolved(Dev.Runnable host, Func<string, string?> inherited,
        IEnumerable<string>? names = null) =>
        Dev.EnvironmentOf(host, inherited, names) is var e ? (string.Join(",", e.Names), e.Variable, e.Value, e.Development) : default;

    private static Func<string, string?> Inherited(string variable, string value) => v => v == variable ? value : null;

    [Fact]
    public void A_Host_that_doesnt_listen_reads_DOTNET_ENVIRONMENT_alone_which_dev_sets_where_its_unset_from_ASPNETCORE_ENVIRONMENT_else_Development()
    {
        var nothing = Host(name: "Worker", listens: false);
        var shell = Inherited(Dev.AspNetCoreEnvironment, "Development");
        var production = Host(name: "Jobs", listens: false, profile: """{ "DOTNET_ENVIRONMENT": "Production" }""");
        string? None(string _) => null;

        Assert.Equal(("Development", Dev.DotnetEnvironment, "Development", true), Resolved(nothing, None));
        Assert.Equal("Development", Dev.Variables(nothing, None)[Dev.DotnetEnvironment]);
        Assert.False(Dev.Variables(nothing, None).ContainsKey(Dev.AspNetCoreEnvironment));
        Assert.Equal([nothing], DevDatabase.Unset([nothing], jobs: false, None).Keys);

        Assert.Equal(("Development", Dev.DotnetEnvironment, "Development", true), Resolved(nothing, shell));
        Assert.Equal([nothing], DevDatabase.Unset([nothing], jobs: false, shell).Keys);
        Assert.Equal(("Staging", Dev.DotnetEnvironment, "Staging", false), Resolved(nothing, Inherited(Dev.AspNetCoreEnvironment, "Staging")));

        Assert.Equal(("Production", null, null, false), Resolved(production, None));
        Assert.DoesNotContain(Dev.DotnetEnvironment, Dev.Variables(production, None).Keys);
        Assert.Empty(DevDatabase.Unset([production], jobs: false, None));
    }

    [Fact]
    public void A_Host_that_listens_is_given_Development_where_nothing_says_otherwise_and_values_that_disagree_provision_nothing()
    {
        var bare = Host(name: "Server");
        var split = Host(name: "Admin", profile: """{ "ASPNETCORE_ENVIRONMENT": "Development" }""");
        string? None(string _) => null;
        var production = Inherited(Dev.DotnetEnvironment, "Production");

        Assert.Equal(("Development", Dev.AspNetCoreEnvironment, "Development", true), Resolved(bare, None));
        Assert.Equal(("Development", null, null, true), Resolved(split, None));
        Assert.Equal(("Production,Development", null, null, false), Resolved(split, production));
        Assert.DoesNotContain(Dev.AspNetCoreEnvironment, Dev.Variables(split, production).Keys);
        Assert.Empty(DevDatabase.Unset([split], jobs: true, production));
    }

    [Fact]
    public void Hosts_some_given_dev_s_database_and_others_naming_their_own_are_refused_with_the_fix()
    {
        var server = Host(name: "Server", development: """{ "Postgres": { "Host": "db.internal" } }""");
        var worker = Host(name: "Worker", listens: false);
        string? None(string _) => null;
        var unset = DevDatabase.Unset([server, worker], jobs: true, None);

        var split = DevDatabase.Split([server, worker], [.. unset.Keys], None);

        Assert.Equal([worker], unset.Keys);
        Assert.Equal("dotnet levee dev would give Worker the database it provisions, while Server (Postgres:Host in appsettings.Development.json) names a server of its own: "
            + "the app's Hosts on different databases. Fix: give Worker the same Postgres settings in its project directory (its appsettings.json, "
            + "appsettings.Development.json or user secrets), where dotnet watch reads them: a file linked only into bin/ isn't read; or run dotnet levee dev --no-database.", split);
        Assert.Null(DevDatabase.Split([server, worker], [], None));
        Assert.Null(DevDatabase.Split([worker, Host(name: "Other", listens: false)], [worker], None));
    }

    [Fact]
    public void A_Host_whose_login_is_reached_at_its_own_host_or_port_keeps_its_database_as_LeveeDataSource_reads_it()
    {
        var pooled = Host(name: "Server", development: """{ "Postgres": { "Logins": { "app": { "Host": "pooler.internal" } } } }""");
        // A number, as the Host's configuration reads any scalar.
        var ported = Host(name: "Jobs", listens: false, development: """{ "Postgres": { "Logins": { "jobs": { "Port": 6432 } } } }""");
        // A login of the app's own naming, which dev neither gives nor knows.
        var inventory = Host(name: "Stock", listens: false, appsettings: """{ "Postgres:Logins:Inventory:Host": "inventory.internal" }""");
        var worker = Host(name: "Worker", listens: false);
        string? None(string _) => null;

        var unset = DevDatabase.Unset([pooled, ported, inventory, worker], jobs: true, None);

        Assert.Equal([worker], unset.Keys);
        var split = DevDatabase.Split([pooled, ported, inventory, worker], [.. unset.Keys], None);
        Assert.Contains("Server (Postgres:Logins:app:Host in appsettings.Development.json) and Jobs (Postgres:Logins:jobs:Port in appsettings.Development.json) "
            + "and Stock (Postgres:Logins:Inventory:Host in appsettings.json) name a server of their own", split, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Hosts_settings_are_its_configurations_a_variable_in_any_case_and_a_blank_that_wins_over_the_value_beneath_it()
    {
        // The case a shell on a case-sensitive system gives it, which the Host's configuration reads in any case.
        const string Billing = "POSTGRES__LOGINS__BILLING__HOST";
        var billed = Host(name: "Billing", listens: false);
        // Development's blank is what the Host reads, over appsettings.json's server: none of its own.
        var blanked = Host(name: "Blank", listens: false, appsettings: """{ "Postgres": { "Host": "base-db" } }""", development: """{ "Postgres": { "Host": "" } }""");
        var worker = Host(name: "Worker", listens: false);
        string? Shell(string name) => name == Billing ? "remote.test" : null;

        string? None(string _) => null;

        // Every Host dev starts inherits the shell's variables.
        Assert.Empty(DevDatabase.Unset([billed, worker], jobs: false, Shell, inherited: [Billing]));
        Assert.Equal("Postgres:Logins:BILLING:Host in the environment's Postgres__Logins__BILLING__Host", DevDatabase.Own(billed, Shell, inherited: [Billing]));
        Assert.Equal([blanked, worker], DevDatabase.Unset([blanked, worker], jobs: false, None, inherited: []).Keys);
    }

    [Fact]
    public void A_Host_naming_its_own_Postgres_Host_is_read_in_the_environment_it_runs_in()
    {
        var staging = Host(name: "Server", profile: """{ "ASPNETCORE_ENVIRONMENT": "Staging" }""");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(staging.Project)!, "appsettings.Staging.json"), """{ "Postgres": { "Host": "db.staging" } }""");
        var production = Host(name: "Admin", development: """{ "Postgres": { "Host": "db.internal" } }""", profile: """{ "ASPNETCORE_ENVIRONMENT": "Production" }""");
        var worker = Host(name: "Worker", listens: false);
        string? None(string _) => null;

        Assert.Contains("Server (Postgres:Host in appsettings.Staging.json)", DevDatabase.Split([staging, worker], [worker], None), StringComparison.Ordinal);
        Assert.Null(DevDatabase.Split([production, worker], [worker], None));
    }

    [Fact]
    public async Task A_Tool_granting_to_a_role_dev_didnt_make_is_told_which_roles_dev_makes()
    {
        var refused = await Assert.ThrowsAsync<CliException>(() => DevDatabase.ProvisionAsync(App(), Defaults, new Owner(OwnerState.Empty), Connection, "/app",
            (_, _, _) => Task.FromResult((1, "Npgsql.PostgresException (0x80004005): 42704: role \"chassis_app\" does not exist")), Ct));

        Assert.Contains("role \"chassis_app\" does not exist\nchassis_app isn't a role dev makes: it makes app and jobs alone, the roles the Hosts name as "
            + "Postgres:Logins:app:Username and Postgres:Logins:jobs:Username (app and jobs where none does). Name it there, in the Hosts' appsettings.Development.json, "
            + "and dev makes it.\nFix: ", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Host_without_a_database_of_its_own_is_given_the_apps_and_the_jobs_logins_and_one_with_its_own_keeps_it()
    {
        var bare = Host();
        var own = Host(development: """{ "Postgres": { "Host": "db", "Logins": { "app": { "Username": "app" } } } }""", name: "Ops");
        var flat = Host(development: """{ "Postgres:Host": "db" }""", name: "Flat");
        var site = new Dev.Runnable("Site", Path.Combine(_dir, "src", "Acme.Desk.Site", "Acme.Desk.Site.csproj"), Web: true);
        string? None(string _) => null;

        var unset = DevDatabase.Unset([bare, own, flat, site], jobs: true, None);

        Assert.Equal([bare], unset.Keys);
        Assert.Equal(["app", "jobs"], unset[bare]);
        Assert.Equal(["app"], DevDatabase.Unset([bare], jobs: false, None)[bare]);
        Assert.Empty(DevDatabase.Unset([bare], jobs: true, v => v == "Postgres__Host" ? "db" : null));
        Assert.Empty(DevDatabase.Unset([bare], jobs: true, v => v == "ASPNETCORE_ENVIRONMENT" ? "Production" : null));
        // A jobs role the Host names is the one dev makes, not one of its own.
        Assert.Equal(["app", "jobs"], DevDatabase.Unset([bare], jobs: true, v => v == "Postgres__Logins__jobs__Username" ? "desk_jobs" : null)[bare]);
    }

    [Fact]
    public void The_roles_are_the_ones_the_Hosts_name_and_a_Host_naming_none_takes_them()
    {
        var api = Host(development: """{ "Postgres": { "Logins": { "app": { "Username": " desk_app " }, "jobs": { "Username": "desk_jobs" } } } }""", name: "Api");
        var worker = Host(name: "Worker", listens: false);
        string? None(string _) => null;

        Assert.Equal(new DevDatabase.Roles("desk_app", "desk_jobs"), DevDatabase.Named([api, worker], jobs: true, None));
        Assert.Equal(new DevDatabase.Roles("desk_app", null), DevDatabase.Named([api, worker], jobs: false, None));
        Assert.Equal(new DevDatabase.Roles("app", "jobs"), DevDatabase.Named([worker], jobs: true, None));
        Assert.Equal(new DevDatabase.Roles("shell_app", "jobs"), DevDatabase.Named([worker], jobs: true, v => v == "Postgres__Logins__app__Username" ? "shell_app" : null));
    }

    [Fact]
    public void A_Hosts_launch_profile_names_its_role_over_the_shells_as_dotnet_watch_runs_it()
    {
        var host = Host(profile: """{ "Postgres__Logins__app__Username": "profile_app" }""");

        var roles = DevDatabase.Named([host], jobs: false, v => v == "Postgres__Logins__app__Username" ? "shell_app" : null);

        Assert.Equal("profile_app", roles.App);
    }

    [Fact]
    public void Hosts_naming_different_roles_refuse_the_run_with_the_fix()
    {
        var api = Host(development: """{ "Postgres": { "Logins": { "app": { "Username": "desk_app" } } } }""", name: "Api");
        var worker = Host("""{ "Postgres": { "Logins": { "app": { "Username": "desk_worker" } } } }""", name: "Worker", listens: false);

        var refused = Assert.Throws<CliException>(() => DevDatabase.Named([api, worker], jobs: true, _ => null));

        Assert.Equal("The Hosts dotnet levee dev gives its database name different roles as Postgres:Logins:app:Username: Api desk_app (appsettings.Development.json), "
            + "Worker desk_worker (appsettings.json), and the database has one. Fix: the same Username in each Host's settings, or in one and none in the others, which take it.",
            refused.Message);
    }

    [Theory]
    [InlineData("app", "postgres", "the database's owner")]
    [InlineData("app", "DeskApp", "lowercase letters, digits and underscores")]
    [InlineData("app", "user", "a role specification or a reserved role")]
    [InlineData("jobs", "pg_monitor", "a role specification or a reserved role")]
    [InlineData("jobs", "all", "a role specification or a reserved role")]
    [InlineData("app", "select", "a word Postgres reserves")]
    public void A_role_dev_cant_make_is_refused_before_anything_runs(string login, string name, string why)
    {
        var host = Host(development: $$"""{ "Postgres": { "Logins": { "{{login}}": { "Username": "{{name}}" } } } }""");

        var refused = Assert.Throws<CliException>(() => DevDatabase.Named([host], jobs: true, _ => null));

        Assert.StartsWith($"Host's Postgres:Logins:{login}:Username is {name} (appsettings.Development.json)", refused.Message, StringComparison.Ordinal);
        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: name a role of the app's own there", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A Host that signs people in with Levee.Identity, as its evaluated references say.</summary>
    private Dev.Runnable SigningHost(string? development = null, string name = "Api") => Host(development: development, name: name) with { SignsIn = true };

    [Fact]
    public void A_variable_the_Hosts_builder_reads_as_host_configuration_names_its_server_as_any_other_does()
    {
        const string Reports = "DOTNET_Postgres__Logins__reports__Host";
        var worker = Host(name: "Worker", listens: false);
        string? Shell(string name) => name == Reports ? "remote.sample" : null;

        Assert.Equal("Postgres:Logins:reports:Host in the environment's DOTNET_Postgres__Logins__reports__Host", DevDatabase.Own(worker, Shell, inherited: [Reports]));
        Assert.Empty(DevDatabase.Unset([worker], jobs: false, Shell, inherited: [Reports]));
    }

    [Fact]
    public void A_Hosts_environment_file_is_the_one_its_environment_names_spelled_as_its_given()
    {
        var worker = Host(name: "Worker", listens: false);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(worker.Project)!, "appsettings.development.json"), """{ "Postgres": { "Host": "db.internal" } }""");
        string? Shell(string name) => name == Dev.DotnetEnvironment ? "development" : null;

        Assert.Equal("Postgres:Host in appsettings.development.json", DevDatabase.Own(worker, Shell, inherited: []));
        Assert.Empty(DevDatabase.Unset([worker], jobs: false, Shell, inherited: []));
    }

    [Fact]
    public void An_environment_variable_is_read_in_any_spelling_of_its_name_as_the_host_reads_it()
    {
        string? None(string _) => null;
        var collector = new Dev.Handoff("http://127.0.0.1:1", "token", "launch");
        bool Handed(Dev.Runnable host, Func<string, string?> inherited, IEnumerable<string> names)
        {
            var start = new ProcessStartInfo();
            Dev.Hand(start, host, inherited, collector, names);
            return start.Environment.ContainsKey(DevShapes.TokenVariable);
        }
        // In the launch profile.
        var worker = Host(name: "Worker", listens: false, profile: """{ "DOTNET_environment": "Production" }""");
        var server = Host(name: "Server", profile: """{ "aspnetcore_environment": "Staging" }""");
        // Inherited, as the shell that ran dev spells it.
        var bare = Host(name: "Bare", listens: false);
        var site = Host(name: "Site");
        string? Shell(string name) => name == "DOTNET_environment" ? "Production" : null;
        string[] shell = ["DOTNET_environment"];
        // Two spellings in one profile: each a value it may run in, and its settings read all the same.
        var both = Host(name: "Both", listens: false, profile: """{ "DOTNET_ENVIRONMENT": "Development", "DOTNET_environment": "Production" }""");

        Assert.Equal(("Production", null, null, false), Resolved(worker, None, []));
        Assert.Equal(("Staging", null, null, false), Resolved(server, None, []));
        Assert.Empty(DevDatabase.Unset([worker, server], jobs: false, None, inherited: []));
        Assert.False(Handed(worker, None, []));
        Assert.Equal(("Production", null, null, false), Resolved(bare, Shell, shell));
        Assert.Equal(("Production", null, null, false), Resolved(site, Shell, shell));
        Assert.Empty(DevDatabase.Unset([bare, site], jobs: false, Shell, inherited: shell));
        Assert.False(Handed(bare, Shell, shell));
        Assert.DoesNotContain(Dev.DotnetEnvironment, Dev.Variables(bare, Shell, shell).Keys);
        Assert.DoesNotContain(Dev.AspNetCoreEnvironment, Dev.Variables(site, Shell, shell).Keys);
        // Nothing named, the same Host runs in Development, handed what dev hands one.
        Assert.True(Handed(bare, None, []));
        Assert.Equal(("Development,Production", null, null, false), Resolved(both, None, []));
        Assert.Null(DevDatabase.Own(both, None, inherited: []));
        // A profile's spelling over another inherited: both reach the process, so which it runs in can't be said.
        var web = Host(name: "Web", appsettings: """{ "Identity": { "ClientId": "web" } }""", profile: """{ "DOTNET_environment": "Development" }""") with { Web = true };
        string? Staging(string name) => name == Dev.DotnetEnvironment ? "Staging" : null;
        Assert.Null(Dev.EnvironmentOf(web, Staging, [Dev.DotnetEnvironment]).Effective);
        Assert.Null(DevDatabase.ClientId(web, Staging));
    }

    [Fact]
    public void A_webs_client_is_read_in_the_one_environment_it_runs_in_and_none_where_that_cant_be_said()
    {
        var web = Host(name: "Site", appsettings: """{ "Identity": { "ClientId": "site" } }""", profile: """{ "DOTNET_ENVIRONMENT": "Development" }""") with { Web = true };
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(web.Project)!, "appsettings.Staging.json"), """{ "Identity": { "ClientId": "site-staging" } }""");
        string? Staging(string name) => name == Dev.DotnetEnvironment ? "Staging" : null;
        string? Disagreeing(string name) => name == Dev.AspNetCoreEnvironment ? "Staging" : null;

        // The profile's Development over the inherited Staging: no file of Staging's is the web's, though dev hands it nothing.
        Assert.Equal("site", DevDatabase.ClientId(web, Staging));
        Assert.False(Dev.EnvironmentOf(web, Staging).Development);
        // Both variables given, differing: which the web runs in is its host's to settle, so no client is said for it.
        Assert.Null(DevDatabase.ClientId(web, Disagreeing));
    }

    [Theory]
    // dotnet run and dotnet watch expand %NAME% from what they inherit, keep one unset as written, and never read $NAME.
    [InlineData("%SITE_ENV%", "site-staging", false)]
    [InlineData("pre%SITE_ENV%%UNSET%", "site-prestaging-unset", false)]
    [InlineData("$SITE_ENV", "site-dollar", false)]
    // Empty, it's set: the web runs in an environment named nothing, over the Development it inherits.
    [InlineData("", "site-nothing", false)]
    [InlineData("Development", "site-development", true)]
    public void A_webs_environment_is_read_from_its_launch_profile_as_the_process_is_given_it(string profiled, string client, bool development)
    {
        var web = Host(name: "Site", appsettings: """{ "Identity": { "ClientId": "site" } }""",
            development: """{ "Identity": { "ClientId": "site-development" } }""", profile: $$"""{ "ASPNETCORE_ENVIRONMENT": "{{profiled}}" }""") with { Web = true };
        var dir = Path.GetDirectoryName(web.Project)!;
        File.WriteAllText(Path.Combine(dir, "appsettings.Staging.json"), """{ "Identity": { "ClientId": "site-staging" } }""");
        File.WriteAllText(Path.Combine(dir, "appsettings.preStaging%UNSET%.json"), """{ "Identity": { "ClientId": "site-prestaging-unset" } }""");
        File.WriteAllText(Path.Combine(dir, "appsettings.$SITE_ENV.json"), """{ "Identity": { "ClientId": "site-dollar" } }""");
        File.WriteAllText(Path.Combine(dir, "appsettings..json"), """{ "Identity": { "ClientId": "site-nothing" } }""");
        string? Shell(string name) => name switch { "SITE_ENV" => "Staging", Dev.AspNetCoreEnvironment => "Development", _ => null };

        Assert.Equal(client, DevDatabase.ClientId(web, Shell));
        Assert.Equal(development, Dev.EnvironmentOf(web, Shell).Development);
    }

    [Fact]
    public void A_launch_profiles_setting_is_read_as_the_process_is_given_it()
    {
        var web = Host(name: "Site", profile: """{ "Identity__ClientId": "%SITE_CLIENT%" }""") with { Web = true };
        // Expanded from what dev starts it with: the Development it sets where nothing names an environment.
        var named = Host(name: "Named", profile: """{ "Identity__ClientId": "site-%ASPNETCORE_ENVIRONMENT%" }""") with { Web = true };

        Assert.Equal("site-live", DevDatabase.ClientId(web, name => name == "SITE_CLIENT" ? "site-live" : null));
        Assert.Equal("%SITE_CLIENT%", DevDatabase.ClientId(web, _ => null));
        Assert.Equal("site-Development", DevDatabase.ClientId(named, _ => null));
    }

    [Fact]
    public void An_empty_environment_a_process_is_handed_is_read_and_dev_still_starts_it_as_it_did()
    {
        // A worker reads DOTNET_ENVIRONMENT alone: an empty ASPNETCORE_ENVIRONMENT isn't copied, and dev sets Development.
        var worker = Host(name: "Worker", listens: false, profile: """{ "ASPNETCORE_ENVIRONMENT": "" }""");
        // Its own DOTNET_ENVIRONMENT empty goes over the Development dev sets.
        var blank = Host(name: "Blank", listens: false, profile: """{ "DOTNET_ENVIRONMENT": "" }""");
        var web = Host(name: "Site", appsettings: """{ "Identity": { "ClientId": "site" } }""", profile: """{ "ASPNETCORE_ENVIRONMENT": "Staging" }""") with { Web = true };
        string? None(string _) => null;

        Assert.Equal(("Development", Dev.DotnetEnvironment, "Development", true), Resolved(worker, None));
        Assert.Equal(("", Dev.DotnetEnvironment, "Development", false), Resolved(blank, None));
        Assert.Equal("", Dev.EnvironmentOf(blank, None).Effective);
        // Handed an empty one beside Development, in either variable, a Host may run as the one named nothing, by its builder:
        // neither given the database nor handed the collector.
        foreach (var (empty, named) in new[] { (Dev.AspNetCoreEnvironment, Dev.DotnetEnvironment), (Dev.DotnetEnvironment, Dev.AspNetCoreEnvironment) })
        {
            var mixed = Host(name: "Mixed", profile: $$"""{ "{{empty}}": "", "{{named}}": "Development" }""");
            Assert.False(Dev.EnvironmentOf(mixed, None).Development);
            Assert.Null(Dev.EnvironmentOf(mixed, None).Effective);
            Assert.Empty(DevDatabase.Unset([mixed], jobs: false, None).Keys);
            var start = new ProcessStartInfo();
            Dev.Hand(start, mixed, None, new Dev.Handoff("http://127.0.0.1:1", "token", "launch"));
            Assert.DoesNotContain(DevShapes.TokenVariable, start.Environment.Keys);
        }
        // One that wasn't, as written, isn't made so by its expansion.
        var unsure = Host(name: "Unsure", profile: """{ "DOTNET_ENVIRONMENT": "", "ASPNETCORE_ENVIRONMENT": "%SITE_ENV%" }""");
        Assert.False(Dev.EnvironmentOf(unsure, name => name == "SITE_ENV" ? "Development" : null).Development);
        // What dev sets is read from the profile as written: two values, disagreeing as written, leave a worker unset, Production.
        var expanding = Host(name: "Expanding", listens: false, profile: """{ "ASPNETCORE_ENVIRONMENT": "%SITE_ENV%" }""");
        string? Shell(string name) => name is "SITE_ENV" or Dev.AspNetCoreEnvironment ? "Development" : null;
        Assert.Equal(("Production", null, null, false), Resolved(expanding, Shell));
        Assert.DoesNotContain(Dev.DotnetEnvironment, Dev.Variables(expanding, Shell).Keys);
        // An empty DOTNET_ENVIRONMENT inherited, which dev doesn't set over, beside the profile's Staging: which wins is the host's.
        Assert.Equal("site", DevDatabase.ClientId(web, None));
        Assert.Null(DevDatabase.ClientId(web, name => name == Dev.DotnetEnvironment ? "" : null));
        Assert.False(Dev.EnvironmentOf(web, name => name == Dev.DotnetEnvironment ? "" : null).Development);
    }

    [Fact]
    public void A_launch_profiles_spelling_of_the_environment_is_the_one_its_settings_file_is_read_by_over_the_one_inherited()
    {
        var worker = Host(name: "Profiled", listens: false, profile: """{ "DOTNET_ENVIRONMENT": "development" }""");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(worker.Project)!, "appsettings.development.json"), """{ "Postgres": { "Host": "db.internal" } }""");
        string? Shell(string name) => name == Dev.DotnetEnvironment ? "Development" : null;

        Assert.True(Dev.EnvironmentOf(worker, Shell).Development);
        Assert.Equal("Postgres:Host in appsettings.development.json", DevDatabase.Own(worker, Shell, inherited: []));
    }

    [Fact]
    public void The_user_secrets_a_Hosts_build_names_are_read_where_its_project_doesnt_name_them()
    {
        var id = $"levee-dev-db-{Guid.NewGuid():N}";
        var secrets = Microsoft.Extensions.Configuration.UserSecrets.PathHelper.GetSecretsPathFromSecretsId(id);
        Directory.CreateDirectory(Path.GetDirectoryName(secrets)!);
        try
        {
            File.WriteAllText(secrets, """{ "Postgres": { "Host": "secret.internal" } }""");
            var host = Host(name: "Secret", listens: false) with { UserSecretsId = id };

            Assert.Equal("Postgres:Host in its user secrets", DevDatabase.Own(host, _ => null, inherited: []));
            Assert.Null(DevDatabase.Own(host with { UserSecretsId = null }, _ => null, inherited: []));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(secrets)!, recursive: true);
        }
    }

    [Fact]
    public async Task A_Hosts_user_secrets_id_and_assembly_name_are_the_ones_its_build_evaluates_wherever_theyre_set()
    {
        var host = Host(name: "Imported", listens: false);
        File.WriteAllText(Path.Combine(_dir, "Directory.Build.props"), "<Project><PropertyGroup><UserSecretsId>acme-desk-imported</UserSecretsId><AssemblyName>Acme.Desk.Imported</AssemblyName></PropertyGroup></Project>");

        var evaluated = await DevDatabase.EvaluatedAsync([host, Host(name: "Site") with { Web = true }], Ct);

        Assert.Equal(["acme-desk-imported", "acme-desk-imported"], evaluated.Select(h => h.UserSecretsId));
        Assert.Equal(["Acme.Desk.Imported", "Acme.Desk.Imported"], evaluated.Select(h => h.AssemblyName));
    }

    [Fact]
    public void A_Host_signing_people_in_is_given_sign_ins_role_as_it_names_it_and_the_others_none()
    {
        var api = SigningHost();
        var worker = Host(name: "Worker", listens: false);
        string? None(string _) => null;

        var unset = DevDatabase.Unset([api, worker], jobs: true, None);

        Assert.Equal(["app", "jobs", "identity"], unset[api]);
        Assert.Equal(["app", "jobs"], unset[worker]);
        Assert.Equal(new DevDatabase.Roles("app", "jobs", "identity"), DevDatabase.Named([api, worker], jobs: true, None));
        Assert.Equal(new DevDatabase.Roles("app", null, "desk_identity"),
            DevDatabase.Named([SigningHost("""{ "Postgres": { "Logins": { "identity": { "Username": "desk_identity" } } } }""", "Site")], jobs: false, None));
        Assert.Equal(new DevDatabase.Roles("app", "jobs"), DevDatabase.Named([worker], jobs: true, None));
        Assert.Equal("identity", new DevDatabase.Roles("app", "jobs", "identity").Of(DevDatabase.IdentityLogin));
        // A Host signing people in is given sign-in's login, so it's none for the developer to set.
        Assert.Empty(DevDatabase.Others(SigningHost("""{ "Postgres": { "Logins": { "identity": { "Username": "" } } } }""", "Desk"), None));
    }

    [Fact]
    public void An_app_that_drains_gives_each_Host_the_drains_role_as_it_names_it()
    {
        var api = Host();
        string? None(string _) => null;

        Assert.Equal(["app", "jobs", "drain"], DevDatabase.Unset([api], jobs: true, None, drains: true)[api]);
        Assert.Equal(new DevDatabase.Roles("app", "jobs", Drain: "drain"), DevDatabase.Named([api], jobs: true, None, drains: true));
        Assert.Equal(new DevDatabase.Roles("app", null, Drain: "desk_drain"),
            DevDatabase.Named([Host(development: """{ "Postgres": { "Logins": { "drain": { "Username": "desk_drain" } } } }""", name: "Desk")], jobs: false, None, drains: true));
        Assert.Equal("drain", new DevDatabase.Roles("app", "jobs").Of(DevDatabase.DrainLogin));
        // Made by dev once the app drains, so it's none for the developer to set; left to them where the app registers none.
        var named = Host("""{ "Postgres": { "Logins": { "drain": { "Username": "" } } } }""", name: "Named");
        Assert.Empty(DevDatabase.Others(named, None, drains: true));
        Assert.Equal(["drain"], DevDatabase.Others(named, None));
    }

    [Fact]
    public void The_drains_role_named_as_the_apps_is_refused()
    {
        var api = Host(development: """{ "Postgres": { "Logins": { "drain": { "Username": "app" } } } }""");

        var refused = Assert.Throws<CliException>(() => DevDatabase.Named([api], jobs: true, _ => null, drains: true));

        Assert.StartsWith("The Hosts name app as both the drains' role (Postgres:Logins:drain:Username) and the app's role", refused.Message, StringComparison.Ordinal);
        Assert.Contains(" Fix: ", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Sign_ins_role_named_as_the_apps_is_refused()
    {
        var api = SigningHost("""{ "Postgres": { "Logins": { "identity": { "Username": "app" } } } }""");

        var refused = Assert.Throws<CliException>(() => DevDatabase.Named([api], jobs: false, _ => null));

        Assert.StartsWith("The Hosts name app as both sign-in's role (Postgres:Logins:identity:Username) and the app's role", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void One_role_named_for_both_the_app_and_the_jobs_is_refused()
    {
        var host = Host(development: """{ "Postgres": { "Logins": { "app": { "Username": "desk" }, "jobs": { "Username": "desk" } } } }""");

        Assert.Contains("desk as both the app's role and the jobs role", Assert.Throws<CliException>(() => DevDatabase.Named([host], jobs: true, _ => null)).Message, StringComparison.Ordinal);
        Assert.Equal(new DevDatabase.Roles("desk", null), DevDatabase.Named([host], jobs: false, _ => null));
    }

    [Fact]
    public void A_login_it_doesnt_make_is_named_for_the_developer_to_set()
    {
        var host = Host("""{ "Postgres": { "Host": "", "Logins": { "app": { "Username": "" }, "identity": { "Username": "" }, "drain": { "Username": "" } } } }""");

        Assert.Equal(["identity"], DevDatabase.Others(host, v => v == "Postgres__Logins__drain__Username" ? "drain" : null));
    }

    [Fact]
    public void Its_port_is_the_one_remembered_while_its_free_else_the_first_free_past_5432()
    {
        Assert.Equal(5440, DevDatabase.Port(5440, [], _ => true));
        Assert.Equal(5434, DevDatabase.Port(5440, [5433], p => p != 5440));
        Assert.Equal(5433, DevDatabase.Port(null, [5100, 5101], _ => true));
        Assert.Equal(5435, DevDatabase.Port(null, [5434], p => p != 5433));
    }

    /// <summary>A database that does what the owner's SQL says, as far as provisioning reads it back.</summary>
    private sealed class Owner(OwnerState state, params string[] unheld) : DevDatabase.IOwner
    {
        public OwnerState State { get; set; } = state;

        public List<string> Ran { get; } = [];

        public Task ReadyAsync(CancellationToken ct) => Task.CompletedTask;

        public Task<OwnerState> StateAsync(CancellationToken ct) => Task.FromResult(State);

        public Task ExecuteAsync(string sql, CancellationToken ct)
        {
            Ran.Add(sql);
            State = State with
            {
                LeveeSchema = State.LeveeSchema || sql.Contains("create table if not exists public.levee_audit", StringComparison.Ordinal),
                JobsVersion = sql.Contains("-- Oxbow schema version", StringComparison.Ordinal) ? Oxbow.OxbowSchema.LatestVersion : State.JobsVersion,
                JobsGuard = State.JobsGuard || sql.Contains("levee_oxbow_enqueue", StringComparison.Ordinal),
            };
            return Task.CompletedTask;
        }

        public int Filled { get; private set; }

        public Task FillSearchAsync(CancellationToken ct)
        {
            Filled++;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<string>> UnheldAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(unheld);
    }

    private static readonly DevDatabase.Roles Defaults = new("app", "jobs");

    private const string Connection = "Host=127.0.0.1;Port=5433;Database=acme_desk;Username=postgres;Password=levee";

    private static DevDatabase.App App(string? tool = "/app/src/Acme.Desk.Tool/Acme.Desk.Tool.csproj", bool dotnetEf = false, params DevDatabase.Migration[] migrations) =>
        new("Acme.Desk", Jobs: true, tool is null ? [] : [tool], migrations, dotnetEf);

    [Fact]
    public async Task A_fresh_database_gets_the_roles_Levees_schema_and_Oxbows_tables_then_the_Tools_migrations_as_the_owner_then_the_grants()
    {
        var owner = new Owner(OwnerState.Empty);
        var ran = new List<ProcessStartInfo>();

        var provisioned = await DevDatabase.ProvisionAsync(App(), Defaults, owner, Connection, "/app", (start, _, _) =>
        {
            ran.Add(start);
            owner.State = owner.State with { Applied = new HashSet<string>(["20261129000000_Init"]) };
            return Task.FromResult((0, "Migrated."));
        }, Ct);

        Assert.Equal(2, owner.Ran.Count);
        var before = owner.Ran[0];
        Assert.True(before.IndexOf("create role app", StringComparison.Ordinal) < before.IndexOf("create role jobs", StringComparison.Ordinal), before);
        // Made by production's definition (LeveeSchema.Roles), then given the development password.
        Assert.Contains(Levee.EntityFrameworkCore.LeveeSchema.Roles("app", "jobs"), before, StringComparison.Ordinal);
        Assert.Contains("alter role app password 'levee';", before, StringComparison.Ordinal);
        Assert.Contains("revoke create, usage on schema public from public;", before, StringComparison.Ordinal);
        Assert.Contains("create table if not exists public.levee_audit", before, StringComparison.Ordinal);
        Assert.Contains("-- Oxbow schema version 1", before, StringComparison.Ordinal);
        var tool = Assert.Single(ran);
        Assert.Equal(["run", "--project", "/app/src/Acme.Desk.Tool/Acme.Desk.Tool.csproj", "--no-build", "--no-launch-profile"], tool.ArgumentList);
        // From its own directory, its content root, so its appsettings.Development.json is read as a Host's is.
        Assert.Equal("/app/src/Acme.Desk.Tool", tool.WorkingDirectory);
        Assert.Equal(("127.0.0.1", "5433", "acme_desk", "Disable", "postgres", "levee", "Development"),
            (tool.Environment["Postgres__Host"], tool.Environment["Postgres__Port"], tool.Environment["Postgres__Database"], tool.Environment["Postgres__SslMode"],
                tool.Environment["Postgres__Logins__owner__Username"], tool.Environment["Postgres__Logins__owner__Password"], tool.Environment["DOTNET_ENVIRONMENT"]));
        Assert.Contains("insert into public.levee_process_job_table", owner.Ran[1], StringComparison.Ordinal);
        Assert.Contains("'app'", owner.Ran[1], StringComparison.Ordinal);
        Assert.Equal(["Levee's schema made", "Oxbow's tables installed", "1 migration applied", "app and jobs granted"], provisioned.Did);
        // The Tool fills what its migrations leave filling.
        Assert.Equal(0, owner.Filled);
    }

    [Fact]
    public void The_leads_the_app_declares_are_read_from_its_one_declaration_and_none_from_two()
    {
        const string Declared = """
            services.AddLeveeOperations(configuration, o => o.CredentialLeads(new CredentialLeads
            {
                RegisteredClients = new("acme_", "old_"),
                ApiKeys = new CredentialLead("acmek_"),
            }));
            """;
        var leads = DevDatabase.DeclaredLeads(["class A;", Declared, Declared]);
        Assert.NotNull(leads);
        Assert.Equal("acme_", leads.RegisteredClients!.Current);
        Assert.Equal(["old_"], leads.RegisteredClients.Retired);
        Assert.Equal("acmek_", leads.ApiKeys!.Current);
        Assert.Null(leads.ThirdPartyClients);
        Assert.Null(DevDatabase.DeclaredLeads([Declared, Declared.Replace("acme_", "other_", StringComparison.Ordinal)]));
        Assert.Null(DevDatabase.DeclaredLeads(["class A;"]));
        // The same declaration spelled across lines another way is one.
        Assert.NotNull(DevDatabase.DeclaredLeads([Declared, Declared.Replace("\n", " ", StringComparison.Ordinal)]));
        // One dev can't read whole is written by no one but its owner: a constant's lead, or anything besides the kinds.
        Assert.Null(DevDatabase.DeclaredLeads(["new CredentialLeads { ApiKeys = new(Prefix, \"oldk_\") }"]));
        Assert.Null(DevDatabase.DeclaredLeads(["new CredentialLeads { ApiKeys = Keys }"]));
        Assert.Null(DevDatabase.DeclaredLeads(["new CredentialLeads { ApiKeys = new(\"acmek_\"), RegisteredClients = Clients }"]));
    }

    [Theory]
    [InlineData("referenced", "acme_ acmek_")]
    [InlineData("named whole", "acme_ acmek_")]
    [InlineData("unreferenced", null)]
    [InlineData("not imported", null)]
    [InlineData("another Host's", null)]
    [InlineData("aliased", null)]
    [InlineData("imported under #if", null)]
    [InlineData("built only", null)]
    [InlineData("under a condition", null)]
    [InlineData("aliased in its namespace", null)]
    [InlineData("its file removed from the compile", null)]
    public void Leads_the_composition_names_are_read_where_its_own_compile_finds_them_and_nowhere_else(string shape, string? read)
    {
        var root = Path.Combine(_dir, shape.Replace(' ', '-').Replace("'", "", StringComparison.Ordinal));
        void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, path))!);
            File.WriteAllText(Path.Combine(root, path), text);
        }
        var reference = shape switch
        {
            "built only" => "<ItemGroup><ProjectReference Include=\"../Acme.Contracts/Acme.Contracts.csproj\" ReferenceOutputAssembly=\"false\" /></ItemGroup>",
            "under a condition" => "<ItemGroup Condition=\"'$(Configuration)' == 'Never'\"><ProjectReference Include=\"../Acme.Contracts/Acme.Contracts.csproj\" /></ItemGroup>",
            _ => "<ItemGroup><ProjectReference Include=\"../Acme.Contracts/Acme.Contracts.csproj\" /></ItemGroup>",
        };
        Write("Acme.slnx", "<Solution><Project Path=\"src/Acme.Host/Acme.Host.csproj\" /><Project Path=\"src/Acme.Admin/Acme.Admin.csproj\" />"
            + "<Project Path=\"src/Acme.Contracts/Acme.Contracts.csproj\" /><Project Path=\"src/Acme.Other/Acme.Other.csproj\" /></Solution>");
        Write("src/Acme.Host/Acme.Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><LeveeRole>Host</LeveeRole></PropertyGroup>"
            + (shape is "unreferenced" or "another Host's" ? "" : reference) + "</Project>");
        Write("src/Acme.Host/Program.cs", shape switch
            {
                "not imported" => "using Vendor;\n",
                // The compiler takes the alias's type; dev follows no alias, so it reads nothing.
                "aliased" => "using Acme.Contracts;\nusing AcmeCredentials = Vendor.Settings;\n",
                "imported under #if" => "#if NEVER\nusing Acme.Contracts;\n#endif\n",
                "aliased in its namespace" => "using Acme.Contracts;\nnamespace Acme.Host\n{\nusing AcmeCredentials = Vendor.Settings;\n",
                _ => "using Acme.Contracts;\n",
            }
            + "builder.Services.AddLeveeOperations(builder.Configuration, o => o.CredentialLeads("
            + (shape == "named whole" ? "Acme.Contracts.AcmeCredentials" : "AcmeCredentials") + ".Leads));"
            + (shape == "aliased in its namespace" ? "\n}" : ""));
        // A second Host that composes with no leads of its own, and reaches the holder the first doesn't.
        Write("src/Acme.Admin/Acme.Admin.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><LeveeRole>Host</LeveeRole></PropertyGroup>"
            + (shape == "another Host's" ? reference : "") + "</Project>");
        Write("src/Acme.Admin/Program.cs", "var builder = WebApplication.CreateBuilder(args);");
        // The compiler reads what the project's items say, which may not be the file under it dev would read.
        Write("src/Acme.Contracts/Acme.Contracts.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><LeveeRole>Contracts</LeveeRole></PropertyGroup>"
            + (shape == "its file removed from the compile" ? "<ItemGroup><Compile Remove=\"AcmeCredentials.cs\" /><Compile Include=\"../Shared/AcmeCredentials.cs\" /></ItemGroup>" : "")
            + "</Project>");
        Write("src/Acme.Contracts/AcmeCredentials.cs", "namespace Acme.Contracts;\n"
            + "public static class AcmeCredentials { public static CredentialLeads Leads { get; } = new CredentialLeads { RegisteredClients = new(\"acme_\"), ApiKeys = new(\"acmek_\") }; }");
        // The same name in a project no Host reaches is no declaration of theirs.
        Write("src/Acme.Other/Acme.Other.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        Write("src/Acme.Other/AcmeCredentials.cs", "namespace Acme.Contracts;\n"
            + "public static class AcmeCredentials { public static CredentialLeads Leads { get; } = new CredentialLeads { RegisteredClients = new(\"other_\") }; }");

        var leads = DevDatabase.Read(root).Leads;

        Assert.Equal(read, leads is null ? null : $"{leads.RegisteredClients!.Current} {leads.ApiKeys!.Current}");
    }

    [Fact]
    public void A_migration_whose_Up_writes_the_leads_apart_from_its_attribute_is_the_owners_writing_them()
    {
        var root = Path.Combine(_dir, "split");
        Directory.CreateDirectory(Path.Combine(root, "src", "Acme.Adapters", "Migrations"));
        File.WriteAllText(Path.Combine(root, "Acme.slnx"), "<Solution><Project Path=\"src/Acme.Adapters/Acme.Adapters.csproj\" /></Solution>");
        File.WriteAllText(Path.Combine(root, "src", "Acme.Adapters", "Acme.Adapters.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        File.WriteAllText(Path.Combine(root, "src", "Acme.Adapters", "Migrations", "1_Leads.Designer.cs"), "[Migration(\"1_Leads\")] partial class Leads;");
        File.WriteAllText(Path.Combine(root, "src", "Acme.Adapters", "Migrations", "1_Leads.cs"),
            "partial class Leads { protected override void Up(MigrationBuilder b) => b.Sql(LeveeSchema.CredentialLeads(new CredentialLeads { ApiKeys = new(\"acmek_\") })); }");

        Assert.True(DevDatabase.Read(root).OwnerWritesLeads);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Dev_writes_the_leads_the_app_declares_where_neither_its_migrations_nor_its_Tool_write_them(bool ownerWrites, bool written)
    {
        var owner = new Owner(OwnerState.Empty);
        var leads = new Levee.CredentialLeads { RegisteredClients = new("acme_") };
        var provisioned = await DevDatabase.ProvisionAsync(App(tool: null) with { Jobs = false, OwnerWritesLeads = ownerWrites, Leads = leads }, Defaults, owner, Connection, "/app",
            (_, _, _) => Task.FromResult((0, "")), Ct);

        Assert.Equal(written, owner.Ran.Contains(Levee.EntityFrameworkCore.LeveeSchema.CredentialLeads(leads, "public")));
        Assert.Equal(written, provisioned.Did.Contains("its credential leads written"));
    }

    [Fact]
    public async Task Dev_refuses_leads_the_Hosts_declare_where_they_compose_no_API_access_which_keeps_them()
    {
        var owner = new Owner(OwnerState.Empty);
        var declared = App(tool: null) with { Jobs = false, Leads = new Levee.CredentialLeads { ApiKeys = new("acmek_") }, LeadsDeclared = true, Modules = [] };

        var refused = await Assert.ThrowsAsync<CliException>(() => DevDatabase.ProvisionAsync(declared, Defaults, owner, Connection, "/app",
            (_, _, _) => Task.FromResult((0, "")), Ct));

        Assert.Equal(DevDatabase.LeadsUncomposed, refused.Message);
        Assert.Empty(owner.Ran);
    }

    [Fact]
    public async Task Dev_finds_API_access_by_the_port_a_module_provides_never_by_its_name()
    {
        var leads = new Levee.CredentialLeads { ApiKeys = new("acmek_") };
        var declared = App(tool: null) with { Jobs = false, Leads = leads, LeadsDeclared = true };
        var provider = declared with { Modules = [new("keys_elsewhere", 0, [typeof(IApiKeys).FullName!])] };
        var named = declared with { Modules = [new("api_access", 2, [])] };

        var owner = new Owner(OwnerState.Empty);
        await DevDatabase.ProvisionAsync(provider, Defaults, owner, Connection, "/app", (_, _, _) => Task.FromResult((0, "")), Ct);
        var refused = await Assert.ThrowsAsync<CliException>(() => DevDatabase.ProvisionAsync(named, Defaults, new Owner(OwnerState.Empty), Connection, "/app",
            (_, _, _) => Task.FromResult((0, "")), Ct));

        Assert.Contains(Levee.EntityFrameworkCore.LeveeSchema.CredentialLeads(leads, "public"), owner.Ran);
        Assert.Equal(DevDatabase.LeadsUncomposed, refused.Message);
    }

    [Fact]
    public async Task The_Tool_dev_provisions_with_is_given_each_webs_and_Hosts_url()
    {
        var owner = new Owner(OwnerState.Empty);
        ProcessStartInfo? tool = null;

        await DevDatabase.ProvisionAsync(App(), Defaults, owner, Connection, "/app", (start, _, _) =>
        {
            tool = start;
            return Task.FromResult((0, "Migrated."));
        }, Ct, urls: new Dictionary<string, string> { [Dev.WebVariable("Site")] = "http://localhost:5101", [Dev.HostVariable("Host")] = "http://localhost:5100" });

        Assert.Equal(("http://localhost:5101", "http://localhost:5100"), (tool!.Environment["Levee__Webs__Site"], tool.Environment["Levee__Hosts__Host"]));
    }

    [Fact]
    public async Task Run_again_on_what_it_made_it_runs_the_same_steps_which_make_only_whats_missing_and_grants_again()
    {
        var owner = new Owner(OwnerState.Empty);
        Task<(int, string)> Tool(ProcessStartInfo start, Action<string>? said, CancellationToken ct) => Task.FromResult((0, "Migrated."));
        await DevDatabase.ProvisionAsync(App(), Defaults, owner, Connection, "/app", Tool, Ct);
        var first = owner.Ran.ToList();
        owner.Ran.Clear();

        var again = await DevDatabase.ProvisionAsync(App(), Defaults, owner, Connection, "/app", Tool, Ct);

        Assert.Equal(first, owner.Ran);
        Assert.Equal(["Levee's schema up to date", "Oxbow's tables up to date", "no migrations yet", "app and jobs granted"], again.Did);
    }

    [Fact]
    public async Task Without_a_Tool_pending_migrations_are_applied_by_dotnet_ef_as_the_owner_and_only_those()
    {
        var owner = new Owner(OwnerState.Empty with { Applied = new HashSet<string>(["1_Init"]) });
        var ran = new List<ProcessStartInfo>();
        var migrations = new[] { new DevDatabase.Migration("1_Init", "/app/src/A/A.csproj", false, false), new DevDatabase.Migration("2_Notes", "/app/src/B/B.csproj", false, false) };

        await DevDatabase.ProvisionAsync(App(tool: null, dotnetEf: true, migrations), Defaults, owner, Connection, "/app", (start, _, _) =>
        {
            ran.Add(start);
            return Task.FromResult((0, ""));
        }, Ct);

        var ef = Assert.Single(ran);
        Assert.Equal(["ef", "database", "update", "--project", "/app/src/B/B.csproj", "--startup-project", "/app/src/B/B.csproj", "--connection", Connection, "--no-build"], ef.ArgumentList);
        var none = new List<ProcessStartInfo>();
        owner.State = owner.State with { Applied = new HashSet<string>(["1_Init", "2_Notes"]) };
        await DevDatabase.ProvisionAsync(App(tool: null, dotnetEf: true, migrations), Defaults, owner, Connection, "/app", (start, _, _) =>
        {
            none.Add(start);
            return Task.FromResult((0, ""));
        }, Ct);
        Assert.Empty(none);
    }

    [Fact]
    public async Task Pending_migrations_with_no_way_to_apply_them_are_refused_with_the_fix()
    {
        var app = App(tool: null, dotnetEf: false, new DevDatabase.Migration("1_Init", "/app/src/A/A.csproj", false, false));

        var refused = await Assert.ThrowsAsync<CliException>(() => DevDatabase.ProvisionAsync(app, Defaults, new Owner(OwnerState.Empty), Connection, "/app", (_, _, _) => Task.FromResult((0, "")), Ct));

        Assert.Contains("1 migration to apply (1_Init)", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: dotnet tool install dotnet-ef --version \"10.*\"", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_the_apps_migrations_make_dev_leaves_to_them_and_one_pending_where_dev_made_it_first_is_applied()
    {
        var app = App(tool: null, dotnetEf: true, new DevDatabase.Migration("1_Init", "/app/src/A/A.csproj", AddsLeveeSchema: true, InstallsJobs: true));
        var owner = new Owner(OwnerState.Empty);

        await DevDatabase.ProvisionAsync(app, Defaults, owner, Connection, "/app", (_, _, _) =>
        {
            owner.State = owner.State with { LeveeSchema = true, JobsVersion = Oxbow.OxbowSchema.LatestVersion, JobsGuard = true, Applied = new HashSet<string>(["1_Init"]) };
            return Task.FromResult((0, ""));
        }, Ct);

        Assert.DoesNotContain("levee_audit", owner.Ran[0], StringComparison.Ordinal);
        Assert.DoesNotContain("Oxbow schema version", owner.Ran[0], StringComparison.Ordinal);
        // No Tool to fill a search dotnet ef's migrations leave filling: dev does, as the owner.
        Assert.Equal(1, owner.Filled);
        // dev made both before the app had a migration: AddLeveeSchema and LeveeJobsSchema.Create make them again harmlessly.
        var made = new Owner(OwnerState.Empty with { LeveeSchema = true, JobsVersion = Oxbow.OxbowSchema.LatestVersion, JobsGuard = true });
        var ran = new List<ProcessStartInfo>();
        var provisioned = await DevDatabase.ProvisionAsync(app, Defaults, made, Connection, "/app", (start, _, _) =>
        {
            ran.Add(start);
            made.State = made.State with { Applied = new HashSet<string>(["1_Init"]) };
            return Task.FromResult((0, ""));
        }, Ct);
        Assert.Equal("ef", Assert.Single(ran).ArgumentList[0]);
        Assert.Contains("1 migration applied", provisioned.Did);
    }

    [Fact]
    public async Task Oxbows_tables_the_apps_migrations_leave_below_the_version_levee_calls_are_refused_naming_the_migration_to_add()
    {
        var app = App(tool: null, dotnetEf: true, new DevDatabase.Migration("1_Init", "/app/src/A/A.csproj", AddsLeveeSchema: true, InstallsJobs: true));
        var owner = new Owner(OwnerState.Empty);

        var refused = await Assert.ThrowsAsync<CliException>(() => DevDatabase.ProvisionAsync(app, Defaults, owner, Connection, "/app", (_, _, _) =>
        {
            owner.State = owner.State with { LeveeSchema = true, JobsVersion = 3, JobsGuard = true, Applied = new HashSet<string>(["1_Init"]) };
            return Task.FromResult((0, ""));
        }, Ct));

        Assert.StartsWith("Oxbow's queue public.oxbow_job is at schema version 3, and Levee's functions call what version 4 installs", refused.Message, StringComparison.Ordinal);
        Assert.Contains("migrationBuilder.Sql(LeveeJobsSchema.Create())", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(owner.Ran, sql => sql.Contains("levee_oxbow_cancel_job", StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_the_apps_Tool_makes_as_the_owner_dev_leaves_to_it()
    {
        var tool = Directory.CreateDirectory(Path.Combine(_dir, "src", "Acme.Desk.Tool")).FullName;
        File.WriteAllText(Path.Combine(_dir, "Acme.Desk.slnx"), """<Solution><Project Path="src/Acme.Desk.Tool/Acme.Desk.Tool.csproj" /></Solution>""");
        File.WriteAllText(Path.Combine(tool, "Acme.Desk.Tool.csproj"), "<Project><PropertyGroup><LeveeRole>Tool</LeveeRole></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(tool, "Owner.cs"), "internal static class Owner { public static string Sql => LeveeSchema.Create() + LeveeJobsSchema.Create(); }");
        File.WriteAllText(Path.Combine(tool, "Grants.cs"), "internal static class Grants { public static string Sql(string app) => LeveeSchema.Grants(app) + LeveeJobsSchema.Grants(app, \"jobs\"); }");
        var app = DevDatabase.Read(_dir) with { Jobs = true };
        var owner = new Owner(OwnerState.Empty);

        await DevDatabase.ProvisionAsync(app, Defaults, owner, Connection, _dir, (_, _, _) =>
        {
            owner.State = owner.State with { LeveeSchema = true, JobsVersion = Oxbow.OxbowSchema.LatestVersion, JobsGuard = true, Runtime = "app", Worker = "jobs", Enqueues = true };
            return Task.FromResult((0, "Migrated."));
        }, Ct);

        Assert.True(app.ToolMakesLeveeSchema && app.ToolInstallsJobs && app.ToolGrants);
        Assert.DoesNotContain("levee_audit", owner.Ran[0], StringComparison.Ordinal);
        Assert.DoesNotContain("Oxbow schema version", owner.Ran[0], StringComparison.Ordinal);
        Assert.Contains("create role jobs", owner.Ran[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_roles_the_Hosts_name_are_made_granted_and_given_to_the_Tool_with_the_owners_login()
    {
        var owner = new Owner(OwnerState.Empty);
        ProcessStartInfo? tool = null;
        var roles = new DevDatabase.Roles("desk_app", "desk_jobs");

        var provisioned = await DevDatabase.ProvisionAsync(App(), roles, owner, Connection, "/app", (start, _, _) =>
        {
            tool = start;
            return Task.FromResult((0, "Migrated."));
        }, Ct);

        Assert.Contains(Levee.EntityFrameworkCore.LeveeSchema.Roles("desk_app", "desk_jobs"), owner.Ran[0], StringComparison.Ordinal);
        Assert.DoesNotContain("create role app", owner.Ran[0], StringComparison.Ordinal);
        Assert.Contains("select 'desk_app'", owner.Ran[1], StringComparison.Ordinal);
        Assert.Equal(("postgres", "desk_app", "levee", "desk_jobs", "levee"),
            (tool!.Environment["Postgres__Logins__owner__Username"], tool.Environment["Postgres__Logins__app__Username"], tool.Environment["Postgres__Logins__app__Password"],
                tool.Environment["Postgres__Logins__jobs__Username"], tool.Environment["Postgres__Logins__jobs__Password"]));
        Assert.Equal("desk_app and desk_jobs granted", provisioned.Did[^1]);
        Assert.Equal(("desk_app", "levee"), (DevDatabase.Variables(["app"], roles, Names, 5433)["Postgres__Logins__app__Username"],
            DevDatabase.Variables(["app"], roles, Names, 5433)["Postgres__Logins__app__Password"]));
    }

    [Fact]
    public async Task The_drains_role_is_made_and_given_to_the_Tool_and_dev_grants_and_takes_back_no_drain()
    {
        var owner = new Owner(OwnerState.Empty);
        ProcessStartInfo? tool = null;
        var roles = new DevDatabase.Roles("app", "jobs", Drain: "drain");

        var provisioned = await DevDatabase.ProvisionAsync(App(), roles, owner, Connection, "/app", (start, _, _) =>
        {
            tool = start;
            return Task.FromResult((0, "Migrated."));
        }, Ct);

        Assert.Contains(Levee.EntityFrameworkCore.LeveeSchema.Roles("app", "jobs", "drain"), owner.Ran[0], StringComparison.Ordinal);
        Assert.Equal(("drain", "levee"), (tool!.Environment["Postgres__Logins__drain__Username"], tool.Environment["Postgres__Logins__drain__Password"]));
        Assert.Equal("drain", DevDatabase.Variables(["app", "drain"], roles, Names, 5433)["Postgres__Logins__drain__Username"]);
        // Referencing the events module declares no drain: a Tool that grants none leaves the role with nothing to read.
        Assert.DoesNotContain(owner.Ran, sql => sql.Contains("levee_drain_", StringComparison.Ordinal));
        Assert.DoesNotContain(provisioned.Did, did => did.Contains("drain", StringComparison.Ordinal));

        // A grant dev can't place as the app's declaration (an earlier release's, or the owner's by hand) is left as it is.
        var earlier = new Owner(OwnerState.Empty with { Drains = new HashSet<string>(["drain"]), DrainReaders = new HashSet<string>(["drain"]) });
        var kept = await DevDatabase.ProvisionAsync(App(), roles, earlier, Connection, "/app", (_, _, _) => Task.FromResult((0, "Migrated.")), Ct);
        Assert.DoesNotContain(earlier.Ran, sql => sql.Contains("levee_drain_", StringComparison.Ordinal));
        Assert.Equal("drain granted as a drain, which dev leaves as it is", kept.Did[^1]);
    }

    [Theory]
    [InlineData("using Schema = Levee.EntityFrameworkCore.LeveeSchema; internal static class Owner { public static string Sql(string[] drains) => Schema.Drains(drains); }", true)]
    [InlineData("internal static class Owner { public static string Sql(string[] drains) => Acme.Desk.Deploy.Grants.Drains(drains); }", true)]
    [InlineData("internal static class Owner { public static string Sql => \"\"; } // LeveeSchema.Drains( is for later", false)]
    [InlineData("internal static class Owner { public static string Sql => \"\"; } // LeveeSchema.DrainGrants( by hand, later", false)]
    public async Task What_the_Tool_grants_as_drains_is_read_from_what_its_run_left_however_its_source_spells_it(string source, bool grants)
    {
        var root = Path.Combine(_dir, $"spelled-{Guid.NewGuid():N}");
        var tool = Directory.CreateDirectory(Path.Combine(root, "src", "Acme.Desk.Tool")).FullName;
        File.WriteAllText(Path.Combine(root, "Acme.Desk.slnx"), """<Solution><Project Path="src/Acme.Desk.Tool/Acme.Desk.Tool.csproj" /></Solution>""");
        File.WriteAllText(Path.Combine(tool, "Acme.Desk.Tool.csproj"), "<Project><PropertyGroup><LeveeRole>Tool</LeveeRole></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(tool, "Owner.cs"), source);
        var declared = new HashSet<string>(["drain"]);
        // A drain an earlier run granted that the Tool's own record holds.
        var owner = new Owner(OwnerState.Empty with { Drains = declared, DrainReaders = declared, DrainsDeclared = grants ? declared : null });

        var provisioned = await DevDatabase.ProvisionAsync(DevDatabase.Read(root), new DevDatabase.Roles("app", "jobs", Drain: "drain"), owner, Connection, root,
            (_, _, _) => Task.FromResult((0, "Migrated.")), Ct);

        Assert.DoesNotContain(owner.Ran, sql => sql.Contains("levee_drain_", StringComparison.Ordinal));
        Assert.Equal(grants ? "drain granted by its Tool as the drains it declares" : "drain granted as a drain, which dev leaves as it is", provisioned.Did[^1]);
    }

    [Fact]
    public async Task A_kept_database_another_drain_role_still_reads_once_the_Tool_ran_is_refused_unless_the_Tools_LeveeSchema_Drains_recorded_it()
    {
        var roles = new DevDatabase.Roles("app", "jobs", Drain: "drain");
        var two = OwnerState.Empty with { DrainReaders = new HashSet<string>(["drain", "audit_drain"]) };

        Assert.StartsWith("Once the owner's setup ran, the database dev keeps still lets audit_drain read every scope's audit as a drain's role",
            DevDatabase.DrainedElsewhere(two, roles), StringComparison.Ordinal);
        Assert.StartsWith("Once the owner's setup ran, the database dev keeps still lets audit_drain read every scope's audit as a drain's role",
            DevDatabase.DrainedElsewhere(two with { DrainsDeclared = new HashSet<string>(["drain"]) }, roles), StringComparison.Ordinal);
        // The Tool's LeveeSchema.Drains takes back a role the app no longer declares itself.
        var recorded = two with { DrainsDeclared = new HashSet<string>(["drain", "audit_drain"]) };
        Assert.Null(DevDatabase.DrainedElsewhere(recorded, roles));
        Assert.Null(DevDatabase.GrantedElsewhere(two, roles));
        var planned = new Owner(recorded);
        await DevDatabase.ProvisionAsync(App(), roles, planned, Connection, "/app", (_, _, _) => Task.FromResult((0, "Migrated.")), Ct);
        Assert.DoesNotContain(planned.Ran, sql => sql.Contains("levee_drain_", StringComparison.Ordinal));
        // A Tool that leaves the other reader is refused once it ran, the reader named.
        var left = await Assert.ThrowsAsync<CliException>(() => DevDatabase.ProvisionAsync(App(), roles, new Owner(two), Connection, "/app",
            (_, _, _) => Task.FromResult((0, "Migrated.")), Ct));
        Assert.Contains("audit_drain", left.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_database_an_earlier_release_granted_another_drain_role_is_the_Tools_to_reconcile_before_dev_holds_it_to_the_Hosts()
    {
        // As 0.17.2 left it: its drain's role granted by hand, read by its audit policy, and no record of the drains the app declares.
        var roles = new DevDatabase.Roles("app", "jobs", Drain: "drain");
        var earlier = new HashSet<string>(["levee_drain"]);
        var owner = new Owner(OwnerState.Empty with { Drains = earlier, DrainReaders = earlier });
        var ran = false;

        var provisioned = await DevDatabase.ProvisionAsync(App(), roles, owner, Connection, "/app", (_, _, _) =>
        {
            // The Tool's first LeveeSchema.Drains run: the earlier role found by its policy and taken back, the declared one granted.
            ran = true;
            var declared = new HashSet<string>(["drain"]);
            owner.State = owner.State with { Drains = declared, DrainReaders = declared, DrainsDeclared = declared };
            return Task.FromResult((0, "Migrated."));
        }, Ct);

        Assert.True(ran);
        Assert.Equal("drain granted by its Tool as the drains it declares", provisioned.Did[^1]);
    }

    [Fact]
    public async Task A_Tool_that_grants_is_the_one_that_grants_and_dev_s_grant_steps_aside()
    {
        var owner = new Owner(OwnerState.Empty);
        var app = App() with { ToolGrants = true };

        var provisioned = await DevDatabase.ProvisionAsync(app, Defaults, owner, Connection, "/app", (_, _, _) =>
        {
            owner.State = owner.State with { Runtime = "app", Worker = "jobs", Enqueues = true };
            return Task.FromResult((0, "Migrated."));
        }, Ct);

        Assert.DoesNotContain(owner.Ran, sql => sql.Contains("levee_runtime() returns text", StringComparison.Ordinal));
        Assert.Contains("insert into public.levee_process_job_table", owner.Ran[^1], StringComparison.Ordinal);
        Assert.Equal("granted by its Tool", provisioned.Did[^1]);
    }

    [Theory]
    [InlineData(null, "jobs", true, "app by LeveeSchema.Grants(app)")]
    [InlineData("app", null, false, "jobs by LeveeJobsSchema.Grants(app, jobs)")]
    // Levee's grants reset the app's role, Oxbow's with them, whatever an earlier run's policy still names.
    [InlineData("app", "jobs", false, "jobs by LeveeJobsSchema.Grants(app, jobs)")]
    public async Task A_Tool_that_grants_and_leaves_a_role_ungranted_is_refused(string? runtime, string? worker, bool enqueues, string missing)
    {
        var owner = new Owner(OwnerState.Empty);
        var app = App() with { ToolGrants = true };

        var refused = await Assert.ThrowsAsync<CliException>(() => DevDatabase.ProvisionAsync(app, Defaults, owner, Connection, "/app", (_, _, _) =>
        {
            owner.State = owner.State with { Runtime = runtime, Worker = worker, Enqueues = enqueues };
            return Task.FromResult((0, "Migrated."));
        }, Ct));

        Assert.StartsWith("The app's Tool grants (it calls LeveeSchema.Grants), so dev doesn't, but once it ran the database wasn't granted to ", refused.Message, StringComparison.Ordinal);
        Assert.Contains(missing, refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("app", null, "app as the app's role")]
    [InlineData(null, "jobs", "jobs as the jobs role")]
    [InlineData("app", "jobs", "app as the app's role and jobs as the jobs role")]
    public async Task A_kept_database_granted_to_other_roles_is_refused_before_anything_runs_with_reset_as_the_fix(string? runtime, string? worker, string granted)
    {
        var owner = new Owner(OwnerState.Empty with { Runtime = runtime, Worker = worker });
        var ran = 0;

        var refused = await Assert.ThrowsAsync<CliException>(() => DevDatabase.ProvisionAsync(App(), new DevDatabase.Roles("desk_app", "desk_jobs"), owner, Connection, "/app",
            (_, _, _) => Task.FromResult((++ran, "")), Ct));

        Assert.StartsWith($"The database dev keeps is granted to {granted}, while the Hosts name ", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: dotnet levee dev --reset-database, which starts it empty and makes the roles the Hosts name", refused.Message, StringComparison.Ordinal);
        Assert.Empty(owner.Ran);
        Assert.Equal(0, ran);
    }

    [Fact]
    public async Task A_kept_database_granted_to_the_roles_the_Hosts_name_is_provisioned_again()
    {
        var owner = new Owner(OwnerState.Empty with { Runtime = "desk_app", Worker = "desk_jobs" });

        var provisioned = await DevDatabase.ProvisionAsync(App(), new DevDatabase.Roles("desk_app", "desk_jobs"), owner, Connection, "/app",
            (_, _, _) => Task.FromResult((0, "")), Ct);

        Assert.Equal("desk_app and desk_jobs granted", provisioned.Did[^1]);
    }

    [Fact]
    public async Task A_table_no_policy_holds_is_named_with_the_command_for_each_never_a_guess()
    {
        var provisioned = await DevDatabase.ProvisionAsync(App(), Defaults, new Owner(OwnerState.Empty, "notes", "billing.invoices"), Connection, "/app",
            (_, _, _) => Task.FromResult((0, "")), Ct);

        var said = DevDatabase.Said(Names, new DevDatabase.Started(5433, "made"), provisioned, [new Dev.Runnable("Host", "/app/Host.csproj", false)], Defaults);

        Assert.StartsWith($"Postgres: {Names.Container} on 127.0.0.1:5433, database acme_desk, made, migrated (Levee's schema made, Oxbow's tables installed, no migrations yet, app and jobs granted); "
            + "Host connects as app, its jobs as jobs.", said, StringComparison.Ordinal);
        Assert.Contains("2 tables have no policy", said, StringComparison.Ordinal);
        Assert.Contains("notes             dotnet levee db isolate notes <scope column>   or   dotnet levee db share notes", said, StringComparison.Ordinal);
        Assert.Contains("billing.invoices  dotnet levee db isolate billing.invoices <scope column>", said, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_Host_dev_provisions_for_is_given_the_server_and_its_logins_and_a_web_none()
    {
        var host = new Dev.Runnable("Host", "/app/src/Acme.Host/Acme.Host.csproj", Web: false);
        var site = new Dev.Runnable("Site", "/app/src/Acme.Site/Acme.Site.csproj", Web: true);
        var ports = DevPorts.Assign([host, site], new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(), _ => null, new Dictionary<string, int>(), _ => true, _ => null);
        var each = new Dictionary<string, IReadOnlyDictionary<string, string>> { [host.Project] = DevDatabase.Variables(["app", "jobs"], Defaults, Names, 5433) };

        var commands = Dev.Commands([host, site], ports, "/app", _ => null, each);

        var given = commands[0].Start.Environment;
        Assert.Equal(("127.0.0.1", "5433", "acme_desk", "Disable"), (given["Postgres__Host"], given["Postgres__Port"], given["Postgres__Database"], given["Postgres__SslMode"]));
        Assert.Equal(("app", "levee", "jobs", "levee"), (given["Postgres__Logins__app__Username"], given["Postgres__Logins__app__Password"],
            given["Postgres__Logins__jobs__Username"], given["Postgres__Logins__jobs__Password"]));
        Assert.False(given.ContainsKey("Postgres__Logins__owner__Username"));
        Assert.False(commands[1].Start.Environment.ContainsKey("Postgres__Host"));
    }

    [Fact]
    public void Its_port_is_remembered_beside_the_projects_and_no_project_takes_it()
    {
        DevPorts.Remember(_dir, Names.Container, 5433);
        var host = new Dev.Runnable("Host", Path.Combine(_dir, "Acme.Host.csproj"), Web: false);

        var ports = DevPorts.Assign([host], new Dictionary<string, IReadOnlyList<DevPorts.Launched>>(), _ => null, DevPorts.Remembered(_dir), _ => true, _ => null);

        Assert.Equal(5433, DevPorts.Remembered(_dir)[Names.Container]);
        Assert.NotEqual(5433, ports[0].Port);
    }

    [Fact]
    public void The_app_is_read_from_its_files_its_jobs_its_tool_and_its_migrations()
    {
        File.WriteAllText(Path.Combine(_dir, "Acme.Desk.slnx"), """<Solution><Project Path="src/Acme.Desk.Adapters/Acme.Desk.Adapters.csproj" /></Solution>""");
        var adapters = Directory.CreateDirectory(Path.Combine(_dir, "src", "Acme.Desk.Adapters", "Migrations")).Parent!.FullName;
        File.WriteAllText(Path.Combine(adapters, "Acme.Desk.Adapters.csproj"), "<Project><ItemGroup><PackageReference Include=\"Levee.Oxbow\" /></ItemGroup></Project>");
        File.WriteAllText(Path.Combine(adapters, "Migrations", "20261129000000_Init.cs"), """
            [DbContext(typeof(AppDbContext))]
            [Migration("20261129000000_Init")]
            public partial class Init : Migration { protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.AddLeveeSchema(); }
            """);
        Directory.CreateDirectory(Path.Combine(adapters, "obj"));
        File.WriteAllText(Path.Combine(adapters, "obj", "Copy.cs"), "[Migration(\"20261129000000_Copy\")]");

        var app = DevDatabase.Read(_dir);

        Assert.Equal(("Acme.Desk", true, null, false), (app.Name, app.Jobs, app.Tool, app.DotnetEf));
        var migration = Assert.Single(app.Migrations);
        Assert.Equal(new DevDatabase.Migration("20261129000000_Init", Path.Combine(adapters, "Acme.Desk.Adapters.csproj"), AddsLeveeSchema: true, InstallsJobs: false), migration);
    }

    [Fact]
    public void A_project_the_solution_doesnt_list_is_no_part_of_the_app_wherever_it_sits()
    {
        File.WriteAllText(Path.Combine(_dir, "Acme.Desk.slnx"), """<Solution><Project Path="src/Acme.Desk.Adapters/Acme.Desk.Adapters.csproj" /></Solution>""");
        var adapters = Directory.CreateDirectory(Path.Combine(_dir, "src", "Acme.Desk.Adapters")).FullName;
        File.WriteAllText(Path.Combine(adapters, "Acme.Desk.Adapters.csproj"), "<Project><PropertyGroup><LeveeRole>Adapter</LeveeRole></PropertyGroup></Project>");
        // A copy of the docs' examples, a vendored sample: its own Tool, jobs and a migration.
        var vendored = Directory.CreateDirectory(Path.Combine(_dir, "levee-docs", "Examples", "Examples.Tool")).FullName;
        File.WriteAllText(Path.Combine(vendored, "Examples.Tool.csproj"),
            "<Project><PropertyGroup><LeveeRole>Tool</LeveeRole></PropertyGroup><ItemGroup><PackageReference Include=\"Levee.Oxbow\" /></ItemGroup></Project>");
        File.WriteAllText(Path.Combine(vendored, "Owner.cs"), "[Migration(\"20260101000000_Theirs\")] class M { string S => LeveeSchema.Grants(\"app\"); }");
        // A project nested in the app's, unlisted: its sources aren't the Adapters'.
        var nested = Directory.CreateDirectory(Path.Combine(adapters, "Sample")).FullName;
        File.WriteAllText(Path.Combine(nested, "Sample.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(nested, "Init.cs"), "[Migration(\"20260101000000_Nested\")] class N { }");

        var app = DevDatabase.Read(_dir);

        Assert.Equal((false, 0, 0, false), (app.Jobs, app.Tools.Count, app.Migrations.Count, app.ToolGrants));
    }

    [Fact]
    public void Several_Tools_in_the_solution_are_refused_naming_them_and_none_is_no_Tool()
    {
        var several = new DevDatabase.App("Acme.Desk", Jobs: false, ["/app/src/Acme.Desk.Tool/Acme.Desk.Tool.csproj", "/app/tools/Seed/Seed.csproj"], [], DotnetEf: false);
        var none = several with { Tools = [] };

        var refused = Assert.Throws<CliException>(() => several.Tool);

        Assert.Null(none.Tool);
        Assert.StartsWith("The app's solution lists 2 Tool projects (Acme.Desk.Tool.csproj, Seed.csproj)", refused.Message, StringComparison.Ordinal);
        Assert.Contains(" Fix: ", refused.Message, StringComparison.Ordinal);
    }

    private static readonly IReadOnlyList<DevDatabase.ComposedModule> Tally = [new("tally", 2, [])];

    private static Task<(int, string)> Installs(Owner owner, int version)
    {
        owner.State = owner.State with { Modules = new Dictionary<string, int> { ["tally"] = version } };
        return Task.FromResult((0, "Migrated."));
    }

    [Fact]
    public async Task A_Levee_module_with_tables_is_the_Tools_to_install_refused_where_the_app_has_none()
    {
        var refused = await Assert.ThrowsAsync<CliException>(() => DevDatabase.ProvisionAsync(App(tool: null) with { Modules = Tally }, Defaults, new Owner(OwnerState.Empty),
            Connection, "/app", (_, _, _) => Task.FromResult((0, "")), Ct));

        Assert.Equal(DevDatabase.ModulesUninstalled(Tally), refused.Message);
        Assert.Contains("dotnet levee new --tool writes a Tool that does", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A Tool whose source never spells LeveeSchema.Modules (an alias, a helper in a project it references) is run, and held by what it installed.</summary>
    [Fact]
    public async Task A_Tool_that_installs_the_modules_however_it_spells_it_runs_and_is_held_by_what_it_installed()
    {
        var tool = Directory.CreateDirectory(Path.Combine(_dir, "aliased", "src", "Acme.Desk.Tool")).FullName;
        var root = Path.Combine(_dir, "aliased");
        File.WriteAllText(Path.Combine(root, "Acme.Desk.slnx"), """<Solution><Project Path="src/Acme.Desk.Tool/Acme.Desk.Tool.csproj" /></Solution>""");
        File.WriteAllText(Path.Combine(tool, "Acme.Desk.Tool.csproj"), "<Project><PropertyGroup><LeveeRole>Tool</LeveeRole></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(tool, "Owner.cs"), "using Install = Levee.EntityFrameworkCore.LeveeSchema; internal static class Owner { public static string Sql => Install.Modules(LeveeComposition.Modules); }");
        var owner = new Owner(OwnerState.Empty);
        var ran = false;

        var made = await DevDatabase.ProvisionAsync(DevDatabase.Read(root) with { Modules = Tally }, Defaults, owner, Connection, root,
            (_, _, _) => { ran = true; return Installs(owner, 2); }, Ct);

        Assert.True(ran);
        Assert.Contains("Levee's module tally installed by its Tool", made.Did);
    }

    [Fact]
    public async Task A_fresh_database_and_a_kept_one_take_the_modules_the_Tool_installs_and_are_granted_after()
    {
        var fresh = new Owner(OwnerState.Empty);
        var kept = new Owner(OwnerState.Empty with { LeveeSchema = true, Modules = new Dictionary<string, int> { ["tally"] = 2 } });

        var made = await DevDatabase.ProvisionAsync(App() with { Modules = Tally }, Defaults, fresh, Connection, "/app",
            (_, _, _) => Installs(fresh, 2), Ct);
        var again = await DevDatabase.ProvisionAsync(App() with { Modules = Tally }, Defaults, kept, Connection, "/app",
            (_, _, _) => Installs(kept, 2), Ct);

        Assert.Contains("Levee's module tally installed by its Tool", made.Did);
        Assert.Contains("Levee's module tally installed by its Tool", again.Did);
        // Levee's grants after the Tool, which give the runtime role each module's functions.
        Assert.Contains(fresh.Ran, sql => sql.Contains("levee_module_function", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_Tool_that_leaves_a_module_missing_or_older_is_refused_after_it_runs_naming_each_version()
    {
        var fresh = new Owner(OwnerState.Empty);
        var kept = new Owner(OwnerState.Empty with { LeveeSchema = true, Modules = new Dictionary<string, int> { ["tally"] = 1 } });

        var missing = await Assert.ThrowsAsync<CliException>(() => DevDatabase.ProvisionAsync(App() with { Modules = Tally }, Defaults, fresh,
            Connection, "/app", (_, _, _) => Task.FromResult((0, "Migrated.")), Ct));
        var older = await Assert.ThrowsAsync<CliException>(() => DevDatabase.ProvisionAsync(App() with { Modules = Tally }, Defaults, kept,
            Connection, "/app", (_, _, _) => Installs(kept, 1), Ct));

        Assert.StartsWith("Acme.Desk.Tool ran, and Levee's module tally isn't installed at this release's version: tally missing, 2 composed.", missing.Message, StringComparison.Ordinal);
        Assert.StartsWith("Acme.Desk.Tool ran, and Levee's module tally isn't installed at this release's version: tally at 1, 2 composed.", older.Message, StringComparison.Ordinal);
        Assert.Contains(" Fix: run LeveeSchema.Modules(LeveeComposition.Modules)", older.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_module_without_tables_asks_nothing_of_the_Tool()
    {
        var owner = new Owner(OwnerState.Empty);

        var provisioned = await DevDatabase.ProvisionAsync(App() with { Modules = [new("greeter", 0, [])] }, Defaults, owner, Connection, "/app",
            (_, _, _) => Task.FromResult((0, "Migrated.")), Ct);

        Assert.DoesNotContain(provisioned.Did, d => d.Contains("Levee's module", StringComparison.Ordinal));
    }
}
