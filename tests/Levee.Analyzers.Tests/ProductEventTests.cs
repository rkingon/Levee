using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A product event is a record the app declares: tracked by its type, published in the catalog, asked for by its type
/// downstream, never a name and a bag of properties or a name compared by hand (LEVEE119).
/// </summary>
public sealed class ProductEventTests
{
    private static Task<Probe.Output> Compile(string role, string code, params MetadataReference[] more) =>
        Probe.CompileAsync(role, "using System;\nusing System.Collections.Generic;\nusing Levee;\n" + code, "App." + role,
            [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, .. more]);

    private static string Message(Diagnostic diagnostic) => diagnostic.GetMessage(CultureInfo.InvariantCulture);

    private const string Contracts = """
        namespace App;
        [ProductEvent] public sealed record FirstInvoiceSent(Guid InvoiceId, int Cents);
        [ProductEvent("Trial Converted")] public sealed record TrialConverted(string Plan);
        public sealed record Unmarked(int Cents);
        [Operation("billing.ping", "member", Unscoped = true)] public sealed record Ping : IOperation<int>;
        """;

    [Theory]
    [InlineData("new FirstInvoiceSent(Guid.NewGuid(), 100)", null)]
    [InlineData("new TrialConverted(\"pro\")", null)]
    [InlineData("new { Cents = 100 }", "context.Track is handed an anonymous type, which nothing declares")]
    [InlineData("(object)new FirstInvoiceSent(Guid.NewGuid(), 100)", "context.Track is handed object, which says nothing of what it holds")]
    [InlineData("new Dictionary<string, object> { [\"cents\"] = 100 }", "context.Track is handed System.Collections.Generic.Dictionary<string, object>, which isn't a [ProductEvent] record")]
    [InlineData("new Unmarked(100)", "context.Track is handed App.Unmarked, which isn't a [ProductEvent] record")]
    [InlineData("new Ping()", "context.Track is handed App.Ping, an operation, whose own call is its event")]
    [InlineData("\"First Invoice Sent\"", "context.Track is handed string, which isn't a [ProductEvent] record")]
    public async Task Track_takes_a_declared_event_by_its_type(string tracked, string? refused)
    {
        var contracts = await Compile("Contracts", Contracts);
        Assert.Empty(contracts.Errors);

        var output = await Compile("Application", $$"""
            namespace App.Application;
            internal static class Billing
            {
                public static void Sent(OperationContext context) => context.Track({{tracked}});
            }
            """, contracts.Reference());

        var found = output.Errors.Where(e => e.Id == "LEVEE119").ToList();
        if (refused is null)
        {
            Assert.Empty(found);
            return;
        }
        Assert.StartsWith(refused, Message(Assert.Single(found)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[property: Unit(\"USD\")] decimal Amount", false)]
    [InlineData("[property: Unit(\"USD\")] string Amount", true)]
    [InlineData("[property: Unit(\"USD\")] IReadOnlyList<decimal> Amounts", false)]
    [InlineData("[property: Unit(\"USD\")] IReadOnlyList<string> Amounts", true)]
    public async Task A_declared_events_unit_is_on_a_number(string member, bool refused)
    {
        var output = await Compile("Contracts", $"namespace App;\n[ProductEvent] public sealed record Paid({member});");

        Assert.Equal(refused, output.Errors.Any(e => e.Id == "LEVEE119" && Message(e).Contains("not a number", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("decimal", "Money Total", null)]
    [InlineData("string", "Money Total", "Total is a value object written as string that carries [Unit(\"USD\")]")]
    [InlineData("decimal", "[property: Unit(\"EUR\")] Money Total", "Total carries [Unit(\"EUR\")], but its type Money is counted in USD")]
    public async Task A_declared_events_value_object_is_counted_by_its_type(string wire, string member, string? refused)
    {
        var output = await Compile("Contracts", $$"""
            namespace App;
            [System.Text.Json.Serialization.JsonConverter(typeof(MoneyJson))][ValueObject(typeof({{wire}}))][Unit("USD")] public readonly record struct Money({{wire}} Value);
            public sealed class MoneyJson : System.Text.Json.Serialization.JsonConverter<Money>
            {
                public override Money Read(ref System.Text.Json.Utf8JsonReader r, System.Type t, System.Text.Json.JsonSerializerOptions o) => throw new System.NotSupportedException();
                public override void Write(System.Text.Json.Utf8JsonWriter w, Money v, System.Text.Json.JsonSerializerOptions o) => throw new System.NotSupportedException();
            }
            [ProductEvent] public sealed record Paid({{member}});
            """);

        var found = output.Errors.Where(e => e.Id == "LEVEE119").Select(Message).ToList();
        if (refused is null)
        {
            Assert.Empty(found);
            return;
        }
        Assert.Contains(refused, Assert.Single(found), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Track_through_a_type_parameter_or_a_method_group_is_held_to_the_same()
    {
        var output = await Compile("PipelineTest", """
            namespace App.Tests;
            [ProductEvent] public sealed record FirstInvoiceSent(Guid InvoiceId);
            internal static class Billing
            {
                public static void Sent<T>(OperationContext context, T sent) where T : class => context.Track(sent);
                public static Action<object> Later(OperationContext context) => context.Track;
                public static Action<FirstInvoiceSent> Declared(OperationContext context) => context.Track;
            }
            """);

        Assert.Equal(["context.Track is handed T", "context.Track is handed object"],
            output.Errors.Where(e => e.Id == "LEVEE119").Select(e => Message(e)[..Message(e).IndexOf(',', StringComparison.Ordinal)]));
    }

    [Fact]
    public async Task A_types_findings_come_in_source_order_however_its_members_are_analyzed()
    {
        // Its members' bodies are analyzed concurrently: compiled often, at once, the order they finish in varies.
        const string code = """
            namespace App.Tests;
            internal static class Billing
            {
                public static void Sent<T>(OperationContext context, T sent) where T : class => context.Track(sent);
                public static Action<object> Later(OperationContext context) => context.Track;
                public static void Anonymous(OperationContext context) => context.Track(new { Cents = 1 });
            }
            """;
        var orders = new System.Collections.Concurrent.ConcurrentBag<string>();
        await Parallel.ForEachAsync(Enumerable.Range(0, 200), new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, async (_, _) =>
        {
            var output = await Compile("PipelineTest", code);
            orders.Add(string.Join(" | ", output.Errors.Where(e => e.Id == "LEVEE119").Select(e => Message(e)[..Message(e).IndexOf(',', StringComparison.Ordinal)])));
        });

        Assert.Equal(["context.Track is handed T | context.Track is handed object | context.Track is handed an anonymous type"], orders.Distinct());
    }

    [Fact]
    public async Task Track_in_a_nested_or_a_partial_type_is_reported_once()
    {
        // A nested type is analyzed on its own, a partial type's parts as one: neither is reported twice nor dropped.
        const string code = """
            namespace App.Tests;
            internal static partial class Billing
            {
                public static void Sent<T>(OperationContext context, T sent) where T : class => context.Track(sent);
                internal static class Inner
                {
                    public static Action<object> Later(OperationContext context) => context.Track;
                }
            }
            internal static partial class Billing
            {
                public static void Anonymous(OperationContext context) => context.Track(new { Cents = 1 });
            }
            """;
        var orders = new System.Collections.Concurrent.ConcurrentBag<string>();
        await Parallel.ForEachAsync(Enumerable.Range(0, 100), new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, async (_, _) =>
        {
            var output = await Compile("PipelineTest", code);
            orders.Add(string.Join(" | ", output.Errors.Where(e => e.Id == "LEVEE119").OrderBy(e => e.Location.SourceSpan.Start)
                .Select(e => Message(e)[..Message(e).IndexOf(',', StringComparison.Ordinal)])));
        });

        Assert.Equal(["context.Track is handed T | context.Track is handed object | context.Track is handed an anonymous type"], orders.Distinct());
    }

    [Fact]
    public async Task A_partial_types_findings_come_in_file_then_source_order_as_reported()
    {
        // Its parts in two files, the compilation's first file sorting last: reported by file path, then by place.
        var files = new Dictionary<string, string>
        {
            ["A.cs"] = """
                using System;
                using Levee;
                namespace App.Tests;
                internal static partial class Billing
                {
                    public static void Sent<T>(OperationContext context, T sent) where T : class => context.Track(sent);
                    public static Action<object> Later(OperationContext context) => context.Track;
                }
                """,
        };
        const string b = "using Levee;\nnamespace App.Tests;\ninternal static partial class Billing\n{\n    public static void Anonymous(OperationContext context) => context.Track(new { Cents = 1 });\n}\n";
        var orders = new System.Collections.Concurrent.ConcurrentBag<string>();
        await Parallel.ForEachAsync(Enumerable.Range(0, 100), new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, async (_, _) =>
        {
            var output = await Probe.CompileAsync(new Probe.Settings("PipelineTest", Path: "B.cs", Files: files), b, "App.Tests",
                [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);
            orders.Add(string.Join(" | ", output.Errors.Where(e => e.Id == "LEVEE119")
                .Select(e => $"{e.Location.SourceTree!.FilePath}: {Message(e)[..Message(e).IndexOf(',', StringComparison.Ordinal)]}")));
        });

        Assert.Equal(["A.cs: context.Track is handed T | A.cs: context.Track is handed object | B.cs: context.Track is handed an anonymous type"],
            orders.Distinct());
    }

    [Fact]
    public async Task A_suppressed_Track_is_left_out_and_the_rest_of_its_type_still_reported()
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Application", Properties: new Dictionary<string, string> { ["LeveeAllowSuppressions"] = "true" }),
            """
            using System;
            using Levee;
            namespace App;
            internal static class Billing
            {
            #pragma warning disable LEVEE119 // migrating: the old tracking stays until its event is declared
                public static void Old(OperationContext context) => context.Track(new { Cents = 1 });
            #pragma warning restore LEVEE119
                public static void Sent<T>(OperationContext context, T sent) where T : class => context.Track(sent);
            }
            """, "App", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        Assert.Equal("context.Track is handed T", Assert.Single(output.Errors, e => e.Id == "LEVEE119") is var found
            ? Message(found)[..Message(found).IndexOf(',', StringComparison.Ordinal)] : null);
        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE006");
    }

    [Fact]
    public async Task Track_in_top_level_statements_is_held_too()
    {
        var output = await Probe.CompileAsync(new Probe.Settings("PipelineTest", Exe: true),
            "using Levee;\nOperationContext context = null!;\ncontext.Track(new { Cents = 1 });\n", "App.Tests",
            [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        Assert.Equal("context.Track is handed an anonymous type", Assert.Single(output.Errors, e => e.Id == "LEVEE119") is var found
            ? Message(found)[..Message(found).IndexOf(',', StringComparison.Ordinal)] : null);
    }

    [Theory]
    [InlineData("[ProductEvent] public sealed record FirstInvoiceSent(Guid InvoiceId, int Cents, string? Note = null);", null)]
    [InlineData("[ProductEvent(\"First Invoice Sent\")] public sealed record FirstInvoiceSent(Guid InvoiceId, List<int> Lines, Size Size);", null)]
    [InlineData("[ProductEvent] public record FirstInvoiceSent(Guid InvoiceId);", "a product event is a public sealed record of its members")]
    [InlineData("[ProductEvent] public sealed class FirstInvoiceSent { public Guid InvoiceId { get; init; } }", "a product event is a public sealed record of its members")]
    [InlineData("[ProductEvent] internal sealed record FirstInvoiceSent(Guid InvoiceId);", "a product event is a public sealed record of its members")]
    [InlineData("[ProductEvent] public sealed record FirstInvoiceSent<T>(T InvoiceId);", "a product event is a public sealed record of its members")]
    [InlineData("public static class Outer { [ProductEvent] public sealed record FirstInvoiceSent(Guid InvoiceId); }", "a product event is a public sealed record of its members")]
    [InlineData("[ProductEvent(Ignore = true)] public sealed record FirstInvoiceSent(Guid InvoiceId);", "Ignore = true leaves out an operation's own event, and this isn't an operation")]
    [InlineData("[ProductEvent(\"\")] public sealed record FirstInvoiceSent(Guid InvoiceId);", "its [ProductEvent] name is empty")]
    [InlineData("[ProductEvent(\"  \")] public sealed record FirstInvoiceSent(Guid InvoiceId);", "its [ProductEvent] name is empty")]
    [InlineData("[ProductEvent] public sealed record FirstInvoiceSent(object Payload);", "its Payload is untyped")]
    [InlineData("[ProductEvent] public sealed record FirstInvoiceSent(Dictionary<string, object> Properties);", "its Properties is untyped")]
    [InlineData("[ProductEvent] public sealed record FirstInvoiceSent(Guid InvoiceId) { public int Cents { get; init; } }", "its App.FirstInvoiceSent declares a member or constructor besides its parameters")]
    [InlineData("[ProductEvent] public sealed record FirstInvoiceSent(Dictionary<Size, int> BySize, int[,] Grid);", "its Grid is a many-dimensional array")]
    [InlineData("[ProductEvent] public sealed record FirstInvoiceSent(Guid InvoiceId);\n[ProductEvent(\"FirstInvoiceSent\")] public sealed record Sent(Guid InvoiceId);", "its event is named 'FirstInvoiceSent', as App.FirstInvoiceSent's is")]
    public async Task A_declared_event_is_a_public_sealed_record_in_the_contract_language(string declaration, string? refused)
    {
        var output = await Compile("Contracts", "namespace App;\npublic enum Size { Small, Large }\n" + declaration);

        var found = output.Errors.Where(e => e.Id == "LEVEE119").ToList();
        if (refused is null)
        {
            Assert.Empty(output.Errors);
            return;
        }
        var message = Message(Assert.Single(found));
        Assert.Contains(refused, message, StringComparison.Ordinal);
        Assert.Contains("Fix: ", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Contracts", false)]
    [InlineData("PipelineTest", false)]
    [InlineData("TestSupport", false)]
    [InlineData("Application", true)]
    [InlineData("Domain", true)]
    [InlineData("Adapter", true)]
    public async Task A_declared_event_is_the_contracts_or_a_tests_own(string role, bool refused)
    {
        var output = await Compile(role, "namespace App.Events;\n[ProductEvent] public sealed record FirstInvoiceSent(Guid InvoiceId);");

        Assert.Equal(refused, output.Errors.Any(e => e.Id == "LEVEE119" && Message(e).Contains($"a product event is declared in a {role} project", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("[ProductEvent(\"Invoice Issued\")]", null)]
    [InlineData("[ProductEvent(Ignore = true)]", null)]
    [InlineData("[ProductEvent]", null)]
    [InlineData("[ProductEvent(\"\")]", "its [ProductEvent] name is empty")]
    [InlineData("[ProductEvent(\"Invoice Issued\", Ignore = true)]", "its [ProductEvent] names its event 'Invoice Issued' and leaves it out")]
    public async Task On_an_operation_it_names_the_operations_event_or_leaves_it_out(string attribute, string? refused)
    {
        var output = await Compile("Contracts", $$"""
            namespace App;
            {{attribute}}
            [Operation("orders.create", "member", Unscoped = true, Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
            public sealed record IssueInvoice(Guid Id) : IOperation<int>;
            """);

        if (refused is null)
        {
            Assert.Empty(output.Errors);
            // An operation's event is in its descriptor, not an event of its own.
            Assert.DoesNotContain("LeveeEvent(", output.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
            return;
        }
        Assert.Contains(refused, Message(Assert.Single(output.Errors, e => e.Id == "LEVEE119")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_declared_event_is_published_on_its_assembly_with_its_shape()
    {
        var output = await Compile("Contracts", """
            namespace App;
            public enum Plan { Free, Pro }
            public sealed record Line(int Cents);
            [ProductEvent("Trial Converted")] public sealed record TrialConverted(Plan Plan, List<Line> Lines, string? Coupon = null);
            """);

        Assert.Empty(output.Errors);
        Assert.Contains("[assembly: global::Levee.LeveeEvent(typeof(global::App.TrialConverted), \"{\\\"type\\\":\\\"App.TrialConverted\\\",\\\"types\\\":{"
            + "\\\"App.Line\\\":{\\\"kind\\\":\\\"record\\\",\\\"members\\\":[{\\\"name\\\":\\\"cents\\\",\\\"type\\\":\\\"int\\\"}]},"
            + "\\\"App.Plan\\\":{\\\"kind\\\":\\\"enum\\\",\\\"values\\\":[\\\"free\\\",\\\"pro\\\"]},"
            + "\\\"App.TrialConverted\\\":{\\\"kind\\\":\\\"record\\\",\\\"members\\\":[{\\\"name\\\":\\\"plan\\\",\\\"type\\\":\\\"App.Plan\\\"},"
            + "{\\\"name\\\":\\\"lines\\\",\\\"type\\\":\\\"list<App.Line>\\\"},{\\\"name\\\":\\\"coupon\\\",\\\"type\\\":\\\"string?\\\",\\\"default\\\":null}]}}}\")]",
            output.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
    }

    private const string Drain = """
        namespace App.Adapters;
        internal static class Drain
        {
            public static object Takes(ProductEvent e, string other) => {0};
        }
        """;

    [Theory]
    [InlineData("e.Event == \"Invoice Issued\"", "Event")]
    [InlineData("e.Operation != \"orders.create\"", "Operation")]
    [InlineData("\"orders.create\" == e.Operation", "Operation")]
    [InlineData("e?.Operation == \"orders.create\"", "Operation")]
    [InlineData("string.Equals(e.Event, \"Invoice Issued\")", "Event")]
    [InlineData("string.Equals(e.Event, \"Invoice Issued\", StringComparison.OrdinalIgnoreCase)", "Event")]
    [InlineData("StringComparer.Ordinal.Equals(e.Event, \"Invoice Issued\")", "Event")]
    [InlineData("e.Event.Equals(\"Invoice Issued\")", "Event")]
    [InlineData("\"Invoice Issued\".Equals(e.Event)", "Event")]
    [InlineData("e.Operation?.Equals(\"orders.create\") == true", "Operation")]
    [InlineData("e is { Event: \"Invoice Issued\" }", "Event")]
    [InlineData("e.Operation is \"orders.create\" or \"orders.edit\"", "Operation")]
    [InlineData("e.Operation is not \"orders.create\"", "Operation")]
    [InlineData("e.Event switch { \"Invoice Issued\" => 1, _ => 0 }", "Event")]
    [InlineData("e switch { { Operation: \"orders.create\" } => 1, _ => 0 }", "Operation")]
    public async Task A_drain_asks_an_event_by_its_type_never_its_name(string expression, string property)
    {
        var output = await Compile("Adapter", Drain.Replace("{0}", expression, StringComparison.Ordinal));

        // Each name written is a name to fix: `is "a" or "b"` is two.
        var refused = output.Errors.Where(e => e.Id == "LEVEE119").ToList();
        Assert.NotEmpty(refused);
        Assert.All(refused, r => Assert.StartsWith($"ProductEvent.{property} is compared to \"", Message(r), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("e.SubjectKind != \"operator\"")]
    [InlineData("e.SubjectKind == \"operator\"")]
    [InlineData("e is { SubjectKind: \"operator\" }")]
    [InlineData("string.Equals(e.SubjectKind, \"operator\")")]
    public async Task A_drain_leaves_out_a_kind_of_subject_by_Levees_enum_never_its_text(string expression)
    {
        var output = await Compile("Adapter", Drain.Replace("{0}", expression, StringComparison.Ordinal));

        var refused = Assert.Single(output.Errors, e => e.Id == "LEVEE119");
        Assert.StartsWith("ProductEvent.SubjectKind is compared to \"operator\", a kind written by hand", Message(refused), StringComparison.Ordinal);
        Assert.Contains("Fix: ask by Levee's enum, as the principal declares it: e.By(SubjectKind.Operator) (or !e.By(SubjectKind.Operator))", Message(refused), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_switch_statement_on_an_events_name_is_refused_at_each_case()
    {
        var output = await Compile("Adapter", """
            namespace App.Adapters;
            internal static class Drain
            {
                public static int Takes(ProductEvent e)
                {
                    switch (e.Event)
                    {
                        case "Invoice Issued": return 1;
                        case "Invoice Voided": return 2;
                        default: return 0;
                    }
                }
            }
            """);

        Assert.Equal(2, output.Errors.Count(e => e.Id == "LEVEE119"));
    }

    [Theory]
    [InlineData("e.Is<Uri>()")]
    [InlineData("e.Kind == \"custom\"")]
    [InlineData("e.Source == \"committed\"")]
    [InlineData("e.Operation == null")]
    [InlineData("e.Event == other")]
    [InlineData("e.Event.Length == 3")]
    [InlineData("e.Operation is null")]
    [InlineData("e is { Kind: \"operation\" }")]
    [InlineData("e.SubjectKind == null")]
    [InlineData("new DrainFilter().WithoutSubjects(SubjectKind.Operator)")]
    [InlineData("e.By(SubjectKind.Operator)")]
    [InlineData("!e.By(SubjectKind.Operator) && e.Is<Uri>()")]
    public async Task Asking_by_type_or_reading_another_member_is_no_comparison_by_name(string expression)
    {
        var output = await Compile("Adapter", Drain.Replace("{0}", expression, StringComparison.Ordinal));

        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE119");
    }

    [Fact]
    public async Task A_test_asserts_the_names_its_events_go_by()
    {
        var output = await Compile("PipelineTest", Drain.Replace("{0}", "e.Event == \"Invoice Issued\"", StringComparison.Ordinal));

        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE119");
    }
}
