using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// An access policy or an admission decides whether a call runs: it holds nothing that acts (LEVEE117), and a policy decides
/// by the scope it authorizes (LEVEE113).
/// </summary>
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

    private static Task<Probe.Output> CompileNamedByRole(string role, string code, string assembly = "App", params MetadataReference[] more) =>
        Probe.CompileAsync(role, code, assembly + "." + role, [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, .. more]);

    private static string Message(Probe.Output output, string id) =>
        output.Errors.First(e => e.Id == id).GetMessage(CultureInfo.InvariantCulture);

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
    public async Task A_flag_source_decides_as_a_check_does_holding_nothing_that_acts()
    {
        const string answers = "public ValueTask<bool?> IsOnAsync(string flag, string partition, CancellationToken ct) => ValueTask.FromResult<bool?>(null);";
        var acting = await Compile("Adapter", "internal sealed class Flags(IJobs jobs) : IFlagSource { " + answers + " }");
        var reading = await Compile("Adapter", "internal sealed class Flags(IMembers members) : IFlagSource { " + answers + " }");

        Assert.StartsWith("Flags is a flag source, and it holds jobs (IJobs)", Assert.Single(Checks(acting)), StringComparison.Ordinal);
        Assert.Empty(Checks(reading));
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
            [Provider("vendor", Dev = DevUses.Sandbox)]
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
            [Provider("vendor", Dev = DevUses.Sandbox)]
            public sealed class Vendor(ProviderClient<Vendor> vendor) { private readonly ProviderClient<Vendor> _vendor = vendor; }
            internal sealed class ByVendor(Vendor vendor) : IAdmission { public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null); }
            internal sealed class ByClient(ProviderClient<Vendor> client) : IAdmission { public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null); }
            """);

        Assert.Equal(2, Checks(output).Length);
    }

    [Theory]
    [InlineData("Application", "internal sealed class Gate(IMembers members) : IAdmission { public async Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => await members.HasAsync(context.Principal.Subject, ct) ? null : Error.Forbidden(\"members.none\", \"No.\"); }")]
    // A test's checks are fakes that drive the dispatcher.
    [InlineData("PipelineTest", "internal sealed class Gate(Dispatcher dispatcher, IJobs jobs) : IAdmission { public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct) => Task.FromResult<Error?>(null); }")]
    // What acts, held by something that isn't a check.
    [InlineData("Application", "internal sealed class Helper(IJobs jobs) { public IJobs Jobs => jobs; }")]
    public async Task A_check_that_decides_from_what_it_reads_is_fine(string role, string check)
    {
        var output = await Compile(role, check);

        Assert.Empty(Checks(output));
    }

    [Theory]
    [InlineData("ValueTask.FromResult<Error?>(request.Principal is SystemPrincipal ? null : Error.Forbidden(\"access.denied\", \"No.\"))", true)]
    [InlineData("ValueTask.FromResult<Error?>(request.Scope.Key == \"acme\" ? null : Error.Forbidden(\"access.denied\", \"No.\"))", false)]
    [InlineData("ValueTask.FromResult<Error?>(request is { Scope.Key: \"acme\" } ? null : Error.Forbidden(\"access.denied\", \"No.\"))", false)]
    [InlineData("ValueTask.FromResult(Decide(request)); private static Error? Decide(AccessRequest request) => request.Scope.Key is null ? Error.Forbidden(\"access.denied\", \"No.\") : null", false)]
    [InlineData("ValueTask.FromResult(Elsewhere.Decide(request))", true)]
    public async Task An_access_policy_reads_the_scope_it_authorizes(string body, bool refused)
    {
        var output = await CompileNamedByRole("Composition", $$"""
            using Levee;
            using System.Threading;
            using System.Threading.Tasks;
            internal static class Elsewhere { public static Error? Decide(AccessRequest request) => request.Scope.Platform ? null : Error.Forbidden("access.denied", "No."); }
            [Refuses("access.denied")]
            internal sealed class Access : IAccessPolicy
            {
                public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => {{body}};
            }
            """);

        Assert.Equal(refused ? ["LEVEE113"] : [], output.Ids.Distinct());
    }

    [Theory]
    // Platform alone: refuses the platform's scope, then grants any member any tenant.
    [InlineData("""
        request.Operation.Access switch
        {
            "member" when request.Scope.Platform => Error.Forbidden("access.denied", "Members act in a tenant."),
            "member" => request.Principal is Member ? null : Error.Forbidden("access.denied", "Sign in."),
            _ => Error.Forbidden("access.denied", "No."),
        }
        """, true)]
    [InlineData("request is { Scope.Platform: false } ? null : Error.Forbidden(\"access.denied\", \"No.\")", true)]
    [InlineData("request.Scope is { Key: _ } ? null : Error.Forbidden(\"access.denied\", \"No.\")", true)]
    [InlineData("request.Scope is (_, false) ? null : Error.Forbidden(\"access.denied\", \"No.\")", true)]
    [InlineData("request.Principal is Member m && request.Scope.Key == m.Tenant ? null : Error.Forbidden(\"access.denied\", \"No.\")", false)]
    [InlineData("request is { Principal: Member m, Scope.Key: var key } && key == m.Tenant ? null : Error.Forbidden(\"access.denied\", \"No.\")", false)]
    [InlineData("request.Principal is Member m && request.Scope is (var key, _) && key == m.Tenant ? null : Error.Forbidden(\"access.denied\", \"No.\")", false)]
    [InlineData("Mine(request.Scope, request.Principal) ? null : Error.Forbidden(\"access.denied\", \"No.\")", false,
        "private static bool Mine(WorkScope scope, Principal principal) { var (key, _) = scope; return principal is Member m && key == m.Tenant; }")]
    [InlineData("Mine(request.Scope, request.Principal) ? null : Error.Forbidden(\"access.denied\", \"No.\")", true,
        "private static bool Mine(WorkScope scope, Principal principal) { var (_, readOnly) = scope; return principal is Member && !readOnly; }")]
    // A policy that grants nothing reaches no scope.
    [InlineData("Error.Forbidden(\"access.denied\", \"Closed.\")", false)]
    [InlineData("request.Principal is Member ? Error.Forbidden(\"access.denied\", \"Not yet.\") : Error.Unauthenticated(\"Sign in.\")", false)]
    [InlineData("request.Operation.Access switch { \"member\" => Error.Forbidden(\"access.denied\", \"Not yet.\"), _ => throw new System.InvalidOperationException() }", false)]
    [InlineData("request.Principal is Member ? null : Error.Unauthenticated(\"Sign in.\")", true)]
    // A caller held to a parent is credited branch by branch: the database holds its work to its parent.
    [InlineData("request.Principal is Connection ? null : Error.Forbidden(\"access.denied\", \"No.\")", false)]
    [InlineData("request.Principal is Connection { Organization: \"o\" } ? null : Error.Forbidden(\"access.denied\", \"No.\")", false)]
    [InlineData("""
        (request.Operation.Access, request.Principal) switch
        {
            ("webhook", Connection) => null,
            _ => Error.Forbidden("access.denied", "No."),
        }
        """, false)]
    [InlineData("""
        (request.Operation.Access, request.Principal) switch
        {
            ("webhook", Connection) => null,
            ("member", Member) => null,
            _ => Error.Forbidden("access.denied", "No."),
        }
        """, true)]
    [InlineData("request.Principal is Connection or Member ? null : Error.Forbidden(\"access.denied\", \"No.\")", true)]
    [InlineData("request.Principal is not Connection ? null : Error.Forbidden(\"access.denied\", \"No.\")", true)]
    public async Task An_access_policy_reads_the_key_of_the_scope_it_authorizes(string decision, bool refused, string helper = "")
    {
        var output = await CompileNamedByRole("Host", $$"""
            using Levee;
            using System.Threading;
            using System.Threading.Tasks;
            internal sealed record Member(string Subject, string Tenant) : Principal(Subject);
            internal sealed record Connection(string Subject, string Organization) : Principal(Subject), IParentScopedPrincipal
            {
                string IParentScopedPrincipal.ParentKey => Organization;
            }
            [Refuses("access.denied")]
            internal sealed class Access : IAccessPolicy
            {
                public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>({{decision}});
                {{helper}}
            }
            public static class Program { public static void Main() { } }
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused ? ["LEVEE113"] : [], output.Ids.Distinct());
        if (refused)
        {
            Assert.Contains("request.Scope.Key == m.<YourTenant>", Message(output, "LEVEE113"), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("request.Principal is Connection", false)]
    [InlineData("request.Principal is Connection c && c.Organization != \"\"", false)]
    [InlineData("request.Principal is Member", true)]
    public async Task A_branch_that_grants_only_a_caller_held_to_a_parent_is_credited(string condition, bool refused)
    {
        var output = await CompileNamedByRole("Host", $$"""
            using Levee;
            using System.Threading;
            using System.Threading.Tasks;
            internal sealed record Member(string Subject, string Tenant) : Principal(Subject);
            internal sealed record Connection(string Subject, string Organization) : Principal(Subject), IParentScopedPrincipal
            {
                string IParentScopedPrincipal.ParentKey => Organization;
            }
            [Refuses("access.denied")]
            internal sealed class Access : IAccessPolicy
            {
                public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct)
                {
                    if ({{condition}})
                    {
                        return ValueTask.FromResult<Error?>(null);
                    }
                    return ValueTask.FromResult<Error?>(Error.Forbidden("access.denied", "No."));
                }
            }
            public static class Program { public static void Main() { } }
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused ? ["LEVEE113"] : [], output.Ids.Distinct());
    }

    [Theory]
    // A module's system, in whatever tenant the input names.
    [InlineData("request.Principal is SystemPrincipal { Subject: \"acme.sso\" }", true)]
    [InlineData("request.Principal is SystemPrincipal { Subject: \"acme.sso\" } && (request.Scope.Unscoped || request.Scope.Key is not null)", false)]
    [InlineData("Mine(request)", false, "private static bool Mine(AccessRequest request) => Deeper(request); private static bool Deeper(AccessRequest request) => request.Scope.Key == request.Principal.Subject;")]
    [InlineData("Mine(request)", true, "private static bool Mine(AccessRequest request) => request.Principal is SystemPrincipal;")]
    // A member is held by the database to the partitions it belongs to.
    [InlineData("request.Principal is Member", false)]
    [InlineData("false", false)]
    [InlineData("request.Operation.Access switch { \"sso\" => false, _ => throw new System.InvalidOperationException() }", false)]
    public async Task A_modules_grant_reads_the_scope_it_grants(string decision, bool refused, string helper = "")
    {
        var output = await CompileNamedByRole("Application", $$"""
            using Levee;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            internal sealed record Member(string Subject) : Principal(Subject), IMemberPrincipal;
            internal sealed class SsoGrants : IAccessGrants
            {
                public IReadOnlyCollection<string> Words => ["sso"];
                public ValueTask<bool> GrantsAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult({{decision}});
                {{helper}}
            }
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused ? ["LEVEE113"] : [], output.Ids.Distinct());
    }

    [Theory]
    // The policy's own read of the key is no credit to the grant beside it.
    [InlineData("ValueTask.FromResult(true)", true)]
    [InlineData("ValueTask.FromResult(request.Scope.Key == \"acme\")", false)]
    public async Task A_grant_is_judged_by_what_its_own_decision_reads_beside_a_policy(string grant, bool refused)
    {
        var output = await CompileNamedByRole("Composition", $$"""
            using Levee;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            [Refuses("access.denied")]
            internal sealed class Both : IAccessPolicy, IAccessGrants
            {
                public IReadOnlyCollection<string> Words => ["sso"];
                public ValueTask<bool> GrantsAsync(AccessRequest request, CancellationToken ct) => {{grant}};
                public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
                    ValueTask.FromResult<Error?>(request.Scope.Key == "acme" ? null : Error.Forbidden("access.denied", "No."));
            }
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused ? ["LEVEE113"] : [], output.Ids.Distinct());
    }

    [Theory]
    // What a module granted was judged where it's written: a policy that accepts it alone needn't read the scope.
    [InlineData("request.ModuleGranted ? null : Error.Forbidden(\"access.denied\", \"No.\")", false)]
    [InlineData("request is { ModuleGranted: true } ? null : Error.Forbidden(\"access.denied\", \"No.\")", false)]
    [InlineData("request.Operation.Access switch { \"closed\" => Error.Forbidden(\"access.denied\", \"Closed.\"), _ when request.ModuleGranted => null, _ => Error.Forbidden(\"access.denied\", \"No.\") }", false)]
    [InlineData("!request.ModuleGranted ? null : Error.Forbidden(\"access.denied\", \"No.\")", true)]
    [InlineData("request.Operation.Access switch { _ when request.ModuleGranted => null, _ => null }", true)]
    [InlineData("request switch { { ModuleGranted: true } => null, _ => Error.Forbidden(\"access.denied\", \"No.\") }", false)]
    [InlineData("request.Input is Asked { ModuleGranted: true } ? null : Error.Forbidden(\"access.denied\", \"No.\")", true)]
    public async Task A_policy_accepting_what_a_module_granted_is_credited_that_branch(string decision, bool refused)
    {
        var output = await CompileNamedByRole("Composition", $$"""
            using Levee;
            using System.Threading;
            using System.Threading.Tasks;
            internal sealed record Asked(bool ModuleGranted) : IOperation;
            [Refuses("access.denied")]
            internal sealed class Access : IAccessPolicy
            {
                public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult<Error?>({{decision}});
            }
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused ? ["LEVEE113"] : [], output.Ids.Distinct());
    }

    [Theory]
    // An unbraced else is what the method returns as much as a braced one.
    [InlineData("if (request.ModuleGranted) return ValueTask.FromResult<Error?>(null); else return ValueTask.FromResult<Error?>(null);", true)]
    [InlineData("if (request.ModuleGranted) return ValueTask.FromResult<Error?>(null); else return ValueTask.FromResult<Error?>(Error.Forbidden(\"access.denied\", \"No.\"));", false)]
    public async Task A_policy_branch_after_what_a_module_granted_is_still_judged(string body, bool refused)
    {
        var output = await CompileNamedByRole("Composition", $$"""
            using Levee;
            using System.Threading;
            using System.Threading.Tasks;
            [Refuses("access.denied")]
            internal sealed class Access : IAccessPolicy
            {
                public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct)
                {
                    {{body}}
                }
            }
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused ? ["LEVEE113"] : [], output.Ids.Distinct());
    }

    [Fact]
    public async Task A_grant_gets_no_credit_for_what_a_module_granted()
    {
        var output = await CompileNamedByRole("Application", """
            using Levee;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            internal sealed record Asked(bool ModuleGranted) : IOperation;
            internal sealed class SsoGrants : IAccessGrants
            {
                public IReadOnlyCollection<string> Words => ["sso"];
                public ValueTask<bool> GrantsAsync(AccessRequest request, CancellationToken ct)
                {
                    if (request.Input is Asked { ModuleGranted: true })
                    {
                        return ValueTask.FromResult(true);
                    }
                    if (request.ModuleGranted)
                    {
                        return ValueTask.FromResult(true);
                    }
                    return ValueTask.FromResult(false);
                }
            }
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(["LEVEE113"], output.Ids.Distinct());
    }

    [Fact]
    public async Task A_modules_grant_that_holds_what_acts_is_refused()
    {
        var output = await Compile("Application", """
            internal sealed class SsoGrants(IJobs jobs) : IAccessGrants
            {
                public System.Collections.Generic.IReadOnlyCollection<string> Words => ["sso"];
                public ValueTask<bool> GrantsAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult(request.Scope.Key is not null);
            }
            internal sealed class Reads(IMembers members) : IAccessGrants
            {
                public System.Collections.Generic.IReadOnlyCollection<string> Words => ["sso-read"];
                public ValueTask<bool> GrantsAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult(request.Scope.Key is not null);
            }
            """);

        var refused = Assert.Single(Checks(output));
        Assert.Contains("SsoGrants is a module's grant, and it holds jobs (IJobs)", refused, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Returning_a_cached_maintenance_error_is_a_deny_all_policy()
    {
        var output = await Probe.CompileAsync("Composition", """
            using Levee;
            using System.Threading;
            using System.Threading.Tasks;
            [Refuses("access.maintenance")]
            internal sealed class Maintenance : IAccessPolicy
            {
                private static readonly Error Closed = Error.Forbidden("access.maintenance", "Temporarily closed.");
                public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
                    ValueTask.FromResult<Error?>(Closed);
            }
            """, "Third.Composition", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);
        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_tests_policy_is_held_to_no_scope()
    {
        var output = await Probe.CompileAsync("PipelineTest", """
            using Levee;
            internal sealed class LetAll : IAccessPolicy
            {
                public System.Threading.Tasks.ValueTask<Error?> AuthorizeAsync(AccessRequest request, System.Threading.CancellationToken ct) => default;
            }
            """, "App.Tests", GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration);

        Assert.DoesNotContain("LEVEE113", output.Ids);
    }
}
