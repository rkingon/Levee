using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>LEVEE127 and LEVEE128: what the catalog declares, a test asserts, read from what the tests run.</summary>
public sealed class OutcomeTests
{
    private static readonly MetadataReference Levee = GeneratorTests.Levee;
    private static readonly MetadataReference Http = MetadataReference.CreateFromFile(typeof(global::Levee.Http.ProviderClient<>).Assembly.Location);
    private static readonly MetadataReference Testing = MetadataReference.CreateFromFile(typeof(global::Levee.Testing.Outcomes).Assembly.Location);
    private static readonly MetadataReference Xunit = MetadataReference.CreateFromFile(typeof(FactAttribute).Assembly.Location);
    private static readonly MetadataReference Services =
        MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.DependencyInjection.ServiceCollection).Assembly.Location);

    private const string Contracts = """
        using Levee;
        namespace App.Contracts;
        public sealed record NoteView(string Text);
        [Operation("notes.create", "member", Effects = Effects.Write, Idempotency = Idempotency.None, Platform = true, Errors = ["notes.too_long"])]
        public sealed record CreateNote(string Text) : IOperation<NoteView>;
        [Operation("notes.count", "member", Platform = true, Internal = true)]
        public sealed record CountNotes : IOperation<int>;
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
        internal sealed class CountNotesHandler : IOperationHandler<CountNotes, int>
        {
            public Task<Result<int>> HandleAsync(CountNotes operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(0);
        }
        """;

    private const string Adapters = """
        using System;
        using System.Net;
        using System.Threading;
        using System.Threading.Tasks;
        using Levee;
        using Levee.Http;
        namespace App.Adapters;
        [Provider("acme", Dev = DevUses.Sandbox)]
        internal sealed class AcmeApi(ProviderClient<AcmeApi> acme, Microsoft.Extensions.Logging.ILogger<AcmeApi> log)
        {
            [ProviderAction("parts.find", Acts.Reads)]
            public Task<Result<string>> FindAsync(CancellationToken ct) => acme.SendAsync(ProviderRequest.Get("parts"), reply => reply.Status switch
            {
                HttpStatusCode.OK => reply.Read<string>(),
                HttpStatusCode.NotFound or HttpStatusCode.Gone => Result<string>.Success(""),
                _ => reply.Unexpected(),
            }, ct);

            [ProviderAction("parts.count", Acts.Reads)]
            public Task<Result<int>> CountAsync(CancellationToken ct)
            {
                // Named, not compared with the reply's status: no answer the action reads.
                Console.WriteLine(HttpStatusCode.BadGateway);
                return acme.SendAsync(ProviderRequest.Get("parts/count"), Counted, ct);
            }

            private static Result<int> Counted(ProviderReply reply) =>
                reply.Status == (HttpStatusCode)409 ? Result<int>.Success(0) : reply.Read<int>();

            [ProviderAction("parts.check", Acts.Reads)]
            public Task<Result<bool>> CheckAsync(CancellationToken ct) =>
                acme.SendAsync(ProviderRequest.Get("parts/check"), reply => reply is { Status: HttpStatusCode.Accepted } ? Result<bool>.Success(true) : reply.Read<bool>(), ct);
        }
        """;

    /// <summary>A test project's body, inside a test class whose one test is <paramref name="test"/>, beside <paramref name="members"/>.</summary>
    private static string Tests(string test, string members = "") => $$"""
        using System.Net;
        using System.Threading;
        using System.Threading.Tasks;
        using Levee;
        using Levee.Testing;
        using App.Contracts;
        using Microsoft.Extensions.DependencyInjection;
        using Xunit;
        namespace App.Tests;
        public sealed record Member(string Subject) : Principal(Subject);
        public sealed class NoteTests
        {
            private static readonly Dispatcher Dispatcher = null!;
            private static readonly Member Ada = new("ada");
            private static CancellationToken Ct => CancellationToken.None;
            private VendorWire _acme;

            public NoteTests()
            {
                var services = new ServiceCollection();
                _acme = services.AddLeveeVendorWire("acme");
            }
        {{members}}
            [Fact]
            public async Task Test()
            {
        {{test}}
            }
        }
        """;

    private const string Everything = """
                var created = await Dispatcher.SendAsync(new CreateNote("x"), Ada, Ct);
                Outcomes.Failed(created, ErrorKind.Validation, "notes.too_long");
                await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);
                _acme.Answers(HttpStatusCode.OK).Answers(HttpStatusCode.NotFound);
                _acme.AnswersJson(HttpStatusCode.Gone, "{}");
                _acme.Answers(HttpStatusCode.Conflict);
                _acme.Answers(HttpStatusCode.Accepted);
        """;

    private static async Task<Probe.Output> Compile(string tests, IReadOnlyDictionary<string, string>? properties = null, bool testing = true, bool referenceAssemblies = false,
        string declared = Contracts, string handled = Application, string role = "PipelineTest", params MetadataReference[] more)
    {
        var contracts = await Probe.CompileAsync("Contracts", declared, "App.Contracts", Levee);
        var application = await Probe.CompileAsync("Application", handled, "App.Application", Levee, Reference(contracts, referenceAssemblies));
        var adapters = await Probe.CompileAsync("Adapter", Adapters, "App.Adapters", Levee, Http, GeneratorTests.Di, Logging, Reference(contracts, referenceAssemblies),
            Reference(application, referenceAssemblies));
        MetadataReference[] references = [Levee, Http, Xunit, Services, GeneratorTests.Di, GeneratorTests.Configuration, Logging,
            Reference(contracts, referenceAssemblies), Reference(application, referenceAssemblies), Reference(adapters, referenceAssemblies),
            .. testing ? [Testing] : Array.Empty<MetadataReference>(), .. more];
        return await Probe.CompileAsync(new Probe.Settings(role, properties), tests, "App.Tests", references);
    }

    /// <summary>A project's build as a referencing project sees it: its full assembly, or the reference assembly the SDK builds against.</summary>
    private static MetadataReference Reference(Probe.Output output, bool referenceAssembly)
    {
        if (!referenceAssembly)
        {
            return output.Reference();
        }
        using var image = new MemoryStream();
        Assert.True(output.Compilation.Emit(image, options: new Microsoft.CodeAnalysis.Emit.EmitOptions(metadataOnly: true), cancellationToken: TestContext.Current.CancellationToken).Success);
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    private static readonly MetadataReference Logging =
        MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.Logging.ILogger<>).Assembly.Location);

    private static List<string> Messages(Probe.Output output, string id) => [.. output.Errors.Where(d => d.Id == id).Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))];

    [Fact]
    public async Task Every_declared_outcome_asserted_fires_nothing_and_is_published()
    {
        var output = await Compile(Tests(Everything));

        Assert.Empty(Messages(output, "LEVEE127"));
        Assert.Empty(Messages(output, "LEVEE128"));
        var published = output.Generated("Levee.Assembly.g.cs");
        Assert.Contains("""LeveeSent("notes.create", "App.Contracts.CreateNote")""", published, StringComparison.Ordinal);
        Assert.Contains("""LeveeAsserted("notes.create", "App.Contracts.CreateNote", "notes.too_long")""", published, StringComparison.Ordinal);
        Assert.Contains("""LeveeAnswered("acme", 410)""", published, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_a_reference_assembly_declares_is_held_and_asserted_alike()
    {
        var unasserted = await Compile(Tests(Everything.Replace("await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);", "", StringComparison.Ordinal)), referenceAssemblies: true);
        var asserted = await Compile(Tests(Everything), referenceAssemblies: true);

        Assert.StartsWith("notes.count is declared and handled", Assert.Single(Messages(unasserted, "LEVEE127")), StringComparison.Ordinal);
        Assert.Empty(Messages(asserted, "LEVEE127"));
    }

    [Fact]
    public async Task An_adapter_publishes_each_status_its_actions_compare_the_reply_with_and_none_it_only_names()
    {
        var contracts = await Probe.CompileAsync("Contracts", Contracts, "App.Contracts", Levee);
        var application = await Probe.CompileAsync("Application", Application, "App.Application", Levee, contracts.Reference());
        var adapters = await Probe.CompileAsync("Adapter", Adapters, "App.Adapters", Levee, Http, GeneratorTests.Di, Logging, contracts.Reference(), application.Reference());

        var published = adapters.Generated("Levee.Assembly.g.cs");

        Assert.Equal(["\"acme\", \"parts.check\", 202", "\"acme\", \"parts.count\", 409", "\"acme\", \"parts.find\", 200", "\"acme\", \"parts.find\", 404", "\"acme\", \"parts.find\", 410"],
            published.Split('\n').Where(l => l.Contains("LeveeMaps(", StringComparison.Ordinal))
                .Select(l => l[(l.IndexOf("LeveeMaps(", StringComparison.Ordinal) + "LeveeMaps(".Length)..l.IndexOf(")]", StringComparison.Ordinal)]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task An_operation_no_test_sends_is_named_with_the_send_that_tests_it()
    {
        var output = await Compile(Tests(Everything.Replace("await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);", "", StringComparison.Ordinal)));

        var message = Assert.Single(Messages(output, "LEVEE127"));
        Assert.StartsWith("notes.count is declared and handled, and no test here sends it", message, StringComparison.Ordinal);
        Assert.Contains("Fix: send it in a test as a caller it admits, and assert what it answers: var result = await <yourDispatcher>.SendAsync(new CountNotes(<YourArguments>), <YourPrincipal>, <yourCancellationToken>);",
            message, StringComparison.Ordinal);
        // A hook's operation runs as a caller only Levee makes: the message says how a test makes it.
        Assert.Contains("a test makes with InboundCallers.InScope(\"<your-source>\", \"public.<your_table>\", <yourConnection>, <yourScope>)", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_operation_a_webhooks_delivery_sends_counts_sent_as_its_connection()
    {
        var output = await Compile(Tests(Everything.Replace("await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);",
            "await Dispatcher.SendAsync(new CountNotes(), InboundCallers.InScope(\"acme-events\", \"public.connections\", System.Guid.CreateVersion7(), \"acme\"), Ct);",
            StringComparison.Ordinal)));

        Assert.Empty(Messages(output, "LEVEE127"));
    }

    [Fact]
    public async Task A_declared_code_no_test_asserts_is_named_with_the_assertion_that_holds_it()
    {
        var output = await Compile(Tests(Everything.Replace("""Outcomes.Failed(created, ErrorKind.Validation, "notes.too_long");""", "", StringComparison.Ordinal)));

        var message = Assert.Single(Messages(output, "LEVEE127"));
        Assert.Contains("""Fix: send CreateNote as it fails, and assert the code on what that send answered: Outcomes.Failed(await <yourDispatcher>.SendAsync(new CreateNote(<YourArguments>), <YourPrincipal>, <yourCancellationToken>), ErrorKind.<YourKind>, "notes.too_long");""",
            message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_status_no_test_answers_on_the_vendors_wire_is_named_with_its_action()
    {
        var output = await Compile(Tests(Everything.Replace("""_acme.AnswersJson(HttpStatusCode.Gone, "{}");""", "", StringComparison.Ordinal)));

        var message = Assert.Single(Messages(output, "LEVEE127"));
        Assert.StartsWith("acme's parts.find reads its answer by Gone (410), and no test here answers it on acme's wire", message, StringComparison.Ordinal);
        Assert.Contains("<yourWire>.Answers(HttpStatusCode.Gone);", message, StringComparison.Ordinal);
    }

    /// <summary>A Levee.Testing whose wire answers one more way than today's: a status is credited by what it is, not the method's name.</summary>
    private static readonly MetadataReference NextTesting = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Levee.Testing",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("""
                using System.Net;
                using Levee;
                using Microsoft.Extensions.DependencyInjection;
                namespace Levee.Testing
                {
                    public sealed class VendorWire
                    {
                        public VendorWire Answers(HttpStatusCode status) => this;
                        public VendorWire AnswersJson(HttpStatusCode status, string json) => this;
                        public VendorWire AnswersStream(HttpStatusCode status, string events) => this;
                    }
                    public static class VendorWireServiceCollectionExtensions
                    {
                        public static VendorWire AddLeveeVendorWire(this IServiceCollection services, string provider) => new();
                    }
                    public static class Outcomes
                    {
                        public static Error Failed<T>(Result<T> result, ErrorKind kind, string code) => result.Error;
                    }
                }
                """)],
            [.. Directory.GetFiles(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System*.dll").Where(p => !p.Contains("Native", StringComparison.Ordinal))
                .Select(p => MetadataReference.CreateFromFile(p)), MetadataReference.CreateFromFile(typeof(object).Assembly.Location), Levee, Services],
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
        .ToMetadataReference();

    [Theory]
    [InlineData("""_acme.AnswersStream(HttpStatusCode.Gone, "data: x");""", false)]
    [InlineData("""var gone = HttpStatusCode.Gone; _acme.AnswersStream(gone, "data: x");""", true)]
    public async Task A_status_a_wire_answers_is_credited_whatever_the_way_it_answers_when_its_a_constant(string answered, bool unanswered)
    {
        var output = await Compile(Tests(Everything.Replace("""_acme.AnswersJson(HttpStatusCode.Gone, "{}");""", answered, StringComparison.Ordinal)),
            testing: false, more: NextTesting);

        Assert.Equal(unanswered, Messages(output, "LEVEE127").Any(m => m.StartsWith("acme's parts.find reads its answer by Gone (410)", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("""_acme.Streams(HttpStatusCode.Gone, events => events.EventData("{}"));""", false)]
    [InlineData("""var gone = HttpStatusCode.Gone; _acme.Streams(gone, events => events.EventData("{}"));""", true)]
    public async Task A_streamed_answer_on_the_wire_credits_its_status_as_any_answer_does(string answered, bool unanswered)
    {
        var output = await Compile(Tests(Everything.Replace("""_acme.AnswersJson(HttpStatusCode.Gone, "{}");""", answered, StringComparison.Ordinal)));

        Assert.Equal(unanswered, Messages(output, "LEVEE127").Any(m => m.StartsWith("acme's parts.find reads its answer by Gone (410)", StringComparison.Ordinal)));
    }

    private const string WithoutTesting = """
        using System.Threading;
        using System.Threading.Tasks;
        using Levee;
        using App.Contracts;
        using Xunit;
        namespace App.Tests;
        public sealed record Member(string Subject) : Principal(Subject);
        public sealed class NoteTests
        {
            private static readonly Dispatcher Dispatcher = null!;
            [Fact]
            public async Task Test() => await Dispatcher.SendAsync(new CountNotes(), new Member("ada"), CancellationToken.None);
        }
        """;

    [Theory]
    [InlineData("PipelineTest", true)]
    [InlineData("BrowserTest", false)]
    public async Task A_secondary_pipeline_project_or_a_browser_test_is_held_to_nothing_and_still_publishes(string role, bool secondary)
    {
        var output = await Compile(Tests("await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);"),
            secondary ? new Dictionary<string, string> { ["LeveeSecondaryTests"] = "true" } : null, role: role);

        Assert.Empty(Messages(output, "LEVEE127"));
        Assert.Contains("""LeveeSent("notes.count", "App.Contracts.CountNotes")""", output.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_unit_test_is_held_to_nothing_and_what_it_sends_still_publishes()
    {
        var output = await Compile(WithoutTesting, testing: false, role: "UnitTest");

        Assert.Empty(Messages(output, "LEVEE127"));
        Assert.Contains("""LeveeSent("notes.count", "App.Contracts.CountNotes")""", output.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pipeline_project_without_Levee_Testing_is_held_all_the_same()
    {
        var output = await Compile(WithoutTesting, testing: false);

        Assert.Contains(Messages(output, "LEVEE127"), m => m.StartsWith("notes.create is declared and handled", StringComparison.Ordinal));
        Assert.DoesNotContain(Messages(output, "LEVEE127"), m => m.StartsWith("notes.count is declared and handled", StringComparison.Ordinal));
    }

    [Theory]
    // A helper no test calls: what a deleted test left behind.
    [InlineData("", """private static async Task Left() => await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);""")]
    // A test its runner skips.
    [InlineData("", """[Fact(Skip = "later")] public async Task Skipped() => await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);""")]
    // A lambda kept, never run.
    [InlineData("""System.Func<Task> later = async () => await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);""", "")]
    // A local function never called.
    [InlineData("""async Task Later() => await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);""", "")]
    // A mark of the app's own named as xUnit's.
    [InlineData("", """[My.Fact] public async Task Marked() => await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);""")]
    public async Task A_send_no_test_the_runner_runs_reaches_counts_for_nothing(string test, string members)
    {
        var output = await Compile(Tests(Everything.Replace("await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);", test, StringComparison.Ordinal), members)
            + "\nnamespace My { public sealed class FactAttribute : System.Attribute; }");

        Assert.StartsWith("notes.count is declared and handled", Assert.Single(Messages(output, "LEVEE127")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("await Count();")]
    [InlineData("await Local(); async Task Local() => await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);")]
    [InlineData("await Run(async () => await Dispatcher.SendAsync(new CountNotes(), Ada, Ct));")]
    public async Task A_send_a_test_runs_through_a_helper_a_local_function_or_a_lambda_it_hands_a_call_counts(string test)
    {
        var output = await Compile(Tests(Everything.Replace("await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);", test, StringComparison.Ordinal),
            """
            private static async Task Count() => await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);
            private static Task Run(System.Func<Task> run) => run();
            """));

        Assert.Empty(Messages(output, "LEVEE127"));
    }

    [Fact]
    public async Task A_send_in_a_helper_a_test_calls_counts()
    {
        var output = await Compile(Tests(Everything.Replace("await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);", "await Count();", StringComparison.Ordinal),
            """private static async Task Count() => await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);"""));

        Assert.Empty(Messages(output, "LEVEE127"));
    }

    [Fact]
    public async Task A_test_local_operation_of_the_same_name_counts_for_nothing_of_the_apps()
    {
        var output = await Compile(Tests(Everything.Replace("await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);", "await Dispatcher.SendAsync(new Mine(), Ada, Ct);", StringComparison.Ordinal))
            + """

            [Operation("notes.count", "member", Platform = true)]
            public sealed record Mine : IOperation<int>;
            public sealed class MineHandler : IOperationHandler<Mine, int>
            {
                public Task<Result<int>> HandleAsync(Mine operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);
            }
            """);

        Assert.Contains(Messages(output, "LEVEE127"), m => m.StartsWith("notes.count is declared and handled", StringComparison.Ordinal));
        Assert.DoesNotContain("LeveeSent(\"notes.count\"", output.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_apps_operation_of_the_same_name_sent_counts_for_its_own_alone()
    {
        var contracts = await Probe.CompileAsync("Contracts", """
            using Levee;
            namespace Other.Contracts;
            [Operation("notes.count", "member", Platform = true, Internal = true)]
            public sealed record CountNotes : IOperation<int>;
            """, "Other.Contracts", Levee);
        var application = await Probe.CompileAsync("Application", """
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            using Other.Contracts;
            namespace Other.Application;
            internal sealed class CountNotesHandler : IOperationHandler<CountNotes, int>
            {
                public Task<Result<int>> HandleAsync(CountNotes operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(0);
            }
            """, "Other.Application", Levee, contracts.Reference());

        var output = await Compile(Tests(Everything.Replace("await Dispatcher.SendAsync(new CountNotes(), Ada, Ct);",
            "await Dispatcher.SendAsync(new Other.Contracts.CountNotes(), Ada, Ct);", StringComparison.Ordinal)), more: [contracts.Reference(), application.Reference()]);

        Assert.Contains(Messages(output, "LEVEE127"), m => m.StartsWith("notes.count is declared and handled", StringComparison.Ordinal));
        var published = output.Generated("Levee.Assembly.g.cs");
        Assert.Contains("""LeveeSent("notes.count", "Other.Contracts.CountNotes")""", published, StringComparison.Ordinal);
        Assert.DoesNotContain("""LeveeSent("notes.count", "App.Contracts.CountNotes")""", published, StringComparison.Ordinal);
    }

    [Theory]
    // Assigned again from another send: which one answered isn't the declaration's.
    [InlineData("""
            var created = await Dispatcher.SendAsync(new CreateNote("x"), Ada, Ct);
            created = await Dispatcher.SendAsync(new CreateNote("y"), Ada, Ct);
            Outcomes.Failed(created, ErrorKind.Validation, "notes.too_long");
        """, "")]
    // Assigned again in parentheses.
    [InlineData("""
            var created = await Dispatcher.SendAsync(new CreateNote("x"), Ada, Ct);
            (created) = await Dispatcher.SendAsync(new CreateNote("y"), Ada, Ct);
            Outcomes.Failed(created, ErrorKind.Validation, "notes.too_long");
        """, "")]
    // A result handed in: no send the build can see.
    [InlineData("""
            await Check(await Dispatcher.SendAsync(new CreateNote("x"), Ada, Ct));
        """, """private static Task Check(Result<NoteView> result) { Outcomes.Failed(result, ErrorKind.Validation, "notes.too_long"); return Task.CompletedTask; }""")]
    public async Task A_code_asserted_on_a_result_no_send_answered_is_refused_and_counts_for_nothing(string test, string members)
    {
        var output = await Compile(Tests(Everything.Replace("""
                var created = await Dispatcher.SendAsync(new CreateNote("x"), Ada, Ct);
                Outcomes.Failed(created, ErrorKind.Validation, "notes.too_long");
        """, test, StringComparison.Ordinal), members));

        var untraced = Assert.Single(Messages(output, "LEVEE128"));
        Assert.Contains("which no dispatcher's send or subscription here answered, so it counts for no operation's code", untraced, StringComparison.Ordinal);
        Assert.StartsWith("notes.create declares it fails with notes.too_long", Assert.Single(Messages(output, "LEVEE127")), StringComparison.Ordinal);
    }

    private const string Watched = """
        [Operation("notes.watch", "member", Platform = true)]
        public sealed record WatchNotes : ISubscription<NoteView>;
        """;

    private const string Watching = """
        internal sealed class WatchNotesHandler : ISubscriptionHandler<WatchNotes, NoteView>
        {
            public async System.Collections.Generic.IAsyncEnumerable<NoteView> SubscribeAsync(WatchNotes subscription, SubscriptionContext context,
                [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
            {
                await Task.Yield();
                yield return new NoteView("x");
            }
        }
        """;

    /// <summary>
    /// A subscription, sent as LEVEE127's fix names (<c>SubscribeAsync</c>), has its refusal asserted on what that call answered,
    /// as a send's is.
    /// </summary>
    [Theory]
    [InlineData("""Outcomes.Failed(await Dispatcher.SubscribeAsync(new WatchNotes(), Ada, Ct), ErrorKind.Forbidden, "access.not_granted");""")]
    [InlineData("""
            var watched = await Dispatcher.SubscribeAsync(new WatchNotes(), Ada, Ct);
            Outcomes.Failed(watched, ErrorKind.Forbidden, "access.not_granted");
        """)]
    public async Task A_code_asserted_on_a_subscriptions_result_counts_as_a_sends(string assertion)
    {
        var unsent = await Compile(Tests(Everything), declared: Contracts + Watched, handled: Application + Watching);
        var output = await Compile(Tests(Everything + assertion), declared: Contracts + Watched, handled: Application + Watching);

        Assert.Contains("SubscribeAsync(new WatchNotes(<YourArguments>)", Assert.Single(Messages(unsent, "LEVEE127")), StringComparison.Ordinal);
        Assert.Empty(Messages(output, "LEVEE127"));
        Assert.Empty(Messages(output, "LEVEE128"));
        Assert.Contains("""LeveeAsserted("notes.watch", "App.Contracts.WatchNotes", "access.not_granted")""", output.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_subscriptions_result_assigned_again_counts_for_nothing()
    {
        var output = await Compile(Tests(Everything + """
                var watched = await Dispatcher.SubscribeAsync(new WatchNotes(), Ada, Ct);
                watched = await Dispatcher.SubscribeAsync(new WatchNotes(), Ada, Ct);
                Outcomes.Failed(watched, ErrorKind.Forbidden, "access.not_granted");
        """), declared: Contracts + Watched, handled: Application + Watching);

        Assert.Contains("SubscribeAsync(new <YourSubscription>(<YourArguments>)", Assert.Single(Messages(output, "LEVEE128")), StringComparison.Ordinal);
    }

    /// <summary>LEVEE128's fix names the call its result's type says answered it, or both, with when each applies, where it can't say.</summary>
    [Theory]
    [InlineData("Result<NoteView>", "<yourDispatcher>.SendAsync(new <YourOperation>(<YourArguments>), <YourPrincipal>, <yourCancellationToken>); Outcomes.Failed(")]
    [InlineData("Result<System.Collections.Generic.IAsyncEnumerable<NoteView>>", "<yourDispatcher>.SubscribeAsync(new <YourSubscription>(<YourArguments>), <YourPrincipal>, <yourCancellationToken>); Outcomes.Failed(")]
    [InlineData("Result<T>", "SendAsync(new <YourOperation>(<YourArguments>), <YourPrincipal>, <yourCancellationToken>) for an operation, or <yourDispatcher>.SubscribeAsync(new <YourSubscription>(<YourArguments>), <YourPrincipal>, <yourCancellationToken>) for a subscription;")]
    public async Task A_code_asserted_on_a_handed_result_is_told_the_call_that_answers_it(string result, string fix)
    {
        var generic = result == "Result<T>" ? "<T>" : "";
        var output = await Compile(Tests(Everything + "await Dispatcher.SubscribeAsync(new WatchNotes(), Ada, Ct);",
            $$"""private static void Check{{generic}}({{result}} result) => Outcomes.Failed(result, ErrorKind.Forbidden, "access.not_granted");"""),
            declared: Contracts + Watched, handled: Application + Watching);

        Assert.Contains(fix, Assert.Single(Messages(output, "LEVEE128")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_code_that_isnt_a_constant_is_refused()
    {
        var output = await Compile(Tests(Everything.Replace("""ErrorKind.Validation, "notes.too_long");""", """ErrorKind.Validation, string.Concat("notes.", "too_long"));""", StringComparison.Ordinal)));

        Assert.Contains("isn't a constant", Assert.Single(Messages(output, "LEVEE128")), StringComparison.Ordinal);
    }

    [Theory]
    // Kept where another provider's wire is kept too.
    [InlineData("""_acme = new ServiceCollection().AddLeveeVendorWire("other");""")]
    // Kept where a wire the build can't read is written.
    [InlineData("""_acme = Elsewhere();""")]
    // Written through a ref.
    [InlineData("""Replace(ref _acme);""")]
    public async Task A_wire_kept_where_something_else_is_written_answers_for_nothing(string write)
    {
        var output = await Compile(Tests(Everything, $$"""
                private static VendorWire Elsewhere() => new ServiceCollection().AddLeveeVendorWire("acme");
                private static void Replace(ref VendorWire wire) => wire = new ServiceCollection().AddLeveeVendorWire("other");
                public void Again() { {{write}} }
            """));

        Assert.Equal(5, Messages(output, "LEVEE127").Count(m => m.StartsWith("acme's", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_wire_a_field_is_initialized_with_counts()
    {
        var output = await Compile(Tests(Everything.Replace("_acme.", "Initialized.", StringComparison.Ordinal),
            """private static readonly VendorWire Initialized = new ServiceCollection().AddLeveeVendorWire("acme");"""));

        Assert.Empty(Messages(output, "LEVEE127"));
    }

    [Fact]
    public async Task A_wire_answered_inline_where_its_made_counts()
    {
        var output = await Compile(Tests(Everything.Replace("""_acme.AnswersJson(HttpStatusCode.Gone, "{}");""",
            """new ServiceCollection().AddLeveeVendorWire("acme").AnswersJson(HttpStatusCode.Gone, "{}");""", StringComparison.Ordinal)));

        Assert.Empty(Messages(output, "LEVEE127"));
    }

    [Fact]
    public async Task What_a_test_asserts_written_by_hand_is_refused()
    {
        var output = await Compile("[assembly: Levee.LeveeSent(\"notes.count\", \"App.Contracts.CountNotes\")]\n" + Tests(Everything));

        Assert.Contains("LEVEE020", output.Ids);
    }
}
