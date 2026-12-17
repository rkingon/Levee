using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

public sealed partial class GeneratorTests
{
    private const string Contracts = """
        using Levee;
        namespace App.Contracts;
        public sealed record NoteView(string Text);
        [Operation("notes.create", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Platform = true)]
        public sealed record CreateNote(string Text) : IOperation<NoteView>;
        """;

    private const string Application = """
        using System.Threading;
        using System.Threading.Tasks;
        using Levee;
        using App.Contracts;
        namespace App.Application;
        internal sealed class CreateNoteHandler : IOperationHandler<CreateNote, NoteView>
        {
            public Task<Result<NoteView>> HandleAsync(CreateNote operation, OperationContext context, CancellationToken ct) =>
                Task.FromResult<Result<NoteView>>(new NoteView(operation.Text));
        }
        """;

    private const string Host = """
        using Microsoft.Extensions.DependencyInjection;
        using Levee.Generated;
        namespace App.Host;
        public static class Program
        {
            public static IServiceCollection Compose(IServiceCollection services) => services.AddLeveeOperations();
        }
        """;

    internal static readonly MetadataReference Di =
        MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location);

    internal static readonly MetadataReference Configuration =
        MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.Configuration.IConfiguration).Assembly.Location);

    internal static readonly MetadataReference Levee =
        MetadataReference.CreateFromFile(typeof(IOperation).Assembly.Location);

    private static Task<Probe.Output> CompileAgainstLevee(string role, string source, string assembly = "App", params MetadataReference[] more) =>
        Probe.CompileAsync(role, "using System;\nusing Levee;\n" + source, assembly, [Levee, .. more]);

    private static Task<Probe.Output> CompileNamedByRole(string role, string code, string assembly = "App", params MetadataReference[] more) =>
        Probe.CompileAsync(role, code, assembly + "." + role, [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, .. more]);

    /// <summary>A pipeline project held to no declared outcome (LEVEE127): what these prove is its composition.</summary>
    private static readonly Dictionary<string, string> Secondary = new() { ["LeveeSecondaryTests"] = "true" };

    private static Task<Probe.Output> CompileWithTasks(string role, string source, string assembly, params MetadataReference[] more) =>
        Probe.CompileAsync(role, "using System;\nusing System.Threading;\nusing System.Threading.Tasks;\nusing Levee;\n" + source,
            assembly, [Levee, Di, Configuration, .. more]);

    private static Task<Probe.Output> CompileWithCollections(string role, string source, string assembly, params MetadataReference[] more) =>
        Probe.CompileAsync(role, "using System;\nusing System.Threading;\nusing System.Threading.Tasks;\nusing System.Collections.Generic;\nusing Levee;\n" + source,
            assembly, [Levee, Di, Configuration, .. more]);

    [Fact]
    public async Task A_host_catalogs_operations_and_handlers_from_the_assemblies_it_references()
    {
        var contracts = await Probe.CompileAsync("Contracts", Contracts, "App.Contracts", Levee);
        var application = await Probe.CompileAsync("Application", Application, "App.Application", Levee, Di, contracts.Reference());
        var host = await Probe.CompileAsync("Host", Host, "App.Host", Levee, Di, Configuration, contracts.Reference(), application.Reference());

        Assert.Empty(contracts.Errors);
        Assert.Empty(application.Errors);
        Assert.Empty(host.Errors);
        var composition = host.Generated("Levee.Composition.g.cs");
        Assert.Contains("""OperationDescriptor.Create<global::App.Contracts.CreateNote, global::App.Contracts.NoteView>("notes.create", "", "member", (global::Levee.Effects)2, (global::Levee.Idempotency)3, true, false)""", composition, StringComparison.Ordinal);
        Assert.Contains("global::Levee.Generated.LeveeRegistration_App_Application.Register(services, configuration);", composition, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_catalog_is_emitted_in_the_order_of_its_names_not_of_their_declarations()
    {
        var contracts = await Probe.CompileAsync("Contracts", Contracts.Replace("notes.create", "zz.last", StringComparison.Ordinal) + """

            [Operation("aa.first", "member", Unscoped = true)]
            public sealed record ReadNote(string Text) : IOperation<NoteView>;
            """, "App.Contracts", Levee);
        var application = await Probe.CompileAsync("Application", Application + """

            internal sealed class ReadNoteHandler : IOperationHandler<ReadNote, NoteView>
            {
                public Task<Result<NoteView>> HandleAsync(ReadNote operation, OperationContext context, CancellationToken ct) =>
                    Task.FromResult<Result<NoteView>>(new NoteView(operation.Text));
            }
            """, "App.Application", Levee, Di, contracts.Reference());
        var host = await Probe.CompileAsync("Host", Host, "App.Host", Levee, Di, Configuration, contracts.Reference(), application.Reference());

        Assert.Empty(host.Errors);
        var composition = host.Generated("Levee.Composition.g.cs");
        var first = composition.IndexOf("(\"aa.first\"", StringComparison.Ordinal);
        Assert.InRange(first, 0, composition.IndexOf("(\"zz.last\"", StringComparison.Ordinal) - 1);
    }

    [Fact]
    public async Task A_composition_project_is_the_root_every_host_shares()
    {
        var contracts = await Probe.CompileAsync("Contracts", Contracts, "App.Contracts", Levee);
        var application = await Probe.CompileAsync("Application", Application, "App.Application", Levee, Di, contracts.Reference());
        var composition = await Probe.CompileAsync("Composition", "public static class Wiring;", "App.Composition", Levee, Di, Configuration,
            contracts.Reference(), application.Reference());
        var host = await Probe.CompileAsync("Host", Host, "App.Host", Levee, Di, Configuration, contracts.Reference(), application.Reference(),
            composition.Reference());

        Assert.Empty(composition.Errors);
        Assert.Contains("public static class LeveeComposition", composition.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
        Assert.Empty(host.Errors);
        Assert.DoesNotContain(host.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.Composition.g.cs", StringComparison.Ordinal));
    }

    private const string ToolSeenByItsTests = """
        using Microsoft.Extensions.DependencyInjection;
        using Levee.Generated;
        [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("App.Tests")]
        namespace App.Tool;
        internal static class OwnerWork
        {
            public static IServiceCollection Compose(IServiceCollection services) => services.AddLeveeOperations();
            public static int Operations => LeveeComposition.Catalog.All.Count;
        }
        internal static class Program
        {
            private static void Main() { }
        }
        """;

    [Fact]
    public async Task A_tool_whose_tests_see_its_internals_keeps_its_own_composition_out_of_theirs_beside_a_composition_project()
    {
        var contracts = await Probe.CompileAsync("Contracts", Contracts, "App.Contracts", Levee);
        var application = await Probe.CompileAsync("Application", Application, "App.Application", Levee, Di, contracts.Reference());
        var composition = await Probe.CompileAsync("Composition", "public static class Wiring;", "App.Composition", Levee, Di, Configuration,
            contracts.Reference(), application.Reference());
        var tool = await Probe.CompileAsync(new Probe.Settings("Tool", Exe: true), ToolSeenByItsTests, "App.Tool", Levee, Di, Configuration, contracts.Reference(), application.Reference());
        var tests = await Probe.CompileAsync(new Probe.Settings("PipelineTest", Secondary, WarningsAsErrors: true), """
            using Levee.Generated;
            namespace App.Tests;
            public static class Calls
            {
                public static int Operations => LeveeComposition.Catalog.All.Count;
                public static int ToolsOperations => App.Tool.OwnerWork.Operations;
            }
            """, "App.Tests", Levee, Di, Configuration, contracts.Reference(), application.Reference(), composition.Reference(), tool.Reference());

        Assert.Empty(tool.Errors);
        Assert.Empty(tests.Errors);
        Assert.Contains("namespace Levee.Generated.Own_App_Tool", tool.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
        Assert.Equal("App.Composition", tests.Compilation.GetTypeByMetadataName("Levee.Generated.LeveeComposition")?.ContainingAssembly.Name);
    }

    [Fact]
    public async Task A_host_whose_tests_see_its_internals_keeps_its_own_composition_out_of_the_tests_own()
    {
        var contracts = await Probe.CompileAsync("Contracts", Contracts, "App.Contracts", Levee);
        var application = await Probe.CompileAsync("Application", Application, "App.Application", Levee, Di, contracts.Reference());
        var host = await Probe.CompileAsync("Host", ToolSeenByItsTests.Replace("App.Tool", "App.Host", StringComparison.Ordinal), "App.Host", Levee, Di, Configuration,
            contracts.Reference(), application.Reference());
        var tests = await Probe.CompileAsync(new Probe.Settings("PipelineTest", Secondary, WarningsAsErrors: true), """
            using Levee.Generated;
            namespace App.Tests;
            public static class Calls
            {
                public static int Operations => LeveeComposition.Catalog.All.Count;
                public static int HostsOperations => App.Host.OwnerWork.Operations;
            }
            """, "App.Tests", Levee, Di, Configuration, contracts.Reference(), application.Reference(), host.Reference());

        Assert.Empty(host.Errors);
        Assert.Empty(tests.Errors);
        Assert.Contains("namespace Levee.Generated.Own_App_Host", host.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
        Assert.Contains("namespace Levee.Generated\n", tests.Generated("Levee.Composition.g.cs").ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Internal_operations_and_the_apps_metadata_are_cataloged()
    {
        var output = await Probe.CompileAsync("PipelineTest", """
            using Levee;
            namespace App;
            public enum Reach { Inside, Outside }
            [OperationMetadata] public sealed class TurnAttribute(Reach reach) : System.Attribute { public Reach Reach { get; } = reach; public bool Pinned { get; set; } public string[] Tags { get; set; } = []; }
            [Operation("auth.sign_in", "anyone", Platform = true, Internal = true)]
            [Turn(Reach.Outside, Pinned = true, Tags = ["a"])]
            public sealed record SignIn : IOperation<int>;
            internal sealed class SignInHandler : IOperationHandler<SignIn, int>
            {
                public System.Threading.Tasks.Task<Result<int>> HandleAsync(SignIn operation, OperationContext context, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult<Result<int>>(1);
            }
            """, "App.Tests", Levee, Di, Configuration);

        Assert.Empty(output.Errors);
        Assert.Contains("""(global::Levee.Idempotency)0, true, true, metadata: new global::System.Attribute[] { new global::App.TurnAttribute((global::App.Reach)1) { Pinned = true, Tags = new string[] { "a" } } })""",
            output.Generated("Levee.Composition.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_operation_without_a_handler_fails_the_host()
    {
        var contracts = await Probe.CompileAsync("Contracts", Contracts, "App.Contracts", Levee);
        var application = await Probe.CompileAsync("Application", "namespace App.Application;\npublic static class Nothing;", "App.Application", Levee, contracts.Reference());
        var host = await Probe.CompileAsync("Host", Host, "App.Host", Levee, Di, Configuration, contracts.Reference(), application.Reference());

        Assert.Contains("LEVEE101", host.Ids);
    }

    [Fact]
    public async Task Two_handlers_for_one_operation_fail_the_host()
    {
        var contracts = await Probe.CompileAsync("Contracts", Contracts, "App.Contracts", Levee);
        var one = await Probe.CompileAsync("Application", Application, "App.One", Levee, Di, contracts.Reference());
        var two = await Probe.CompileAsync("Application", Application, "App.Two", Levee, Di, contracts.Reference());
        var host = await Probe.CompileAsync("Host", Host, "App.Host", Levee, Di, Configuration, contracts.Reference(), one.Reference(), two.Reference());

        Assert.Contains("LEVEE102", host.Ids);
    }

    private const string Resumable = """
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using Levee;
        namespace App;
        public sealed record Line(int Number);
        [Operation("lines.follow", "member", Platform = true)]
        public sealed record FollowLines : ISubscription<Line>;
        internal sealed class FollowLinesHandler : IResumableSubscriptionHandler<FollowLines, Line>
        {
            public async IAsyncEnumerable<Resumable<Line>> SubscribeAsync(FollowLines subscription, SubscriptionContext context, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
            {
                await Task.Yield();
                yield return new Line(1);
                yield return Levee.Resumable.At("1");
            }

            public Task<IAsyncEnumerable<Resumable<Line>>?> ResumeAsync(FollowLines subscription, string after, SubscriptionContext context, CancellationToken ct) =>
                Task.FromResult<IAsyncEnumerable<Resumable<Line>>?>(null);
        }
        """;

    [Fact]
    public async Task A_resumable_handler_is_a_subscriptions_handler_registered_as_one_and_a_second_beside_it_fails_the_host()
    {
        var one = await Probe.CompileAsync("PipelineTest", Resumable, "App.Tests", Levee, Di, Configuration);
        var two = await Probe.CompileAsync("PipelineTest", Resumable + """

            internal sealed class AlsoFollowLines : ISubscriptionHandler<FollowLines, Line>
            {
                public async IAsyncEnumerable<Line> SubscribeAsync(FollowLines subscription, SubscriptionContext context, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
                {
                    await Task.Yield();
                    yield break;
                }
            }
            """, "App.Tests", Levee, Di, Configuration);

        Assert.Empty(one.Errors);
        Assert.Contains("global::Levee.IResumableSubscriptionHandler<global::App.FollowLines, global::App.Line>, global::App.FollowLinesHandler>",
            one.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
        Assert.Contains("LEVEE102", two.Ids);
    }

    [Fact]
    public async Task Two_operations_with_one_name_fail_the_host()
    {
        var source = Contracts + """

            [Operation("notes.create", "member", Platform = true)]
            public sealed record CreateAnother : IOperation<NoteView>;
            """;
        var host = await Probe.CompileAsync("PipelineTest", source, "App.Tests", Levee, Di, Configuration);

        Assert.Contains("LEVEE103", host.Ids);
    }

    [Theory]
    [InlineData("""[Operation("notes.list", "member")] public sealed record ListNotes;""")]
    [InlineData("""public sealed record ListNotes : IOperation<int>;""")]
    [InlineData("""[Operation("Notes List", "member")] public sealed record ListNotes : IOperation<int>;""")]
    [InlineData("""[Operation("notes.list", " ")] public sealed record ListNotes : IOperation<int>;""")]
    [InlineData("""[Operation("notes.list", "member")] internal sealed record ListNotes : IOperation<int>;""")]
    public async Task A_malformed_operation_fails_where_it_is_declared(string declaration)
    {
        var output = await Probe.CompileAsync("Contracts", $"using Levee;\nnamespace App;\n{declaration}", "App", Levee);

        Assert.Contains("LEVEE104", output.Ids);
    }

    [Theory]
    [InlineData("Effects.Write")]
    // Reading beside acting outside the platform is no read: whoever tries it again would act again.
    [InlineData("Effects.Read | Effects.External")]
    public async Task An_operation_with_effects_says_whether_it_can_be_repeated(string effects)
    {
        var output = await Probe.CompileAsync("Contracts", $$"""
            using Levee;
            namespace App;
            [Operation("notes.create", "member", Effects = {{effects}}, Platform = true)]
            public sealed record CreateNote : IOperation<int>;
            """, "App", Levee);

        Assert.Equal(["LEVEE105"], output.Ids);
    }

    [Theory]
    [InlineData("Effects.Write | Effects.External", "Idempotency.Conflicts", true)]
    [InlineData("Effects.External", "Idempotency.None", true)]
    [InlineData("Effects.Read | Effects.External", "Idempotency.Safe", true)]
    [InlineData("Effects.Write | Effects.External", "Idempotency.Idempotent", false)]
    public async Task An_operation_acting_outside_the_platform_declares_a_repeat_harmless(string effects, string idempotency, bool refused)
    {
        var output = await Probe.CompileAsync("Contracts", $$"""
            using Levee;
            namespace App;
            [Operation("cards.charge", "member", Effects = {{effects}}, Idempotency = {{idempotency}}, Platform = true)]
            public sealed record ChargeCard : IOperation<int>;
            """, "App", Levee);

        Assert.Equal(refused ? ["LEVEE105"] : [], output.Ids);
        if (refused)
        {
            Assert.Contains("Fix: declare Idempotency = Idempotency.Idempotent", output.Errors.Single().GetMessage(System.Globalization.CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("""[Operation("notes.list", "member")] public sealed record ListNotes : IOperation<int>;""", true)]
    [InlineData("""[Operation("notes.list", "member", Platform = true)] public sealed record ListNotes(string Tenant) : IOperation<int>, IScopedOperation { string IScopedOperation.ScopeKey => Tenant; }""", true)]
    [InlineData("""[Operation("notes.list", "member")] public sealed record ListNotes(string Tenant) : IOperation<int>, IScopedOperation { string IScopedOperation.ScopeKey => Tenant; }""", false)]
    [InlineData("""[Operation("notes.list", "member", Platform = true)] public sealed record ListNotes : IOperation<int>;""", false)]
    [InlineData("""[Operation("notes.list", "member", CallerScoped = true)] public sealed record ListNotes : IOperation<int>;""", false)]
    [InlineData("""[Operation("notes.list", "member", CallerScoped = true, Platform = true)] public sealed record ListNotes : IOperation<int>;""", true)]
    [InlineData("""[Operation("notes.list", "member", CallerScoped = true)] public sealed record ListNotes(string Tenant) : IOperation<int>, IScopedOperation { string IScopedOperation.ScopeKey => Tenant; }""", true)]
    [InlineData("""[Operation("routes.find", "webhook", Level = ScopeLevel.Parent)] public sealed record FindRoute : IOperation<int>;""", false)]
    [InlineData("""[Operation("routes.find", "webhook", Level = ScopeLevel.Parent, CallerScoped = true)] public sealed record FindRoute : IOperation<int>;""", true)]
    [InlineData("""[Operation("routes.find", "webhook", Level = ScopeLevel.Parent)] public sealed record FindRoute(string Project) : IOperation<int>, IScopedOperation { string IScopedOperation.ScopeKey => Project; }""", true)]
    [InlineData("""[Operation("routes.find", "webhook", Level = ScopeLevel.Partition)] public sealed record FindRoute : IOperation<int>;""", true)]
    public async Task An_operation_is_scoped_or_declared_platform_wide(string declaration, bool refused)
    {
        var output = await Probe.CompileAsync("Contracts", $"using Levee;\nnamespace App;\n{declaration}", "App", Levee);

        Assert.Equal(refused ? ["LEVEE106"] : [], output.Ids);
    }

    [Fact]
    public async Task A_contracts_project_catalogs_what_its_clients_may_call()
    {
        static string Declares(string area) => $$"""
            using Levee;
            namespace App.{{area}};
            [Operation("{{area.ToLowerInvariant()}}.list", "member", Summary = "Lists.", Platform = true)]
            public sealed record List{{area}} : IOperation<int>;
            [Operation("{{area.ToLowerInvariant()}}.sign_in", "anyone", Platform = true, Internal = true)]
            public sealed record SignIn{{area}} : IOperation<int>;
            """;
        var notes = await Probe.CompileAsync("Contracts", Declares("Notes"), "App.Notes.Contracts", Levee);
        var billing = await Probe.CompileAsync("Contracts", Declares("Billing"), "App.Billing.Contracts", Levee);
        var client = await Probe.CompileAsync("Client", """
            namespace App.Cli;
            public static class Calls
            {
                public static int Count => App.Notes.Contracts.LeveeCatalog.Catalog.All.Count + App.Billing.Contracts.LeveeCatalog.Catalog.All.Count;
            }
            """, "App.Cli", Levee, notes.Reference(), billing.Reference());

        Assert.Empty(notes.Errors);
        var generated = notes.Generated("Levee.Contracts.g.cs");
        Assert.Contains("namespace App.Notes.Contracts", generated, StringComparison.Ordinal);
        Assert.Contains("\"notes.list\"", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("notes.sign_in", generated, StringComparison.Ordinal);
        Assert.Empty(client.Errors);
    }

    [Fact]
    public async Task A_closed_generic_helper_is_registered_as_constructed()
    {
        var output = await CompileNamedByRole("Application", """
            using Levee;
            using System.Threading;
            using System.Threading.Tasks;
            internal sealed class Formatter<T>;
            internal sealed class FormatNumber(Formatter<int> numbers, Formatter<string> labels) : IProcess<int>
            {
                public Task RunAsync(int input, ProcessContext context, CancellationToken ct) => Task.CompletedTask;
            }
            """);
        var registration = output.Generated("Levee.Assembly.g.cs");

        Assert.Empty(output.Errors);
        Assert.Contains("TryAddScoped<global::Formatter<int>>(services);", registration, StringComparison.Ordinal);
        Assert.Contains("TryAddScoped<global::Formatter<string>>(services);", registration, StringComparison.Ordinal);
        Assert.DoesNotContain("Formatter<T>", registration, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_process_in_Application_is_registered_and_held_to_no_rule()
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Application"), """
            using Levee;
            namespace App;
            public sealed record TurnStarted(System.Guid Turn);
            internal sealed class RunTurn : IProcess<TurnStarted>
            {
                public System.Threading.Tasks.Task RunAsync(TurnStarted input, ProcessContext context, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.CompletedTask;
            }
            """, "App.Application", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);

        Assert.Empty(output.Errors);
        Assert.Contains("AddScoped<global::Levee.IProcess<global::App.TurnStarted>, global::App.RunTurn>(services);", output.Generated("Levee.Assembly.g.cs"),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Application_registers_the_classes_its_handlers_take_and_not_its_settings()
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Application"), """
            using Levee;
            namespace App;
            [Port] public interface IPrices;
            public sealed record Limits(int Max);
            internal sealed class Pricing(IPrices prices);
            internal sealed class Store(Pricing pricing, Dispatcher dispatcher);
            [Operation("quotes.make", "member", Internal = true, Platform = true)] public sealed record MakeQuote : IOperation<int>;
            internal sealed class MakeQuoteHandler(Store store, Limits limits) : IOperationHandler<MakeQuote, int>
            {
                public System.Threading.Tasks.Task<Result<int>> HandleAsync(MakeQuote operation, OperationContext context, System.Threading.CancellationToken ct) =>
                    System.Threading.Tasks.Task.FromResult<Result<int>>(1);
            }
            """, "App.Application", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);
        var registration = output.Generated("Levee.Assembly.g.cs");

        Assert.Empty(output.Errors);
        Assert.Contains("TryAddScoped<global::App.Store>(services);", registration, StringComparison.Ordinal);
        Assert.Contains("TryAddScoped<global::App.Pricing>(services);", registration, StringComparison.Ordinal);
        Assert.DoesNotContain("global::App.Limits>", registration, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public sealed record PublicSite(System.Uri BaseUrl);")]
    [InlineData("internal sealed record PublicSite(Pricing Pricing);")]
    [InlineData("public sealed class PublicSite { public System.Uri? BaseUrl { get; init; } }")]
    public async Task Application_leaves_a_settings_record_or_public_class_to_composition(string settings)
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Application"), $$"""
            using Levee;
            namespace App;
            [Port] public interface IPrices;
            {{settings}}
            internal sealed class Pricing(IPrices prices);
            [Operation("quotes.make", "member", Internal = true, Platform = true)] public sealed record MakeQuote : IOperation<int>;
            internal sealed class MakeQuoteHandler(Pricing pricing, PublicSite site) : IOperationHandler<MakeQuote, int>
            {
                public System.Threading.Tasks.Task<Result<int>> HandleAsync(MakeQuote operation, OperationContext context, System.Threading.CancellationToken ct) =>
                    System.Threading.Tasks.Task.FromResult<Result<int>>(1);
            }
            """, "App.Application", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);
        var registration = output.Generated("Levee.Assembly.g.cs");

        Assert.Empty(output.Errors);
        Assert.Contains("TryAddScoped<global::App.Pricing>(services);", registration, StringComparison.Ordinal);
        Assert.DoesNotContain("global::App.PublicSite>", registration, StringComparison.Ordinal);
    }

    private const string Processes = """
        using Levee;
        using System.Threading;
        using System.Threading.Tasks;
        internal abstract class Processor<T> : IProcess<T>
        {
            public Task RunAsync(T input, ProcessContext context, CancellationToken ct) => Task.CompletedTask;
        }
        """;

    [Theory]
    [InlineData("internal sealed class First : Processor<int>; internal sealed class Second : Processor<int>;", true)]
    [InlineData("internal sealed class First : Processor<int>; internal sealed class Second : Processor<long>;", false)]
    public async Task A_process_input_is_run_by_one_process(string processes, bool refused)
    {
        var application = await CompileNamedByRole("Application", Processes + processes);
        Assert.Empty(application.Errors);

        var host = await CompileNamedByRole("Host", "public static class Program;", "App", application.Reference());

        Assert.Equal(refused, host.Ids.Contains("LEVEE112"));
    }

    [Fact]
    public async Task A_tests_own_process_for_the_apps_input_is_a_second_one()
    {
        var application = await CompileNamedByRole("Application", Processes + "internal sealed class Real : Processor<int>;");
        var composition = await CompileNamedByRole("Composition", "internal static class Wiring;", "App", application.Reference());
        Assert.Empty(composition.Errors);

        var test = await CompileNamedByRole("PipelineTest", Processes + "internal sealed class Fake : Processor<int>; internal sealed class Own : Processor<long>;", "App",
            application.Reference(), composition.Reference());

        var error = Assert.Single(test.Errors, e => e.Id == "LEVEE112");
        Assert.Contains("Fake", error.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private const string Operation = """
        namespace App;
        [Operation("notes.list", "member", Platform = true)] public sealed record ListNotes : IOperation<int>;
        internal sealed class ListNotesHandler : IOperationHandler<ListNotes, int>
        {
            public Task<Result<int>> HandleAsync(ListNotes operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);
        }
        """;

    [Fact]
    public async Task A_test_adds_its_own_operations_on_top_of_the_apps_composition()
    {
        var application = await CompileWithTasks("Application", Operation, "App.Application");
        var composition = await CompileWithTasks("Composition", "public static class Nothing;", "App.Composition", application.Reference());
        var test = await Probe.CompileAsync(new Probe.Settings("PipelineTest", Secondary), "using System;\nusing System.Threading;\nusing System.Threading.Tasks;\nusing Levee;\n" + """
            namespace App.Tests;
            [Operation("test.pay", "member", Platform = true, Effects = Effects.External, Idempotency = Idempotency.Idempotent)] public sealed record Pay : IOperation<int>;
            internal sealed class PayHandler : IOperationHandler<Pay, int>
            {
                public Task<Result<int>> HandleAsync(Pay operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);
            }
            """, "App.Tests", Levee, Di, Configuration, application.Reference(), composition.Reference());

        Assert.Empty(test.Errors);
        var part = test.Generated("Levee.TestComposition.g.cs");
        Assert.Contains("\"test.pay\"", part, StringComparison.Ordinal);
        Assert.DoesNotContain("\"notes.list\"", part, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generated_code_is_documented_for_a_strict_build()
    {
        var contracts = await Probe.CompileAsync(new Probe.Settings("Contracts", Documented: true), """
            using Levee;
            namespace App;
            /// <summary>Lists.</summary>
            [Operation("notes.list", "member", Summary = "Lists.", Platform = true)]
            public sealed record ListNotes : IOperation<int>;
            """, "App.Contracts", Levee);
        var application = await Probe.CompileAsync(new Probe.Settings("Application", Documented: true), """
            using Levee;
            namespace App.Application;
            internal sealed class ListNotesHandler : IOperationHandler<App.ListNotes, int>
            {
                public System.Threading.Tasks.Task<Result<int>> HandleAsync(App.ListNotes operation, OperationContext context, System.Threading.CancellationToken ct) =>
                    System.Threading.Tasks.Task.FromResult<Result<int>>(1);
            }
            """, "App.Application", Levee, GeneratorTests.Di, contracts.Reference());
        var composition = await Probe.CompileAsync(new Probe.Settings("Composition", Documented: true), "namespace App.Composition;\n/// <summary>Wiring.</summary>\npublic static class Wiring;",
            "App.Composition", Levee, GeneratorTests.Di, GeneratorTests.Configuration, contracts.Reference(), application.Reference());

        foreach (var output in new[] { contracts, application, composition })
        {
            Assert.DoesNotContain(output.Compilation.GetDiagnostics(TestContext.Current.CancellationToken), d => d.Id is "CS1591" or "CS1573");
        }
    }

    [Fact]
    public async Task A_result_may_be_nullable()
    {
        var output = await CompileWithCollections("PipelineTest", """
            namespace App;
            public sealed record View(string Text);
            [Operation("views.find", "member", Platform = true)] public sealed record Find : IOperation<View?>;
            [Operation("views.all", "member", Platform = true)] public sealed record All : IOperation<IReadOnlyList<View>?>;
            internal sealed class FindHandler : IOperationHandler<Find, View?>
            {
                public Task<Result<View?>> HandleAsync(Find operation, OperationContext context, CancellationToken ct) => Task.FromResult(Result<View?>.Success(null));
            }
            internal sealed class AllHandler : IOperationHandler<All, IReadOnlyList<View>?>
            {
                public Task<Result<IReadOnlyList<View>?>> HandleAsync(All operation, OperationContext context, CancellationToken ct) => Task.FromResult(Result<IReadOnlyList<View>?>.Success(null));
            }
            """, "App.Tests");

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_host_that_only_calls_the_api_composes_nothing()
    {
        var contracts = await CompileWithCollections("Contracts", """
            namespace App;
            [Operation("notes.list", "member", Platform = true)] public sealed record ListNotes : IOperation<int>;
            """, "App.Contracts");
        var host = await CompileWithCollections("Host", "public static class Program;", "App.Web", contracts.Reference());

        Assert.Empty(host.Errors);
        Assert.DoesNotContain(host.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.Composition.g.cs", StringComparison.Ordinal));
    }
}
