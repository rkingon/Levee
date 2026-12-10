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
        """;

    [Fact]
    public async Task Each_kind_marked_once_where_the_app_composes_is_mapped_from_the_token()
    {
        var output = await Compile("Composition", Records);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal) || e.Id == "LEVEE044");
        var mapping = Assert.Single(output.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.SignIn.g.cs", StringComparison.Ordinal)).ToString();
        Assert.Contains("public static class LeveeSignIn", mapping, StringComparison.Ordinal);
        Assert.Contains("\"person\" when !user.HasClaim(c => c.Type == \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && !user.HasClaim(c => c.Type == \"levee_access\") => new global::App.Member(Subject: subject),", mapping, StringComparison.Ordinal);
        Assert.Contains("\"client\" when scope is not null && !Several(user, \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && Access(user) is { } access => new global::App.Integration(Subject: subject, ScopeKey: scope, Access: access),", mapping, StringComparison.Ordinal);
        Assert.Contains("\"platform\" when !user.HasClaim(c => c.Type == \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && Access(user) is { } access => new global::App.Staff(Subject: subject, Access: access),", mapping, StringComparison.Ordinal);
        // A guest's scope is its own subject, or the token is no one's; a guest is no credential's, so it carries no access words.
        Assert.Contains("\"guest\" when scope == subject && !Several(user, \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && !user.HasClaim(c => c.Type == \"levee_access\") => new global::App.Visitor(Subject: subject, ScopeKey: scope),", mapping, StringComparison.Ordinal);
        // A delegate: its member, the partition and the words they consented to, and the client acting, each once.
        Assert.Contains("\"delegate\" when scope is not null && !Several(user, \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && Single(user, \"levee_client\") is { } client && Access(user) is { } access => new global::App.Connector(Subject: subject, ScopeKey: scope, Client: client, Access: access),", mapping, StringComparison.Ordinal);
        // An organization's client: its parent once, no scope key, and its words.
        Assert.Contains("\"parent_client\" when !user.HasClaim(c => c.Type == \"levee_scope\") && Single(user, \"levee_parent\") is { } parent && Access(user) is { } access => new global::App.OrgIntegration(Subject: subject, ParentKey: parent, Access: access),", mapping, StringComparison.Ordinal);
        Assert.Contains("_ => null,", mapping, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public override SubjectKind Kind => SubjectKind.Operator;")]
    [InlineData("public override SubjectKind Kind { get => SubjectKind.Operator; }")]
    [InlineData("public override SubjectKind Kind { get { return SubjectKind.Operator; } }")]
    public async Task Staff_and_a_session_id_are_mapped_from_the_token(string kind)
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
        Assert.Contains("\"person\" when !user.HasClaim(c => c.Type == \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && !user.HasClaim(c => c.Type == \"levee_access\") && Single(user, \"sid\") is { } session => new global::App.Member(Subject: subject, SessionId: session),", mapping, StringComparison.Ordinal);
        Assert.Contains("\"guest\" when scope == subject && !Several(user, \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && !user.HasClaim(c => c.Type == \"levee_access\") && Single(user, \"sid\") is { } session => new global::App.Visitor(Subject: subject, ScopeKey: scope, SessionId: session),", mapping, StringComparison.Ordinal);
        Assert.Contains("\"staff\" when !user.HasClaim(c => c.Type == \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && !user.HasClaim(c => c.Type == \"levee_access\") => new global::App.Operator(Subject: subject),", mapping, StringComparison.Ordinal);
        // Beside staff, a delegate is mapped as before: no session id, its session the member's consent.
        Assert.Contains("\"delegate\" when scope is not null && !Several(user, \"levee_scope\") && !user.HasClaim(c => c.Type == \"levee_parent\") && Single(user, \"levee_client\") is { } client && Access(user) is { } access => new global::App.Connector(Subject: subject, ScopeKey: scope, Client: client, Access: access),", mapping, StringComparison.Ordinal);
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
        "Integration is marked [SignedIn(Caller.Client)], but it has no constructor taking the subject, the scope key and the access words, (string Subject, string ScopeKey, IReadOnlySet<string> Access). Fix")]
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
    public async Task A_record_marked_where_or_as_the_mapping_cant_make_it_is_refused(string role, string code, string saying)
    {
        var output = await Compile(role, code);

        Assert.Contains(output.Errors, e => e.Id == "LEVEE044" && e.GetMessage(CultureInfo.InvariantCulture).StartsWith(saying, StringComparison.Ordinal));
        Assert.DoesNotContain(output.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.SignIn.g.cs", StringComparison.Ordinal) && t.ToString().Contains("Staff", StringComparison.Ordinal));
    }
}
