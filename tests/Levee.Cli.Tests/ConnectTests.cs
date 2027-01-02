using System.Collections.Immutable;
using System.Net;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Text.Json.Schema;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Levee.Cli.Tests;

/// <summary>
/// <c>dotnet levee connect</c> over an Adapter project, from catalogs Levee's generator published here: the client it writes
/// compiles under Levee's rules and has the wire of the contracts it was written from, and what it refuses it refuses
/// before writing anything.
/// </summary>
public sealed class ConnectTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("levee-connect-").FullName;

    public ConnectTests()
    {
        Write("App.slnx", """<Solution><Project Path="src/App.Adapters/App.Adapters.csproj" /><Project Path="src/App.Host/App.Host.csproj" /></Solution>""");
        Write("Directory.Packages.props", """
            <Project>
              <ItemGroup>
                <PackageVersion Include="Levee" Version="9.9.9" />
              </ItemGroup>
            </Project>

            """);
        Write("src/App.Adapters/App.Adapters.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <LeveeRole>Adapter</LeveeRole>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Levee" />
              </ItemGroup>
            </Project>

            """);
        Write("src/App.Host/App.Host.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <LeveeRole>Host</LeveeRole>
              </PropertyGroup>
            </Project>

            """);
        Write("src/App.Host/appsettings.json", "{\n  \"Logging\": {}\n}\n");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private const string Folder = "src/App.Adapters/Billing/";

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_dir, path))!);
        File.WriteAllText(Path.Combine(_dir, path), text);
    }

    private string Read(string path) => File.ReadAllText(Path.Combine(_dir, path));

    private Dictionary<string, string> Files() => Directory.GetFiles(_dir, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(_dir, f), File.ReadAllText, StringComparer.Ordinal);

    /// <summary>The platform's contracts, published where <c>--catalog</c> names.</summary>
    private void Publish(string contracts) => Write("billing.json", CatalogFile.Serialize(Generated.Published(contracts)));

    private async Task<(int Code, string Output)> Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await Levee.Cli.Cli.RunAsync(["connect", .. args], output, error, _dir);
        return (code, output.ToString() + error);
    }

    private Task<(int Code, string Output)> FromFile(params string[] more) =>
        Run(["Billing", "--url", "https://billing.example.com/ops", "--catalog", "billing.json", .. more]);

    private static readonly DiagnosticAnalyzer[] Rules = [.. Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "generator", "Levee.Analyzers.dll"))
        .GetTypes().Where(t => t.IsSubclassOf(typeof(DiagnosticAnalyzer)) && !t.IsAbstract).Select(t => (DiagnosticAnalyzer)Activator.CreateInstance(t)!)];

    /// <summary>What an Adapter project references: Levee and Levee.Http, with what each brings.</summary>
    private static List<MetadataReference> References(Generated build)
    {
        var beside = Directory.GetFiles(AppContext.BaseDirectory, "*.dll").Where(f => Path.GetFileName(f) is var n
            && (n == "Levee.Http.dll" || n.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal) || n.StartsWith("Polly", StringComparison.Ordinal))).ToList();
        var shared = Path.GetDirectoryName(typeof(Microsoft.Extensions.DependencyInjection.IHttpClientBuilder).Assembly.Location)!;
        var levee = build.Levee();
        var had = levee.Select(r => Path.GetFileName(r.Display)).ToHashSet(StringComparer.Ordinal);
        return [.. Generated.Framework(Generated.Runtime), .. levee,
            .. beside.Concat(Directory.GetFiles(shared, "Microsoft.Extensions.*.dll")).Where(f => had.Add(Path.GetFileName(f))).Select(f => MetadataReference.CreateFromFile(f))];
    }

    /// <summary>The Adapter project as its build compiles it, Levee's rules over it, with <paramref name="more"/> of the app's own.</summary>
    private async Task<string> CompiledAsync(Generated build, params string[] more)
    {
        var sources = Directory.GetFiles(Path.Combine(_dir, "src", "App.Adapters"), "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText).ToArray();
        var (path, compiled) = build.Built("Adapter", "App.Adapters", References(build), [Generated.Usings, .. sources, .. more]);
        // Over what the generator added, as the build runs them: a stand-in implements an interface only it declares.
        var found = await compiled.WithAnalyzers([.. Rules], new AnalyzerOptions([], new Adapter())).GetAllDiagnosticsAsync(TestContext.Current.CancellationToken);
        Assert.Empty(found.Where(d => d.Severity >= DiagnosticSeverity.Warning).Select(d => d.ToString()));
        return path;
    }

    private const string Shapes = """
        using System.ComponentModel;
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Levee;

        namespace Acme.Billing.Kernel
        {
            [JsonConverter(typeof(Json))]
            [ValueObject(typeof(Guid), Format = "uuid")]
            public readonly record struct AccountId(Guid Value)
            {
                private sealed class Json : JsonConverter<AccountId>
                {
                    public override AccountId Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => new(reader.GetGuid());
                    public override void Write(Utf8JsonWriter writer, AccountId value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
                }
            }

            [JsonConverter(typeof(Json))]
            [ValueObject(typeof(string), Pattern = "^\"?[A-Z]{3}\\d$")]
            public readonly record struct Currency(string Value)
            {
                private sealed class Json : JsonConverter<Currency>
                {
                    public override Currency Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => new(reader.GetString()!);
                    public override void Write(Utf8JsonWriter writer, Currency value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
                }
            }
        }

        namespace Acme.Billing.Contracts.Invoices
        {
            using Acme.Billing.Kernel;

            public enum State { Draft, Sent, PaidInFull }

            [JsonDerivedType(typeof(Card), "card")]
            [JsonDerivedType(typeof(Wire), 2)]
            public abstract record Payment;
            public sealed record Card(string Last4) : Payment;
            public sealed record Wire(string Bank, Payment? Fallback = null) : Payment;

            public sealed record Page<T>(IReadOnlyList<T> Items, string? Next);

            public static class Outer
            {
                public sealed record Line([property: Unit("cent")] long Amount, string What);
            }

            public sealed record Everything(
                Guid Id, AccountId Account, AccountId? Parent, Currency In, State State, State? Before,
                IReadOnlyList<Outer.Line> Lines, IReadOnlyList<string?> Notes, IReadOnlyDictionary<string, int?> Counts, IReadOnlyDictionary<State, decimal> ByState,
                byte[] Pdf, byte[]? Logo, Uri Link, Version Release, DateOnly Due, TimeOnly At, TimeSpan Took, DateTime Local, DateTimeOffset Sent, char Grade,
                float Ratio, double Rate, short Small, ushort Smaller, uint Whole, ulong Big, sbyte Signed, byte Octet,
                [property: JsonPropertyName("odd-name")] string Odd, [property: JsonPropertyName("everything")] string Own, [property: JsonPropertyName("class")] string Class,
                Payment By, IReadOnlyDictionary<string, IReadOnlyList<Payment>> Tried,
                string Said = "a \"quoted\" \\ line\u2028 end", char Mark = '\'', int Count = -3, long Long = 5_000_000_000, decimal Price = 1.50m, double Half = 0.5, float Third = 0.25f,
                ulong Most = 18446744073709551615, bool Yes = true, State Now = State.PaidInFull, string? InvoicesState = null, State? Later = State.Sent, string? None = null, int? Five = 5);

            /// <remarks>Its summary holds what XML and C# each read their own way.</remarks>
            [Operation("invoices.find", "member", Platform = true, Summary = "Finds <one> & \"says\" so.")]
            public sealed record FindInvoice(Guid Id) : IOperation<Everything?>;

            [Operation("invoices.search", "member", Platform = true)]
            public sealed record SearchInvoices([Description("Words of its <title>.")] string? Words = null, State State = State.Draft) : IOperation<Page<Everything>>;

            [Operation("invoices.names", "reader", Platform = true)]
            public sealed record InvoiceNames() : IOperation<IReadOnlyDictionary<string, IReadOnlyList<string?>?>>;

            [Operation("invoices.pdf", "member", Platform = true)]
            public sealed record InvoicePdf(Guid Id) : IOperation<byte[]?>;

            [Operation("invoices.send", "member", Platform = true, Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, Errors = ["invoices.not_found"])]
            public sealed record SendInvoice(Guid Id, Payment By) : IOperation<Unit>;

            [Operation("invoices.void", "admin", Platform = true, Destructive = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record VoidInvoice(Guid Id) : IOperation<Unit>;

            [Operation("invoices.reindex", "admin", Platform = true, Internal = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
            public sealed record ReindexInvoices() : IOperation<Unit>;

            [Operation("invoices.watch", "member", Platform = true)]
            public sealed record WatchInvoices(Guid? Id = null) : ISubscription<IReadOnlyList<Everything>>;
        }
        """;

    /// <summary>Every shape a contract has, read back by its client as the same JSON its platform's own type writes and reads.</summary>
    [Fact]
    public async Task Its_client_compiles_under_levees_rules_with_the_wire_of_the_contracts_it_was_written_from()
    {
        Publish(Shapes);

        var (code, output) = await FromFile();

        Assert.True(code == 0, output);
        Assert.Contains("Billing: 6 operations.", output, StringComparison.Ordinal);
        Assert.Contains("left out  invoices.void: destructive", output, StringComparison.Ordinal);
        Assert.DoesNotContain("reindex", output + Read(Folder + "Billing.g.cs"), StringComparison.Ordinal);

        using var theirs = new Generated();
        var contracts = theirs.Compile("Contracts", "Acme.Billing.Contracts", [.. Generated.Framework(Generated.Runtime), .. theirs.Levee()], Generated.Usings, Shapes);
        using var ours = new Generated();
        var client = await CompiledAsync(ours);
        var context = new AssemblyLoadContext(nameof(ConnectTests), isCollectible: true);
        try
        {
            var published = context.LoadFromAssemblyPath(contracts);
            var connected = context.LoadFromAssemblyPath(client);
            foreach (var (theirName, ourName) in new[]
            {
                ("Acme.Billing.Contracts.Invoices.Everything", "InvoicesEverything"), ("Acme.Billing.Contracts.Invoices.SearchInvoices", "InvoicesSearchInvoices"),
                ("Acme.Billing.Contracts.Invoices.Payment", "InvoicesPayment"), ("Acme.Billing.Contracts.Invoices.Outer+Line", "InvoicesOuterLine"),
                ("Acme.Billing.Contracts.Invoices.SendInvoice", "InvoicesSendInvoice"), ("Acme.Billing.Kernel.AccountId", "KernelAccountId"),
                ("Acme.Billing.Kernel.Currency", "KernelCurrency"), ("Acme.Billing.Contracts.Invoices.State", "InvoicesState"),
            })
            {
                var mine = connected.GetType($"App.Adapters.Billing.{ourName}", throwOnError: true)!;
                Assert.Equal(LeveeJson.Options.GetJsonSchemaAsNode(published.GetType(theirName, throwOnError: true)!).ToJsonString(), LeveeJson.Options.GetJsonSchemaAsNode(mine).ToJsonString());
            }

            const string written = """
                {"id":"3f2c0000-0000-0000-0000-000000000001","account":"3f2c0000-0000-0000-0000-000000000002","parent":null,"in":"USD1","state":"paidInFull","before":"sent",
                "lines":[{"amount":5,"what":"x"}],"notes":["a",null],"counts":{"a":1,"b":null},"byState":{"paidInFull":1.50},"pdf":"AQID","logo":null,"link":"https://a.example/b",
                "release":"1.2.3","due":"2026-01-02","at":"03:04:05","took":"00:01:00","local":"2026-01-02T03:04:05","sent":"2026-01-02T03:04:05+02:00","grade":"A","ratio":0.5,"rate":0.25,
                "small":-1,"smaller":1,"whole":2,"big":3,"signed":-4,"octet":5,"odd-name":"o","everything":"e","class":"c","by":{"$type":2,"bank":"b","fallback":{"$type":"card","last4":"4242"}},
                "tried":{"x":[{"$type":"card","last4":"1"}]}}
                """;
            string Again(Type type) => JsonSerializer.Serialize(JsonSerializer.Deserialize(written, type, LeveeJson.Options), type, LeveeJson.Options);
            // Read with every default left out, and written with each: the same defaults, the same text.
            var expected = Again(published.GetType("Acme.Billing.Contracts.Invoices.Everything", throwOnError: true)!);
            Assert.Contains("\"most\":18446744073709551615", expected, StringComparison.Ordinal);
            Assert.Equal(expected, Again(connected.GetType("App.Adapters.Billing.InvoicesEverything", throwOnError: true)!));
        }
        finally
        {
            context.Unload();
        }
    }

    private const string Payments = """
        using System.Text.Json.Serialization;
        using Levee;

        namespace Acme.Billing.Contracts.Payments
        {
            [JsonDerivedType(typeof(Card), "card")]
            [JsonDerivedType(typeof(Transfer), "transfer")]
            public abstract record Payment;
            public sealed record Card(string Last4) : Payment;
            public sealed record Transfer(string Bank) : Payment;

            [Operation("payments.find", "member", Platform = true)]
            public sealed record FindPayment(string Id) : IOperation<Payment>;

            [Operation("payments.maybe", "member", Platform = true)]
            public sealed record MaybePayment(string Id) : IOperation<Payment?>;

            [Operation("payments.take", "member", Platform = true, Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
            public sealed record TakePayment(string Id, Payment By) : IOperation<Unit>;

            [Operation("payments.watch", "member", Platform = true)]
            public sealed record WatchPayments(string Customer) : ISubscription<Payment>;
        }
        """;

    /// <summary>The app's stand-in of the connected platform, each member typed as the client <c>connect</c> wrote, each answer depending on what it was asked.</summary>
    private const string PaymentsStandIn = """
        using System.Net;
        using Levee;
        using Levee.Http;

        namespace App.Adapters.Billing;

        [StandIn(typeof(BillingApi))]
        internal sealed class BillingStandIn : IBillingApiStandIn
        {
            public StandInAnswer<PaymentsPayment>? PaymentsFind(PaymentsFindPayment input, StandInRequest request) =>
                input.Id == "c 1" ? new PaymentsCard("4242") : Vendor.Refuses(Error.NotFound("payments.unknown", "No such payment."));

            public StandInAnswer<PaymentsPayment?>? PaymentsMaybe(PaymentsMaybePayment input, StandInRequest request) =>
                input.Id == "none" ? StandInAnswer<PaymentsPayment?>.Success(null) : new PaymentsTransfer(input.Id);

            public StandInAnswer<Unit>? PaymentsTake(PaymentsTakePayment input, StandInRequest request) =>
                input.By is PaymentsCard { Last4: "4242" } ? Unit.Value : Vendor.Refuses(Error.Validation("payments.declined", "Declined."));

            public StandInItems<PaymentsPayment>? PaymentsWatch(PaymentsWatchPayments input, StandInRequest request) => input.Customer switch
            {
                "ada & bob?" => StandInItems<PaymentsPayment>.Of(new PaymentsCard("1"), new PaymentsTransfer("b")),
                "ends" => StandInItems<PaymentsPayment>.Of(new PaymentsCard("2")).ThenFails(Error.Forbidden("payments.closed", "Closed.")),
                _ => Vendor.Refuses(Error.Forbidden("access.denied", "Not yours.")),
            };
        }
        """;

    /// <summary>What the app's own code would see calling the client: each answer, said as text the test reads across the load context.</summary>
    private const string PaymentsCalls = """
        using Levee;
        using Microsoft.Extensions.DependencyInjection;

        namespace App.Adapters.Billing;

        public static class Calls
        {
            public static async Task<IReadOnlyList<string>> RunAsync(IServiceProvider services, CancellationToken ct)
            {
                var billing = services.GetRequiredService<BillingApi>();
                var said = new List<string>
                {
                    Said(await billing.PaymentsFindAsync(new PaymentsFindPayment("c 1"), ct)),
                    Said(await billing.PaymentsFindAsync(new PaymentsFindPayment("c 2"), ct)),
                    Said(await billing.PaymentsMaybeAsync(new PaymentsMaybePayment("none"), ct)),
                    Said(await billing.PaymentsMaybeAsync(new PaymentsMaybePayment("t 1"), ct)),
                    Said(await billing.PaymentsTakeAsync(new PaymentsTakePayment("p 1", new PaymentsCard("4242")), "send-1", ct)),
                    Said(await billing.PaymentsTakeAsync(new PaymentsTakePayment("p 2", new PaymentsTransfer("b")), "send-2", ct)),
                };
                foreach (var customer in new[] { "ada & bob?", "ends", "eve" })
                {
                    var watched = await billing.PaymentsWatchAsync(new PaymentsWatchPayments(customer), ct);
                    if (!watched.IsSuccess)
                    {
                        said.Add($"refused {watched.Error.Code}");
                        continue;
                    }
                    await using var stream = watched.Value;
                    var items = new List<string>();
                    try
                    {
                        await foreach (var item in stream.WithCancellation(ct))
                        {
                            items.Add($"{item}");
                        }
                        items.Add("done");
                    }
                    catch (OperationFailedException failed)
                    {
                        items.Add($"failed {failed.Error.Code}");
                    }
                    said.Add(string.Join(", ", items));
                }
                return said;
            }

            private static string Said<T>(Result<T> result) => result.IsSuccess ? $"{result.Value?.ToString() ?? "null"}" : $"failed {result.Error.Code}";
        }
        """;

    /// <summary>
    /// A connected platform's stand-in, typed as its contract, through what the app composes in Development: its generated
    /// registration, the generated dispatch reading each input from where it travels, and the client's own reader.
    /// </summary>
    [Fact]
    public async Task A_connected_platforms_stand_in_is_answered_typed_through_the_clients_own_read()
    {
        Publish(Payments);
        Assert.Equal(0, (await FromFile()).Code);
        Write(Folder + "Billing.cs", Read(Folder + "Billing.cs").Replace(", Dev = DevUses.Off", "", StringComparison.Ordinal)
            .Replace("(settings => settings.Url)", "(settings => settings.Url, o => o.UnscopedKeys = true)", StringComparison.Ordinal));
        using (var analysed = new Generated())
        {
            await CompiledAsync(analysed, PaymentsStandIn);
        }

        using var build = new Generated();
        var sources = Directory.GetFiles(Path.Combine(_dir, "src", "App.Adapters"), "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText);
        var path = build.Compile("Adapter", "App.Adapters", References(build), [Generated.Usings, .. sources, PaymentsStandIn, PaymentsCalls]);
        var context = new AssemblyLoadContext(nameof(A_connected_platforms_stand_in_is_answered_typed_through_the_clients_own_read), isCollectible: true);
        try
        {
            var adapters = context.LoadFromAssemblyPath(path);
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Billing:Url"] = "https://billing.example.com/ops/",
                ["Billing:TokenUrl"] = "https://billing.example.com/connect/token",
            }).Build();
            var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(configuration)
                .AddSingleton<IHostEnvironment>(new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Development, ApplicationName = "App.Host", ContentRootPath = _dir });
            adapters.GetType("Levee.Generated.LeveeRegistration_App_Adapters", throwOnError: true)!.GetMethod("Register")!.Invoke(null, [services, configuration]);
            await using var built = services.BuildServiceProvider();
            var run = adapters.GetType("App.Adapters.Billing.Calls", throwOnError: true)!.GetMethod("RunAsync")!
                .CreateDelegate<Func<IServiceProvider, CancellationToken, Task<IReadOnlyList<string>>>>();

            IReadOnlyList<string> said;
            using (Levee.Testing.AdapterOperation.Enter())
            {
                said = await run(built, TestContext.Current.CancellationToken);
            }

            Assert.Equal(
            [
                // A choice's case at the root, read back as the case it was.
                "PaymentsCard { Last4 = 4242 }",
                "failed payments.unknown",
                "null",
                "PaymentsTransfer { Bank = t 1 }",
                // A keyed write, answered Unit as the platform's JSON.
                "Unit { }",
                "failed payments.declined",
                // Asked with what its query had to escape.
                "PaymentsCard { Last4 = 1 }, PaymentsTransfer { Bank = b }, done",
                "PaymentsCard { Last4 = 2 }, failed payments.closed",
                "refused access.denied",
            ], said);
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public async Task It_writes_the_client_its_setup_and_its_addresses_and_a_rerun_keeps_what_the_app_made_of_them()
    {
        Publish(Shapes);
        await FromFile("--access", "member");

        Assert.Contains("""<PackageReference Include="Levee.Http" />""", Read("src/App.Adapters/App.Adapters.csproj"), StringComparison.Ordinal);
        Assert.Contains("""<PackageVersion Include="Levee.Http" Version="9.9.9" />""", Read("Directory.Packages.props"), StringComparison.Ordinal);
        using (var settings = JsonDocument.Parse(Read("src/App.Host/appsettings.json")))
        {
            var billing = settings.RootElement.GetProperty("Billing");
            Assert.Equal("https://billing.example.com/ops/", billing.GetProperty("Url").GetString());
            Assert.Equal("https://billing.example.com/connect/token", billing.GetProperty("TokenUrl").GetString());
        }
        Assert.Contains("Dev = DevUses.Off", Read(Folder + "Billing.cs"), StringComparison.Ordinal);
        Write("src/App.Adapters/Platforms.cs", Read(Folder + "Billing.cs").Replace("DevUses.Off", "DevUses.Sandbox", StringComparison.Ordinal));
        File.Delete(Path.Combine(_dir, Folder, "Billing.cs"));
        var before = Files();

        var (code, output) = await Run("Billing");

        Assert.True(code == 0, output);
        Assert.Equal(before, Files());
        Assert.DoesNotContain("invoices.names", Read(Folder + "Billing.g.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rerun_says_what_the_platform_changed_and_check_fails_until_its_taken()
    {
        Publish(Shapes);
        await FromFile("--access", "member");
        Assert.Equal(0, (await Run("Billing", "--check")).Code);

        Publish(Shapes.Replace("string? Next", "string? Next, int Total", StringComparison.Ordinal).Replace("\"invoices.pdf\", \"member\"", "\"invoices.pdf\", \"admin\"", StringComparison.Ordinal));
        var before = Files();
        var (stale, said) = await Run("Billing", "--check");

        Assert.Equal(1, stale);
        Assert.Contains("total", said, StringComparison.Ordinal);
        Assert.Contains("invoices.pdf: left out by what this asks for (--access member); the platform still has it, granted by admin.", said, StringComparison.Ordinal);
        // The change's own fix is the platform's to make.
        Assert.DoesNotContain("App.Contracts", said, StringComparison.Ordinal);
        Assert.Equal(before, Files());

        Assert.Equal(0, (await Run("Billing")).Code);
        Assert.Equal(0, (await Run("Billing", "--check")).Code);
        Write(Folder + "Billing.g.cs", Read(Folder + "Billing.g.cs") + "// edited");
        Assert.Equal(1, (await Run("Billing", "--check")).Code);
    }

    /// <summary>What calls the client is the app's, so what the platform adds renames nothing it already calls.</summary>
    [Fact]
    public async Task An_operation_added_beside_a_type_of_the_same_name_renames_nothing()
    {
        const string first = """
            using Levee;
            namespace Acme.Contracts.Notes { public sealed record View(string Text); [Operation("notes.find", "member", Platform = true)] public sealed record Find(Guid Id) : IOperation<View>; }
            """;
        const string caller = """
            namespace App.Adapters;
            internal sealed class Caller(Billing.BillingApi billing)
            {
                public Task<Levee.Result<Billing.NotesView>> FindAsync(Guid id, CancellationToken ct) => billing.NotesFindAsync(new Billing.NotesFind(id), ct);
            }
            """;
        Publish(first);
        await FromFile();
        using (var build = new Generated())
        {
            await CompiledAsync(build, caller);
        }

        Publish(first + """
            namespace Acme.Contracts.Tasks { public sealed record View(int Count); [Operation("tasks.find", "member", Platform = true)] public sealed record Find(Guid Id) : IOperation<View>; }
            """);
        Assert.Equal(0, (await Run("Billing")).Code);
        using (var build = new Generated())
        {
            await CompiledAsync(build, caller);
        }
    }

    [Theory]
    [InlineData("invoices", "PascalCase", "--url", "https://billing.example.com/ops")]
    [InlineData("Billing", "--url is required")]
    [InlineData("Billing", "--url is an https address", "--url", "http://localhost:5000/ops")]
    [InlineData("Billing", "--url is an https address", "--url", "https://me:secret@billing.example.com/ops")]
    [InlineData("Billing", "--token-url is an https address", "--url", "https://billing.example.com/ops", "--token-url", "http://localhost/token")]
    [InlineData("Billing", "There's no catalog at", "--url", "https://billing.example.com/ops", "--catalog", "gone.json")]
    [InlineData("Billing", "has no operation invoices.gone", "--url", "https://billing.example.com/ops", "--catalog", "billing.json", "--operation", "invoices.gone")]
    [InlineData("Billing", "among those asked for", "--url", "https://billing.example.com/ops", "--catalog", "billing.json", "--access", "nobody")]
    [InlineData("Billing", "invoices.void is left out (destructive, so a person approves each call of it). Nothing was written. Fix: name others", "--url", "https://billing.example.com/ops", "--catalog", "billing.json", "--operation", "invoices.void")]
    [InlineData("Billing", "isn't connected", "--check")]
    public async Task What_it_cant_connect_is_refused_before_anything_is_written(string name, string why, params string[] args)
    {
        Publish(Shapes);
        var before = Files();

        var (code, output) = await Run([name, .. args]);

        Assert.NotEqual(0, code);
        Assert.Contains(why, output, StringComparison.Ordinal);
        Assert.Equal(before, Files());
    }

    [Fact]
    public async Task Two_types_one_client_cant_name_apart_are_refused()
    {
        Publish("""
            using Levee;
            namespace Acme.Contracts.A { public sealed record BC(int N); [Operation("a.one", "member", Platform = true)] public sealed record One() : IOperation<BC>; }
            namespace Acme.Contracts.A.B { public sealed record C(int N); [Operation("a.two", "member", Platform = true)] public sealed record Two() : IOperation<C>; }
            namespace Acme.Contracts { [Operation("three", "member", Platform = true)] public sealed record Three() : IOperation<int>; }
            """);

        var (code, output) = await FromFile();

        Assert.NotEqual(0, code);
        Assert.Contains("Acme.Contracts.A.B.C and Acme.Contracts.A.BC would each be ABC in the client. Fix:", output, StringComparison.Ordinal);
        Assert.Equal(0, (await FromFile("--operation", "a.one", "--operation", "three")).Code);
    }

    [Fact]
    public async Task A_setting_already_there_is_kept_and_said_where_it_points_elsewhere()
    {
        Publish(Shapes);
        Write("src/App.Host/appsettings.json", """
            {
              // The client written by hand before it.
              "billing": {
                "Url": "https://billing.example.com/v1/"
              }
            }

            """);

        var (code, output) = await FromFile();

        Assert.True(code == 0, output);
        Assert.Contains("Billing:Url in src/App.Host/appsettings.json is https://billing.example.com/v1/, and Billing was connected at https://billing.example.com/ops/: set it to that", output, StringComparison.Ordinal);
        Assert.Contains("Billing:TokenUrl in src/App.Host/appsettings.json is unset", output, StringComparison.Ordinal);
        Assert.Contains("/v1/", Read("src/App.Host/appsettings.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_setting_written_or_already_right_is_left_unsaid()
    {
        Publish(Shapes);
        var (_, written) = await FromFile();
        Directory.Delete(Path.Combine(_dir, Folder), recursive: true);
        Write("src/App.Host/appsettings.json", """{ "Billing": { "Url": "https://billing.example.com", "TokenUrl": "https://billing.example.com/connect/token" } }""");
        var (_, right) = await FromFile();

        Assert.DoesNotContain("appsettings.json is", written + right, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Narrowing_what_it_asks_for_isnt_said_as_the_platforms_doing()
    {
        Publish(Shapes);
        await FromFile();

        var (code, output) = await Run("Billing", "--access", "member");

        Assert.True(code == 0, output);
        Assert.Contains("invoices.names: left out by what this asks for (--access member); the platform still has it, granted by reader.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("the platform removed it", output, StringComparison.Ordinal);

        Publish(Shapes.Replace("\"invoices.pdf\", \"member\", Platform = true", "\"invoices.pdf\", \"member\", Platform = true, Destructive = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent", StringComparison.Ordinal)
            .Replace("\"invoices.send\", \"member\",", "\"invoices.send\", \"member\", Internal = true,", StringComparison.Ordinal));
        (_, output) = await Run("Billing");

        Assert.Contains("invoices.pdf: left out now: destructive, so a person approves each call of it.", output, StringComparison.Ordinal);
        Assert.Contains("invoices.send: no longer among this client's: the platform removed it, or no longer grants it.", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_catalog_kept_outside_the_repository_is_said()
    {
        Publish(Shapes);
        var elsewhere = Directory.CreateTempSubdirectory("levee-connect-elsewhere-").FullName;
        try
        {
            File.Copy(Path.Combine(_dir, "billing.json"), Path.Combine(elsewhere, "billing.json"));
            var (_, inside) = await FromFile();
            var (code, outside) = await Run("Billing", "--catalog", Path.Combine(elsewhere, "billing.json"));

            Assert.True(code == 0, outside);
            Assert.DoesNotContain("outside this repository", inside, StringComparison.Ordinal);
            Assert.Contains("The catalog it's written from is outside this repository", outside, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(elsewhere, recursive: true);
        }
    }

    [Fact]
    public async Task What_the_platform_marks_secret_or_personal_is_marked_in_its_client()
    {
        Publish("""
            using Levee;
            namespace Acme.Contracts
            {
                public sealed record Issued([property: Secret] string Key);
                [Operation("keys.issue", "member", Platform = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
                public sealed record IssueKey([property: Personal] string Email, [property: Secret] string? Pin = null, int Count = 1) : IOperation<Issued>;
            }
            """);

        var (code, output) = await FromFile();

        Assert.True(code == 0, output);
        var client = Read(Folder + "Billing.g.cs");
        Assert.Contains("record IssueKey([property: global::Levee.Personal] string Email, [property: global::Levee.Secret] string? Pin = null, int Count = 1)", client, StringComparison.Ordinal);
        Assert.Contains("record Issued([property: global::Levee.Secret] string Key)", client, StringComparison.Ordinal);
        using var build = new Generated();
        await CompiledAsync(build);
    }

    /// <summary>A class has no member of its own name, so one its client writes gives way.</summary>
    [Fact]
    public async Task A_code_or_a_value_named_as_what_holds_it_still_compiles()
    {
        Publish("""
            using System.Text.Json;
            using System.Text.Json.Serialization;
            using Levee;
            namespace Acme.Contracts
            {
                [JsonConverter(typeof(Converter))]
                [ValueObject(typeof(string))]
                public readonly record struct Json(string Text)
                {
                    private sealed class Converter : JsonConverter<Json>
                    {
                        public override Json Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => new(reader.GetString()!);
                        public override void Write(Utf8JsonWriter writer, Json value, JsonSerializerOptions options) => writer.WriteStringValue(value.Text);
                    }
                }

                [JsonConverter(typeof(Converter))]
                [ValueObject(typeof(long))]
                public readonly record struct Value(long Cents)
                {
                    private sealed class Converter : JsonConverter<Value>
                    {
                        public override Value Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => new(reader.GetInt64());
                        public override void Write(Utf8JsonWriter writer, Value value, JsonSerializerOptions options) => writer.WriteNumberValue(value.Cents);
                    }
                }

                [Operation("prices.find", "member", Platform = true, Errors = ["billing.errors", "equals"])]
                public sealed record FindPrice(Json Said) : IOperation<Value>;
            }
            """);

        var (code, output) = await FromFile();

        Assert.True(code == 0, output);
        using var build = new Generated();
        await CompiledAsync(build, """
            namespace App.Adapters;
            internal static class Caller
            {
                public static string Codes => Billing.BillingErrors.BillingErrors_ + Billing.BillingErrors.Equals_;
                public static long Cents(Billing.Value price) => price.Value_;
                public static string Said(Billing.Json said) => said.Value;
            }
            """);
    }

    [Fact]
    public async Task An_address_changed_says_the_settings_that_still_name_the_old_one()
    {
        Publish(Shapes);
        await FromFile();
        var settings = Read("src/App.Host/appsettings.json");

        var (_, same) = await Run("Billing");
        var (code, moved) = await Run("Billing", "--url", "https://billing.example.org/ops", "--catalog", "billing.json");

        Assert.True(code == 0, moved);
        Assert.DoesNotContain("Left for you", same, StringComparison.Ordinal);
        Assert.Contains("Billing:Url in src/App.Host/appsettings.json is https://billing.example.com/ops/, and Billing was connected at https://billing.example.org/ops/", moved, StringComparison.Ordinal);
        Assert.Contains("Billing:TokenUrl in src/App.Host/appsettings.json is https://billing.example.com/connect/token, and Billing was connected at https://billing.example.org/connect/token", moved, StringComparison.Ordinal);
        Assert.Equal(settings, Read("src/App.Host/appsettings.json"));
    }

    [Fact]
    public async Task A_client_shown_only_what_a_person_approves_isnt_sent_for_more_access()
    {
        Publish("""
            using Levee;
            namespace Acme.Contracts { [Operation("invoices.void", "admin", Platform = true, Destructive = true, Effects = Effects.Write, Idempotency = Idempotency.Idempotent)] public sealed record VoidInvoice(Guid Id) : IOperation<Unit>; }
            """);

        var (code, output) = await FromFile();

        Assert.NotEqual(0, code);
        Assert.Contains("invoices.void is left out (destructive", output, StringComparison.Ordinal);
        Assert.DoesNotContain("grant", output, StringComparison.Ordinal);
    }

    /// <summary>The guide's client, committed in docs/Examples: what the tool writes from the catalog beside it.</summary>
    [Fact]
    public void The_guides_client_is_the_one_the_tool_writes()
    {
        var folder = Path.Combine(BriefTests.Repo, "docs", "Examples", "Examples.Adapters", "Billing");
        var client = Path.Combine(folder, "Billing.g.cs");
        var catalog = File.ReadAllText(Path.Combine(folder, "Billing.catalog.json"));
        var written = new ConnectedClient("Billing", "Examples.Adapters.Billing", Connection.Read(Path.Combine(folder, "Billing.connection.json"))!.LeftOut,
            "dotnet levee connect Billing", CatalogFile.Parse(catalog, "Billing.catalog.json").Operations).Write();
        if (Environment.GetEnvironmentVariable("LEVEE_DOCS_WRITE") == "1")
        {
            File.WriteAllText(client, written);
        }

        Assert.True(File.ReadAllText(client) == written, $"{client} isn't what the tool writes. Fix: LEVEE_DOCS_WRITE=1 dotnet test tests/Levee.Cli.Tests.");
    }

    private sealed class Platform(string catalog) : HttpMessageHandler
    {
        public List<(string Url, string? Credential, string? Body)> Asked { get; } = [];

        public Func<HttpRequestMessage, HttpResponseMessage?> Answers { get; set; } = _ => null;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add((request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString(), request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
            return Answers(request) ?? (request.RequestUri.AbsolutePath.EndsWith("/token", StringComparison.Ordinal)
                ? Json("""{"access_token":"tok-3n","token_type":"Bearer","expires_in":3600}""") : Json(catalog));
        }

        public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private async Task<(int Code, string Output)> Ask(Platform platform, string[] args, Dictionary<string, string>? environment = null)
    {
        environment ??= new() { ["Billing__ClientId"] = "app one", ["Billing__ClientSecret"] = "s3:cret" };
        using var output = new StringWriter();
        try
        {
            var code = await Connect.RunAsync(Args.Parse(args), _dir, output, TestContext.Current.CancellationToken, platform, environment.GetValueOrDefault);
            return (code, output.ToString());
        }
        catch (CliException refused)
        {
            return (1, output + refused.Message);
        }
    }

    [Fact]
    public async Task It_asks_the_platform_as_the_apps_client_there_and_says_neither_secret()
    {
        using var platform = new Platform(CatalogFile.Serialize(new(Generated.Catalog(Shapes))));

        var (code, output) = await Ask(platform, ["Billing", "--url", "https://billing.example.com/ops"]);

        Assert.True(code == 0, output);
        Assert.Equal(("https://billing.example.com/connect/token", $"Basic {Convert.ToBase64String("app+one:s3%3Acret"u8)}", "grant_type=client_credentials"), platform.Asked[0]);
        Assert.Equal(("https://billing.example.com/ops/catalog", "Bearer tok-3n", null), platform.Asked[1]);
        var written = output + string.Concat(Files().Values);
        Assert.DoesNotContain("tok-3n", written, StringComparison.Ordinal);
        Assert.DoesNotContain("s3:cret", written, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/token", 401, """{"error":"invalid_client","error_description":"echoed s3:cret"}""", "answered 401, invalid_client, and no token")]
    [InlineData("/token", 400, """{"error":"echoed s3:cret"}""", "answered 400 and no token")]
    [InlineData("/token", 200, "<html>s3:cret</html>", "answered 200 and no token")]
    [InlineData("/token", 200, """{"access_token":"s3:cret\r\nX: y","token_type":"Bearer"}""", "answered 200 and no token")]
    [InlineData("/catalog", 403, "s3:cret", "refused Billing's client (403)")]
    [InlineData("/catalog", 404, "s3:cret", "--catalog <its catalog.json>")]
    [InlineData("/catalog", 302, "s3:cret", "answered 302")]
    [InlineData("/catalog", 200, """[{"name":"s3:cret","later":true}]""", "update this app's Levee")]
    [InlineData("/catalog", 200, "[]", "it shows this client 0 operations")]
    public async Task A_platform_that_doesnt_answer_with_a_catalog_is_said_by_its_status_never_its_body(string at, int status, string body, string why)
    {
        using var platform = new Platform("[]")
        {
            Answers = r => r.RequestUri!.AbsolutePath.EndsWith(at, StringComparison.Ordinal) ? Platform.Json(body, (HttpStatusCode)status) : null,
        };
        var before = Files();

        var (code, output) = await Ask(platform, ["Billing", "--url", "https://billing.example.com/ops"]);

        Assert.NotEqual(0, code);
        Assert.Contains(why, output, StringComparison.Ordinal);
        Assert.Contains("Fix:", output, StringComparison.Ordinal);
        Assert.DoesNotContain("s3:cret", output, StringComparison.Ordinal);
        Assert.Equal(before, Files());
    }

    [Fact]
    public async Task A_credential_unset_is_named_before_anything_is_sent()
    {
        using var platform = new Platform("[]");

        var (code, output) = await Ask(platform, ["Billing", "--url", "https://billing.example.com/ops"], new() { ["Billing__ClientId"] = "app" });

        Assert.NotEqual(0, code);
        Assert.Contains("Billing__ClientSecret isn't set", output, StringComparison.Ordinal);
        Assert.Empty(platform.Asked);
    }

    /// <summary>A platform upgraded to one that serves its catalog is asked from then on, its other choices as they were.</summary>
    [Fact]
    public async Task An_address_given_after_a_catalog_file_asks_the_platform_and_keeps_the_rest()
    {
        Publish(Shapes);
        await FromFile("--access", "member");
        using var platform = new Platform(CatalogFile.Serialize(new(Generated.Catalog(Shapes))));

        Assert.Equal(0, (await Ask(platform, ["Billing"])).Code);
        Assert.Empty(platform.Asked);
        Assert.Equal(0, (await Ask(platform, ["Billing", "--url", "https://billing.example.com/ops"])).Code);
        Assert.Equal(2, platform.Asked.Count);

        var connection = Connection.Read(Path.Combine(_dir, Folder, "Billing.connection.json"))!;
        Assert.Null(connection.Catalog);
        Assert.Equal(["member"], connection.Access);
    }

    private sealed class Adapter : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Role();

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;

        private sealed class Role : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, out string value)
            {
                value = key == "build_property.LeveeRole" ? "Adapter" : "";
                return value.Length > 0;
            }
        }
    }
}
