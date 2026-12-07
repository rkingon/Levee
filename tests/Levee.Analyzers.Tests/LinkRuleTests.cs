using System.Globalization;

namespace Levee.Analyzers.Tests;

/// <summary>
/// LEVEE045: a Host sends no operation carrying a secret as a principal it makes there, unless the operation is the sign-in
/// that establishes who its caller is.
/// </summary>
public sealed class LinkRuleTests
{
    private const string Contracts = """
        [Operation("notes.shared", "link")]
        public sealed record OpenSharedNote([property: Secret] string Token) : IOperation<string>;

        [Operation("notes.shared_by_link", "link")]
        public sealed record OpenNote(string Note) : IOperation<string>;

        public sealed record Proof([property: Secret] string Code);

        [Operation("sessions.code", "anyone", Internal = true, Unscoped = true, SignsIn = true)]
        public sealed record SignInByCode(string Address, Proof Proof) : IOperation<string>;

        [SignedIn(Caller.Person)] public sealed record Member(string Subject) : Principal(Subject), IMemberPrincipal;
        """;

    private static Task<Probe.Output> Compile(string role, string code) =>
        Probe.CompileAsync(role, "using System.Threading;\nusing System.Threading.Tasks;\nusing Levee;\nnamespace App\n{\n" + Contracts + "\n" + code + "\n}", $"App.{role}",
            GeneratorTests.Levee);

    [Theory]
    [InlineData("""
        public static class Links
        {
            public static Task<Result<string>> Open(Dispatcher dispatcher, string token, CancellationToken ct) =>
                dispatcher.SendAsync(new OpenSharedNote(token), new SystemPrincipal("links"), ct);
        }
        """, "Links.Open", "OpenSharedNote", "Token", "SystemPrincipal")]
    [InlineData("""
        public static class Links
        {
            public static async Task<string> Open(Dispatcher dispatcher, string token, CancellationToken ct)
            {
                var anyone = new AnonymousPrincipal();
                var opened = await dispatcher.SendAsync(new OpenSharedNote(token), anyone, ct);
                return opened.IsSuccess ? opened.Value : "";
            }
        }
        """, "Links.Open", "OpenSharedNote", "Token", "AnonymousPrincipal")]
    [InlineData("""
        public static class Links
        {
            private static readonly SystemPrincipal Platform = new("links");

            public static Task<Result<string>> Open(Dispatcher dispatcher, string token, CancellationToken ct) =>
                dispatcher.SendAsync(new OpenSharedNote(token), Platform, ct);
        }
        """, "Links.Open", "OpenSharedNote", "Token", "SystemPrincipal")]
    [InlineData("""
        public static class Links
        {
            public static SystemPrincipal Platform { get; } = new SystemPrincipal("links");

            public static Task<Result<string>> Open(Dispatcher dispatcher, string token, CancellationToken ct) =>
                dispatcher.SendAsync(new OpenSharedNote(token), Platform, ct);
        }
        """, "Links.Open", "OpenSharedNote", "Token", "SystemPrincipal")]
    [InlineData("""
        public static class Links
        {
            public static async Task<string> Open(Dispatcher dispatcher, Principal caller, string token, CancellationToken ct)
            {
                var who = caller;
                who = new SystemPrincipal("links");
                var opened = await dispatcher.SendAsync(new OpenSharedNote(token), who, ct);
                return opened.IsSuccess ? opened.Value : "";
            }
        }
        """, "Links.Open", "OpenSharedNote", "Token", "SystemPrincipal")]
    [InlineData("""
        public static class Links
        {
            public static Task<Result<string>> Open(Dispatcher dispatcher, SystemPrincipal platform, string token, CancellationToken ct) =>
                dispatcher.SendAsync(new OpenSharedNote(token), platform with { Subject = "links" }, ct);
        }
        """, "Links.Open", "OpenSharedNote", "Token", "SystemPrincipal")]
    // Made, then overwritten by the authenticated principal only on a branch the send isn't in.
    [InlineData("""
        public static class Links
        {
            public static async Task<string> Open(Dispatcher dispatcher, System.Security.Claims.ClaimsPrincipal user, bool signedIn, string token, CancellationToken ct)
            {
                Principal who = new SystemPrincipal("links");
                if (signedIn)
                {
                    who = Levee.Generated.LeveeSignIn.Principal(user)!;
                }
                var opened = await dispatcher.SendAsync(new OpenSharedNote(token), who, ct);
                return opened.IsSuccess ? opened.Value : "";
            }
        }
        """, "Links.Open", "OpenSharedNote", "Token", "SystemPrincipal")]
    public async Task A_Host_sending_a_secret_as_a_principal_it_made_is_refused(string code, string where, string operation, string secret, string principal)
    {
        var output = await Compile("Host", code);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE045");
        Assert.StartsWith($"{where} sends {operation}, whose input carries a secret ({secret}), as {principal}, a principal it makes there",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    // The principal the app's authentication made from the request's token.
    [InlineData("""
        public static class Links
        {
            public static Task<Result<string>> Open(Dispatcher dispatcher, System.Security.Claims.ClaimsPrincipal user, string token, CancellationToken ct) =>
                dispatcher.SendAsync(new OpenSharedNote(token), Levee.Generated.LeveeSignIn.Principal(user)!, ct);
        }
        """, "Host")]
    // A principal handed in.
    [InlineData("""
        public static class Links
        {
            public static Task<Result<string>> Open(Dispatcher dispatcher, Principal caller, string token, CancellationToken ct) =>
                dispatcher.SendAsync(new OpenSharedNote(token), caller, ct);
        }
        """, "Host")]
    // The sign-in itself, marked so.
    [InlineData("""
        public static class SignIn
        {
            public static Task<Result<string>> ByCode(Dispatcher dispatcher, string address, string code, CancellationToken ct) =>
                dispatcher.SendAsync(new SignInByCode(address, new Proof(code)), new AnonymousPrincipal(), ct);
        }
        """, "Host")]
    // No secret in the input.
    [InlineData("""
        public static class Links
        {
            public static Task<Result<string>> Open(Dispatcher dispatcher, string note, CancellationToken ct) =>
                dispatcher.SendAsync(new OpenNote(note), new SystemPrincipal("links"), ct);
        }
        """, "Host")]
    // Where the app composes but isn't a Host: LEVEE021 and the roles hold it there.
    [InlineData("""
        public static class Links
        {
            public static Task<Result<string>> Open(Dispatcher dispatcher, string token, CancellationToken ct) =>
                dispatcher.SendAsync(new OpenSharedNote(token), new SystemPrincipal("links"), ct);
        }
        """, "Composition")]
    // A principal made, then the authenticated one on the send's own path; and one made only after the send.
    [InlineData("""
        public static class Links
        {
            public static async Task<string> Open(Dispatcher dispatcher, System.Security.Claims.ClaimsPrincipal user, string token, CancellationToken ct)
            {
                Principal who = new AnonymousPrincipal();
                who = Levee.Generated.LeveeSignIn.Principal(user)!;
                var opened = await dispatcher.SendAsync(new OpenSharedNote(token), who, ct);
                who = new SystemPrincipal("after");
                return opened.IsSuccess ? opened.Value + who.Subject : "";
            }
        }
        """, "Host")]
    // Made only inside a local function that's never called.
    [InlineData("""
        public static class Links
        {
            public static async Task<string> Open(Dispatcher dispatcher, Principal caller, string token, CancellationToken ct)
            {
                var who = caller;
                void Unused() => who = new SystemPrincipal("never");
                var opened = await dispatcher.SendAsync(new OpenSharedNote(token), who, ct);
                return opened.IsSuccess ? opened.Value : "";
            }
        }
        """, "Host")]
    // Made only on a branch that leaves before the send.
    [InlineData("""
        public static class Links
        {
            public static async Task<string> Open(Dispatcher dispatcher, Principal caller, bool refused, string token, CancellationToken ct)
            {
                var who = caller;
                if (refused)
                {
                    who = new AnonymousPrincipal();
                    return who.Subject;
                }
                var opened = await dispatcher.SendAsync(new OpenSharedNote(token), who, ct);
                return opened.IsSuccess ? opened.Value : "";
            }
        }
        """, "Host")]
    // Made on the other arm of the branch the send is in.
    [InlineData("""
        public static class Links
        {
            public static async Task<string> Open(Dispatcher dispatcher, Principal caller, bool anyone, string token, CancellationToken ct)
            {
                var who = caller;
                if (anyone)
                {
                    who = new AnonymousPrincipal();
                }
                else
                {
                    var opened = await dispatcher.SendAsync(new OpenSharedNote(token), who, ct);
                    return opened.IsSuccess ? opened.Value : "";
                }
                return who.Subject;
            }
        }
        """, "Host")]
    public async Task A_principal_the_app_authenticated_a_sign_in_or_no_secret_is_not(string code, string role)
    {
        var output = await Compile(role, code);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal) || e.Id == "LEVEE045");
    }

    [Fact]
    public async Task A_secret_nested_in_a_Contracts_assembly_is_read_from_its_reference()
    {
        var contracts = await Probe.CompileAsync("Contracts", "using Levee;\nnamespace App.Contracts\n{\npublic sealed record Proof([property: Secret] string Token);\n"
            + "[Operation(\"notes.shared\", \"link\")] public sealed record OpenSharedNote(string Note, Proof Proof) : IOperation<string>;\n}", "App.Contracts", GeneratorTests.Levee);
        Assert.DoesNotContain(contracts.Errors, e => e.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && !e.Id.StartsWith("LEVEE1", StringComparison.Ordinal));

        var output = await Probe.CompileAsync("Host", """
            using System.Threading;
            using System.Threading.Tasks;
            using Levee;
            using App.Contracts;
            namespace App
            {
                public static class Links
                {
                    public static Task<Result<string>> Open(Dispatcher dispatcher, string note, string token, CancellationToken ct) =>
                        dispatcher.SendAsync(new OpenSharedNote(note, new Proof(token)), new AnonymousPrincipal(), ct);
                }
            }
            """, "App.Host", GeneratorTests.Levee, contracts.Compilation.ToMetadataReference());

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE045");
        Assert.StartsWith("Links.Open sends OpenSharedNote, whose input carries a secret (Proof.Token), as AnonymousPrincipal, a principal it makes there",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
