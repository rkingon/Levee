using System.Text.Json;
using Microsoft.CodeAnalysis;

namespace Levee.Cli.Tests;

/// <summary>
/// A Host's architecture model, read from assemblies Levee's own generator built: what each proves is known, saying what
/// proves it, and what nothing in the build proves is unknown, saying why.
/// </summary>
public sealed class DiagramTests
{
    private const string Contracts = """
        using Levee;
        namespace App;
        [Operation("notes.create", "member", Summary = "Writes a note.", Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
        public sealed record CreateNote(System.Guid Id, string Tenant, string Text) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Tenant; }
        [Operation("notes.watch", "member", Summary = "Each note as it's written.")]
        public sealed record WatchNotes(string Tenant) : ISubscription<string>, IScopedOperation { string IScopedOperation.ScopeKey => Tenant; }
        """;

    private const string Application = """
        using Levee;
        namespace App;
        [Port] public interface IClock { System.DateTimeOffset Now { get; } }
        public sealed class CreateNoteHandler : IOperationHandler<CreateNote, Unit>
        {
            public Task<Result<Unit>> HandleAsync(CreateNote operation, OperationContext context, CancellationToken ct) => Task.FromResult(Result<Unit>.Success(Unit.Value));
        }
        public sealed class WatchNotesHandler : ISubscriptionHandler<WatchNotes, string>
        {
            public async IAsyncEnumerable<string> SubscribeAsync(WatchNotes subscription, SubscriptionContext context, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
            {
                await Task.Yield();
                yield break;
            }
        }
        """;

    private const string Adapters = """
        namespace App.Adapters;
        internal sealed class SystemClock : App.IClock { public System.DateTimeOffset Now => System.DateTimeOffset.UtcNow; }
        """;

    /// <summary>The app's projects, each built as its role, the Host last: <c>App.Host</c>'s assembly.</summary>
    internal static string App(Generated build, bool client = true)
    {
        List<MetadataReference> framework = [.. Generated.Framework(Generated.Runtime), .. build.Levee()];
        MetadataReference Of(string path) => MetadataReference.CreateFromFile(path);
        var contracts = build.Compile("Contracts", "App.Contracts", framework, Generated.Usings, Contracts);
        var application = build.Compile("Application", "App.Application", [.. framework, Of(contracts)], Generated.Usings, Application);
        var adapters = build.Compile("Adapter", "App.Adapters", [.. framework, Of(contracts), Of(application)], Generated.Usings, Adapters);
        var composition = build.Compile("Composition", "App.Composition", [.. framework, Of(contracts), Of(application), Of(adapters)], Generated.Usings,
            "namespace App; internal static class Wiring;");
        List<MetadataReference> host = [.. framework, Of(composition)];
        if (client)
        {
            host.Add(Of(build.Compile("Client", "App.Client", [.. framework, Of(contracts)], Generated.Usings,
                "namespace App.Client; public static class Notes { public static System.Type Create => typeof(App.CreateNote); }")));
        }
        return build.Compile("Host", "App.Host", host, Generated.Usings, "namespace App; public static class Served { public static System.Type Of => typeof(Levee.Generated.LeveeComposition); }"
            + (client ? " public static class Uses { public static System.Type Of => typeof(App.Client.Notes); }" : ""));
    }

    private static Task<ArchModel> Read(string host) =>
        ArchModelReader.ReadAsync(host, Path.GetDirectoryName(host)!, noBuild: true, TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_hosts_model_is_what_its_build_declares()
    {
        using var build = new Generated();

        var model = await Read(App(build));

        Assert.Equal(1, model.V);
        Assert.Equal(new HostView("App.Host", null), model.Host);
        Assert.Equal(["App.Adapters", "App.Application", "App.Client", "App.Composition", "App.Contracts", "App.Host"], model.Roles.Select(r => r.Assembly));
        Assert.All(model.Roles, r => Assert.Equal("host", r.Reached));
        Assert.Equal(["App.Contracts"], model.Roles.Single(r => r.Assembly == "App.Client").References);
        var own = Assert.Single(model.Modules);
        Assert.Equal("App", own.Name);
        Assert.Contains("App.Contracts", own.Assemblies);

        var create = Assert.Single(model.Operations);
        Assert.Equal(("notes.create", "App.Contracts", "member", "write", "conflicts", "input"),
            (create.Name, create.Assembly, create.Access, create.Effects, create.Idempotency, create.Scope));
        Assert.True(create.Handled);
        Assert.False(create.Policy.Known);
        Assert.False(create.Writes.Known);
        Assert.False(create.Enqueues.Known);
        var watch = Assert.Single(model.Subscriptions);
        Assert.Equal(("notes.watch", "string"), (watch.Name, watch.Item));

        var clock = Assert.Single(model.Ports);
        Assert.Equal(("App.IClock", "App.Application"), (clock.Port, clock.Assembly));
        Assert.Equal("App.Adapters", Assert.Single(clock.Adapters).Assembly);
        Assert.Equal(Evidence.Of("App.Adapters", "the one adapter of it in the Host's build"), clock.Chosen);

        var client = Assert.Single(model.Clients);
        Assert.Equal(("App.Client", "Client"), (client.Assembly, client.Role));
        Assert.Equal(["App.Contracts"], client.Contracts);
        Assert.False(client.PackageContracts.Known);
        Assert.False(client.Calls.Known);

        Assert.Empty(model.Tables);
        Assert.True(model.SignInMethods.Known);
        Assert.Empty(model.SignInMethods.Value!);
    }

    [Fact]
    public async Task The_same_build_reads_the_same_bytes()
    {
        using var build = new Generated();
        var host = App(build);

        Assert.Equal(ArchModelJson.Serialize(await Read(host)), ArchModelJson.Serialize(await Read(host)));
        Assert.Equal(ArchModelJson.Serialize(await Read(host)), ArchModelJson.Serialize(await Read(build.Directory)));
    }

    [Fact]
    public async Task A_build_directory_holding_two_hosts_is_refused()
    {
        using var build = new Generated();
        App(build, client: false);
        build.Compile("Host", "Other.Host", [.. Generated.Framework(Generated.Runtime), .. build.Levee()], Generated.Usings, "namespace Other; public static class Nothing;");

        var refused = await Assert.ThrowsAsync<CliException>(() => Read(build.Directory));

        Assert.Equal($"{build.Directory} holds 2 Hosts' assemblies (App.Host.dll, Other.Host.dll). Fix: name the one to draw: dotnet levee diagram "
            + Path.Combine(build.Directory, "App.Host.dll"), refused.Message);
    }

    [Fact]
    public async Task An_assembly_of_another_role_named_alone_is_refused_as_its_project_would_be()
    {
        using var build = new Generated();
        App(build, client: false);

        var refused = await Assert.ThrowsAsync<CliException>(() => Read(Path.Combine(build.Directory, "App.Contracts.dll")));

        Assert.StartsWith("App.Contracts.dll is a Contracts, and the diagram is a Host's", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_solutions_clients_outside_the_hosts_references_are_read_by_their_evaluated_references()
    {
        using var build = new Generated();
        var host = App(build, client: false);
        var app = Directory.CreateTempSubdirectory("levee-diagram-").FullName;
        try
        {
            void Project(string name, string role, string output, params string[] references) => File.WriteAllText(Path.Combine(app, name + ".csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework><LeveeRole>{role}</LeveeRole><OutputType>{output}</OutputType></PropertyGroup>
                  <ItemGroup>{string.Concat(references)}</ItemGroup>
                </Project>
                """);
            Project("App.Contracts", "Contracts", "Library");
            Project("App.Site", "Web", "Exe", """<ProjectReference Include="App.Contracts.csproj" />""");
            Project("App.Web", "Web", "Library", """<ProjectReference Include="App.Contracts.csproj" ReferenceOutputAssembly="false" />""");
            Project("App.Tests", "Test", "Exe", """<ProjectReference Include="App.Contracts.csproj" />""");
            Project("Sample.Site", "Web", "Exe");
            var solution = Path.Combine(app, "App.slnx");
            File.WriteAllText(solution, """
                <Solution>
                  <Project Path="App.Contracts.csproj" />
                  <Project Path="App.Site.csproj" />
                  <Project Path="App.Web.csproj" />
                  <Project Path="App.Tests.csproj" />
                  <Project Path="Sample.Site.csproj" />
                </Solution>
                """);

            var model = await ArchModelReader.ReadAsync(new CatalogCommand.Build(host, null), solution, noBuild: true, [], TestContext.Current.CancellationToken);

            Assert.Equal("App.slnx", model.Host.Solution);
            // A reference whose assembly the build doesn't take reaches nothing, and a web reaching nothing of the Host's is another app's.
            Assert.Equal(["App.Site"], model.Roles.Where(r => r.Reached == "solution").Select(r => r.Assembly));
            var site = Assert.Single(model.Clients);
            Assert.Equal(("App.Site", "Web", true), (site.Assembly, site.Role, site.Process));
            Assert.Equal(["App.Contracts"], site.Contracts);
            Assert.DoesNotContain(model.Roles, r => r.Assembly == "App.Tests");
        }
        finally
        {
            Directory.Delete(app, recursive: true);
        }
    }

    [Fact]
    public void The_model_is_written_as_v1_says_every_unknown_alike()
    {
        var model = Model();

        var json = ArchModelJson.Serialize(model);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal(["v", "host", "roles", "modules", "operations", "subscriptions", "ports", "tables", "inventories", "clients", "signInMethods"],
            root.EnumerateObject().Select(p => p.Name));
        Assert.EndsWith("}\n", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", json, StringComparison.Ordinal);
        var unknown = root.GetProperty("signInMethods");
        Assert.Equal(["known", "source"], unknown.EnumerateObject().Select(p => p.Name));
        Assert.False(unknown.GetProperty("known").GetBoolean());
        // Known to be none is written as the value it is.
        var child = root.GetProperty("tables")[0].GetProperty("child");
        Assert.Equal(JsonValueKind.Null, child.GetProperty("value").ValueKind);
        var vendor = root.GetProperty("roles")[0].GetProperty("vendors")[0].GetProperty("devChoice");
        Assert.Equal("{\"known\":true,\"source\":\"runtime\",\"value\":{\"uses\":\"drop\"}}", JsonSerializer.Serialize(vendor));
        Assert.Equal(json, ArchModelJson.Serialize(ArchModelJson.Parse(json, "the model")));
    }

    [Theory]
    [InlineData(2, null, false, false, "Sandbox", null, "[Provider(Dev = DevUses.Sandbox)]")]
    [InlineData(3, null, false, false, "Local", null, "[Provider(Dev = DevUses.Local)]")]
    [InlineData(4, "the sandbox values every address the same", false, false, "Real", "the sandbox values every address the same", "[Provider(Dev = DevUses.Real)]")]
    [InlineData(5, null, true, false, "Off", null, "[Provider(Dev = DevUses.Off)]")]
    [InlineData(6, null, false, false, "Drop", null, "[Provider(Dev = DevUses.Drop)]")]
    [InlineData(1, null, true, false, "StandIn", null, "[Provider(Dev = DevUses.StandIn)]")]
    [InlineData(0, null, true, false, "StandIn", null, "the [StandIn] its project declares for it")]
    [InlineData(0, null, false, true, "Captured", null, "every action a delivery ([Delivers]), captured into the dev inbox")]
    [InlineData(0, null, true, true, "Captured", null, "every action a delivery ([Delivers]), captured into the dev inbox")]
    [InlineData(1, null, false, true, "Captured", null, "every action a delivery ([Delivers]), captured into the dev inbox")]
    [InlineData(5, null, false, true, "Off", null, "[Provider(Dev = DevUses.Off)]")]
    [InlineData(4, "the vendor's test inbox is shared", true, true, "Real", "the vendor's test inbox is shared", "[Provider(Dev = DevUses.Real)]")]
    public void A_providers_dev_choice_is_what_its_declaration_says(int dev, string? because, bool stoodIn, bool delivered, string uses, string? why, string source)
    {
        var choice = ArchModelReader.DevChoiceOf(dev, because, stoodIn, delivered);

        Assert.Equal(Evidence.Of(new DevChoice(Enum.Parse<DevUse>(uses), why), source), choice);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(42)]
    public void A_providers_dev_choice_nothing_declares_is_unknown(int dev)
    {
        var choice = ArchModelReader.DevChoiceOf(dev, "ignored", stoodIn: false, delivered: false);

        Assert.False(choice.Known);
        Assert.Null(choice.Value);
    }

    [Fact]
    public void A_providers_actions_are_those_its_sends_find_and_a_stand_in_beside_deliveries_alone_is_captured()
    {
        var dir = Directory.CreateTempSubdirectory("levee-diagram-vendors-").FullName;
        try
        {
            var built = BuiltAssembly.Compile(dir, "App.Adapters", """
                [assembly: Levee.LeveeRole("Adapter")]

                namespace App.Adapters;

                public abstract class Lookups
                {
                    [Levee.Http.ProviderAction("addresses.lookup", Levee.Http.Acts.Reads)]
                    public void Lookup() { }

                    [Levee.Http.ProviderAction("addresses.flush", Levee.Http.Acts.Reads)]
                    public static void Flush() { }
                }

                public interface IAddressBook
                {
                    void Find();
                }

                [Levee.Http.Provider("letters", Dev = Levee.Http.DevUses.StandIn)]
                public sealed class LettersApi : Lookups, IAddressBook
                {
                    [Levee.Http.ProviderAction("letters.send", Levee.Http.Acts.ByKey), Levee.Http.Delivers(Levee.Http.DeliveryChannel.Email)]
                    public void Send() { }

                    [Levee.Http.ProviderAction("addresses.find", Levee.Http.Acts.Reads)]
                    void IAddressBook.Find() { }
                }

                [Levee.Http.Provider("mail", Dev = Levee.Http.DevUses.StandIn)]
                public sealed class MailApi
                {
                    [Levee.Http.ProviderAction("mail.send", Levee.Http.Acts.ByKey), Levee.Http.Delivers(Levee.Http.DeliveryChannel.Email)]
                    public void Send() { }
                }
                """);
            using var context = new System.Reflection.MetadataLoadContext(new System.Reflection.PathAssemblyResolver([.. CatalogCommand.Frameworks(), .. Directory.GetFiles(dir, "*.dll")]));

            var vendors = ArchModelReader.Vendors([.. CatalogCommand.Types(context.LoadFromAssemblyPath(built))]);

            // The inherited read is the provider's action, as a send from it finds; an inherited static or an explicit implementation isn't, as a send from either doesn't.
            var letters = vendors.Single(v => v.Provider == "letters");
            Assert.Equal(["addresses.lookup", "letters.send"], letters.Actions.Select(a => a.Name));
            Assert.Equal(DevUse.StandIn, letters.DevChoice.Value!.Uses);
            Assert.Equal(DevUse.Captured, vendors.Single(v => v.Provider == "mail").DevChoice.Value!.Uses);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Because_is_reals_alone()
    {
        Assert.Null(ArchModelReader.DevChoiceOf(2, "a reason for a sandbox", stoodIn: false, delivered: false).Value!.Because);
    }

    [Theory]
    [InlineData("{\"known\":true,\"source\":\"runtime\",\"value\":{\"uses\":\"typo\"}}", "'typo' isn't a dev choice")]
    [InlineData("{\"known\":true,\"source\":\"\",\"value\":{\"uses\":\"drop\"}}", "a fact says what proves it")]
    [InlineData("{\"known\":false,\"source\":\" \"}", "a fact says what proves it")]
    [InlineData("{\"known\":true,\"source\":\"runtime\",\"value\":{\"uses\":\"drop\",\"because\":\"why not\"}}", "only real says why it's chosen")]
    public void A_model_whose_fact_v1_never_writes_is_refused(string devChoice, string why)
    {
        var model = System.Text.Json.Nodes.JsonNode.Parse(ArchModelJson.Serialize(Model()))!;
        model["roles"]![0]!["vendors"]![0]!["devChoice"] = System.Text.Json.Nodes.JsonNode.Parse(devChoice);

        var refused = Assert.Throws<CliException>(() => ArchModelJson.Parse(model.ToJsonString(), "base.json"));

        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void What_the_writer_can_be_given_its_reader_reads_back_a_fact_without_its_source_never_made()
    {
        var drop = Evidence.Of(new DevChoice(DevUse.Drop, null), Evidence.Runtime);

        Assert.Throws<ArgumentException>(() => drop with { Source = " " });
        Assert.Throws<ArgumentException>(() => Evidence.Unknown<string>(""));

        var model = Model();
        var vendor = model.Roles[0].Vendors[0];
        var restated = model with { Roles = [model.Roles[0] with { Vendors = [vendor with { DevChoice = drop with { Source = "the run's --off" } }] }, .. model.Roles.Skip(1)] };
        var json = ArchModelJson.Serialize(restated);
        Assert.Equal(json, ArchModelJson.Serialize(ArchModelJson.Parse(json, "the model")));
    }

    [Fact]
    public void A_model_of_another_version_is_refused()
    {
        var json = ArchModelJson.Serialize(Model()).Replace("\"v\": 1", "\"v\": 2", StringComparison.Ordinal);

        var refused = Assert.Throws<CliException>(() => ArchModelJson.Parse(json, "base.json"));

        Assert.StartsWith("base.json isn't an architecture model this version of Levee", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_later_source_proves_only_what_was_unknown()
    {
        var unknown = Evidence.Unknown<string>("the setting Providers:Rates names it, at run time");
        var known = Evidence.Of("acme", "the one adapter of it in the Host's build");
        var reported = Evidence.Of("other", Evidence.Runtime);

        Assert.Equal(reported, unknown.Or(reported));
        Assert.Equal(known, known.Or(reported));
        Assert.Equal(unknown, unknown.Or(Evidence.Unknown<string>("still nothing")));
    }

    /// <summary>A model of each kind of fact: known, known to be none, and unknown.</summary>
    internal static ArchModel Model() => new(
        ArchModel.Version,
        new HostView("App.Host", "App.slnx"),
        [
            new("App.Adapters", "Adapter", "host", ["App.Application"],
                [new("acme", [new("rates.find", "reads")], Evidence.Of(new DevChoice(DevUse.Drop, null), Evidence.Runtime))]),
            new("App.Application", "Application", "host", [], []),
            new("App.Host", "Host", "host", ["App.Adapters", "App.Application"], []),
            new("App.Site", "Web", "solution", ["App.Contracts"], []),
        ],
        [new("App", ["App.Adapters", "App.Application", "App.Host"], [], "named App.<Part>: the app's own projects")],
        [new("notes.create", "App.Contracts", "member", "read|write", "idempotent", "input", false, true, false, "Writes a note.", [], null,
            Evidence.Unknown<IReadOnlyList<string>>("policy"), Evidence.Unknown<IReadOnlyList<string>>("enqueues"), Evidence.Unknown<IReadOnlyList<string>>("writes"))],
        [],
        [new("App.IRates", "App.Application", "Providers:Rates", [new("App.Adapters", "acme", "scoped")], Evidence.Unknown<string>("at run time"))],
        [
            new("notes", "App.AppDb", "App.Adapters", "001_Notes", Evidence.Of(new IsolationView("scope", "Tenant"), "EnableScopeIsolation in 001_Notes"), null,
                Evidence.Of<ChildView?>(null, "none"), Evidence.Of<ParentsView?>(null, "none"), Evidence.Of(true, "EnableFeed in 001_Notes"),
                Evidence.Of(false, "none"), Evidence.Unknown<IReadOnlyList<string>>("writers")),
            new("notes.archive", "App.AppDb", "App.Adapters", "002_Archive", Evidence.Unknown<IsolationView>("raw SQL in 002_Archive"), new("scope", "Tenant"),
                Evidence.Unknown<ChildView?>("raw SQL"), Evidence.Unknown<ParentsView?>("raw SQL"), Evidence.Unknown<bool>("raw SQL"),
                Evidence.Unknown<bool>("raw SQL"), Evidence.Unknown<IReadOnlyList<string>>("writers")),
        ],
        [
            new("App.AppDb", "App.Adapters", Evidence.Of(2, "every migration of it read, every table it makes, drops or renames proved")),
            new("App.ArchiveDb", "App.Adapters", Evidence.Unknown<int>("003_Move keeps its MigrationBuilder in a local, a field or another slot, or writes over it")),
        ],
        [new("App.Site", "Web", true, ["App.Contracts"], Evidence.Unknown<IReadOnlyList<string>>("packages"), Evidence.Unknown<IReadOnlyList<string>>("calls"))],
        Evidence.Unknown<IReadOnlyList<string>>("configured at run time"));
}
