namespace Levee.Cli.Tests;

/// <summary>
/// The database dev makes for a checkout, over a Docker that's a fake: its names, the container and volume it makes and
/// whose they say they are, what it refuses to use or remove, the image it runs, and down and prune.
/// </summary>
public sealed class DevCheckoutTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-dev-checkout-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Machine = "this-machine";

    private static readonly DevDatabase.Names Names = DevDatabase.For("Acme.Desk", "/work/acme-desk", Machine);

    private static readonly DevDatabase.Names Other = DevDatabase.For("Acme.Desk", "/work/acme-desk-feature", Machine);

    private const string Image = DevDatabase.DefaultImage;

    private static Task<DevDatabase.Started> Start(FakeDocker docker, DevDatabase.Names names, string image = Image, bool reset = false, int port = 5433) =>
        DevDatabase.StartAsync(docker, names, image, reset, refused => refused.Count > 0 ? refused.Max() + 1 : port, Ct);

    [Fact]
    public void Each_checkout_of_an_app_has_its_own_container_and_volume_the_same_checkout_always_the_same()
    {
        Assert.Matches("^levee-acme-desk-dev-[0-9a-f]{12}$", Names.Container);
        Assert.NotEqual(Names.Container, Other.Container);
        Assert.Equal(Names, DevDatabase.For("Acme.Desk", "/work/acme-desk", Machine));
        Assert.Equal((Names.Container, "acme_desk", "levee-acme-desk-dev"), (Names.Volume, Names.Database, Names.Legacy));
        Assert.Equal("app_2fa", DevDatabase.For("2FA", "/x", Machine).Database);
    }

    [Fact]
    public void A_checkout_is_its_app_roots_real_path_from_anywhere_in_it_and_through_a_link()
    {
        var app = Path.Combine(_dir, "Acme.Desk");
        Directory.CreateDirectory(Path.Combine(app, "src", "Acme.Desk.Host"));
        File.WriteAllText(Path.Combine(app, "Acme.Desk.slnx"), "<Solution />");
        var link = Path.Combine(_dir, "linked");
        Directory.CreateSymbolicLink(link, app);

        var fromRoot = DevDatabase.For(DevDatabase.Root(app));

        Assert.Equal(fromRoot, DevDatabase.For(DevDatabase.Root(Path.Combine(app, "src", "Acme.Desk.Host"))));
        Assert.Equal(fromRoot, DevDatabase.For(DevDatabase.Root(link)));
        Assert.Equal("Acme.Desk", fromRoot.App);
    }

    [Fact]
    public async Task A_first_run_makes_the_volume_labeled_with_its_image_then_the_container_labeled_on_the_loopback()
    {
        var docker = new FakeDocker();

        var started = await Start(docker, Names);

        Assert.Equal(new DevDatabase.Started(5433, "made"), started);
        var labels = $"--label levee.dev=postgres --label levee.dev.app=Acme.Desk --label levee.dev.checkout=/work/acme-desk --label levee.dev.machine={Machine}";
        Assert.Equal([
            "info --format {{.ServerVersion}}", $"container inspect {Names.Container}", $"volume inspect {Names.Volume}",
            $"volume create {labels} --label levee.dev.image={Image} {Names.Volume}",
            $"volume inspect {Names.Volume}",
            $"run --detach --name {Names.Container} --publish 127.0.0.1:5433:5432 --volume {Names.Volume}:/var/lib/postgresql/data "
                + $"--env POSTGRES_PASSWORD=levee --env POSTGRES_DB=acme_desk --env PGDATA=/var/lib/postgresql/data {labels} {Image}",
        ], docker.Ran);
    }

    [Fact]
    public async Task Two_checkouts_of_one_app_run_side_by_side_the_second_moving_past_the_port_the_first_bound()
    {
        var docker = new FakeDocker();
        await Start(docker, Names);
        docker.Taken.Add(5433);

        var second = await Start(docker, Other);

        Assert.Equal(new DevDatabase.Started(5434, "made"), second);
        Assert.Equal([Names.Container, Other.Container], docker.Containers.Keys);
        Assert.Contains($"rm --force --volumes {Other.Container}", docker.Ran);
        Assert.True(docker.Volumes.ContainsKey(Other.Volume));
    }

    [Fact]
    public async Task A_port_docker_refused_is_never_chosen_again_though_the_host_calls_it_free()
    {
        var docker = new FakeDocker();
        await Start(docker, Names, port: 5433);
        docker.Containers[Names.Container].Running = false;
        docker.Taken.UnionWith([5433, 5434]);

        // As dev chooses: the port remembered first, then the first free from 5433, by a probe that sees nothing docker holds.
        var moved = await DevDatabase.StartAsync(docker, Names, Image, reset: false, refused => DevDatabase.Port(5433, refused, _ => true), Ct);

        Assert.Equal(5435, moved.Port);
        Assert.Equal([5433, 5434, 5435], docker.Ran.Where(r => r.StartsWith("run ", StringComparison.Ordinal))
            .Select(r => int.Parse(r.Split("--publish 127.0.0.1:")[1].Split(':')[0], System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public async Task A_running_container_is_kept_a_stopped_one_started_and_one_whose_port_is_taken_made_again_its_volume_kept()
    {
        var docker = new FakeDocker();
        await Start(docker, Names, port: 5440);
        Assert.Equal(new DevDatabase.Started(5440, "running"), await Start(docker, Names));

        docker.Containers[Names.Container].Running = false;
        Assert.Equal(new DevDatabase.Started(5440, "started"), await Start(docker, Names));

        docker.Containers[Names.Container].Running = false;
        docker.Taken.Add(5440);
        var moved = await Start(docker, Names);

        Assert.Equal(5441, moved.Port);
        Assert.Contains("its data kept, since 5440 was taken", moved.Did, StringComparison.Ordinal);
        Assert.DoesNotContain(docker.Ran, r => r.StartsWith("volume rm", StringComparison.Ordinal));
        Assert.True(docker.Volumes.ContainsKey(Names.Volume));
    }

    [Fact]
    public async Task A_stopped_container_that_fails_to_start_for_another_reason_is_refused_and_kept()
    {
        var docker = new FakeDocker();
        await Start(docker, Names);
        docker.Containers[Names.Container].Running = false;
        docker.Answers["start"] = (1, "Error response from daemon: error while creating mount source path: permission denied");

        var refused = await Assert.ThrowsAsync<CliException>(() => Start(docker, Names));

        Assert.Contains("permission denied", refused.Message, StringComparison.Ordinal);
        Assert.True(docker.Containers.ContainsKey(Names.Container));
        Assert.DoesNotContain(docker.Ran, r => r.StartsWith("rm ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reset_removes_this_checkouts_container_and_volume_first_and_no_other_checkouts()
    {
        var docker = new FakeDocker();
        await Start(docker, Names);
        await Start(docker, Other, port: 5434);

        var started = await Start(docker, Names, reset: true);

        Assert.Equal("made afresh", started.Did);
        Assert.Contains($"rm --force --volumes {Names.Container}", docker.Ran);
        Assert.Contains($"volume rm {Names.Volume}", docker.Ran);
        Assert.True(docker.Containers[Other.Container].Running);
        Assert.DoesNotContain(docker.Ran, r => r.Contains($"rm --force --volumes {Other.Container}", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("container")]
    [InlineData("volume")]
    public async Task One_of_its_name_dev_didnt_make_for_this_checkout_is_refused_never_used_or_removed(string kind)
    {
        var docker = new FakeDocker();
        if (kind == "container")
        {
            docker.Containers[Names.Container] = new(new(StringComparer.Ordinal), Names.Volume, 5433, Image) { Running = true };
        }
        else
        {
            docker.Volumes[Names.Volume] = new(StringComparer.Ordinal) { ["levee.dev"] = "postgres", ["levee.dev.app"] = "Acme.Desk", ["levee.dev.checkout"] = "/elsewhere" };
        }

        var refused = await Assert.ThrowsAsync<CliException>(() => Start(docker, Names, reset: true));

        Assert.StartsWith($"A {kind} named {Names.Container} is there, and dev didn't make it for this checkout (/work/acme-desk), so it neither uses nor removes it. Fix: ",
            refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(docker.Ran, r => r.StartsWith("rm ", StringComparison.Ordinal) || r.StartsWith("volume rm", StringComparison.Ordinal) || r.StartsWith("run ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task One_another_machine_made_for_the_same_path_is_refused()
    {
        var docker = new FakeDocker();
        await Start(docker, DevDatabase.For("Acme.Desk", "/work/acme-desk", "another-machine"));

        await Assert.ThrowsAsync<CliException>(() => Start(docker, Names));
    }

    [Fact]
    public async Task A_volume_another_run_made_between_the_look_and_the_create_is_checked_before_its_attached()
    {
        var docker = new FakeDocker();
        docker.Meanwhile = volume => docker.Volumes[volume] = new(StringComparer.Ordinal)
        {
            ["levee.dev"] = "postgres", ["levee.dev.app"] = "Acme.Desk", ["levee.dev.checkout"] = "/work/acme-desk", ["levee.dev.machine"] = "another-machine",
            ["levee.dev.image"] = Image,
        };

        await Assert.ThrowsAsync<CliException>(() => Start(docker, Names));

        Assert.DoesNotContain(docker.Ran, r => r.StartsWith("run ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_volume_this_checkout_made_meanwhile_on_another_image_is_refused_before_its_attached()
    {
        var docker = new FakeDocker();
        docker.Meanwhile = volume => docker.Volumes[volume] = new(StringComparer.Ordinal)
        {
            ["levee.dev"] = "postgres", ["levee.dev.app"] = "Acme.Desk", ["levee.dev.checkout"] = "/work/acme-desk", ["levee.dev.machine"] = Machine,
            ["levee.dev.image"] = "pgvector/pgvector:pg17",
        };

        var refused = await Assert.ThrowsAsync<CliException>(() => Start(docker, Names));

        Assert.StartsWith($"{Names.Volume} holds data pgvector/pgvector:pg17 wrote", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(docker.Ran, r => r.StartsWith("run ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Docker_failing_to_say_what_a_container_is_refuses_the_run_and_changes_nothing()
    {
        var docker = new FakeDocker();
        docker.Answers["container inspect"] = (1, "Cannot connect to the Docker daemon at unix:///var/run/docker.sock: dial unix /var/run/docker.sock: connect: no such file or directory");

        var refused = await Assert.ThrowsAsync<CliException>(() => Start(docker, Names));

        Assert.Contains("docker couldn't say what", refused.Message, StringComparison.Ordinal);
        Assert.Equal(["info --format {{.ServerVersion}}", $"container inspect {Names.Container}"], docker.Ran);
    }

    [Fact]
    public async Task Data_another_image_wrote_is_refused_with_reset_as_the_fix_and_reset_makes_it_on_the_new_one()
    {
        var docker = new FakeDocker();
        await Start(docker, Names);
        // As Docker Desktop's delete leaves it: the volume outlives the container, and with it the image that wrote it.
        docker.Containers.Remove(Names.Container);

        var refused = await Assert.ThrowsAsync<CliException>(() => Start(docker, Names, "pgvector/pgvector:pg17"));
        var kept = await Start(docker, Names);
        var reset = await Start(docker, Names, "pgvector/pgvector:pg17", reset: true);

        Assert.Equal($"{Names.Volume} holds data postgres:17-alpine wrote, and the app's Hosts now name pgvector/pgvector:pg17 (LeveeDevPostgresImage): one image's Postgres "
            + "isn't held to read another's. Fix: dotnet levee dev --reset-database, which makes it afresh on pgvector/pgvector:pg17; or name postgres:17-alpine again.", refused.Message);
        Assert.Equal("made", kept.Did);
        Assert.Equal("made afresh", reset.Did);
        Assert.Equal("pgvector/pgvector:pg17", docker.Volumes[Names.Volume]["levee.dev.image"]);
        Assert.Equal("pgvector/pgvector:pg17", docker.Containers[Names.Container].Image);
    }

    [Fact]
    public async Task Docker_not_running_fails_the_run_with_its_fix()
    {
        var docker = new FakeDocker();
        docker.Answers["info"] = (1, "Cannot connect to the Docker daemon at unix:///var/run/docker.sock. Is the docker daemon running?");

        var refused = await Assert.ThrowsAsync<CliException>(() => Start(docker, Names));

        Assert.Contains("Docker isn't running (Cannot connect to the Docker daemon", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: start Docker (Docker Desktop, or colima start) and run dotnet levee dev again; or set the Postgres settings (Postgres:Host", refused.Message, StringComparison.Ordinal);
        Assert.Contains("dotnet levee dev --no-database", refused.Message, StringComparison.Ordinal);
        Assert.Single(docker.Ran);
    }

    private static Dev.Runnable Host(string name) => new(name, $"/app/src/Acme.Desk.{name}/Acme.Desk.{name}.csproj", Web: false);

    [Fact]
    public void The_image_is_the_one_the_Hosts_name_a_Host_naming_none_taking_it_and_the_default_where_none_does()
    {
        Assert.Equal(DevDatabase.DefaultImage, DevDatabase.Image([]));
        Assert.Equal(DevDatabase.DefaultImage, DevDatabase.Image([(Host("Server"), ""), (Host("Worker"), null)]));
        Assert.Equal("pgvector/pgvector:pg17", DevDatabase.Image([(Host("Server"), " pgvector/pgvector:pg17\n"), (Host("Worker"), "")]));
    }

    [Fact]
    public async Task A_test_project_carries_the_image_the_Hosts_name_into_its_run_and_none_where_the_app_names_none()
    {
        string Project(string name, string role)
        {
            var project = Path.Combine(_dir, name, $"{name}.csproj");
            Directory.CreateDirectory(Path.GetDirectoryName(project)!);
            File.WriteAllText(project, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework><LeveeRole>{role}</LeveeRole></PropertyGroup>
                  <Import Project="{BriefTests.Repo}/src/Levee/build/Levee.targets" />
                </Project>
                """);
            return project;
        }
        var host = Project("Server", "Host");
        var tests = Project("Server.Tests", "PipelineTest");
        async Task<string?> Carried()
        {
            // The target the build runs before the runtimeconfig's inputs are hashed, so its items are what the run gets.
            var ran = await Child.RunAsync(Child.Dotnet(["msbuild", tests, "-nologo", .. Child.NoNodeReuse, "-t:_LeveeDevPostgresImage", "-getItem:RuntimeHostConfigurationOption"]),
                Child.Evaluate, Ct);
            Assert.True(ran.Code == 0, ran.Said);
            using var evaluated = System.Text.Json.JsonDocument.Parse(ran.Output);
            return evaluated.RootElement.GetProperty("Items").GetProperty("RuntimeHostConfigurationOption").EnumerateArray()
                .Where(o => o.GetProperty("Identity").GetString() == "Levee.DevPostgresImage").Select(o => o.GetProperty("Value").GetString()).SingleOrDefault();
        }

        Assert.Null(await Carried());
        Assert.Equal(DevDatabase.DefaultImage, DevPostgresImage.Of(null));

        File.WriteAllText(Path.Combine(_dir, "Directory.Build.props"), """
            <Project><PropertyGroup><LeveeDevPostgresImage>postgres:16-alpine</LeveeDevPostgresImage></PropertyGroup></Project>
            """);
        // Imported after Levee.targets, as a package's are: the value evaluation ends with is the one carried.
        File.WriteAllText(Path.Combine(_dir, "Directory.Build.targets"), """
            <Project><PropertyGroup><LeveeDevPostgresImage> pgvector/pgvector:pg17 </LeveeDevPostgresImage></PropertyGroup></Project>
            """);

        Assert.Equal("pgvector/pgvector:pg17", await Carried());
        Assert.Equal("pgvector/pgvector:pg17", await DevDatabase.ImageAsync([new Dev.Runnable("Server", host, Web: false)], Ct));
    }

    [Fact]
    public void Hosts_naming_different_images_or_one_docker_cant_pull_are_refused()
    {
        var different = Assert.Throws<CliException>(() => DevDatabase.Image([(Host("Server"), "pgvector/pgvector:pg17"), (Host("Worker"), "postgres:17-alpine")]));
        var flag = Assert.Throws<CliException>(() => DevDatabase.Image([(Host("Server"), "--privileged")]));

        Assert.Equal("The Hosts dotnet levee dev gives its database name different images as LeveeDevPostgresImage: Server pgvector/pgvector:pg17, Worker postgres:17-alpine, "
            + "and the database runs on one. Fix: name it once, in the app's Directory.Build.props: <LeveeDevPostgresImage>pgvector/pgvector:pg17</LeveeDevPostgresImage>.", different.Message);
        Assert.Contains("isn't an image docker pulls by name", flag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Down_stops_this_checkouts_container_its_data_kept_and_says_when_theres_nothing_to_stop()
    {
        var docker = new FakeDocker();
        Assert.StartsWith($"There's no {Names.Container}", await DevDatabase.DownAsync(docker, Names, Ct), StringComparison.Ordinal);
        await Start(docker, Names);
        await Start(docker, Other, port: 5434);

        var stopped = await DevDatabase.DownAsync(docker, Names, Ct);
        var again = await DevDatabase.DownAsync(docker, Names, Ct);

        Assert.Equal($"{Names.Container} stopped, its data kept: dotnet levee dev starts it again.", stopped);
        Assert.Equal($"{Names.Container} isn't running: nothing to stop.", again);
        Assert.False(docker.Containers[Names.Container].Running);
        Assert.True(docker.Containers[Other.Container].Running);
        Assert.True(docker.Volumes.ContainsKey(Names.Volume));
    }

    [Fact]
    public async Task Prune_removes_a_gone_checkouts_container_and_volume_and_keeps_every_other()
    {
        var docker = new FakeDocker();
        var gone = DevDatabase.For("Acme.Desk", "/work/acme-desk-old", Machine);
        var unreadable = DevDatabase.For("Acme.Desk", "/mnt/unreadable", Machine);
        var elsewhere = DevDatabase.For("Acme.Desk", "/work/acme-desk-old2", "another-machine");
        var otherApp = DevDatabase.For("Acme.Billing", "/work/acme-billing-old", Machine);
        foreach (var (names, port) in new[] { (Names, 5433), (Other, 5434), (gone, 5435), (unreadable, 5436), (elsewhere, 5437), (otherApp, 5438) })
        {
            await Start(docker, names, port: port);
        }
        docker.Containers[Other.Container].Running = false;
        // A gone checkout whose container was removed by hand: its volume alone.
        var volumeAlone = DevDatabase.For("Acme.Desk", "/work/acme-desk-older", Machine);
        await Start(docker, volumeAlone, port: 5439);
        docker.Containers.Remove(volumeAlone.Container);
        string[] missing = ["/work/acme-desk-old", "/work/acme-desk-old2", "/work/acme-desk-older", "/work/acme-billing-old"];

        var said = await DevDatabase.PruneAsync(docker, Names, missing.Contains, Ct);

        Assert.Equal([
            $"Removed {gone.Container}, the container of /work/acme-desk-old, which is gone.",
            $"Removed {gone.Volume}, the data of /work/acme-desk-old, which is gone.",
            $"Removed {volumeAlone.Volume}, the data of /work/acme-desk-older, which is gone.",
        ], said);
        Assert.Equal([Names.Container, Other.Container, unreadable.Container, elsewhere.Container, otherApp.Container], docker.Containers.Keys);
        Assert.Equal([Names.Volume, Other.Volume, unreadable.Volume, elsewhere.Volume, otherApp.Volume], docker.Volumes.Keys);
    }

    [Fact]
    public async Task Prune_keeps_a_gone_checkouts_container_whose_data_isnt_its_own_volume()
    {
        var docker = new FakeDocker();
        var gone = DevDatabase.For("Acme.Desk", "/work/acme-desk-old", Machine);
        await Start(docker, gone);
        docker.Containers[gone.Container] = docker.Containers[gone.Container] with { Volume = "3f2a9c" };
        docker.Volumes.Remove(gone.Volume);

        var said = await DevDatabase.PruneAsync(docker, Names, _ => true, Ct);

        Assert.StartsWith("Nothing to prune", said[0], StringComparison.Ordinal);
        Assert.True(docker.Containers.ContainsKey(gone.Container));
    }

    [Fact]
    public async Task Prune_with_nothing_gone_says_so()
    {
        var docker = new FakeDocker();
        await Start(docker, Names);

        Assert.Equal(["Nothing to prune: every database dev made for Acme.Desk on this machine is a checkout's that's still there."],
            await DevDatabase.PruneAsync(docker, Names, _ => true, Ct));
    }

    [Fact]
    public void A_path_is_gone_only_when_the_file_system_says_nothing_is_there()
    {
        Assert.False(DevDatabase.Gone(_dir));
        Assert.True(DevDatabase.Gone(Path.Combine(_dir, "removed-worktree")));
        Assert.True(DevDatabase.Gone(Path.Combine(_dir, "removed", "worktree")));
    }

    private static Dictionary<string, string> LegacyLabels() => new(StringComparer.Ordinal) { ["levee.dev"] = "postgres" };

    [Fact]
    public async Task The_app_wide_database_from_before_is_named_with_how_to_retire_it_never_removed()
    {
        var docker = new FakeDocker();
        docker.Containers[Names.Legacy] = new(LegacyLabels(), Names.Legacy, 5433, Image) { Running = true };
        docker.Volumes[Names.Legacy] = new(StringComparer.Ordinal);

        var said = await DevDatabase.PruneAsync(docker, Names, _ => true, Ct);

        Assert.Equal("levee-acme-desk-dev, the one database every checkout of Acme.Desk shared before each had its own, is kept: a checkout on an earlier Levee still uses it. "
            + "Once none does: docker rm --force --volumes levee-acme-desk-dev && docker volume rm levee-acme-desk-dev", said[^1]);
        Assert.True(docker.Containers.ContainsKey(Names.Legacy));
        Assert.True(docker.Volumes.ContainsKey(Names.Legacy));
    }

    [Fact]
    public async Task An_app_wide_container_whose_data_isnt_its_volume_is_named_without_a_volume_to_remove_and_a_volume_alone_not_at_all()
    {
        var unexpected = new FakeDocker();
        unexpected.Containers[Names.Legacy] = new(LegacyLabels(), "3f2a9c", 5433, Image);
        var alone = new FakeDocker();
        alone.Volumes[Names.Legacy] = new(StringComparer.Ordinal);
        var unlabeled = new FakeDocker();
        unlabeled.Containers[Names.Legacy] = new(new(StringComparer.Ordinal), Names.Legacy, 5433, Image);

        var said = await DevDatabase.LegacyAsync(unexpected, Names, Ct);

        Assert.EndsWith("Its data isn't in the volume levee-acme-desk-dev, as dev made it, so dev names none to remove. Once no checkout uses it: docker rm --force levee-acme-desk-dev",
            said, StringComparison.Ordinal);
        Assert.Null(await DevDatabase.LegacyAsync(alone, Names, Ct));
        Assert.Null(await DevDatabase.LegacyAsync(unlabeled, Names, Ct));
    }
}
