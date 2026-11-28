using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>An access policy or an admission decides whether a call runs: it holds nothing that acts (LEVEE117).</summary>
public sealed class CheckTests
{
    private static readonly MetadataReference Http = MetadataReference.CreateFromFile(typeof(Levee.Http.ProviderClient<>).Assembly.Location);

    private static Task<Probe.Output> Compile(string role, string source, params MetadataReference[] more) =>
        Probe.CompileAsync(role, $$"""
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            using Levee.Http;
            namespace App;
            public interface IMembers { Task<bool> HasAsync(string subject, CancellationToken ct); }
            {{source}}
            """, $"App.{role}", [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, Http, .. more]);

    private const string Admits = "public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null);";

    private static string[] Checks(Probe.Output output) => [.. output.Errors.Where(d => d.Id == "LEVEE117").Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))];

    [Theory]
    [InlineData("internal sealed class Gate(Dispatcher dispatcher) : IAdmission { public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null); }", "dispatcher (Dispatcher)")]
    [InlineData("internal sealed class Gate : IAdmission { private readonly IJobs _jobs; public Gate(IJobs jobs) => _jobs = jobs; public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null); }", "_jobs (IJobs)")]
    [InlineData("internal sealed class Gate(Func<IJobs> jobs) : IAdmission { public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null); }", "jobs (Func<IJobs>)")]
    [InlineData("[Refuses(\"access.denied\")] internal sealed class Access(Lazy<Dispatcher> dispatcher) : IAccessPolicy { public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>(request.Scope.Key == \"acme\" ? null : Error.Forbidden(\"access.denied\", \"No.\")); }", "dispatcher (Lazy<Dispatcher>)")]
    [InlineData("internal abstract class Base { protected IJobs? Jobs { get; init; } } internal sealed class Gate : Base, IAdmission { public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null); }", "Jobs (IJobs?)")]
    public async Task A_check_that_holds_what_acts_is_refused(string check, string held)
    {
        var output = await Compile("Application", check);

        var refused = Assert.Single(Checks(output));
        Assert.Contains($"it holds {held}", refused, StringComparison.Ordinal);
        Assert.Contains("Fix: decide from the request and what its ports read", refused, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("internal sealed class Gate(IServiceProvider services) : IAdmission { " + Admits + " }", "services (IServiceProvider)")]
    [InlineData("internal sealed class Gate(Func<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory> scopes) : IAdmission { " + Admits + " }",
        "scopes (Func<IServiceScopeFactory>)")]
    [InlineData("internal sealed class Container : System.IServiceProvider { public object? GetService(Type type) => null; } internal sealed class Gate(Container container) : IAdmission { " + Admits + " }",
        "container (Container)")]
    public async Task A_check_that_holds_a_service_lookup_is_refused_since_the_build_cant_follow_it(string check, string held)
    {
        var output = await Compile("Application", check);

        var refused = Assert.Single(Checks(output));
        Assert.Contains($"it holds {held}, which resolves services by type as it runs", refused, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_a_check_holds_is_followed_into_the_apps_own_classes()
    {
        var output = await Compile("Application", "internal sealed class Ledger(Ledgers ledgers) { } internal sealed class Ledgers(IJobs jobs) { } "
            + "internal sealed class Gate(Ledger ledger) : IAdmission { " + Admits + " }");

        Assert.Contains("it holds ledger (Ledger → Ledgers → IJobs)", Assert.Single(Checks(output)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_a_wrapper_carries_is_followed_however_deep_it_nests()
    {
        var output = await Compile("Application", "internal sealed class Gate(Lazy<Lazy<IJobs>> jobs) : IAdmission { " + Admits + " }");

        Assert.Contains("it holds jobs (Lazy<Lazy<IJobs>>)", Assert.Single(Checks(output)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_path_of_any_length_is_followed_to_what_acts()
    {
        var output = await Compile("Application", "internal sealed class Link0(Link1 next) { } internal sealed class Link1(Link2 next) { } internal sealed class Link2(Link3 next) { } internal sealed class Link3(Link4 next) { } internal sealed class Link4(Link5 next) { } internal sealed class Link5(Link6 next) { } internal sealed class Link6(Link7 next) { } internal sealed class Link7(Link8 next) { } internal sealed class Link8(Link9 next) { } internal sealed class Link9(Link10 next) { } internal sealed class Link10(Link11 next) { } internal sealed class Link11(Link12 next) { } internal sealed class Link12(Link13 next) { } internal sealed class Link13(Link14 next) { } internal sealed class Link14(Link15 next) { } internal sealed class Link15(Link16 next) { } internal sealed class Link16(Link17 next) { } internal sealed class Link17(Link18 next) { } internal sealed class Link18(Link19 next) { } internal sealed class Link19(Link20 next) { } internal sealed class Link20(IJobs jobs) { } internal sealed class Gate(Link0 first) : IAdmission { " + Admits + " }");

        Assert.Contains("→ Link20 → IJobs)", Assert.Single(Checks(output)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cycle_in_what_a_check_holds_ends_the_walk_and_what_acts_beyond_it_is_still_found()
    {
        var quiet = await Compile("Application", "internal sealed class Ring(Ring? next) { } internal sealed class Pair(Mate mate) { } internal sealed class Mate(Pair? pair) { } "
            + "internal sealed class Gate(Ring ring, Pair pair) : IAdmission { " + Admits + " }");
        var acting = await Compile("Application", "internal sealed class Pair(Mate mate) { } internal sealed class Mate(Pair? pair, IJobs jobs) { } "
            + "internal sealed class Gate(Pair pair) : IAdmission { " + Admits + " }");

        Assert.Empty(Checks(quiet));
        Assert.Contains("it holds pair (Pair → Mate → IJobs)", Assert.Single(Checks(acting)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_port_is_followed_to_its_adapters_where_the_build_sees_them_and_a_vendor_read_through_one_is_the_adapters()
    {
        var output = await Compile("Adapter", """
            [Port] public interface IUsage { Task<int> UsedAsync(CancellationToken ct); }
            [Port] public interface IQuotes { Task<int> QuoteAsync(CancellationToken ct); }
            internal sealed class Usage(IJobs jobs) : IUsage { public Task<int> UsedAsync(CancellationToken ct) => Task.FromResult(jobs is null ? 0 : 1); }
            [Provider("vendor")]
            public sealed class Vendor(ProviderClient<Vendor> vendor) { private readonly ProviderClient<Vendor> _vendor = vendor; }
            internal sealed class Quotes(Vendor vendor) : IQuotes { public Task<int> QuoteAsync(CancellationToken ct) => Task.FromResult(vendor is null ? 0 : 1); }
            """ + "internal sealed class ByUsage(IUsage usage) : IAdmission { " + Admits + " } internal sealed class ByQuotes(IQuotes quotes) : IAdmission { " + Admits + " }");

        Assert.Contains("ByUsage is an admission, and it holds usage (IUsage → Usage → IJobs)", Assert.Single(Checks(output)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_referenced_projects_check_is_followed_at_the_composition_root_through_the_adapters_only_it_sees()
    {
        var application = await Compile("Application", "[Port] public interface IUsage { Task<int> UsedAsync(CancellationToken ct); } "
            + "public sealed class ByUsage(IUsage usage) : IAdmission { " + Admits + " }");
        Assert.Empty(Checks(application));
        var adapter = await Compile("Adapter",
            "internal sealed class Usage(Dispatcher dispatcher) : IUsage { public Task<int> UsedAsync(CancellationToken ct) => Task.FromResult(dispatcher is null ? 0 : 1); }",
            application.Reference());

        var composition = await Compile("Composition", "", application.Reference(), adapter.Reference());

        Assert.Contains("App.ByUsage is an admission, and what it holds as usage reaches, through a port's adapter its own project doesn't see, what acts or "
            + "resolves services (IUsage → Usage → Dispatcher)", Assert.Single(Checks(composition)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_check_in_an_adapter_holds_no_vendor_client()
    {
        var output = await Compile("Adapter", """
            [Provider("vendor")]
            public sealed class Vendor(ProviderClient<Vendor> vendor) { private readonly ProviderClient<Vendor> _vendor = vendor; }
            internal sealed class ByVendor(Vendor vendor) : IAdmission { public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null); }
            internal sealed class ByClient(ProviderClient<Vendor> client) : IAdmission { public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null); }
            """);

        Assert.Equal(2, Checks(output).Length);
    }

    [Theory]
    [InlineData("Application", "internal sealed class Gate(IMembers members) : IAdmission { public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => await members.HasAsync(context.Principal.Subject, ct) ? null : Error.Forbidden(\"members.none\", \"No.\"); }")]
    // A test's checks are fakes that drive the dispatcher.
    [InlineData("Test", "internal sealed class Gate(Dispatcher dispatcher, IJobs jobs) : IAdmission { public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null); }")]
    // What acts, held by something that isn't a check.
    [InlineData("Application", "internal sealed class Helper(IJobs jobs) { public IJobs Jobs => jobs; }")]
    public async Task A_check_that_decides_from_what_it_reads_is_fine(string role, string check)
    {
        var output = await Compile(role, check);

        Assert.Empty(Checks(output));
    }
}
