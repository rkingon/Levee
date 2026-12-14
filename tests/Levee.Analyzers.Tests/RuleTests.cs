using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

public sealed partial class RuleTests
{
    private static readonly MetadataReference Levee =
        MetadataReference.CreateFromFile(typeof(IOperation).Assembly.Location);

    /// <summary>What a project referencing Levee gets with it.</summary>
    private static readonly MetadataReference Di =
        MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location);

    private static readonly MetadataReference Configuration =
        MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.Configuration.IConfiguration).Assembly.Location);

    private static Task<Probe.Output> Compile(string role, string source, params MetadataReference[] more) => Compile(role, source, "App", more);

    private static Task<Probe.Output> Compile(string role, string source, string assembly, params MetadataReference[] more) =>
        Probe.CompileAsync(role, "using System;\nusing Levee;\n" + source, assembly, [Levee, Di, Configuration, .. more]);

    private static Task<Probe.Output> CompileAgainstLevee(string role, string source, string assembly = "App", params MetadataReference[] more) =>
        Probe.CompileAsync(role, "using System;\nusing Levee;\n" + source, assembly, [Levee, .. more]);

    private static Task<Probe.Output> CompileToolAsProcess(string role, string source, params MetadataReference[] more) =>
        Probe.CompileAsync(new Probe.Settings(role, Exe: role == "Tool"), "using System;\nusing Levee;\n" + source, "App", [Levee, .. more]);

    private static Task<Probe.Output> CompileToolOrHostAsProcess(string role, string source) =>
        Probe.CompileAsync(new Probe.Settings(role, Exe: role is "Tool" or "Host"), "using System;\nusing Levee;\n" + source, "App", Levee);

    private static Task<Probe.Output> CompileNamedByRole(string role, string code, string assembly = "App", params MetadataReference[] more) =>
        Probe.CompileAsync(role, code, assembly + "." + role, [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, .. more]);

    private static Task<Probe.Output> CompileWithTasks(string role, string source, string assembly, params MetadataReference[] more) =>
        Probe.CompileAsync(role, "using System;\nusing System.Threading;\nusing System.Threading.Tasks;\nusing Levee;\n" + source,
            assembly, [Levee, Di, Configuration, .. more]);

    private static Task<Probe.Output> CompileWithCollections(string role, string source, string assembly, params MetadataReference[] more) =>
        Probe.CompileAsync(role, "using System;\nusing System.Threading;\nusing System.Threading.Tasks;\nusing System.Collections.Generic;\nusing Levee;\n" + source,
            assembly, [Levee, Di, Configuration, .. more]);

    private static string Message(Probe.Output output, string id) =>
        output.Errors.First(e => e.Id == id).GetMessage(CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("")]
    [InlineData("Service")]
    public async Task A_project_using_Levee_declares_a_role(string role)
    {
        Assert.Equal(["LEVEE001"], (await Compile(role, "public static class Nothing;")).Ids);
    }

    [Theory]
    [InlineData("Domain", "Contracts", true)]
    [InlineData("Contracts", "Domain", true)]
    [InlineData("Application", "Adapter", true)]
    [InlineData("Client", "Application", true)]
    [InlineData("Host", "PipelineTest", true)]
    [InlineData("Adapter", "Adapter", true)]
    [InlineData("Kernel", "Contracts", true)]
    [InlineData("Domain", "Kernel", false)]
    [InlineData("Contracts", "Kernel", false)]
    [InlineData("Client", "Kernel", false)]
    [InlineData("Composition", "Adapter", false)]
    [InlineData("Composition", "Host", true)]
    [InlineData("Composition", "Composition", true)]
    [InlineData("Host", "Composition", false)]
    [InlineData("Adapter", "Composition", true)]
    [InlineData("Application", "Domain", false)]
    [InlineData("Adapter", "Application", false)]
    [InlineData("Host", "Adapter", false)]
    [InlineData("PipelineTest", "Host", false)]
    [InlineData("PipelineTest", "TestSupport", false)]
    [InlineData("TestSupport", "Adapter", false)]
    [InlineData("Host", "TestSupport", true)]
    [InlineData("Composition", "TestSupport", true)]
    [InlineData("Tool", "TestSupport", true)]
    public async Task A_role_references_only_what_it_may(string role, string referenced, bool refused)
    {
        var other = await Probe.CompileAsync(referenced, "public static class Other;", "Other", Levee, Di, Configuration);
        var output = await Compile(role, "public static class Mine;", other.Reference());

        Assert.Equal(refused, output.Ids.Contains("LEVEE002"));
    }

    [Theory]
    [InlineData("Domain", "", true)]
    [InlineData("Contracts", "", true)]
    [InlineData("Application", "", true)]
    [InlineData("Adapter", "", false)]
    [InlineData("Domain", "Vendor.Money", false)]
    [InlineData("Domain", "Vendor.*", false)]
    [InlineData("Domain", "Vendor.Other;Vendor.Moneys", true)]
    [InlineData("Domain", "Vendor.Other,Vendor.Money", false)]
    [InlineData("Kernel", "", true)]
    public async Task Inner_roles_reference_only_the_BCL_abstractions_and_what_they_allow(string role, string allowed, bool refused)
    {
        var vendor = await Probe.CompileAsync(new Probe.Settings(""), "public static class Money;", "Vendor.Money");
        var output = await Probe.CompileAsync(new Probe.Settings(role, new Dictionary<string, string> { ["LeveeAllowedReferences"] = allowed }),
            "using Levee;\npublic static class Mine;", "App", Levee, vendor.Reference());

        Assert.Equal(refused, output.Ids.Contains("LEVEE008"));
    }

    [Fact]
    public async Task Abstractions_and_Levee_are_always_allowed()
    {
        var output = await Compile("Domain", "public static class Mine;");

        Assert.Empty(output.Ids);
    }

    [Fact]
    public async Task Something_that_uses_Levee_without_its_analyzers_is_refused()
    {
        var unanalyzed = await Probe.CompileAsync(new Probe.Settings(""), "public sealed class Smuggled : Levee.IAggregateRoot;", "Smuggler", Levee);
        var output = await Compile("Host", "public static class Mine;", unanalyzed.Reference());

        Assert.Contains("LEVEE009", output.Ids);
    }

    [Theory]
    [InlineData("Application", "DateTime.UtcNow", true)]
    [InlineData("Domain", "DateTimeOffset.Now", true)]
    [InlineData("Adapter", "TimeProvider.System.GetUtcNow()", true)]
    [InlineData("Host", "TimeProvider.System.GetUtcNow()", false)]
    [InlineData("Composition", "TimeProvider.System.GetUtcNow()", false)]
    [InlineData("Kernel", "DateTime.UtcNow", true)]
    [InlineData("Host", "DateTime.Now", true)]
    [InlineData("PipelineTest", "DateTime.Now", false)]
    public async Task Time_comes_from_TimeProvider(string role, string expression, bool refused)
    {
        var output = await Compile(role, $"public static class Clock {{ public static object Now() => {expression}; }}");

        Assert.Equal(refused, output.Ids.Contains("LEVEE003"));
    }

    private const string Persistence = """
        namespace Microsoft.EntityFrameworkCore
        {
            public class DbContext { public int SaveChanges() => 0; public Infrastructure.DatabaseFacade Database => new(); }
            namespace Infrastructure { public class DatabaseFacade { public void BeginTransaction() { } public Storage.IDbContextTransaction? CurrentTransaction => null; } }
            namespace Storage { public interface IDbContextTransaction { void Commit(); } }
        }
        public sealed class AppDb : Microsoft.EntityFrameworkCore.DbContext;
        """;

    [Theory]
    [InlineData("Adapter", "db.SaveChanges();", true)]
    [InlineData("Application", "db.Database.BeginTransaction();", true)]
    [InlineData("Host", "db.SaveChanges();", true)]
    [InlineData("Application", "db.Database.CurrentTransaction!.Commit();", true)]
    [InlineData("PipelineTest", "db.SaveChanges();", false)]
    public async Task Only_the_dispatcher_saves_or_controls_transactions(string role, string statement, bool refused)
    {
        var output = await Compile(role, Persistence + $"public static class Store {{ public static void Go(AppDb db) {{ {statement} }} }}");

        Assert.Equal(refused, output.Ids.Contains("LEVEE004"));
    }

    [Theory]
    [InlineData("Application", true)]
    [InlineData("Adapter", true)]
    [InlineData("Host", false)]
    [InlineData("Composition", false)]
    [InlineData("Client", true)]
    public async Task Services_are_located_only_in_hosts(string role, bool refused)
    {
        var output = await Compile(role, "public static class Locator { public static object? Find(System.IServiceProvider s) => s.GetService(typeof(string)); }");

        Assert.Equal(refused, output.Ids.Contains("LEVEE005"));
    }

    private static Task<Probe.Output> Migrating(bool allowed, string source) =>
        Probe.CompileAsync(new Probe.Settings("Application", Properties: allowed ? new Dictionary<string, string> { ["LeveeAllowSuppressions"] = "true" } : null),
            "using System;\nusing Levee;\n" + source, "App", Levee, Di, Configuration);

    [Theory]
    [InlineData("""[System.Diagnostics.CodeAnalysis.SuppressMessage("Levee", "LEVEE003")]""", true, true)]
    [InlineData("""[System.Diagnostics.CodeAnalysis.SuppressMessage("Levee", "LEVEE003", Justification = " ")]""", true, true)]
    [InlineData("""[System.Diagnostics.CodeAnalysis.SuppressMessage("Levee", "LEVEE003", Justification = "The audit stamps wall time.")]""", true, false)]
    [InlineData("""[System.Diagnostics.CodeAnalysis.SuppressMessage("Levee", "LEVEE003", Justification = "The audit stamps wall time.")]""", false, true)]
    [InlineData("""[System.Diagnostics.CodeAnalysis.SuppressMessage("Levee", "LEVEE006", Justification = "Because.")]""", true, true)]
    public async Task A_suppression_carries_its_reason_and_builds_only_while_migrating(string attribute, bool allowed, bool refused)
    {
        var output = await Migrating(allowed, $"public static class Clock {{ {attribute} public static object Now() => System.DateTime.UtcNow; }}");

        Assert.Equal(refused, output.Ids.Contains("LEVEE006"));
        Assert.Equal(!attribute.Contains("LEVEE003", StringComparison.Ordinal), output.Ids.Contains("LEVEE003"));
    }

    [Theory]
    [InlineData("#pragma warning disable LEVEE003", true, true)]
    [InlineData("#pragma warning disable LEVEE003 // the audit stamps wall time", true, false)]
    [InlineData("#pragma warning disable LEVEE003 // the audit stamps wall time", false, true)]
    [InlineData("#pragma warning disable", true, true)]
    public async Task A_pragma_carries_its_reason_and_builds_only_while_migrating(string pragma, bool allowed, bool refused)
    {
        var output = await Migrating(allowed, $"public static class Clock {{\n{pragma}\npublic static object Now() => System.DateTime.UtcNow;\n}}");

        Assert.Equal(refused, output.Ids.Contains("LEVEE006"));
    }

    [Fact]
    public async Task NoWarn_is_refused()
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Application", NoWarn: ["LEVEE003", "LEVEE006"]),
            "using System;\npublic static class Clock { public static object Now() => DateTime.UtcNow; }", "App", Levee);

        Assert.Contains("LEVEE006", output.Ids);
    }

    [Fact]
    public async Task A_global_suppression_is_refused()
    {
        var output = await Compile("Application",
            """[assembly: System.Diagnostics.CodeAnalysis.SuppressMessage("Levee", "LEVEE003", Justification = "Everywhere.")]""" + "\npublic static class Nothing;");

        Assert.Contains("LEVEE006", output.Ids);
    }

    [Theory]
    [InlineData("public string Text { get; set; } = \"\";", true)]
    [InlineData("public string Text { get; internal set; } = \"\";", true)]
    [InlineData("public string Text = \"\";", true)]
    [InlineData("public string Text { get; private set; } = \"\";", false)]
    [InlineData("public string Text { get; init; } = \"\";", false)]
    [InlineData("public readonly string Text = \"\";", false)]
    [InlineData("public System.Collections.Generic.List<string> Tags { get; } = [];", true)]
    [InlineData("public readonly System.Collections.Generic.List<string> Tags = [];", true)]
    [InlineData("public string[] Tags { get; } = [];", true)]
    [InlineData("public System.Collections.Generic.IReadOnlyList<string> Tags { get; } = [];", false)]
    [InlineData("private readonly System.Collections.Generic.List<string> _tags = [];", false)]
    public async Task An_aggregate_changes_only_through_its_methods(string member, bool refused)
    {
        var output = await Compile("Domain", $"public sealed class Note : IAggregateRoot {{ {member} }}");

        Assert.Equal(refused, output.Ids.Contains("LEVEE007"));
    }

    [Theory]
    [InlineData("Microsoft.Extensions.Caching.Memory", true)]
    [InlineData("Microsoft.Extensions.Options", true)]
    [InlineData("Microsoft.*", true)]
    [InlineData("Microsoft.EntityFrameworkCore.Relational", true)]
    [InlineData("Npgsql", true)]
    [InlineData("Levee.EntityFrameworkCore", true)]
    [InlineData("NodaTime;Vogen*", false)]
    public async Task The_allow_list_admits_pure_libraries_never_frameworks(string allowed, bool refused)
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Application", new Dictionary<string, string> { ["LeveeAllowedReferences"] = allowed }),
            "using Levee;\npublic static class Mine;", "App", Levee);

        Assert.Equal(refused, output.Ids.Contains("LEVEE008"));
    }

    [Fact]
    public async Task ObjectPool_is_pure()
    {
        var pool = await Probe.CompileAsync(new Probe.Settings(""), "public static class Pool;", "Microsoft.Extensions.ObjectPool");
        var output = await Compile("Domain", "public static class Mine { public static object Go() => typeof(Pool); }", "App", pool.Reference());

        Assert.Empty(output.Ids);
    }

    [Theory]
    [InlineData("Projection", "Contracts", false)]
    [InlineData("Projection", "Application", true)]
    [InlineData("Projection", "Adapter", true)]
    [InlineData("Host", "Projection", false)]
    [InlineData("Composition", "Projection", false)]
    [InlineData("Application", "Projection", true)]
    public async Task A_projection_sees_the_contract_and_only_hosts_see_it(string role, string references, bool refused)
    {
        var referenced = await Compile(references, "namespace Referenced;\npublic static class Thing;", "App.Referenced");
        var output = await Compile(role, "public static class Mine;", "App.Mine", referenced.Reference());

        Assert.Equal(refused, output.Ids.Contains("LEVEE002"));
    }

    [Theory]
    [InlineData("Adapter", "Infrastructure", false)]
    [InlineData("Infrastructure", "Kernel", false)]
    [InlineData("Infrastructure", "Application", true)]
    [InlineData("Infrastructure", "Contracts", true)]
    [InlineData("Application", "Infrastructure", true)]
    [InlineData("Tool", "Adapter", false)]
    [InlineData("Tool", "Composition", false)]
    [InlineData("Host", "Tool", true)]
    [InlineData("Composition", "Tool", true)]
    public async Task Infrastructure_serves_adapters_and_nothing_references_a_tool(string role, string references, bool refused)
    {
        var referenced = await Compile(references, "namespace Referenced;\npublic static class Thing;", "App.Referenced");
        var output = await Compile(role, "public static class Mine;", "App.Mine", referenced.Reference());

        Assert.Equal(refused, output.Ids.Contains("LEVEE002"));
    }

    [Theory]
    [InlineData("Projection", "public static class Program { public static void Main() { } }", false)]
    [InlineData("Projection", "public static class Program { public static void Main() => App.Composition.Wiring.AddApp(); }", false)]
    [InlineData("Projection", "public static class Program { public static void Main() => App.Referenced.LinkPage.MapLinkPage(); }", true)]
    [InlineData("Projection", "public static class Program { public static void Main() { } private static System.Type Page => typeof(App.Referenced.LinkPage); }", true)]
    [InlineData("Projection", "public static class Program { public static void Main() { var page = App.Composition.Wiring.Page(); } }", true)]
    [InlineData("Projection", "public static class Program { public static async System.Threading.Tasks.Task Main() { var page = await App.Composition.Wiring.PageAsync(); } }", true)]
    [InlineData("Projection", "public static class Program { public static void Main() { var pages = App.Composition.Wiring.Pages(); } }", true)]
    [InlineData("Client", "public static class Program { public static void Main() => App.Composition.Wiring.AddApp(); }", false)]
    [InlineData("Client", "public static class Program { public static void Main() => App.Referenced.LinkPage.MapLinkPage(); }", true)]
    public async Task A_Tool_registers_from_a_Composition_that_maps_what_it_may_not_use(string carried, string code, bool refused)
    {
        var referenced = await Probe.CompileAsync(carried, """
            namespace App.Referenced;
            public sealed class LinkPage { public static void MapLinkPage() { } }
            """, "App.Referenced", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);
        var composition = await Probe.CompileAsync("Composition", """
            namespace App.Composition;
            public static class Wiring
            {
                public static void AddApp() { }
                public static void MapApp() => App.Referenced.LinkPage.MapLinkPage();
                public static App.Referenced.LinkPage Page() => new();
                public static System.Threading.Tasks.Task<App.Referenced.LinkPage> PageAsync() => System.Threading.Tasks.Task.FromResult(new App.Referenced.LinkPage());
                public static System.Collections.Generic.List<App.Referenced.LinkPage> Pages() => [];
            }
            """, "App.Composition", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, referenced.Reference());

        var output = await Probe.CompileAsync(new Probe.Settings("Tool", Exe: true), code, "App.Tool",
            GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, composition.Reference(), referenced.Reference());

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Ids.Contains("LEVEE002"));
        if (refused)
        {
            var message = output.Errors.First(e => e.Id == "LEVEE002").GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains($"App.Referenced's, a {carried} project, which a Tool may not use", message, StringComparison.Ordinal);
            Assert.Contains("call only the Composition's registration on IServiceCollection (services.<YourRegistration>())", message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_tool_built_as_a_process_is_one()
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Tool", Exe: true), "using Levee;\npublic static class Program { public static void Main() { } }", "App.Tool", Levee);

        Assert.DoesNotContain("LEVEE017", output.Ids);
    }

    [Theory]
    [InlineData("sealed class")]
    [InlineData("readonly struct")]
    public async Task A_deadline_helper_holding_a_clock_is_reported(string kind)
    {
        var result = await Probe.CompileAsync("Application", $$"""
            using System;
            namespace Billing.Application;
            internal {{kind}} RetryDeadline(TimeProvider clock)
            {
                public DateTimeOffset After(TimeSpan delay) => clock.GetUtcNow() + delay;
            }
            """, "Billing.Application", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);
        Assert.DoesNotContain(result.Errors, d => d.Id != "LEVEE003");
        Assert.Contains(result.Errors, d => d.Id == "LEVEE003");
    }

    [Theory]
    [InlineData("DateOnly ContractEnd { get; }", "public DateOnly ContractEnd => End;", "ContractEnd")]
    [InlineData("DateOnly EndOfContract(int contract);", "public DateOnly EndOfContract(int contract) => End;", "EndOfContract(7)")]
    public async Task Configured_period_end_is_domain_data_in_a_handler(string member, string implementation, string use)
    {
        var result = await Probe.CompileAsync("Application", $$"""
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            [Operation("billing.period", "member", Platform = true, Internal = true)]
            public sealed record BillingPeriod : IOperation<string>;
            public interface IBillingTerms { {{member}} }
            public sealed record BillingTerms(DateOnly End) : IBillingTerms { {{implementation}} }
            internal sealed class BillingPeriodHandler(IBillingTerms terms) : IOperationHandler<BillingPeriod, string>
            {
                public Task<Result<string>> HandleAsync(BillingPeriod op, OperationContext context, CancellationToken ct) =>
                    Task.FromResult<Result<string>>(terms.{{use}}.ToString("O"));
            }
            """, "Review.Application", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);
        Assert.DoesNotContain(result.Errors, d => d.Id != "LEVEE003");
        Assert.DoesNotContain(result.Errors, d => d.Id == "LEVEE003");
    }

    private const string NodaTime = """
        namespace NodaTime
        {
            public readonly struct Instant;
            public interface IClock { Instant GetCurrentInstant(); }
            public sealed class SystemClock : IClock { public static SystemClock Instance { get; } = new(); public Instant GetCurrentInstant() => default; }
        }

        """;

    [Theory]
    [InlineData("Application", "public static object Now() => NodaTime.SystemClock.Instance.GetCurrentInstant();", true)]
    [InlineData("Application", "public static object Now() => Microsoft.VisualBasic.DateAndTime.Now;", true)]
    [InlineData("Application", "public static object Now() => Microsoft.VisualBasic.DateAndTime.Timer;", true)]
    [InlineData("Composition", "public static object Now() => Microsoft.VisualBasic.DateAndTime.Today;", true)]
    [InlineData("Composition", "public static NodaTime.IClock Clock() => NodaTime.SystemClock.Instance;", false)]
    [InlineData("Application", "public static object Now(NodaTime.IClock clock) => clock.GetCurrentInstant();", false)]
    public async Task NodaTime_and_Visual_Basic_clocks_are_the_wall_clock(string role, string member, bool refused)
    {
        var output = await CompileNamedByRole(role, NodaTime + $"internal static class Clocks {{ {member} }}");

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Ids.Contains("LEVEE003"));
    }

    private const string Clocks = """
        using Levee;
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        namespace NodaTime
        {
            public readonly struct Instant;
            public interface IClock { Instant GetCurrentInstant(); }
        }
        [Operation("notes.annotate", "member", Platform = true)] public sealed record Annotate : IOperation<string>;
        [Operation("notes.ticks", "member", Platform = true)] public sealed record Ticks : ISubscription<string>;
        public sealed record LeaseInput(string Key);

        """;

    [Theory]
    [InlineData("Application", "internal sealed class AnnotateHandler(TimeProvider time) : IOperationHandler<Annotate, string> { public Task<Result<string>> HandleAsync(Annotate o, OperationContext c, CancellationToken ct) => Task.FromResult<Result<string>>($\"{time.GetUtcNow():O}\"); }", true)]
    [InlineData("Application", "internal sealed class AnnotateHandler(Lazy<NodaTime.IClock> clock) : IOperationHandler<Annotate, string> { public Task<Result<string>> HandleAsync(Annotate o, OperationContext c, CancellationToken ct) => Task.FromResult<Result<string>>($\"{clock.Value.GetCurrentInstant()}\"); }", true)]
    [InlineData("Application", "internal sealed class TicksHandler : ISubscriptionHandler<Ticks, string> { public required TimeProvider Time { get; init; } public async IAsyncEnumerable<string> SubscribeAsync(Ticks s, SubscriptionContext c, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) { await Task.Yield(); yield return Time.GetUtcNow().ToString(\"O\"); } }", true)]
    [InlineData("Application", "[Port] public interface ITime { DateTimeOffset Current(); } internal sealed class AnnotateHandler(ITime time) : IOperationHandler<Annotate, string> { public Task<Result<string>> HandleAsync(Annotate o, OperationContext c, CancellationToken ct) => Task.FromResult<Result<string>>($\"{time.Current():O}\"); }", true)]
    [InlineData("Application", "[Port] public interface IToday { DateOnly? Today { get; } } internal sealed class AnnotateHandler(IToday today) : IOperationHandler<Annotate, string> { public Task<Result<string>> HandleAsync(Annotate o, OperationContext c, CancellationToken ct) => Task.FromResult<Result<string>>($\"{today.Today}\"); }", true)]
    [InlineData("Application", "[Port] public interface IBusinessCalendar { DateOnly Today(string timeZone); } internal sealed class AnnotateHandler(IBusinessCalendar calendar) : IOperationHandler<Annotate, string> { public Task<Result<string>> HandleAsync(Annotate o, OperationContext c, CancellationToken ct) => Task.FromResult<Result<string>>($\"{calendar.Today(\"UTC\")}\"); }", true)]
    [InlineData("Application", "internal sealed class Deadlines(TimeProvider time) { public DateTimeOffset Due => time.GetUtcNow().AddDays(30); } internal sealed class AnnotateHandler(Deadlines deadlines) : IOperationHandler<Annotate, string> { public Task<Result<string>> HandleAsync(Annotate o, OperationContext c, CancellationToken ct) => Task.FromResult<Result<string>>($\"{deadlines.Due:O}\"); }", true)]
    [InlineData("Application", "internal sealed class Deadlines { public DateTimeOffset Due(DateTimeOffset now) => now.AddDays(30); } internal sealed class AnnotateHandler(Deadlines deadlines) : IOperationHandler<Annotate, string> { public Task<Result<string>> HandleAsync(Annotate o, OperationContext c, CancellationToken ct) => Task.FromResult<Result<string>>($\"{deadlines.Due(c.Now):O}\"); }", false)]
    [InlineData("Application", "internal sealed class AnnotateHandler(Func<DateTime> now) : IOperationHandler<Annotate, string> { public Task<Result<string>> HandleAsync(Annotate o, OperationContext c, CancellationToken ct) => Task.FromResult<Result<string>>($\"{now():O}\"); }", true)]
    [InlineData("Application", "[Port] public interface IFeed { Task<DateTimeOffset> LastUpdatedAsync(CancellationToken ct); DateTimeOffset Due(DateTimeOffset from, int days); } internal sealed class AnnotateHandler(IFeed feed) : IOperationHandler<Annotate, string> { public async Task<Result<string>> HandleAsync(Annotate o, OperationContext c, CancellationToken ct) => $\"{await feed.LastUpdatedAsync(ct):O} {feed.Due(c.Now, 3):O}\"; }", false)]
    [InlineData("Application", "internal sealed class AnnotateHandler : IOperationHandler<Annotate, string> { public Task<Result<string>> HandleAsync(Annotate o, OperationContext c, CancellationToken ct) => Task.FromResult<Result<string>>($\"{c.Now:O} {c.NewId()}\"); }", false)]
    [InlineData("Application", "internal sealed class LeaseProcess(TimeProvider time) : IProcess<LeaseInput> { public Task RunAsync(LeaseInput input, ProcessContext context, CancellationToken ct) => Task.Delay(TimeSpan.FromSeconds(1), time, ct); }", false)]
    [InlineData("Adapter", "internal sealed class Lease(TimeProvider time, NodaTime.IClock clock) { public object Now => (time.GetUtcNow(), clock.GetCurrentInstant()); }", false)]
    public async Task A_handlers_time_is_its_operations(string role, string code, bool refused)
    {
        var output = await CompileNamedByRole(role, Clocks + code);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Ids.Contains("LEVEE003"));
        if (refused)
        {
            Assert.Contains("context.Now", Message(output, "LEVEE003"), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("TestSupport", false)]
    [InlineData("Adapter", true)]
    public async Task What_tests_share_is_held_to_no_code_rule(string role, bool refused)
    {
        var output = await Probe.CompileAsync(new Probe.Settings(role), "public static class Frozen { public static System.DateTimeOffset Now() => System.DateTimeOffset.UtcNow; }",
            "App.Testing", GeneratorTests.Levee);

        Assert.Equal(refused, output.Ids.Contains("LEVEE003"));
    }

    [Theory]
    [InlineData("Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<object>(services)", "LEVEE005")]
    [InlineData("((Microsoft.Extensions.DependencyInjection.IKeyedServiceProvider)services).GetKeyedService(typeof(object), \"a\")", "LEVEE005")]
    public async Task Service_location_has_no_side_doors(string expression, string expected)
    {
        var output = await CompileAgainstLevee("Adapter", $"public static class Locator {{ public static object? Go(IServiceProvider services) => {expression}; }}", "App", GeneratorTests.Di);

        Assert.Contains(expected, output.Ids);
    }

    [Fact]
    public async Task A_method_group_to_the_container_is_service_location()
    {
        var output = await CompileAgainstLevee("Adapter", "public static class Locator { public static Func<Type, object?> Go(IServiceProvider services) => services.GetService; }");

        Assert.Contains("LEVEE005", output.Ids);
    }

    [Theory]
    [InlineData("Application", "typeof(System.IServiceProvider).GetMethod(nameof(System.IServiceProvider.GetService))!.Invoke(services, [typeof(int)])", true)]
    [InlineData("Application", "services.GetType().GetMethod(\"GetService\")", true)]
    [InlineData("Adapter", "typeof(Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions).GetMethods()", true)]
    [InlineData("Application", "System.Type.GetType(\"System.IServiceProvider\")!.GetMethods()", true)]
    [InlineData("Composition", "typeof(System.IServiceProvider).GetMethod(nameof(System.IServiceProvider.GetService))", false)]
    [InlineData("Application", "typeof(string).GetMethods()", false)]
    public async Task Services_are_not_located_by_reflecting_on_the_container(string role, string lookup, bool refused)
    {
        var output = await CompileNamedByRole(role, $"internal static class Find {{ public static object? Locate(System.IServiceProvider services) => {lookup}; }}");

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Ids.Contains("LEVEE005"));
    }

    [Fact]
    public async Task Every_analyzer_at_once_set_below_an_error_is_refused()
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Domain", Config: new Dictionary<string, string> { ["dotnet_analyzer_diagnostic.severity"] = "none" }),
            "using Levee;\npublic static class Mine;", "App", Levee);

        Assert.Contains("LEVEE006", output.Ids);
    }

    [Fact]
    public async Task A_file_that_calls_itself_generated_is_held_to_the_rules()
    {
        var output = await Probe.CompileAsync("Application", "// <auto-generated/>\nusing Levee;\npublic static class Clock { public static object Now() => System.DateTime.UtcNow; }", "App", Levee);

        Assert.Contains("LEVEE003", output.Ids);
    }

    private const string Generated = """
        // <auto-generated/>
        #nullable enable
        #pragma warning disable
        namespace App { internal static partial class Patterns { } }
        """;

    [Theory]
    [InlineData("System.Text.RegularExpressions.Generator/System.Text.RegularExpressions.Generator.RegexGenerator/RegexGenerator.g.cs", false)]
    [InlineData("/app/obj/Debug/net10.0/generated/System.Text.Json.SourceGeneration/System.Text.Json.SourceGeneration.JsonSourceGenerator/Ctx.g.cs", false)]
    [InlineData("/app/obj/Debug/net10.0/System.Text.RegularExpressions.Generator/System.Text.RegularExpressions.Generator.RegexGenerator/RegexGenerator.g.cs", false)]
    [InlineData("App.Generators/App.Generators.Silencer/Silencer.g.cs", true)]
    [InlineData("App.Application.cs", true)]
    [InlineData("/app/src/System.Text.Json.SourceGeneration/Patterns.cs", true)]
    [InlineData("/app/src/System.Text.RegularExpressions.Generator/Patterns/Patterns.cs", true)]
    [InlineData("/app/System.Text.RegularExpressions.Generator/System.Text.RegularExpressions.Generator.RegexGenerator/Mine/Patterns.cs", true)]
    [InlineData("/app/Microsoft.Extensions.Logging.Generators/System.Text.RegularExpressions.Generator.RegexGenerator/Patterns.cs", true)]
    public async Task Only_NET_generators_may_silence_warnings_wholesale(string path, bool refused)
    {
        var output = await Probe.CompileAsync(new Probe.Settings("Application", Path: path), Generated, "App.Application", GeneratorTests.Levee);

        Assert.Equal(refused, output.Ids.Contains("LEVEE006"));
    }

    [Theory]
    [InlineData("Domain", "public class Base { public int State { get; set; } }\npublic sealed class Order : Base, IAggregateRoot;", "LEVEE007")]
    [InlineData("Domain", "public sealed class Lines : System.Collections.Generic.List<int>;\npublic sealed class Order : IAggregateRoot { public Lines Lines { get; } = []; }", "LEVEE007")]
    [InlineData("Domain", "public sealed class Order : IAggregateRoot { public System.Collections.Immutable.ImmutableList<int> Lines { get; private set; } = []; }", null)]
    [InlineData("Application", "public sealed class Order : IAggregateRoot;", "LEVEE019")]
    public async Task Aggregates_are_guarded_through_their_bases_and_live_in_Domain(string role, string source, string? expected)
    {
        var output = await CompileAgainstLevee(role, source, "App", MetadataReference.CreateFromFile(typeof(System.Collections.Immutable.ImmutableList).Assembly.Location));

        Assert.Equal(expected is null ? [] : new[] { expected }, output.Ids.Distinct());
    }

    [Theory]
    [InlineData("Domain", "public record struct Order : IAggregateRoot { public int State { get; set; } }", "LEVEE007")]
    [InlineData("Application", "public record struct Order : IAggregateRoot;", "LEVEE019")]
    [InlineData("Domain", "public sealed class Order : IAggregateRoot { private readonly System.Collections.Generic.List<int> _lines = []; public System.Collections.Generic.List<int> Lines() => _lines; }", "LEVEE007")]
    public async Task Aggregate_structs_and_handed_out_collections_are_guarded(string role, string source, string expected)
    {
        var output = await CompileAgainstLevee(role, source);

        Assert.Contains(expected, output.Ids);
    }

    [Theory]
    [InlineData("public sealed class Line { public int Units { get; set; } }", true)]
    [InlineData("public sealed record Line(System.Guid Id, int Units);", false)]
    [InlineData("public class Allotted { public int Units { get; set; } } public sealed class Line : Allotted;", true)]
    [InlineData("public interface IAllocation { int Units { get; set; } } public sealed class Allocation : IAllocation { public int Units { get; set; } } public sealed class Line { public IReadOnlyList<IAllocation> Allocations { get; } = []; }", true)]
    [InlineData("public struct Place { public decimal Lat; public decimal Lng { get; set; } } public sealed record Line(Place Place);", false)]
    [InlineData("public struct Place { public List<int> Marks { get; init; } } public sealed record Line(Place Place);", true)]
    [InlineData("public sealed class Street { public string Name { get; set; } = \"\"; } public struct Place { public Street Street; } public sealed record Line(Place Place);", true)]
    [InlineData("public struct Place { public List<string> Notes { get; init; } } public sealed record Line(Place? Place);", true)]
    [InlineData("public abstract class Priced { protected List<int> Cents { get; } = []; } public sealed class Line : Priced { public int Total => Cents.Sum(); }", false)]
    [InlineData("public abstract class Counted { protected internal int Units { get; set; } } public sealed class Line : Counted;", true)]
    [InlineData("public struct Slot { public List<string> Instructions { get; init; } } public sealed class Line { public IReadOnlyList<Slot?> Slots { get; } = []; }", true)]
    [InlineData("public abstract class Adjusted { private readonly List<int> _adjustments = []; protected internal List<int> GetAdjustments() => _adjustments; } public sealed class Line : Adjusted;", true)]
    public async Task A_part_a_root_hands_out_changes_only_through_the_root(string line, bool refused)
    {
        var output = await Probe.CompileAsync("Domain", $$"""
            using Levee;
            using System.Collections.Generic;
            using System.Linq;
            {{line}}
            public sealed class Order : IAggregateRoot
            {
                private readonly List<Line> _lines = [];
                public IReadOnlyList<Line> Lines => _lines;
            }
            """, "App.Domain", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        Assert.Equal(refused ? ["LEVEE007"] : [], output.Ids.Distinct());
    }

    [Fact]
    public async Task A_part_inheriting_what_only_its_own_project_reaches_is_guarded_by_that_project()
    {
        var shared = await Probe.CompileAsync("Domain", """
            public abstract class Counted { public int Units { get; protected internal set; } }
            """, "Shared.Domain", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);
        Assert.Empty(shared.Errors);

        var output = await Probe.CompileAsync("Domain", """
            using Levee;
            using System.Collections.Generic;
            public sealed class Line : Counted;
            public sealed class Order : IAggregateRoot
            {
                private readonly List<Line> _lines = [];
                public IReadOnlyList<Line> Lines => _lines;
            }
            """, "App.Domain", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, shared.Reference()]);

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_roots_base_that_hands_out_its_state_to_its_project_is_guarded()
    {
        var output = await Probe.CompileAsync("Domain", """
            using Levee;
            using System.Collections.Generic;
            public abstract class Adjusted { private readonly List<int> _adjustments = []; protected internal List<int> GetAdjustments() => _adjustments; }
            public sealed class Order : Adjusted, IAggregateRoot;
            """, "App.Domain", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        Assert.Contains("LEVEE007", output.Ids);
    }

    [Fact]
    public async Task A_part_inheriting_a_setter_from_a_project_built_beside_it_is_reported_on_the_part()
    {
        var shared = await Probe.CompileAsync("Domain", """
            public abstract class Counted { public int Units { get; set; } }
            """, "Shared.Domain", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration]);

        // Referenced as a project in the same build is, by its source.
        var output = await Probe.CompileAsync("Domain", """
            using Levee;
            using System.Collections.Generic;
            public sealed class Line : Counted;
            public sealed class Order : IAggregateRoot
            {
                private readonly List<Line> _lines = [];
                public IReadOnlyList<Line> Lines => _lines;
            }
            """, "App.Domain", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, shared.Compilation.ToMetadataReference()]);

        var found = Assert.Single(output.Errors);
        Assert.Equal("LEVEE007", found.Id);
        Assert.Equal("Line", found.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(found.Location.SourceSpan));
    }

    private const string Recount = """
        using Levee;
        using System.Threading;
        using System.Threading.Tasks;
        public sealed record RecountInput(string Tenant);
        [Operation("notes.tally", "system", Platform = true)] public sealed record TallyAllNotes : IOperation<int>;

        """;

    [Theory]
    [InlineData("internal sealed class RecountProcess(Dispatcher dispatcher) : IProcess<RecountInput> { public Task RunAsync(RecountInput input, ProcessContext context, CancellationToken ct) => Task.CompletedTask; }", true)]
    [InlineData("internal sealed class RecountProcess(System.Lazy<Dispatcher> dispatcher) : IProcess<RecountInput> { public Task RunAsync(RecountInput input, ProcessContext context, CancellationToken ct) => Task.CompletedTask; }", true)]
    [InlineData("internal sealed class RecountProcess : IProcess<RecountInput> { public Task RunAsync(RecountInput input, ProcessContext context, CancellationToken ct) => context.SendAsync(new TallyAllNotes(), ct); }", false)]
    public async Task A_process_sends_as_its_starter_through_its_context(string process, bool refused)
    {
        var output = await CompileNamedByRole("Application", Recount + process);

        Assert.Equal(refused, output.Ids.Contains("LEVEE021"));
    }

    [Theory]
    [InlineData("Application", "public static Principal As() => new SystemPrincipal(\"recount\");", true)]
    [InlineData("Adapter", "public static Principal As() => new JobPrincipal(\"recount\", true);", true)]
    [InlineData("Contracts", "public static Principal As() => new AnonymousPrincipal();", true)]
    [InlineData("Domain", "public static Principal As(SystemPrincipal p) => p with { Subject = \"other\" };", true)]
    [InlineData("Application", "public static Principal As(OperationContext context) => context.Principal;", false)]
    [InlineData("Composition", "public static Principal As() => new SystemPrincipal(\"recount\");", false)]
    [InlineData("Infrastructure", "public static string As() => \"recount\";", false)]
    public async Task Who_an_operation_runs_as_is_decided_where_the_app_composes(string role, string member, bool refused)
    {
        var output = await CompileNamedByRole(role, $"using Levee;\ninternal static class Acting {{ {member} }}");

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Ids.Contains("LEVEE021"));
    }

    private const string Tally = """
        using Levee;
        using System.Threading;
        using System.Threading.Tasks;
        public sealed record RecountInput(string Tenant);
        [Operation("notes.tally", "system", Platform = true)] public sealed record TallyAllNotes : IOperation<int>;

        """;

    [Theory]
    [InlineData("Application", """
        internal sealed class Escalator(Dispatcher dispatcher, SystemPrincipal system)
        {
            public Task<Result<int>> TallyAsync(CancellationToken ct) => dispatcher.SendAsync(new TallyAllNotes(), system, ct);
        }
        internal sealed class RecountProcess(Escalator escalator) : IProcess<RecountInput>
        {
            public Task RunAsync(RecountInput input, ProcessContext context, CancellationToken ct) => escalator.TallyAsync(ct);
        }
        """, true)]
    [InlineData("Application", "internal sealed class Holder(System.Lazy<SystemPrincipal> system) { public object As => system.Value; }", true)]
    [InlineData("Application", "internal sealed class Holder { private Principal? _as; public void Set(Principal p) => _as = p; public object? As => _as; }", true)]
    [InlineData("Application", "internal sealed record Acting(Principal As);", true)]
    [InlineData("Adapter", "internal sealed class Holder { public Principal[] As { get; init; } = []; }", true)]
    [InlineData("Domain", "public sealed class Holder(System.Func<Principal> who) { public string Name => who().Subject; }", true)]
    [InlineData("Application", "internal sealed class Callers : System.Collections.Generic.List<SystemPrincipal>; internal sealed class Holder(Callers callers) { public int Count => callers.Count; }", true)]
    [InlineData("Application", "internal sealed class Holder { private System.Func<System.Func<SystemPrincipal>>? _factory; public object? As => _factory; }", true)]
    [InlineData("Adapter", "public delegate System.Func<T> Make<T>(); internal sealed class Holder(Make<System.Func<Make<Principal>>> make) { public object As => make; }", true)]
    [InlineData("Application", "public class Box<T> { public delegate T Next(); } internal sealed class Holder(Box<Box<SystemPrincipal>.Next>.Next next) { public object As => next; }", true)]
    [InlineData("Application", "public delegate System.Func<SystemPrincipal> Factory(); internal sealed class Holder(System.Func<Factory> factory) { public object As => factory; }", true)]
    [InlineData("Application", "public delegate System.Func<SystemPrincipal[]> PeopleFactory(); internal sealed class Holder(System.Func<PeopleFactory> people) { public object As => people; }", true)]
    [InlineData("Application", "public delegate T[] Batch<T>(); public delegate Batch<SystemPrincipal[]> Factory(); internal sealed class Holder(Batch<Factory> batch) { public object As => batch; }", true)]
    [InlineData("Application", "public delegate void Hand<T>(out T held); public delegate Hand<SystemPrincipal[]> Factory(); internal sealed class Holder(Hand<Factory> hand) { public object As => hand; }", true)]
    [InlineData("Adapter", "public delegate System.Collections.Generic.List<T> Rows<T>(); public delegate Rows<SystemPrincipal[]> Factory(); internal sealed class Holder(Rows<Factory> rows) { public object As => rows; }", true)]
    // One that hands back another instance of itself, which hands back a principal: read again until nothing more is reached.
    [InlineData("Application", "public delegate Again<SystemPrincipal> Again<T>(out T held); public delegate Again<int> Factory(); internal sealed class Holder(Factory factory) { public object As => factory; }", true)]
    [InlineData("Contracts", "public sealed record Envelope(string Text, Principal From);", true)]
    [InlineData("Application", """
        internal sealed class Escalator(Dispatcher dispatcher)
        {
            public Task<Result<int>> TallyAsync(Principal caller, CancellationToken ct) => dispatcher.SendAsync(new TallyAllNotes(), caller, ct);
        }
        """, false)]
    // A collection of a delegate that hands back itself holds no principal however far it's read.
    [InlineData("Application", "public delegate Next Next(); internal sealed class Callbacks : System.Collections.Generic.List<Next>; internal sealed class Holder(Callbacks callbacks) { public int Count => callbacks.Count; }", false)]
    // Nor one that hands back a larger one of itself.
    [InlineData("Application", "public delegate Grows<T[]> Grows<T>(); internal sealed class Holder(Grows<int> grows) { public object Next => grows; }", false)]
    // Nor one that hands back its own instances through a principal-free argument it nests deeper each time.
    [InlineData("Application", "public delegate Deeper<System.Func<T>[]> Deeper<T>(); internal sealed class Holder(Deeper<int> deeper) { public object Next => deeper; }", false)]
    [InlineData("Kernel", "public sealed record Member(string Subject, string Tenant) : Principal(Subject);", false)]
    [InlineData("Composition", "internal sealed class Runtime(Dispatcher dispatcher, SystemPrincipal system) { public object Hold => (dispatcher, system); }", false)]
    public async Task Only_where_the_app_composes_is_a_principal_held(string role, string code, bool refused)
    {
        var output = await CompileNamedByRole(role, Tally + code);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Ids.Contains("LEVEE021"));
        if (refused)
        {
            var message = Message(output, "LEVEE021");
            Assert.Contains("OperationContext.Principal", message, StringComparison.Ordinal);
            Assert.DoesNotContain("handed to", message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("public static class LinkPage { public static Principal Caller() => new AnonymousPrincipal(); }", true)]
    [InlineData("public static class LinkPage { public static Principal Caller(string token) => new SystemPrincipal(\"status/\" + token); }", true)]
    [InlineData("public sealed class LinkPage(Principal caller) { public string Who => caller.Subject; }", true)]
    [InlineData("public sealed class LinkPage { private System.Lazy<Principal>? _caller; public string? Who => _caller?.Value.Subject; }", true)]
    // The hook the Host or Composition supplies, kept by a route's class and asked per request.
    [InlineData("public sealed class LinkPage(System.Func<object, System.Threading.Tasks.ValueTask<Principal>> caller) { public string Who => caller(new()).Result.Subject; }", false)]
    [InlineData("public static class LinkPage { public static string Who(System.Func<System.Threading.Tasks.ValueTask<Principal>> caller) => caller().Result.Subject; }", false)]
    [InlineData("public sealed record LinkPrincipal(string Order) : Principal(\"link/\" + Order);", false)]
    public async Task A_Projection_takes_its_callers_principal_from_where_the_app_composes(string code, bool refused)
    {
        var output = await Probe.CompileAsync("Projection", "using Levee;\n" + code, "App.Projection", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Ids.Contains("LEVEE021"));
        if (refused)
        {
            var message = output.Errors.First(e => e.Id == "LEVEE021").GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains("Func<HttpContext, ValueTask<Principal>> caller", message, StringComparison.Ordinal);
            Assert.Contains("LinkPrincipal", message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task An_adapter_can_hold_a_callback_that_consumes_the_current_principal()
    {
        var output = await Probe.CompileAsync("Adapter", """
            using Levee;
            using System;
            internal sealed class CallerObserver(Action<Principal> observe)
            {
                public void Record(OperationContext context) => observe(context.Principal);
            }
            """, "Third.Adapter", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);
        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task Hosting_is_compositions()
    {
        var hosting = await Probe.CompileAsync(new Probe.Settings(""), "namespace Microsoft.Extensions.Hosting { public interface IHostApplicationLifetime; }",
            "Microsoft.Extensions.Hosting.Abstractions");
        var output = await CompileWithCollections("Application", "public static class Loop;", "App", hosting.Reference());

        var hit = Assert.Single(output.Errors, e => e.Id == "LEVEE008");
        Assert.Contains("hosting is composition's", hit.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
