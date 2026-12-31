using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// Sign-in is the Host's: nothing an operation runs holds Identity's or OpenIddict's own (LEVEE043), and the app's
/// principal is made from a token by generated code, from one record of each kind where the app composes (LEVEE044).
/// </summary>
public sealed class SignInRuleTests
{
    private static readonly string AspNetCore = Path.GetDirectoryName(typeof(Microsoft.AspNetCore.Builder.WebApplication).Assembly.Location)!;

    private static readonly MetadataReference[] Identity =
    [
        GeneratorTests.Levee,
        .. Directory.GetFiles(AspNetCore, "Microsoft.AspNetCore.Identity*.dll").Concat(Directory.GetFiles(AspNetCore, "Microsoft.Extensions.Identity*.dll"))
            .Concat(Directory.GetFiles(AspNetCore, "Microsoft.AspNetCore.Http.Abstractions.dll"))
            .Select(p => MetadataReference.CreateFromFile(p)),
    ];

    // OpenIddict's managers by their names alone: the rule knows them by namespace and name, never by its package.
    private const string OpenIddict = """
        namespace OpenIddict.Abstractions
        {
            public interface IOpenIddictApplicationManager { System.Threading.Tasks.ValueTask<object?> FindByClientIdAsync(string id); }
        }
        """;

    private static Task<Probe.Output> Compile(string role, string code) =>
        Probe.CompileAsync(role, "using System.Collections.Generic;\nusing Levee;\nusing Microsoft.AspNetCore.Identity;\nusing OpenIddict.Abstractions;\nusing Microsoft.Extensions.DependencyInjection;\n"
            + OpenIddict + "\nnamespace App\n{\n" + code + "\n}", $"App.{role}", [.. Identity, GeneratorTests.Di]);

    [Theory]
    [InlineData("Application", "internal sealed class Users(UserManager<IdentityUser> users) { public object Held => users; }", "Users..ctor", "UserManager")]
    [InlineData("Adapter", "internal sealed class Sessions { private readonly SignInManager<IdentityUser>? _signIn; public bool Held => _signIn is not null; }", "Sessions._signIn", "SignInManager")]
    [InlineData("Adapter", "internal sealed class Roles(RoleManager<IdentityRole> roles) { public object Held => roles; }", "Roles..ctor", "RoleManager")]
    [InlineData("Adapter", "internal sealed class Stored(IUserPasswordStore<IdentityUser> store) { public object Held => store; }", "Stored..ctor", "IUserPasswordStore")]
    [InlineData("Adapter", "internal sealed class Clients(IOpenIddictApplicationManager apps) { public object Held => apps; }", "Clients..ctor", "IOpenIddictApplicationManager")]
    [InlineData("Infrastructure", "internal sealed class Found { public object Find(System.IServiceProvider services) => services.GetRequiredService<UserManager<IdentityUser>>(); }",
        "Found: GetRequiredService<UserManager>", "UserManager")]
    [InlineData("Projection", "internal static class Lookup { public static System.Type Of() => typeof(UserManager<IdentityUser>); }", "Lookup: typeof(UserManager)", "UserManager")]
    public async Task Identity_held_where_an_operation_runs_is_refused(string role, string code, string where, string held)
    {
        var output = await Compile(role, code);

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE043");
        Assert.StartsWith($"{where} holds {held}, sign-in's own", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
    }

    [Theory]
    // Where the app composes, sign-in is registered and its store set up; an operation's caller is its principal alone.
    [InlineData("Host", "internal static class SignIn { public static object Of(UserManager<IdentityUser> users) => users; }")]
    [InlineData("Composition", "public static class Wiring { public static object Of(SignInManager<IdentityUser> signIn) => signIn; }")]
    [InlineData("Tool", "internal static class Seed { public static object Of(IOpenIddictApplicationManager apps) => apps; }")]
    [InlineData("Application", "internal sealed class Users { public string Who(OperationContext context) => context.Principal.Subject; }")]
    public async Task Identity_where_the_app_composes_or_the_principal_alone_is_not(string role, string code)
    {
        var output = await Compile(role, code);

        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE043");
        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
    }

    // The owner's setup by its name alone, as LEVEE018 knows it.
    private const string Setup = "namespace Levee.Identity { public static class LeveeIdentitySetup { public static string Grants(string role) => role; } }\n";

    [Theory]
    [InlineData("Host", true)]
    [InlineData("Composition", true)]
    [InlineData("Tool", false)]
    public async Task Sign_ins_owner_setup_is_a_Tools_alone(string role, bool refused)
    {
        var output = await Probe.CompileAsync(role, Setup + "public static class Owner { public static string Grant() => Levee.Identity.LeveeIdentitySetup.Grants(\"identity\"); }",
            $"App.{role}", GeneratorTests.Levee);

        Assert.Equal(refused, output.Errors.Any(e => e.Id == "LEVEE018"
            && e.GetMessage(CultureInfo.InvariantCulture).StartsWith("LeveeIdentitySetup.Grants steps around", StringComparison.Ordinal)));
    }

    private const string Records = """
        [SignedIn(Caller.Person)] public sealed record Member(string Subject) : Principal(Subject), IMemberPrincipal;
        [SignedIn(Caller.Client)] public sealed record Integration(string Subject, string ScopeKey, IReadOnlySet<string> Access) : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal;
        [SignedIn(Caller.Platform)] internal sealed record Staff(string Subject, IReadOnlySet<string> Access) : Principal(Subject), IAccessLimitedPrincipal { public override SubjectKind Kind => SubjectKind.Operator; }
        [SignedIn(Caller.Guest)] public sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;
        [SignedIn(Caller.Delegate)] public sealed record Connector(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal;
        [SignedIn(Caller.ParentClient)] public sealed record OrgIntegration(string Subject, string ParentKey, IReadOnlySet<string> Access) : Principal(Subject), IParentScopedPrincipal, IAccessLimitedPrincipal;
        [SignedIn(Caller.ParentDelegate)] public sealed record OrgConnector(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal;
        """;

    [Fact]
    public async Task Each_kind_marked_once_where_the_app_composes_is_mapped_from_the_token()
    {
        var output = await Compile("Composition", Records);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal) || e.Id == "LEVEE044");
        var mapping = Assert.Single(output.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.SignIn.g.cs", StringComparison.Ordinal)).ToString();
        Assert.Contains("public static class LeveeSignIn", mapping, StringComparison.Ordinal);
        Assert.Contains("\"person\" when !user.HasClaim(c => c.Type == \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && !user.HasClaim(c => c.Type == \"levee_client\") && !user.HasClaim(c => c.Type == \"levee_access\") && !user.HasClaim(c => c.Type == \"levee_holder\") => new global::App.Member(Subject: subject),", mapping, StringComparison.Ordinal);
        Assert.Contains("\"client\" when scope is not null && !Several(user, \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && !user.HasClaim(c => c.Type == \"levee_client\") && Access(user) is { } access && !user.HasClaim(c => c.Type == \"levee_holder\") => new global::App.Integration(Subject: subject, ScopeKey: scope, Access: access),", mapping, StringComparison.Ordinal);
        Assert.Contains("\"platform\" when !user.HasClaim(c => c.Type == \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && !user.HasClaim(c => c.Type == \"levee_client\") && Access(user) is { } access && !user.HasClaim(c => c.Type == \"levee_holder\") => new global::App.Staff(Subject: subject, Access: access),", mapping, StringComparison.Ordinal);
        // A guest's scope is its own subject, or the token is no one's; a guest is no credential's, so it carries no access words.
        Assert.Contains("\"guest\" when scope == subject && !Several(user, \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && !user.HasClaim(c => c.Type == \"levee_client\") && !user.HasClaim(c => c.Type == \"levee_access\") && !user.HasClaim(c => c.Type == \"levee_holder\") => new global::App.Visitor(Subject: subject, ScopeKey: scope),", mapping, StringComparison.Ordinal);
        // A delegate: its member, the partition and the words they consented to, and the client acting, each once.
        Assert.Contains("\"delegate\" when scope is not null && !Several(user, \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && Single(user, \"levee_client\") is { } client && Access(user) is { } access && !user.HasClaim(c => c.Type == \"levee_holder\") => new global::App.Connector(Subject: subject, ScopeKey: scope, Client: client, Access: access),", mapping, StringComparison.Ordinal);
        // A client a member consented to at an organization: its parent and its client once each, no scope key, and its words.
        Assert.Contains("\"parent_delegate\" when !user.HasClaim(c => c.Type == \"levee_scope\") && Single(user, \"levee_parent\") is { } parent && Single(user, \"levee_client\") is { } client && Access(user) is { } access && !user.HasClaim(c => c.Type == \"levee_holder\") => new global::App.OrgConnector(Subject: subject, ParentKey: parent, Client: client, Access: access),", mapping, StringComparison.Ordinal);
        // An organization's client: its parent once, no scope key, and its words.
        Assert.Contains("\"parent_client\" when !user.HasClaim(c => c.Type == \"levee_scope\") && Single(user, \"levee_parent\") is { } parent && !user.HasClaim(c => c.Type == \"levee_client\") && Access(user) is { } access && !user.HasClaim(c => c.Type == \"levee_holder\") => new global::App.OrgIntegration(Subject: subject, ParentKey: parent, Access: access),", mapping, StringComparison.Ordinal);
        Assert.Contains("_ => null,", mapping, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public override SubjectKind Kind => SubjectKind.Operator;")]
    [InlineData("public override SubjectKind Kind { get => SubjectKind.Operator; }")]
    [InlineData("public override SubjectKind Kind { get { return SubjectKind.Operator; } }")]
    public async Task A_session_id_is_mapped_from_the_token_and_staff_of_the_credential_validated_for_it(string kind)
    {
        var output = await Compile("Composition", $$"""
            [SignedIn(Caller.Person)] public sealed record Member(string Subject, string SessionId) : Principal(Subject), IMemberPrincipal;
            [SignedIn(Caller.Staff)] public sealed record Operator(string Subject) : Principal(Subject) { {{kind}} }
            [SignedIn(Caller.Guest)] public sealed record Visitor(string ScopeKey, string SessionId, string Subject) : Principal(Subject), IGuestPrincipal;
            [SignedIn(Caller.Delegate)] public sealed record Connector(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal;
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal) || e.Id == "LEVEE044");
        var mapping = Assert.Single(output.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.SignIn.g.cs", StringComparison.Ordinal)).ToString();
        // A record that takes the session id is made only from a token that carries one.
        Assert.Contains("\"person\" when !user.HasClaim(c => c.Type == \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && !user.HasClaim(c => c.Type == \"levee_client\") && !user.HasClaim(c => c.Type == \"levee_access\") && !user.HasClaim(c => c.Type == \"levee_holder\") && Single(user, \"sid\") is { } session => new global::App.Member(Subject: subject, SessionId: session),", mapping, StringComparison.Ordinal);
        Assert.Contains("\"guest\" when scope == subject && !Several(user, \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && !user.HasClaim(c => c.Type == \"levee_client\") && !user.HasClaim(c => c.Type == \"levee_access\") && !user.HasClaim(c => c.Type == \"levee_holder\") && Single(user, \"sid\") is { } session => new global::App.Visitor(Subject: subject, ScopeKey: scope, SessionId: session),", mapping, StringComparison.Ordinal);
        // Staff are made of the credential validated for the result alone, its sign-in included where the record takes one, never of claims.
        Assert.Contains("global::Levee.LeveeStaffCredential.Validated(user, static (s, sid) => new global::App.Operator(Subject: s), null, out var validated)", mapping, StringComparison.Ordinal);
        Assert.DoesNotContain("\"staff\" when", mapping, StringComparison.Ordinal);
        // Beside staff, a delegate is mapped as before: no session id, its session the member's consent.
        Assert.Contains("\"delegate\" when scope is not null && !Several(user, \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && Single(user, \"levee_client\") is { } client && Access(user) is { } access && !user.HasClaim(c => c.Type == \"levee_holder\") => new global::App.Connector(Subject: subject, ScopeKey: scope, Client: client, Access: access),", mapping, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_optional_session_id_holds_none_where_the_token_names_none_and_a_required_one_is_made_only_of_one()
    {
        var output = await Compile("Composition", """
            [SignedIn(Caller.Person)] public sealed record Member(string Subject, string SessionId = "") : Principal(Subject), IMemberPrincipal, ISessionPrincipal;
            [SignedIn(Caller.Staff)] public sealed record Operator(string Subject, string? SessionId = null) : Principal(Subject) { public override SubjectKind Kind => SubjectKind.Operator; }
            [SignedIn(Caller.Guest)] public sealed record Visitor(string Subject, string ScopeKey, string SessionId = "fallback") : Principal(Subject), IGuestPrincipal;
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal) || e.Id == "LEVEE044");
        var mapping = Assert.Single(output.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.SignIn.g.cs", StringComparison.Ordinal)).ToString();
        // Made of a token naming none, holding none; never of one naming it blank or twice.
        Assert.Contains("\"person\" when !user.HasClaim(c => c.Type == \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && !user.HasClaim(c => c.Type == \"levee_client\") && !user.HasClaim(c => c.Type == \"levee_access\") && !user.HasClaim(c => c.Type == \"levee_holder\") && (user.FindFirst(\"sid\") is null || Single(user, \"sid\") is not null) => new global::App.Member(Subject: subject, SessionId: Single(user, \"sid\") ?? \"\"),", mapping, StringComparison.Ordinal);
        Assert.Contains("global::Levee.LeveeStaffCredential.Validated(user, static (s, sid) => new global::App.Operator(Subject: s, SessionId: sid), null, out var validated)", mapping, StringComparison.Ordinal);
        // A default naming a sign-in is no none: the token's own is required.
        Assert.Contains("\"guest\" when scope == subject && !Several(user, \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && !user.HasClaim(c => c.Type == \"levee_client\") && !user.HasClaim(c => c.Type == \"levee_access\") && !user.HasClaim(c => c.Type == \"levee_holder\") && Single(user, \"sid\") is { } session => new global::App.Visitor(Subject: subject, ScopeKey: scope, SessionId: session),", mapping, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_id_another_constructor_defaults_to_a_sign_in_is_required()
    {
        var output = await Compile("Composition", """
            [SignedIn(Caller.Person)]
            public sealed record Member(string Subject, string SessionId = "") : Principal(Subject), IMemberPrincipal
            {
                public Member(string Subject, int Seat, string SessionId = "fallback") : this(Subject, SessionId) { }
            }
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal) || e.Id == "LEVEE044");
        var mapping = Assert.Single(output.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.SignIn.g.cs", StringComparison.Ordinal)).ToString();
        Assert.Contains("&& Single(user, \"sid\") is { } session => new global::App.Member(Subject: subject, SessionId: session),", mapping, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Staff_and_a_staff_delegate_are_made_of_what_their_requests_credential_was_validated_as_and_never_of_claims()
    {
        var output = await Compile("Composition", """
            [SignedIn(Caller.Person)] public sealed record Member(string Subject) : Principal(Subject), IMemberPrincipal;
            [SignedIn(Caller.StaffDelegate)] public sealed record StaffConnection(string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal { public override SubjectKind Kind => SubjectKind.Operator; }
            """);
        var none = await Compile("Composition", """
            [SignedIn(Caller.Person)] public sealed record Member(string Subject) : Principal(Subject), IMemberPrincipal;
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal) || e.Id is "LEVEE044" or "LEVEE020");
        var mapping = Assert.Single(output.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.SignIn.g.cs", StringComparison.Ordinal)).ToString();
        // First, whatever the claims say: a result whose credential was validated as a staff delegate's is that delegate, of what was validated.
        Assert.Contains("if (global::Levee.LeveeStaffCredential.Validated(user, null, static (s, c, a) => new global::App.StaffConnection(Subject: s, Client: c, Access: a), out var validated))", mapping, StringComparison.Ordinal);
        Assert.True(mapping.IndexOf("LeveeStaffCredential.Validated", StringComparison.Ordinal) < mapping.IndexOf("IsAuthenticated", StringComparison.Ordinal));
        // Never of claims: no claim names a staff delegate into being.
        Assert.DoesNotContain("\"staff_delegate\"", mapping, StringComparison.Ordinal);
        // An app that marks no record for one makes no one of such a request.
        var unmarked = Assert.Single(none.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.SignIn.g.cs", StringComparison.Ordinal)).ToString();
        Assert.Contains("if (global::Levee.LeveeStaffCredential.Validated(user, null, null, out var validated))", unmarked, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_staff_delegate_made_by_hand_is_refused()
    {
        var output = await Compile("Host", """
            public static class Mapping
            {
                public static Principal? Of(System.Security.Claims.ClaimsPrincipal user) => LeveeStaffCredential.Validated(user, null, null, out var made) ? made : null;
            }
            """);

        Assert.Contains(output.Errors, e => e.Id == "LEVEE020" && e.GetMessage(CultureInfo.InvariantCulture).StartsWith("LeveeStaffCredential.Validated builds part of the catalog", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_clients_record_that_takes_the_holder_is_made_from_a_key_issued_for_one()
    {
        var output = await Compile("Composition", """
            [SignedIn(Caller.Person)] public sealed record Member(string Subject) : Principal(Subject), IMemberPrincipal;
            [SignedIn(Caller.Client)] public sealed record Agent(string Subject, string ScopeKey, IReadOnlySet<string> Access, string Holder) : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal, IHeldPrincipal;
            """);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal) || e.Id == "LEVEE044");
        var mapping = Assert.Single(output.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.SignIn.g.cs", StringComparison.Ordinal)).ToString();
        // An issuer's key names no holder, and is the same record holding none; a held key, that holder; several, or a blank one, no one.
        Assert.Contains("\"client\" when scope is not null && !Several(user, \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && !user.HasClaim(c => c.Type == \"levee_client\") && Access(user) is { } access && Holder(user) is { } holder => new global::App.Agent(Subject: subject, ScopeKey: scope, Access: access, Holder: holder),", mapping, StringComparison.Ordinal);
        Assert.Contains("user.HasClaim(c => c.Type == \"levee_holder\") ? Single(user, \"levee_holder\") : \"\";", mapping, StringComparison.Ordinal);
        // A person's token never names one.
        Assert.Contains("\"person\" when !user.HasClaim(c => c.Type == \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && !user.HasClaim(c => c.Type == \"levee_client\") && !user.HasClaim(c => c.Type == \"levee_access\") && !user.HasClaim(c => c.Type == \"levee_holder\") => new global::App.Member(Subject: subject),", mapping, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Composition")]
    [InlineData("Host")]
    public async Task An_app_with_no_sign_in_gets_no_mapping_and_no_rule(string role)
    {
        var output = await Compile(role, "public sealed record Visitor(string Subject) : Principal(Subject);\n"
            + "public static class Anyone { public static Principal Of() => new AnonymousPrincipal(); }");

        Assert.DoesNotContain(output.Errors, e => e.Id is "LEVEE043" or "LEVEE044" || e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.DoesNotContain(output.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.SignIn.g.cs", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Application", "[SignedIn(Caller.Person)] public sealed record Member(string Subject) : Principal(Subject), IMemberPrincipal;",
        "Member is marked [SignedIn(Caller.Person)], but it's in a Application project")]
    [InlineData("Composition", "[SignedIn(Caller.Person)] public sealed record Member(string Subject) : Principal(Subject);",
        "Member is marked [SignedIn(Caller.Person)], but it isn't an IMemberPrincipal. Fix: internal sealed record Member(string Subject) : Principal(Subject), IMemberPrincipal;")]
    [InlineData("Host", "[SignedIn(Caller.Person)] public sealed record Member(string Subject) : Principal(Subject);",
        "Member is marked [SignedIn(Caller.Person)], but it isn't an IMemberPrincipal. Fix: public sealed record Member(string Subject) : Principal(Subject), IMemberPrincipal;")]
    [InlineData("Composition", "[SignedIn(Caller.Client)] public sealed record Integration(string Subject, IReadOnlySet<string> Access) : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal { public string ScopeKey => \"\"; }",
        "Integration is marked [SignedIn(Caller.Client)], but it has no constructor taking the subject, the scope key and the access words")]
    [InlineData("Composition", "[SignedIn(Caller.Client)] public sealed record Integration(string Subject, string ScopeKey) : Principal(Subject), IScopedPrincipal;",
        "Integration is marked [SignedIn(Caller.Client)], but it isn't an IAccessLimitedPrincipal")]
    [InlineData("Host", "[SignedIn(Caller.Platform)] internal sealed record Staff(string Subject, IReadOnlySet<string> Access) : Principal(Subject), IAccessLimitedPrincipal { public IReadOnlySet<string> Access { get; } = new HashSet<string> { \"everything\" }; }",
        "Staff is marked [SignedIn(Caller.Platform)], but its Access isn't the positional parameter's own property")]
    [InlineData("Host", "[SignedIn(Caller.Platform)] internal sealed record Staff(string Subject, IReadOnlySet<string> Access) : Principal(Subject), IAccessLimitedPrincipal { IReadOnlySet<string> IAccessLimitedPrincipal.Access => new HashSet<string>(); }",
        "Staff is marked [SignedIn(Caller.Platform)], but its Access isn't the positional parameter's own property")]
    [InlineData("Host", "[SignedIn(Caller.Platform)] internal sealed record Staff : Principal, IAccessLimitedPrincipal { public Staff(string Subject, IReadOnlySet<string> Access) : base(Subject) { this.Access = new HashSet<string>(); } public IReadOnlySet<string> Access { get; } }",
        "Staff is marked [SignedIn(Caller.Platform)], but its Access isn't the positional parameter's own property")]
    [InlineData("Host", "[SignedIn(Caller.Platform)] public sealed record Staff(string Subject) : Principal(Subject);\n[SignedIn(Caller.Platform)] public sealed record Admin(string Subject) : Principal(Subject);",
        "Staff is marked [SignedIn(Caller.Platform)], but so is Admin, and a token is made one principal of each kind")]
    [InlineData("Composition", "[SignedIn(Caller.Client)] public sealed record Integration(string Tenant, string Subject, IReadOnlySet<string> Access) : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal { public string ScopeKey => Tenant; }",
        "Integration is marked [SignedIn(Caller.Client)], but it has no constructor taking the subject, the scope key and the access words")]
    [InlineData("Composition", "[SignedIn(Caller.Guest)] public sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IScopedPrincipal;",
        "Visitor is marked [SignedIn(Caller.Guest)], but it isn't an IGuestPrincipal. Fix: internal sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;")]
    [InlineData("Composition", "[SignedIn(Caller.Person)] public record Member(string Subject) : Principal(Subject), IMemberPrincipal;",
        "Member is marked [SignedIn(Caller.Person)], but it isn't a principal the mapping can make")]
    [InlineData("Composition", "[SignedIn(Caller.Staff)] public sealed record Operator(string Subject) : Principal(Subject), IMemberPrincipal { public override SubjectKind Kind => SubjectKind.Operator; }",
        "Operator is marked [SignedIn(Caller.Staff)], but it's an IMemberPrincipal, and staff hold no membership")]
    [InlineData("Composition", "[SignedIn(Caller.Staff)] public sealed record Operator(string Subject, IReadOnlySet<string> Access) : Principal(Subject), IAccessLimitedPrincipal { public override SubjectKind Kind => SubjectKind.Operator; }",
        "Operator is marked [SignedIn(Caller.Staff)], but it's an IAccessLimitedPrincipal")]
    [InlineData("Composition", "[SignedIn(Caller.Staff)] public sealed record Operator(string Subject) : Principal(Subject);",
        "Operator is marked [SignedIn(Caller.Staff)], but its Kind isn't SubjectKind.Operator, so what staff do would be recorded as a customer's, and kept in a drain of what customers did. "
        + "Fix: internal sealed record Operator(string Subject) : Principal(Subject) { public override SubjectKind Kind => SubjectKind.Operator; }")]
    [InlineData("Host", "[SignedIn(Caller.Staff)] public sealed record Operator(string Subject) : Principal(Subject) { public override SubjectKind Kind => SubjectKind.User; }",
        "Operator is marked [SignedIn(Caller.Staff)], but its Kind isn't SubjectKind.Operator")]
    [InlineData("Host", "[SignedIn(Caller.Staff)] public sealed record Operator(string Subject) : Principal(Subject) { public override SubjectKind Kind => System.DateTime.Now.Second > 1 ? SubjectKind.Operator : SubjectKind.User; }",
        "Operator is marked [SignedIn(Caller.Staff)], but its Kind isn't SubjectKind.Operator")]
    [InlineData("Composition", "[SignedIn(Caller.Person)] public sealed record Member(string Subject, string Session) : Principal(Subject), IMemberPrincipal;",
        "Member is marked [SignedIn(Caller.Person)], but it has no constructor taking the subject alone, (string Subject), or the subject and the session id, (string Subject, string SessionId)")]
    [InlineData("Composition", "[SignedIn(Caller.Guest)] public sealed record Visitor(string Subject) : Principal(Subject), IGuestPrincipal { public string ScopeKey => Subject; }",
        "Visitor is marked [SignedIn(Caller.Guest)], but it has no constructor taking the subject and the scope key, (string Subject, string ScopeKey), or the subject, the scope key and the session id")]
    [InlineData("Composition", "[SignedIn(Caller.Client)] public sealed record Integration(string Subject, string ScopeKey, IReadOnlySet<string> Access, string SessionId) : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal;",
        "Integration is marked [SignedIn(Caller.Client)], but it has no constructor taking the subject, the scope key and the access words, (string Subject, string ScopeKey, IReadOnlySet<string> Access), or the subject, the scope key, the access words and the holder, (string Subject, string ScopeKey, IReadOnlySet<string> Access, string Holder). Fix")]
    [InlineData("Composition", "[SignedIn(Caller.Delegate)] public sealed record Connector(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IMemberPrincipal, IScopedPrincipal, IAccessLimitedPrincipal;",
        "Connector is marked [SignedIn(Caller.Delegate)], but it isn't an IDelegatePrincipal. Fix: internal sealed record Connector(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal;")]
    [InlineData("Composition", "[SignedIn(Caller.Delegate)] public sealed record Connector(string Subject, string ScopeKey, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal { public string Client => \"\"; }",
        "Connector is marked [SignedIn(Caller.Delegate)], but it has no constructor taking the subject, the scope key, the client and the access words")]
    [InlineData("Composition", "[SignedIn(Caller.Delegate)] public sealed record Connector(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal { string IDelegatePrincipal.Client => \"someone-else\"; }",
        "Connector is marked [SignedIn(Caller.Delegate)], but its Client isn't the positional parameter's own property")]
    [InlineData("Composition", "[SignedIn(Caller.Delegate)] public sealed record Connector(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal { string IScopedPrincipal.ScopeKey => \"elsewhere\"; }",
        "Connector is marked [SignedIn(Caller.Delegate)], but its ScopeKey isn't the positional parameter's own property")]
    [InlineData("Composition", "[SignedIn(Caller.Delegate)] public sealed record Connector(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access, string SessionId) : Principal(Subject), IDelegatePrincipal;",
        "Connector is marked [SignedIn(Caller.Delegate)], but it has no constructor taking the subject, the scope key, the client and the access words, (string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access). Fix")]
    [InlineData("Composition", "[SignedIn(Caller.Staff)] public sealed record Operator(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal { public override SubjectKind Kind => SubjectKind.Operator; }",
        "Operator is marked [SignedIn(Caller.Staff)], but it's an IMemberPrincipal, and staff hold no membership")]
    [InlineData("Composition", "[SignedIn(Caller.ParentClient)] public sealed record OrgIntegration(string Subject, string ParentKey, IReadOnlySet<string> Access) : Principal(Subject), IAccessLimitedPrincipal;",
        "OrgIntegration is marked [SignedIn(Caller.ParentClient)], but it isn't an IParentScopedPrincipal. Fix: internal sealed record OrgIntegration(string Subject, string ParentKey, IReadOnlySet<string> Access) : Principal(Subject), IParentScopedPrincipal, IAccessLimitedPrincipal;")]
    [InlineData("Composition", "[SignedIn(Caller.ParentClient)] public sealed record OrgIntegration(string Subject, string ParentKey, IReadOnlySet<string> Access) : Principal(Subject), IParentScopedPrincipal, IAccessLimitedPrincipal { string IParentScopedPrincipal.ParentKey => \"another-org\"; }",
        "OrgIntegration is marked [SignedIn(Caller.ParentClient)], but its ParentKey isn't the positional parameter's own property, so it could hold the caller to another parent")]
    [InlineData("Composition", "[SignedIn(Caller.ParentClient)] public sealed record OrgIntegration(string Subject, string ParentKey, string ScopeKey, IReadOnlySet<string> Access) : Principal(Subject), IParentScopedPrincipal, IScopedPrincipal, IAccessLimitedPrincipal;",
        "OrgIntegration is marked [SignedIn(Caller.ParentClient)], but it's an IScopedPrincipal, and a parent's client is held to its parent's partitions")]
    [InlineData("Composition", "[SignedIn(Caller.ParentClient)] public sealed record OrgIntegration(string Subject, IReadOnlySet<string> Access) : Principal(Subject), IParentScopedPrincipal, IAccessLimitedPrincipal { public string ParentKey => \"org\"; }",
        "OrgIntegration is marked [SignedIn(Caller.ParentClient)], but it has no constructor taking the subject, the parent key and the access words, (string Subject, string ParentKey, IReadOnlySet<string> Access)")]
    [InlineData("Composition", "[SignedIn(Caller.ParentDelegate)] public sealed record OrgConnector(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IMemberPrincipal, IAccessLimitedPrincipal;",
        "OrgConnector is marked [SignedIn(Caller.ParentDelegate)], but it isn't an IParentDelegatePrincipal. Fix: internal sealed record OrgConnector(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal;")]
    [InlineData("Composition", "[SignedIn(Caller.ParentDelegate)] public sealed record OrgConnector(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal, IParentScopedPrincipal;",
        "OrgConnector is marked [SignedIn(Caller.ParentDelegate)], but it's an IParentScopedPrincipal, and a client a member consented to at a parent acts in each partition under it that a call names, held to their membership there")]
    [InlineData("Composition", "[SignedIn(Caller.ParentDelegate)] public sealed record OrgConnector(string Subject, string ParentKey, string Client, string ScopeKey, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal, IScopedPrincipal;",
        "OrgConnector is marked [SignedIn(Caller.ParentDelegate)], but it's an IScopedPrincipal")]
    [InlineData("Composition", "[SignedIn(Caller.ParentDelegate)] public sealed record OrgConnector(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal { string IParentDelegatePrincipal.ParentKey => \"another-org\"; }",
        "OrgConnector is marked [SignedIn(Caller.ParentDelegate)], but its ParentKey isn't the positional parameter's own property, so it could hold the caller to another parent")]
    [InlineData("Composition", "[SignedIn(Caller.ParentDelegate)] public sealed record OrgConnector(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal { string IParentDelegatePrincipal.Client => \"another\"; }",
        "OrgConnector is marked [SignedIn(Caller.ParentDelegate)], but its Client isn't the positional parameter's own property, so it could hold the caller to another client")]
    [InlineData("Composition", "[SignedIn(Caller.ParentDelegate)] public sealed record OrgConnector(string Subject, string ParentKey, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal { public string Client => \"\"; }",
        "OrgConnector is marked [SignedIn(Caller.ParentDelegate)], but it has no constructor taking the subject, the parent key, the client and the access words, (string Subject, string ParentKey, string Client, IReadOnlySet<string> Access)")]
    [InlineData("Composition", "[SignedIn(Caller.Delegate)] public sealed record Connector(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access, string ParentKey) : Principal(Subject), IDelegatePrincipal, IParentDelegatePrincipal;",
        "Connector is marked [SignedIn(Caller.Delegate)], but it's an IParentDelegatePrincipal, and a client a member consented to in a partition is held to that one partition")]
    [InlineData("Composition", "[SignedIn(Caller.StaffDelegate)] public sealed record StaffConnection(string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal;",
        "StaffConnection is marked [SignedIn(Caller.StaffDelegate)], but its Kind isn't SubjectKind.Operator, so what staff do would be recorded as a customer's, and kept in a drain of what customers did. "
        + "Fix: internal sealed record StaffConnection(string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal { public override SubjectKind Kind => SubjectKind.Operator; }")]
    [InlineData("Composition", "[SignedIn(Caller.StaffDelegate)] public sealed record StaffConnection(string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IAccessLimitedPrincipal { public override SubjectKind Kind => SubjectKind.Operator; }",
        "StaffConnection is marked [SignedIn(Caller.StaffDelegate)], but it isn't an IStaffDelegatePrincipal")]
    [InlineData("Composition", "[SignedIn(Caller.StaffDelegate)] public sealed record StaffConnection(string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal, IMemberPrincipal { public override SubjectKind Kind => SubjectKind.Operator; }",
        "StaffConnection is marked [SignedIn(Caller.StaffDelegate)], but it's an IMemberPrincipal, and a client staff connected holds no membership and no scope")]
    [InlineData("Composition", "[SignedIn(Caller.StaffDelegate)] public sealed record StaffConnection(string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal { public override SubjectKind Kind => SubjectKind.Operator; string IStaffDelegatePrincipal.Client => \"another\"; }",
        "StaffConnection is marked [SignedIn(Caller.StaffDelegate)], but its Client isn't the positional parameter's own property, so it could hold the caller to another client")]
    [InlineData("Composition", "[SignedIn(Caller.StaffDelegate)] public sealed record StaffConnection(string Subject, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal { public override SubjectKind Kind => SubjectKind.Operator; public string Client => \"\"; }",
        "StaffConnection is marked [SignedIn(Caller.StaffDelegate)], but it has no constructor taking the subject, the client and the access words, (string Subject, string Client, IReadOnlySet<string> Access)")]
    // A client's record held to the holder its key was issued for: the holder and the scope each the token's, or none is made.
    [InlineData("Composition", "[SignedIn(Caller.Client)] public sealed record Agent(string Subject, string ScopeKey, IReadOnlySet<string> Access, string Holder) : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal;",
        "Agent is marked [SignedIn(Caller.Client)], but it takes a Holder and isn't an IHeldPrincipal, so the dispatcher wouldn't hold its caller to the holder its key was issued for. "
        + "Fix: internal sealed record Agent(string Subject, string ScopeKey, IReadOnlySet<string> Access, string Holder) : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal, IHeldPrincipal;")]
    [InlineData("Composition", "[SignedIn(Caller.Client)] public sealed record Agent(string Subject, string ScopeKey, IReadOnlySet<string> Access) : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal, IHeldPrincipal { public string Holder => \"agent:1\"; }",
        "Agent is marked [SignedIn(Caller.Client)], but it's an IHeldPrincipal with no constructor taking the holder, so its holder isn't the one its key was issued for. "
        + "Fix: internal sealed record Agent(string Subject, string ScopeKey, IReadOnlySet<string> Access, string Holder)")]
    [InlineData("Composition", "[SignedIn(Caller.Client)] public sealed record Agent(string Subject, string ScopeKey, IReadOnlySet<string> Access, string Holder) : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal, IHeldPrincipal { string IHeldPrincipal.Holder => \"agent:1\"; }",
        "Agent is marked [SignedIn(Caller.Client)], but its Holder isn't the positional parameter's own property, so it could hold the caller to another holder than its credential carried")]
    [InlineData("Composition", "[SignedIn(Caller.Client)] public sealed record Agent(string Subject, string ScopeKey, IReadOnlySet<string> Access, string Holder) : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal, IHeldPrincipal { string IScopedPrincipal.ScopeKey => \"elsewhere\"; }",
        "Agent is marked [SignedIn(Caller.Client)], but its ScopeKey isn't the positional parameter's own property, so it could hold the caller to another scope")]
    [InlineData("Composition", "[SignedIn(Caller.Person)] public sealed record Member(string Subject) : Principal(Subject), IMemberPrincipal, IHeldPrincipal { public string Holder => \"agent:1\"; }",
        "Member is marked [SignedIn(Caller.Person)], but it's an IHeldPrincipal, and only a key's client is issued for a holder")]
    [InlineData("Composition", "[SignedIn(Caller.Guest)] public sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal, IHeldPrincipal { public string Holder => \"agent:1\"; }",
        "Visitor is marked [SignedIn(Caller.Guest)], but it's an IHeldPrincipal, and only a key's client is issued for a holder")]
    public async Task A_record_marked_where_or_as_the_mapping_cant_make_it_is_refused(string role, string code, string saying)
    {
        var output = await Compile(role, code);

        Assert.Contains(output.Errors, e => e.Id == "LEVEE044" && e.GetMessage(CultureInfo.InvariantCulture).StartsWith(saying, StringComparison.Ordinal));
        Assert.DoesNotContain(output.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.SignIn.g.cs", StringComparison.Ordinal) && t.ToString().Contains("Staff", StringComparison.Ordinal));
    }
}

/// <summary>Guests declared only where the app has a guest's principal for their tokens to become (LEVEE178).</summary>
public sealed class GuestRecordTests
{
    // Levee.Identity's declaration by its name alone, as the rule knows it.
    private const string Identity = """
        namespace Levee.Identity
        {
            public sealed record GuestPromotion(string Partition, string Member);
            public sealed class SignInMethods { public SignInMethods Guests<T>(System.Func<GuestPromotion, T> promote) => this; }
        }
        """;

    private const string Declares = """
        namespace App
        {
            public static class SignIn { public static void Compose(Levee.Identity.SignInMethods m) => m.Guests(p => p.Member); }
        }
        """;

    internal const string Person = "[SignedIn(Caller.Person)] internal sealed record Member(string Subject) : Principal(Subject), IMemberPrincipal;";

    private const string Guest = "[SignedIn(Caller.Guest)] internal sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;";

    internal const string Unmarked = "internal sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;";

    // A mapping of the app's own in its Composition, which makes the guest itself.
    private const string Helper = "internal static class Callers { public static Principal? Of(System.Security.Claims.ClaimsPrincipal user) => "
        + "user.FindFirst(\"levee_caller\")?.Value == \"guest\" ? new Visitor(user.FindFirst(\"sub\")!.Value, user.FindFirst(\"sub\")!.Value) : null; "
        + "public static System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Mapping => Of; "
        + "public static bool TryGuest(System.Security.Claims.ClaimsPrincipal user, out Principal? guest) { guest = Of(user); return guest is not null; } }";

    /// <summary>The Host's mapping, the generated one alone, as the docs' Host maps /ops and MCP.</summary>
    internal const string Maps = "public static class Map\n{\n"
        + "    public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Ops = user => global::Levee.Generated.LeveeSignIn.Principal(user);\n"
        + "    public static readonly System.Func<System.Security.Claims.ClaimsPrincipal?, System.Threading.Tasks.ValueTask<Principal?>> Mcp = "
        + "user => System.Threading.Tasks.ValueTask.FromResult(user is { } signedIn ? global::Levee.Generated.LeveeSignIn.Principal(signedIn) : null);\n}";

    internal static Task<Probe.Output> Compile(string role, string code, string assembly, params MetadataReference[] references) =>
        Probe.CompileAsync(role, "using System.Collections.Generic;\nusing Levee;\n" + Identity + "\nnamespace App\n{\n" + code + "\n}\n" + Declares, assembly,
            [GeneratorTests.Levee, .. references]);

    /// <summary>The Composition as a Host compiles against it: its reference assembly, internal types kept and nothing else.</summary>
    internal static async Task<MetadataReference> CompositionAsync(string code)
    {
        var composition = await Probe.CompileAsync("Composition", "using System.Collections.Generic;\nusing Levee;\n"
            + "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"App.Host\")]\n[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"App.Tests\")]\n"
            + "namespace App.Records\n{\n" + code + "\n}", "App.Composition",
            GeneratorTests.Levee);
        Assert.DoesNotContain(composition.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal) || e.Id.StartsWith("LEVEE", StringComparison.Ordinal));
        return ReferenceAssembly(composition);
    }

    internal static PortableExecutableReference ReferenceAssembly(Probe.Output project)
    {
        using var image = new MemoryStream();
        var emitted = project.Compilation.Emit(image, options: new Microsoft.CodeAnalysis.Emit.EmitOptions(metadataOnly: true, includePrivateMembers: false));
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    [Fact]
    public async Task Guests_declared_beside_a_Composition_that_marks_no_guest_are_refused()
    {
        var output = await Compile("Host", "", "App.Host", await CompositionAsync(Person));

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE178");
        Assert.Equal("The Host's sign-in declares guests (o.SignIn.Guests), and none of the app's [SignedIn] records is a guest's, so the mapping makes a guest's token no caller: "
            + "every call a guest makes is answered 401. Fix: mark the guest's record in App.Composition, beside the app's other [SignedIn] records, "
            + "[SignedIn(Caller.Guest)] internal sealed record <YourGuest>(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal; (dotnet levee explain LEVEE178)",
            error.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal("Guests", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    [Theory]
    [InlineData("Host", Person, "App.Host, beside the app's other [SignedIn] records, [SignedIn(Caller.Guest)] public sealed record")]
    [InlineData("PipelineTest", Person, "App.PipelineTest, beside the app's other [SignedIn] records, [SignedIn(Caller.Guest)] public sealed record")]
    // A guest's record left unmarked, and made nowhere: the mapping still has no guest.
    [InlineData("Host", Person + "\npublic sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;",
        "Visitor, the app's IGuestPrincipal in App.Host, isn't marked [SignedIn(Caller.Guest)]")]
    public async Task Guests_declared_where_the_app_has_no_guests_principal_are_refused(string role, string code, string fix)
    {
        var output = await Compile(role, code, $"App.{role}");

        Assert.Contains(fix, Assert.Single(output.Errors, e => e.Id == "LEVEE178").GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    // Marked in the Composition the Host references, read from its reference assembly.
    [InlineData(Person + "\n" + Guest, "")]
    // Marked by the Host itself, where it has no Composition's.
    [InlineData(null, Person + "\n" + Guest)]
    // A guest's principal the Host makes in its own mapping, beside the generated one for the rest.
    [InlineData(Person, "public sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;\n"
        + "public static class Callers { public static Principal? Of(System.Security.Claims.ClaimsPrincipal user) => user.FindFirst(\"levee_caller\")?.Value == \"guest\" "
        + "? new Visitor(user.FindFirst(\"sub\")!.Value, user.FindFirst(\"sub\")!.Value) : global::Levee.Generated.LeveeSignIn.Principal(user); }")]
    // The same, made by a factory.
    [InlineData(Person, "public sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;\n"
        + "public static class Callers { public static Principal? Of(System.IServiceProvider services, string subject) => Make<Visitor>(services, subject); "
        + "private static T Make<T>(System.IServiceProvider services, string subject) => (T)System.Activator.CreateInstance(typeof(T), subject, subject)!; }")]
    // The same, by a closed generic factory whose method answers Principal.
    [InlineData(Person, "public sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;\n"
        + "public static class Factory<T> where T : Principal { public static Principal Make(string subject) => (T)System.Activator.CreateInstance(typeof(T), subject, subject)!; }\n"
        + "public static class Callers { public static Principal Of(string subject) => Factory<Visitor>.Make(subject); }")]
    // The same, by typeof.
    [InlineData(Person, "public sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;\n"
        + "public static class Callers { public static Principal Of(string subject) => (Principal)System.Activator.CreateInstance(typeof(Visitor), subject, subject)!; }")]
    // The same, by with.
    [InlineData(Person, "public sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;\n"
        + "public static class Callers { public static Principal Of(Visitor seed, string subject) => seed with { ScopeKey = subject }; }")]
    // An unmarked guest's principal in the Composition, and no mapping in the Host: it's composed where the build can't see.
    [InlineData(Person + "\n" + Unmarked, "")]
    // The same, the Host's mapping one of the Composition's, whose code the build can't see.
    [InlineData(Person + "\n" + Unmarked + "\n" + Helper, "public static class Map { public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Callers = "
        + "user => App.Records.Callers.Of(user); }")]
    // The same, the guest handed back through an out parameter beside the generated mapping for the rest.
    [InlineData(Person + "\n" + Unmarked + "\n" + Helper, "public static class Map { public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Callers = "
        + "user => App.Records.Callers.TryGuest(user, out var guest) ? guest : global::Levee.Generated.LeveeSignIn.Principal(user); }")]
    // The same, the guest read from what isn't a principal, set by the app's own code the build can't see.
    [InlineData(Person + "\n" + Unmarked, "public static class Map { public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Callers = "
        + "user => System.AppContext.GetData(\"guest\") as Principal ?? global::Levee.Generated.LeveeSignIn.Principal(user); }")]
    // The same, matched by a pattern.
    [InlineData(Person + "\n" + Unmarked, "public static class Map { public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Callers = "
        + "user => System.AppContext.GetData(\"guest\") is Principal guest ? guest : global::Levee.Generated.LeveeSignIn.Principal(user); }")]
    [InlineData(Person + "\n" + Unmarked, "public static class Map { public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Callers = "
        + "user => System.AppContext.GetData(\"guest\") switch { Principal guest => guest, _ => global::Levee.Generated.LeveeSignIn.Principal(user) }; }")]
    // The same, the mapping read from the Composition whole.
    [InlineData(Person + "\n" + Unmarked + "\n" + Helper, "public static class Map { public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Callers = "
        + "App.Records.Callers.Mapping; }")]
    public async Task Guests_declared_where_the_app_has_a_guests_principal_are_not(string? composition, string host)
    {
        var output = await Compile("Host", host, "App.Host", composition is null ? [] : [await CompositionAsync(composition)]);

        Assert.DoesNotContain(output.Errors, e => e.Id is "LEVEE178" or "LEVEE044" || e.Id.StartsWith("CS", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Guests_declared_where_the_Compositions_guest_record_is_unmarked_and_the_mapping_is_generated_are_refused()
    {
        var output = await Compile("Host", Maps, "App.Host", await CompositionAsync(Person + "\n" + Unmarked));

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE178");
        Assert.Equal("The Host's sign-in declares guests (o.SignIn.Guests), and Visitor, the app's IGuestPrincipal in App.Composition, isn't marked [SignedIn(Caller.Guest)], "
            + "so the mapping makes a guest's token no caller: every call a guest makes is answered 401. "
            + "Fix: mark it where it is, as the app's other [SignedIn] records are, [SignedIn(Caller.Guest)] on Visitor (dotnet levee explain LEVEE178)",
            error.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal("Guests", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    [Theory]
    // A method of the Composition's answering a principal, outside any mapping, makes no guest a caller.
    [InlineData(Maps + "\npublic static class Elsewhere { public static Principal? Of(System.Security.Claims.ClaimsPrincipal user) => App.Records.Callers.Of(user); }")]
    // A delegate answering a principal that reaches none of the app's code is no mapping.
    [InlineData(Maps + "\npublic static class Other { public static readonly System.Func<Principal> Anyone = () => new AnonymousPrincipal(); }")]
    // The same, made in a method of the project's own, followed into.
    [InlineData(Maps + "\npublic static class Other { private static Principal Anonymous() => new AnonymousPrincipal(); public static readonly System.Func<Principal> Factory = Anonymous; }")]
    // A mapping that calls the generated one and nothing else, a null for no one.
    [InlineData("public static class Map { public static readonly System.Func<System.Security.Claims.ClaimsPrincipal?, Principal?> Ops = "
        + "user => user is null ? null : global::Levee.Generated.LeveeSignIn.Principal(user); }")]
    public async Task A_mapping_that_is_the_generated_one_alone_doesnt_make_the_unmarked_record_a_caller(string host)
    {
        var output = await Compile("Host", host, "App.Host", await CompositionAsync(Person + "\n" + Unmarked + "\n" + Helper));

        Assert.Contains("[SignedIn(Caller.Guest)] on Visitor", Assert.Single(output.Errors, e => e.Id == "LEVEE178").GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unmarked_guest_record_outside_where_the_others_are_is_told_to_move_there()
    {
        var output = await Compile("Host", "public sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;", "App.Host",
            await CompositionAsync(Person));

        Assert.EndsWith("Visitor, the app's IGuestPrincipal in App.Host, isn't marked [SignedIn(Caller.Guest)], so the mapping makes a guest's token no caller: "
            + "every call a guest makes is answered 401. Fix: move it into App.Composition, beside the app's other [SignedIn] records (one assembly marks them all), "
            + "internal, and mark it [SignedIn(Caller.Guest)] (dotnet levee explain LEVEE178)",
            Assert.Single(output.Errors, e => e.Id == "LEVEE178").GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    // A test that maps the generated way itself is judged as its Host would be.
    [InlineData(Maps, true)]
    // One that maps nothing of its own uses its Host's, which the build can't see.
    [InlineData("", false)]
    public async Task A_test_beside_a_Composition_whose_guest_record_is_unmarked_is_judged_by_its_own_mapping(string code, bool refused)
    {
        var composition = await CompositionAsync(Person + "\n" + Unmarked);
        var host = await Probe.CompileAsync("Host", "using Levee;\nnamespace App.Host\n{\npublic static class Program { }\n}", "App.Host", GeneratorTests.Levee, composition);

        var output = await Compile("PipelineTest", code, "App.Tests", composition, ReferenceAssembly(host));

        Assert.Equal(refused, output.Errors.Any(e => e.Id == "LEVEE178"));
    }

    // A fixture of the tests' own, shared from TestSupport, that maps a guest's token by hand to a guest it makes.
    private const string Support = "public sealed record Visitor(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;\n"
        + "public static class SupportCallers { public static Principal? Of(System.Security.Claims.ClaimsPrincipal user) => user.FindFirst(\"levee_caller\")?.Value == \"guest\" "
        + "? new Visitor(user.FindFirst(\"sub\")!.Value, user.FindFirst(\"sub\")!.Value) : null; }";

    [Theory]
    // The fixture's mapper passed whole, as to MapLeveeOperations.
    [InlineData("public static class Map { public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Ops = App.Support.SupportCallers.Of; }",
        false)]
    // The same, called from a mapping beside the generated one.
    [InlineData("public static class Map { public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Ops = "
        + "user => App.Support.SupportCallers.Of(user) ?? global::Levee.Generated.LeveeSignIn.Principal(user); }", false)]
    // The fixture's mapper passed whole beside a mapping that's the generated one: the fixture's may make its guest.
    [InlineData(Maps + "\npublic static class Fixture { public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Ops = "
        + "App.Support.SupportCallers.Of; }", false)]
    // A test whose mapping is the generated one alone can't make the fixture's guest a caller.
    [InlineData(Maps, true)]
    public async Task A_test_mapping_by_a_TestSupport_fixture_is_judged_by_it(string code, bool refused)
    {
        var composition = await CompositionAsync(Person);
        var support = await Probe.CompileAsync("TestSupport", "using Levee;\nnamespace App.Support\n{\n" + Support + "\n}", "App.TestSupport",
            GeneratorTests.Levee, composition);
        Assert.DoesNotContain(support.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));

        var output = await Compile("PipelineTest", code, "App.Tests", composition, ReferenceAssembly(support));

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Errors.Any(e => e.Id == "LEVEE178"));
    }

    [Fact]
    public async Task A_test_mapping_by_its_Hosts_generated_mapping_of_its_own_namespace_is_judged()
    {
        var host = await Probe.CompileAsync("Host", "using Levee;\n[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"App.Tests\")]\nnamespace App.Host\n{\n"
            + Person + "\n" + Unmarked + "\n}", "App.Host", GeneratorTests.Levee);

        var output = await Compile("PipelineTest", "public static class Map { public static readonly System.Func<System.Security.Claims.ClaimsPrincipal, Principal?> Ops = "
            + "user => global::Levee.Generated.Own_App_Host.LeveeSignIn.Principal(user); }", "App.Tests", ReferenceAssembly(host));

        Assert.Contains("Visitor, the app's IGuestPrincipal in App.Host", Assert.Single(output.Errors, e => e.Id == "LEVEE178").GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    [Theory]
    // No record marked: the app maps its tokens by hand, which the build doesn't judge.
    [InlineData("Host", "")]
    // A Composition sees neither its Host's records nor its mapping.
    [InlineData("Composition", Person)]
    public async Task Guests_declared_where_the_build_cant_see_the_mapping_are_not_judged(string role, string code)
    {
        var output = await Compile(role, code, $"App.{role}");

        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE178");
    }

    [Theory]
    // The Host marks its own beside a Composition that marks none: they go where the others are, never where LEVEE044 would refuse them.
    [InlineData("Host", "Host", "App.Host, beside the app's other [SignedIn] records, [SignedIn(Caller.Guest)] public sealed record")]
    // A test composing a Host whose records are its own: the Host's.
    [InlineData("PipelineTest", "Host", "App.Host, beside the app's other [SignedIn] records, [SignedIn(Caller.Guest)] public sealed record")]
    public async Task The_fix_names_the_assembly_that_marks_the_others(string role, string marks, string fix)
    {
        var composition = await CompositionAsync("internal sealed record Nobody(string Subject) : Principal(Subject);");
        var host = await Probe.CompileAsync("Host", "using Levee;\nnamespace App.Host\n{\n" + Person + "\n}", "App.Host", GeneratorTests.Levee, composition);
        var output = role == marks
            ? await Compile(role, Person, "App.Host", composition)
            : await Compile(role, "", "App.Tests", composition, ReferenceAssembly(host));

        Assert.Contains(fix, Assert.Single(output.Errors, e => e.Id == "LEVEE178").GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_test_composing_a_Host_whose_records_mark_a_guest_is_not_refused()
    {
        var host = await Probe.CompileAsync("Host", "using Levee;\nnamespace App.Host\n{\n" + Person + "\n" + Guest + "\n}", "App.Host", GeneratorTests.Levee);
        var output = await Compile("PipelineTest", "", "App.Tests", ReferenceAssembly(host));

        Assert.DoesNotContain(output.Errors, e => e.Id == "LEVEE178");
    }

    [Fact]
    public async Task A_guests_record_with_guests_turned_off_is_not_refused()
    {
        var output = await Probe.CompileAsync("Host", "using Levee;\n" + Identity + "\nnamespace App\n{\n" + Person + "\n" + Guest + "\n}", "App.Host", GeneratorTests.Levee);

        Assert.DoesNotContain(output.Errors, e => e.Id is "LEVEE178" || e.Id.StartsWith("CS", StringComparison.Ordinal));
    }
}
