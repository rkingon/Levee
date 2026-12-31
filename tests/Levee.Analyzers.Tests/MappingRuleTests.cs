using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>What a mapping can return judges LEVEE178 and LEVEE180, however it's shared: a fixture's, a Composition's, Levee's installers'.</summary>
public sealed class MappingRuleTests
{
    // Levee.Identity's declarations by their names alone, an assembly of their own so a Composition and its Host share them.
    private const string IdentitySource = """
        namespace Levee.Identity
        {
            public sealed record GuestPromotion(string Partition, string Member);
            public sealed class SignInMethods { public SignInMethods Guests<T>(System.Func<GuestPromotion, T> promote) => this; }
            public sealed class LeveeIdentityOptions { public LeveeIdentityOptions ThirdPartyClients(System.Action<LeveeThirdPartyClients>? configure = null, bool localhost = false) => this; }
            public sealed class LeveeThirdPartyClients { public LeveeThirdPartyClients Staff(System.Action<object>? configure = null) => this; public LeveeThirdPartyClients ParentConnections() => this; }
        }
        """;

    // Levee's installers by their names alone: /ops' and MCP's, each taking a request rather than a ClaimsPrincipal.
    private const string InstallersSource = """
        namespace Levee
        {
            public sealed class Request { public System.Security.Claims.ClaimsPrincipal User { get; } = new(); }
            public static class LeveeEndpoints { public static object MapLeveeOperations(this object endpoints, System.Func<Request, global::Levee.Principal?> principal) => endpoints; }
            public sealed class LeveeMcpOptions { public System.Func<Request, System.Threading.Tasks.ValueTask<global::Levee.Principal?>>? Principal { get; set; } }
            public static class Projections { public static TOut Project<T, TOut>(this T value, System.Func<T, TOut> map) => map(value); }
        }
        """;

    internal const string Connected =
        "[SignedIn(Caller.Delegate)] internal sealed record ConnectedApp(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal;";

    internal const string UnmarkedConnected =
        "internal sealed record ConnectedApp(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal;";

    private static async Task<MetadataReference> AssemblyAsync(string source, string name)
    {
        var built = await Probe.CompileAsync("", source, name, GeneratorTests.Levee);
        Assert.DoesNotContain(built.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        return built.Reference();
    }

    private static Task<MetadataReference> IdentityAsync() => AssemblyAsync(IdentitySource, "Levee.Identity");

    private static Task<MetadataReference> InstallersAsync() => AssemblyAsync(InstallersSource, "Levee.AspNetCore");

    internal static async Task<MetadataReference> PartAsync(string role, string code, string assembly, params MetadataReference[] references)
    {
        var part = await Probe.CompileAsync(role, "using System.Collections.Generic;\nusing Levee;\n"
            + "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"App.Host\")]\n[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"App.Tests\")]\n[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"App.TestSupport\")]\n"
            + "namespace App.Records\n{\n" + code + "\n}", assembly, [GeneratorTests.Levee, .. references]);
        Assert.DoesNotContain(part.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal) || e.Id.StartsWith("LEVEE", StringComparison.Ordinal));
        return GuestRecordTests.ReferenceAssembly(part);
    }

    /// <summary>A Host or test whose own code is <paramref name="code"/>, Levee.Identity and Levee's installers referenced, declaring nothing itself.</summary>
    internal static async Task<Probe.Output> ConsumerAsync(string role, string code, params MetadataReference[] references)
    {
        var output = await Probe.CompileAsync(role, "using System.Collections.Generic;\nusing Levee;\nnamespace App\n{\n" + code + "\n}",
            role == "Host" ? "App.Host" : "App.Tests", [GeneratorTests.Levee, await IdentityAsync(), await InstallersAsync(), .. references]);
        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        return output;
    }

    private const string DeclaresGuests = "public static class Declares { public static void Compose(Levee.Identity.SignInMethods m) => m.Guests(p => p.Member); }";

    internal const string TakesClients = "public static class Takes { public static void Compose(Levee.Identity.LeveeIdentityOptions o) => o.ThirdPartyClients(); }";

    internal const string TakesStaff = "public static class Takes { public static void Compose(Levee.Identity.LeveeIdentityOptions o) => o.ThirdPartyClients(t => t.Staff()); }";

    internal const string TakesWholeOrganizations = "public static class Takes { public static void Compose(Levee.Identity.LeveeIdentityOptions o) => o.ThirdPartyClients(t => t.ParentConnections()); }";

    private const string OrganizationConnection =
        "[SignedIn(Caller.ParentDelegate)] internal sealed record ConnectedOrganizationApp(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal;";

    private const string StaffConnection =
        "[SignedIn(Caller.StaffDelegate)] internal sealed record StaffConnection(string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal { public override SubjectKind Kind => SubjectKind.Operator; }";

    // A fixture's, in TestSupport: a guest's record unmarked and a mapper making it, and what else a fixture holds.
    private const string Fixture = "public sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;\n"
        + "public static class Fixture\n{\n"
        + "    public static Principal? Of(System.Security.Claims.ClaimsPrincipal user) => user.FindFirst(\"levee_caller\")?.Value == \"guest\" "
        + "? new Visitor(user.FindFirst(\"sub\")!.Value, user.FindFirst(\"sub\")!.Value) : null;\n"
        + "    public static AnonymousPrincipal Anonymous() => new();\n"
        + "    public static readonly AnonymousPrincipal Nobody = new();\n"
        + "    public static AnonymousPrincipal OnlyAnonymous(System.Security.Claims.ClaimsPrincipal user) => new();\n"
        + "    public static System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Mapping => Of;\n"
        + "    public static Token Wrap(System.Security.Claims.ClaimsPrincipal user) => new(user);\n"
        + "    public static Token? MaybeToken(System.Security.Claims.ClaimsPrincipal user) => user.FindFirst(\"levee_caller\") is null ? null : new(user);\n"
        + "}\n"
        + "public sealed record Token(System.Security.Claims.ClaimsPrincipal User) { public static implicit operator Principal(Token token) => Fixture.Of(token.User)!; }";

    private const string Generated = "global::Levee.Generated.LeveeSignIn.Principal";

    [Theory]
    // Beside the generated mapping, a fixture's delegate that can hand back only what no guest's could be.
    [InlineData(GuestRecordTests.Maps + "\npublic static class Test { public static readonly System.Func<AnonymousPrincipal> Anonymous = App.Support.Fixture.Anonymous; }", true)]
    [InlineData(GuestRecordTests.Maps + "\npublic static class Test { public static readonly System.Func<Principal> Anonymous = () => App.Support.Fixture.Anonymous(); }", true)]
    [InlineData(GuestRecordTests.Maps + "\npublic static class Test { public static readonly System.Func<Principal> Anonymous = App.Support.Fixture.Anonymous; }", true)]
    [InlineData(GuestRecordTests.Maps + "\npublic static class Test { public static readonly System.Func<Principal> Anonymous = () => App.Support.Fixture.Nobody; }", true)]
    [InlineData(GuestRecordTests.Maps + "\npublic static class Test { private static AnonymousPrincipal OnlyAnonymous(System.Security.Claims.ClaimsPrincipal user) => "
        + "App.Support.Fixture.Of(user) as AnonymousPrincipal ?? new(); "
        + "public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal> Anonymous = OnlyAnonymous; }", true)]
    [InlineData(GuestRecordTests.Maps + "\npublic static class Test { public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal> Anonymous = "
        + "user => App.Support.Fixture.Of(user) as AnonymousPrincipal ?? new AnonymousPrincipal(); }", true)]
    // The fixture's mapping read beside the generated one, and only discarded, asked about, or replaced before it's handed on.
    [InlineData(GuestRecordTests.Maps + "\npublic static class Test { public static void Read() { _ = App.Support.Fixture.Mapping; } }", true)]
    [InlineData(GuestRecordTests.Maps + "\npublic static class Test { public static bool Read() { var mapping = App.Support.Fixture.Mapping; return mapping is not null; } }", true)]
    [InlineData(GuestRecordTests.Maps + "\npublic static class Test { public static System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Ops() "
        + "{ var mapping = App.Support.Fixture.Mapping; mapping = user => " + Generated + "(user); return mapping; } }", true)]
    // The same mapping handed on, as the mapping.
    [InlineData("public static class Test { public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Ops = App.Support.Fixture.Mapping; }", false)]
    [InlineData(GuestRecordTests.Maps + "\npublic static class Test { public static System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Ops() "
        + "{ var mapping = App.Support.Fixture.Mapping; return mapping; } }", false)]
    // The same mapping handed on through another local.
    [InlineData(GuestRecordTests.Maps + "\npublic static class Test { public static System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Ops() "
        + "{ var first = App.Support.Fixture.Mapping; var mapper = first; return mapper; } }", false)]
    // A guest by the fixture's user-defined conversion, alone or on the left of a ??.
    [InlineData(GuestRecordTests.Maps + "\npublic static class Test { public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Ops = "
        + "user => App.Support.Fixture.Wrap(user); }", false)]
    [InlineData("public static class Test { public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Ops = "
        + "user => App.Support.Fixture.MaybeToken(user) ?? " + Generated + "(user); }", false)]
    public async Task A_tests_mapping_is_judged_by_what_its_fixtures_can_hand_back(string code, bool refused)
    {
        var composition = await GuestRecordTests.CompositionAsync(GuestRecordTests.Person);
        var support = await Probe.CompileAsync("TestSupport", "using Levee;\nnamespace App.Support\n{\n" + Fixture + "\n}", "App.TestSupport", GeneratorTests.Levee, composition);
        Assert.DoesNotContain(support.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));

        var output = await GuestRecordTests.Compile("PipelineTest", code, "App.Tests", composition, GuestRecordTests.ReferenceAssembly(support));

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Errors.Any(e => e.Id == "LEVEE178"));
    }

    // The Composition's: a guest's record unmarked, a mapper of its own making it, and one making only an anonymous caller.
    private const string Shared = GuestRecordTests.Person + "\n" + GuestRecordTests.Unmarked + "\n"
        + "internal static class Callers { public static Principal? Of(System.Security.Claims.ClaimsPrincipal user) => user.FindFirst(\"levee_caller\")?.Value == \"guest\" "
        + "? new Visitor(user.FindFirst(\"sub\")!.Value, user.FindFirst(\"sub\")!.Value) : null; "
        + "public static AnonymousPrincipal OnlyAnonymous(System.Security.Claims.ClaimsPrincipal user) => new(); }";

    [Theory]
    // Installed alone, on /ops or MCP, a mapping that can make no guest.
    [InlineData("public static class Map { public static object Install(object app) => app.MapLeveeOperations(request => App.Records.Callers.OnlyAnonymous(request.User)); }", true)]
    [InlineData("public static class Map { public static LeveeMcpOptions Mcp() => new() { Principal = async request => App.Records.Callers.OnlyAnonymous(request.User) }; }", true)]
    [InlineData("public static class Map { public static LeveeMcpOptions Mcp() => new() { Principal = _ => System.Threading.Tasks.ValueTask.FromResult<Principal?>(new AnonymousPrincipal()) }; }", true)]
    [InlineData("public static class Map { public static object Install(object app) => app.MapLeveeOperations(request => " + Generated + "(request.User) as App.Records.Member); }", true)]
    // The generated mapping narrowed to a person's, through a method of the Host's own.
    [InlineData("public static class Map { private static Principal? Members(System.Security.Claims.ClaimsPrincipal user) => " + Generated + "(user) as App.Records.Member; "
        + "public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Ops = user => Members(user); }", true)]
    // Installed, the Composition's mapper that makes its guest.
    [InlineData("public static class Map { public static object Install(object app) => app.MapLeveeOperations(request => App.Records.Callers.Of(request.User)); }", false)]
    // A delegate that makes no guest, never installed: the Host's mapping may be composed where the build can't see.
    [InlineData("public static class Map { public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, AnonymousPrincipal> Anonymous = _ => new(); }", false)]
    // The same, handed to a projection of Levee's that isn't a mapping.
    [InlineData("public static class Map { public static AnonymousPrincipal Projected(int value) => value.Project(_ => new AnonymousPrincipal()); }", false)]
    public async Task A_Hosts_mapping_is_judged_by_what_it_can_hand_back_where_its_installed(string code, bool refused)
    {
        var composition = await PartAsync("Composition", Shared, "App.Composition");

        var output = await ConsumerAsync("Host", code + "\n" + DeclaresGuests, composition);

        Assert.Equal(refused, output.Errors.Any(e => e.Id == "LEVEE178"));
    }

    [Fact]
    public async Task A_guests_record_of_the_Hosts_own_made_by_a_mapping_that_reads_it_from_elsewhere_is_not_refused()
    {
        var composition = await PartAsync("Composition", GuestRecordTests.Person, "App.Composition");

        var output = await ConsumerAsync("Host", GuestRecordTests.Unmarked.Replace("internal", "public", StringComparison.Ordinal) + "\n"
            + "public static class Map { public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Ops = "
            + "user => System.AppContext.GetData(\"guest\") as Principal ?? " + Generated + "(user); }\n" + DeclaresGuests, composition);

        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE178");
    }

    // A Composition's setup, which a Host calls or doesn't: guests declared in it, directly, through another of its own, or handed on as a callback.
    private const string Setup = GuestRecordTests.Person + "\n"
        + "internal static class Setup\n{\n"
        + "    public static void Guests(Levee.Identity.SignInMethods m) => m.Guests(p => p.Member);\n"
        + "    public static void Members(Levee.Identity.SignInMethods m) { }\n"
        + "    public static void Through(Levee.Identity.SignInMethods m) => Guests(m);\n"
        + "    public static void Called(Levee.Identity.SignInMethods m) => Run(m, Guests);\n"
        + "    public static void Captured(Levee.Identity.SignInMethods m) { System.Action<Levee.Identity.SignInMethods> kept = Guests; Run(m, Members); }\n"
        + "    public static void Kept(Levee.Identity.SignInMethods m) { System.Action<Levee.Identity.SignInMethods> setup = Guests; Run(m, setup); }\n"
        + "    public static void Maybe(Levee.Identity.SignInMethods m, bool on) { if (on) { m.Guests(p => p.Member); } }\n"
        + "    private static void Run(Levee.Identity.SignInMethods m, System.Action<Levee.Identity.SignInMethods> configure) => configure(m);\n"
        + "}";

    [Theory]
    [InlineData("Guests", true)]
    [InlineData("Through", true)]
    [InlineData("Called", true)]
    [InlineData("Kept", true)]
    [InlineData("Members", false)]
    [InlineData("Captured", false)]
    public async Task Guests_declared_by_a_Compositions_setup_are_judged_where_the_Host_calls_it(string setup, bool refused)
    {
        var composition = await PartAsync("Composition", Setup, "App.Composition", await IdentityAsync());

        var output = await ConsumerAsync("Host", GuestRecordTests.Maps + "\npublic static class Program { public static void Compose(Levee.Identity.SignInMethods methods) => "
            + $"App.Records.Setup.{setup}(methods); }}", composition);

        Assert.Equal(refused, output.Errors.Any(e => e.Id == "LEVEE178"));
        if (refused)
        {
            var error = Assert.Single(output.Errors, e => e.Id == "LEVEE178");
            Assert.Equal(setup, error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        }
    }

    [Fact]
    public async Task Guests_declared_by_a_Host_parts_setup_are_judged_where_the_Host_calls_it()
    {
        var composition = await PartAsync("Composition", GuestRecordTests.Person, "App.Composition");
        var part = await PartAsync("HostPart", "public static class PartSetup { public static void Guests(Levee.Identity.SignInMethods m) => m.Guests(p => p.Member); }",
            "App.Part", await IdentityAsync());

        var output = await ConsumerAsync("Host", GuestRecordTests.Maps + "\npublic static class Program { public static void Compose(Levee.Identity.SignInMethods methods) => "
            + "App.Records.PartSetup.Guests(methods); }", composition, part);

        Assert.Contains(output.Errors, e => e.Id == "LEVEE178");
    }

    [Theory]
    // A Host part's mapping takes the caller as MapLeveeOperations does: what the Host hands it is judged as the Host's mapping.
    [InlineData("MapPart", "App.Records.Callers.OnlyAnonymous(request.User)", true)]
    [InlineData("MapPart", "App.Records.Callers.Of(request.User)", false)]
    // Another of its helpers taking a delegate installs no caller.
    [InlineData("DescribePart", "App.Records.Callers.OnlyAnonymous(request.User)", false)]
    public async Task A_mapping_handed_to_a_Host_parts_mapping_is_judged_where_its_installed(string method, string mapping, bool refused)
    {
        var routing = await AssemblyAsync("namespace Microsoft.AspNetCore.Routing { public interface IEndpointRouteBuilder { } }", "Microsoft.AspNetCore.Routing");
        var composition = await PartAsync("Composition", Shared, "App.Composition");
        var part = await PartAsync("HostPart", "public static class PartHost\n{\n"
            + "    public static Microsoft.AspNetCore.Routing.IEndpointRouteBuilder MapPart(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, System.Func<Levee.Request, Principal?> caller) => endpoints;\n"
            + "    public static Microsoft.AspNetCore.Routing.IEndpointRouteBuilder DescribePart(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, System.Func<Levee.Request, Principal?> caller) => endpoints;\n"
            + "}", "App.Part", await InstallersAsync(), routing);

        var output = await ConsumerAsync("Host", $"public static class Map {{ public static object Install(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder app) => App.Records.PartHost.{method}(app, request => {mapping}); }}\n"
            + DeclaresGuests, composition, part, routing);

        Assert.Equal(refused, output.Errors.Any(e => e.Id == "LEVEE178"));
    }

    [Fact]
    public async Task Guests_a_Compositions_setup_declares_on_a_flag_are_left_to_its_caller()
    {
        var composition = await PartAsync("Composition", Setup, "App.Composition", await IdentityAsync());

        var output = await ConsumerAsync("Host", GuestRecordTests.Maps + "\npublic static class Program { public static void Compose(Levee.Identity.SignInMethods methods) => "
            + "App.Records.Setup.Maybe(methods, false); }", composition);

        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE178");
    }

    [Fact]
    public async Task Guests_declared_by_a_Compositions_setup_the_Host_keeps_and_hands_on_are_judged()
    {
        var composition = await PartAsync("Composition", Setup, "App.Composition", await IdentityAsync());

        var output = await ConsumerAsync("Host", GuestRecordTests.Maps + "\npublic static class Program\n{\n"
            + "    public static void Compose(Levee.Identity.SignInMethods methods) { System.Action<Levee.Identity.SignInMethods> setup = App.Records.Setup.Guests; Run(methods, setup); }\n"
            + "    private static void Run(Levee.Identity.SignInMethods m, System.Action<Levee.Identity.SignInMethods> configure) => configure(m);\n}", composition);

        Assert.Single(output.Errors, e => e.Id == "LEVEE178");
    }

    [Fact]
    public async Task Guests_declared_by_a_TestSupport_fixture_through_the_Compositions_setup_are_judged_where_the_test_calls_it()
    {
        var identity = await IdentityAsync();
        var composition = await PartAsync("Composition", Setup, "App.Composition", identity);
        var support = await PartAsync("TestSupport", "public static class Hosting { public static void Compose(Levee.Identity.SignInMethods m) => App.Records.Setup.Guests(m); }",
            "App.TestSupport", identity, composition);

        var output = await ConsumerAsync("PipelineTest", GuestRecordTests.Maps + "\npublic static class Program { public static void Compose(Levee.Identity.SignInMethods methods) => "
            + "App.Records.Hosting.Compose(methods); }", composition, support);

        Assert.Single(output.Errors, e => e.Id == "LEVEE178");
    }

    [Fact]
    public async Task Third_party_clients_taken_where_no_record_is_a_delegates_are_refused()
    {
        var composition = await PartAsync("Composition", GuestRecordTests.Person, "App.Composition");

        var output = await ConsumerAsync("Host", GuestRecordTests.Maps + "\n" + TakesClients, composition);

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE180");
        Assert.Equal("The Host's sign-in takes third-party clients (o.ThirdPartyClients), and none of the app's [SignedIn] records is a delegate's, so the mapping makes the token "
            + "a member consents to no caller: a client is listed tools and refused every call. Fix: mark the delegate's record in App.Composition, beside the app's other [SignedIn] "
            + "records, [SignedIn(Caller.Delegate)] internal sealed record <YourConnectedApp>(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) "
            + ": Principal(Subject), IDelegatePrincipal; (dotnet levee explain LEVEE180)", error.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal("ThirdPartyClients", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    [Fact]
    public async Task Staff_connections_taken_where_no_record_is_a_staff_delegates_are_refused()
    {
        var composition = await PartAsync("Composition", GuestRecordTests.Person + "\n" + Connected, "App.Composition");

        var output = await ConsumerAsync("Host", GuestRecordTests.Maps + "\n" + TakesStaff, composition);

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE180");
        Assert.Equal("The Host's sign-in takes clients staff connect (t.Staff()), and none of the app's [SignedIn] records is a staff delegate's, so the mapping makes the token "
            + "staff consent to no caller: a client is listed tools and refused every call. Fix: mark the staff delegate's record in App.Composition, beside the app's other "
            + "[SignedIn] records, [SignedIn(Caller.StaffDelegate)] internal sealed record <YourStaffConnection>(string Subject, string Client, IReadOnlySet<string> Access) "
            + ": Principal(Subject), IStaffDelegatePrincipal { public override SubjectKind Kind => SubjectKind.Operator; } (dotnet levee explain LEVEE180)",
            error.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal("Staff", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    [Fact]
    public async Task Staff_connections_taken_beside_a_staff_delegates_record_build()
    {
        var composition = await PartAsync("Composition", GuestRecordTests.Person + "\n" + Connected + "\n" + StaffConnection, "App.Composition");

        var output = await ConsumerAsync("Host", GuestRecordTests.Maps + "\n" + TakesStaff, composition);

        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE180");
    }

    [Fact]
    public async Task Whole_organizations_taken_where_no_record_is_a_parents_delegates_are_refused()
    {
        var composition = await PartAsync("Composition", GuestRecordTests.Person + "\n" + Connected, "App.Composition");

        var output = await ConsumerAsync("Host", GuestRecordTests.Maps + "\n" + TakesWholeOrganizations, composition);

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE180");
        Assert.Equal("The Host's sign-in takes clients a member connects to a whole organization (t.ParentConnections()), and none of the app's [SignedIn] records is a parent's "
            + "delegate's, so the mapping makes the token a member consents to at an organization no caller: a client is listed tools and refused every call. Fix: mark the "
            + "parent's delegate's record in App.Composition, beside the app's other [SignedIn] records, [SignedIn(Caller.ParentDelegate)] internal sealed record "
            + "<YourConnectedOrganizationApp>(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal; "
            + "(dotnet levee explain LEVEE180)", error.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal("ParentConnections", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    [Fact]
    public async Task Whole_organizations_taken_beside_a_parents_delegates_record_build()
    {
        var composition = await PartAsync("Composition", GuestRecordTests.Person + "\n" + Connected + "\n" + OrganizationConnection, "App.Composition");

        var output = await ConsumerAsync("Host", GuestRecordTests.Maps + "\n" + TakesWholeOrganizations, composition);

        Assert.DoesNotContain(output.Errors, e => e.Id is "LEVEE180" or "LEVEE044");
    }

    [Fact]
    public async Task Whole_organizations_a_compositions_helper_takes_are_judged_where_the_host_calls_it()
    {
        var composition = await PartAsync("Composition", GuestRecordTests.Person + "\n" + Connected
            + "\npublic static class Connectors { public static Levee.Identity.LeveeIdentityOptions Whole(this Levee.Identity.LeveeIdentityOptions o) => o.ThirdPartyClients(t => t.ParentConnections()); }",
            "App.Composition", await IdentityAsync());

        var output = await ConsumerAsync("Host", GuestRecordTests.Maps + "\npublic static class Takes { public static void Compose(Levee.Identity.LeveeIdentityOptions o) => App.Records.Connectors.Whole(o); }",
            composition);

        Assert.Contains(output.Errors, e => e.Id == "LEVEE180" && e.GetMessage(CultureInfo.InvariantCulture).Contains("t.ParentConnections()", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unmarked_parents_delegates_record_with_the_generated_mapping_is_told_its_mark()
    {
        var composition = await PartAsync("Composition", GuestRecordTests.Person + "\n" + Connected + "\n"
            + "internal sealed record ConnectedOrganizationApp(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal;",
            "App.Composition");

        var output = await ConsumerAsync("Host", GuestRecordTests.Maps + "\n" + TakesWholeOrganizations, composition);

        Assert.EndsWith("Fix: mark it where it is, as the app's other [SignedIn] records are, [SignedIn(Caller.ParentDelegate)] on ConnectedOrganizationApp (dotnet levee explain LEVEE180)",
            Assert.Single(output.Errors, e => e.Id == "LEVEE180").GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unmarked_delegates_record_with_the_generated_mapping_is_told_its_mark()
    {
        var composition = await PartAsync("Composition", GuestRecordTests.Person + "\n" + UnmarkedConnected, "App.Composition");

        var output = await ConsumerAsync("Host", GuestRecordTests.Maps + "\n" + TakesClients, composition);

        Assert.EndsWith("ConnectedApp, the app's IDelegatePrincipal in App.Composition, isn't marked [SignedIn(Caller.Delegate)], so the mapping makes the token a member "
            + "consents to no caller: a client is listed tools and refused every call. Fix: mark it where it is, as the app's other [SignedIn] records are, "
            + "[SignedIn(Caller.Delegate)] on ConnectedApp (dotnet levee explain LEVEE180)",
            Assert.Single(output.Errors, e => e.Id == "LEVEE180").GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    // The delegate's record marked.
    [InlineData(GuestRecordTests.Person + "\n" + Connected, GuestRecordTests.Maps)]
    // Made by the Host's own mapping, beside the generated one for the rest.
    [InlineData(GuestRecordTests.Person, "public sealed record ConnectedApp(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal;\n"
        + "public static class Map { public static object Install(object app) => app.MapLeveeOperations(request => request.User.FindFirst(\"levee_caller\")?.Value == \"delegate\" "
        + "? new ConnectedApp(request.User.FindFirst(\"sub\")!.Value, \"\", \"\", new HashSet<string> { \"read\" }) : " + Generated + "(request.User)); }")]
    // Made by the Composition's mapper, the record unmarked there.
    [InlineData(GuestRecordTests.Person + "\n" + UnmarkedConnected + "\ninternal static class Callers { public static Principal? Of(System.Security.Claims.ClaimsPrincipal user) => "
        + "new ConnectedApp(user.FindFirst(\"sub\")!.Value, \"\", \"\", new HashSet<string> { \"read\" }); }",
        "public static class Map { public static object Install(object app) => app.MapLeveeOperations(request => App.Records.Callers.Of(request.User)); }")]
    // No record marked at all: mapped by hand.
    [InlineData("internal sealed record Nobody(string Subject) : Principal(Subject);", "")]
    public async Task Third_party_clients_taken_where_the_mapping_can_make_a_delegate_are_not_refused(string composition, string host)
    {
        var output = await ConsumerAsync("Host", host + "\n" + TakesClients, await PartAsync("Composition", composition, "App.Composition"));

        Assert.DoesNotContain(output.Errors, e => e.Id is "LEVEE180" or "LEVEE044");
    }

    [Fact]
    public async Task A_mapping_that_makes_a_guest_by_hand_and_no_delegate_is_refused_for_the_delegate_alone()
    {
        var composition = await PartAsync("Composition", GuestRecordTests.Person, "App.Composition");

        var output = await ConsumerAsync("Host", "public sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;\n"
            + "public static class Map { public static object Install(object app) => app.MapLeveeOperations(request => request.User.FindFirst(\"levee_caller\")?.Value == \"guest\" "
            + "? new Visitor(request.User.FindFirst(\"sub\")!.Value, request.User.FindFirst(\"sub\")!.Value) : " + Generated + "(request.User)); }\n"
            + DeclaresGuests + "\n" + TakesClients, composition);

        Assert.Single(output.Errors, e => e.Id == "LEVEE180");
        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE178");
    }
}
