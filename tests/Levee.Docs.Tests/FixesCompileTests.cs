using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Levee.Docs.Tests;

/// <summary>
/// What a Fix or a Shape tells an app to write compiles. Each piece of C# a rule, a startup or run-time check, or a Brief
/// writes is compiled against Levee's real types: a Host's composition (<c>builder.AddLeveeHost(...)</c>, <c>app.MapLeveeHost()</c>,
/// as Levee's generator writes them for a Host serving every Host side), the app's registration (<c>AddLeveeOperations</c>,
/// <c>AddLevee</c>), the owner's SQL (<c>LeveeSchema.*</c>) and a test's database (<c>LeveePostgresOptions</c>). A placeholder is
/// the app's to fill and compiles as the app's would; nothing else is spared. A string where a type is asked, a member that
/// isn't there, or a literal "..." fails here, never in an app.
/// </summary>
public sealed partial class FixesCompileTests
{
    /// <summary>
    /// The arguments a message whose code holds a format item is raised with, as one of its raisers gives them; a message
    /// holding one not given here is rendered with "Arg" in its place, which fails where it's code, so a new templated Fix
    /// says its own.
    /// </summary>
    private static readonly Dictionary<string, object[][]> Raised = new(StringComparer.Ordinal)
    {
        ["LEVEE280"] = [["AddGoogle", "AddGoogle(<YourConfigureOptions>)"], ["AddOAuth", "AddOAuth(\"acme\", \"Acme\", <YourConfigureOptions>)"]],
        ["IdentityPathChecks.NotAPath"] = [["Authorize", "\"authorize\"", "a path starts with /", "/connect/authorize"], ["Pages.Login", "\"login\"", "a path starts with /", "unset"]],
        ["IdentityPathChecks.Overlapping"] = [["o.Paths.Authorize", "/connect", "o.Paths.Token", "/connect/token"], ["o.Paths.Pages.Login", "/login", "o.Paths.Account", "/"]],
        ["IdentityPathChecks.Shared"] = [["Operations", "/ops", "o.Paths.Account", "/ops"]],
        ["IdentityPathChecks.SharedMoved"] = [["o.Paths.Account", "/ops", "Operations", "/ops"]],
        ["IdentityPathChecks.Taken"] = [["Paths.Token", "/connect/token", "the app's /connect/token"]],
        ["HostPaths.NotAPath"] = [["Operations", "\"ops\"", "a path starts with /", "/ops"]],
        ["HostPaths.Overlapping"] = [["Operations", "/ops", "Live", "/ops/live"]],
        ["HostPaths.Taken"] = [["Operations", "/ops", "the app's /ops"]],
        ["SignInChecks.VouchUnoffered"] = [["google"]],
        ["SignInChecks.NewUnoffered"] = [["google"]],
        ["WebhookChecks.RootUnnamed"] = [["/webhooks/acme/{connection}", "AcmeSource", "AcmeLines, AcmeAccounts"]],
        // The leads as CredentialLeads.Declared() writes them.
        ["PostgresChecks.CredentialLeadsDiffer"] = [["new CredentialLeads { ApiKeys = new(\"acmek_\") }", "public", "new CredentialLeads { ApiKeys = new(\"lvk_\") }"]],
        ["PostgresChecks.CredentialLeadsUnlisted"] = [["public", "API keys under 'lvk_'", "new CredentialLeads { ApiKeys = new(\"acmek_\", \"lvk_\") }"]],
        ["DrainChecks.Ungranted"] = [["warehouse", "drain", "a select on levee_audit", "public"]],
        ["TestingChecks.DrainRoleTaken"] = [["drain", "Role"]],
        ["CredentialLeadChecks.UndeclaredAtStart"] = [["serves Levee.ApiAccess", "api_key", "ApiKeys"]],
        ["CredentialLeadChecks.Undeclared"] = [["IApiKeys", "api_key", "ApiKeys"], ["IRegisteredClients", "registered_client", "RegisteredClients"]],
        ["InvitationChecks.ParentUndelivered"] = [["levee.invitations.invite", "SendInvitation"]],
        // The one call as LEVEE253 writes it for each package: a web's, a Host's serving Levee.Identity or not, and both.
        ["LEVEE253"] = [.. new[] { (true, false, false), (false, true, true), (false, true, false), (true, true, true) }
            .Select(p => new object[] { "Mapping.Configure", ConsentFix(p.Item1, p.Item2, p.Item3) })],
    };

    private static string ConsentFix(bool web, bool host, bool identity) =>
        (string)typeof(Levee.Analyzers.ConsentAnalyzer).GetMethod("Fix", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [web, host, identity])!;

    /// <summary>The code each message and Shape writes, where it writes code, and what each is compiled as.</summary>
    [GeneratedRegex(@"builder\.AddLeveeHost\(|app\.MapLeveeHost\(\)|app\.MapLeveeConsent(?:<[Yy]our[A-Za-z]+>)?\(|(?:builder\.Services|services)\.AddLeveeOperations\(|(?<![\w.])AddLevee\(|(?<![\w.])o\.Invitations\(|LeveeSchema\.\w+|LeveePostgresOptions\.\w+")]
    private static partial Regex Start();

    [Fact]
    public void Every_piece_of_code_a_fix_or_shape_writes_compiles()
    {
        var fragments = Fragments().Distinct().ToList();
        Assert.Contains(fragments, f => f.Code.StartsWith("builder.AddLeveeHost(host => host.Identity(", StringComparison.Ordinal));
        Assert.Contains(fragments, f => f.Code.StartsWith("_ = LeveeSchema.", StringComparison.Ordinal));
        Assert.Contains(fragments, f => f.Code.StartsWith("_ = new LeveePostgresOptions", StringComparison.Ordinal));
        Assert.Contains(fragments, f => f.Code.StartsWith("builder.Services.AddLeveeOperations(", StringComparison.Ordinal));
        Assert.Contains(fragments, f => f.Code.StartsWith("builder.AddLeveeHost(o => o.Webhook<", StringComparison.Ordinal));
        Assert.Contains(fragments, f => f.Code == "app.MapLeveeHost();");
        Assert.Contains(fragments, f => f.Code.StartsWith("app.MapLeveeConsent", StringComparison.Ordinal));
        Assert.Contains(fragments, f => f.Code.StartsWith("services.AddLeveeOperations(configuration, o => o.Invitations(", StringComparison.Ordinal));

        var source = new StringBuilder(Yours);
        for (var i = 0; i < fragments.Count; i++)
        {
            // The owner's Tool names its roles (app, jobs); a Host its builder and app.
            var context = fragments[i].Code.StartsWith("_ = ", StringComparison.Ordinal)
                ? "string app, string jobs, string role, IReadOnlyList<string> roles"
                : "WebApplicationBuilder builder, WebApplication app, IServiceCollection services, IConfiguration configuration";
            source.AppendLine(CultureInfo.InvariantCulture, $"    private static void F{i}({context}) {{ {fragments[i].Code} }}");
        }
        source.AppendLine("}");
        var tree = CSharpSyntaxTree.ParseText(source.ToString(), path: "Fragments.cs", cancellationToken: TestContext.Current.CancellationToken);
        var failed = Compile(tree).Where(d => d.Severity == DiagnosticSeverity.Error && d.Location.SourceTree == tree)
            .Select(d => tree.GetText().Lines[d.Location.GetLineSpan().StartLinePosition.Line].ToString() is var line && FragmentLine().Match(line) is { Success: true } at
                ? $"{fragments[int.Parse(at.Groups["i"].Value, CultureInfo.InvariantCulture)].Where}: {d.GetMessage(CultureInfo.InvariantCulture)} in {fragments[int.Parse(at.Groups["i"].Value, CultureInfo.InvariantCulture)].Code}"
                : d.ToString())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        Assert.True(failed.Count == 0, string.Join(Environment.NewLine, failed));
    }

    /// <summary>
    /// What the app's own types and methods a placeholder stands for are, as the Fix or Shape says they are: the app's scheme,
    /// its inbound source, its credential leads, its guest's work. A placeholder of a kind not here fails, so a new one is said.
    /// </summary>
    private const string Yours = """
        using System;
        using System.Collections.Generic;
        using Levee;
        using Levee.AspNetCore;
        using Levee.EntityFrameworkCore;
        using Levee.Generated;
        using Levee.Identity;
        using Levee.Testing;
        using Levee.Web;
        using Microsoft.AspNetCore.Authentication;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.Extensions.Configuration;
        using Microsoft.Extensions.DependencyInjection;

        internal static class YourAuthentication
        {
            public static AuthenticationBuilder AddYourScheme(this AuthenticationBuilder auth, object? options = null) => auth;
        }

        internal sealed record YourKeepGuestWork(string ScopeKey, string Member) : IOperation<Unit>, IScopedOperation;

        internal sealed record YourNameOrganization(string ParentKey) : IOperation<string>, IParentScopedOperation;

        internal sealed class YourSource;

        internal sealed class YourFormPage : LeveePage<ConsentFormState>;

        // The Host's generated mapper of its signed-in callers, as Levee's generator writes it where the app marks [SignedIn] records.
        internal static class LeveeSignIn
        {
            public static Principal? Principal(System.Security.Claims.ClaimsPrincipal user) => null;
        }

        internal sealed record YourConnect(string Key) : IOperation<OAuthConsentRequest>;

        internal sealed record YourFinish(OAuthConsentCallback Callback) : IOperation<Unit>;

        internal sealed record YourSendInvitation(Guid Id, string To, string Partition, string Role, DateTimeOffset Expires, string InvitedBy) : IOperation<Unit>;

        internal sealed record YourSendOrganizationInvitation(Guid Id, string To, string Organization, string Role, DateTimeOffset Expires, string InvitedBy) : IOperation<Unit>;

        internal sealed class AcmeSource;

        internal static class YourAppCredentials
        {
            public static CredentialLeads Leads { get; } = new();
        }

        internal static class Fragments
        {

        """;

    /// <summary>
    /// The code in every message, as it reads raised (<see cref="Raised"/>, else "Arg" for each item), and in every Brief's
    /// Shape, each piece as the statement that compiles it.
    /// </summary>
    private static IEnumerable<(string Where, string Code)> Fragments()
    {
        foreach (var (where, text) in Texts())
        {
            foreach (Match start in Start().Matches(text))
            {
                if (Statement(text, start) is { } code)
                {
                    yield return (where, Fillable(code));
                }
            }
        }
    }

    /// <summary>Every message, as it reads raised (<see cref="Raised"/>, else "Arg" for each item), and every Brief's Shape.</summary>
    private static IEnumerable<(string Where, string Text)> Texts()
    {
        var messages = ReferencePages.Checks().Concat(ReferencePages.RunTimeCheckList()).Select(c => (Where: $"{c.Declared}.{c.Name}", Format: c.Message))
            .Concat(ReferencePages.Descriptors.Select(d => (Where: d.Id, Format: d.MessageFormat.ToString(CultureInfo.InvariantCulture))))
            .SelectMany(m => (Raised.TryGetValue(m.Where, out var given) ? given : [[.. Enumerable.Repeat<object>("Arg", 10)]])
                .Select(args => (m.Where, Text: string.Format(CultureInfo.InvariantCulture, m.Format, [.. args, .. Enumerable.Repeat<object>("Arg", 10)]))));
        return messages.Concat(ReferencePages.Needs().Split('\n').Select(l => (Where: "needs.md", Text: System.Net.WebUtility.HtmlDecode(l))));
    }

    /// <summary>
    /// A type argument the app names is written as its name inside the generic's own brackets (<c>ConsentRefused&lt;YourConsentRefusedPage&gt;()</c>),
    /// which compiles once the app declares that type; a placeholder's brackets doubled inside them (<c>&lt;&lt;YourX&gt;&gt;</c>) never does.
    /// </summary>
    [Fact]
    public void A_type_argument_the_app_names_is_written_as_a_name()
    {
        var doubled = Texts().Where(t => DoubledBrackets().IsMatch(t.Text)).Select(t => $"{t.Where}: {DoubledBrackets().Match(t.Text).Value}")
            .Distinct(StringComparer.Ordinal).ToList();
        Assert.True(doubled.Count == 0, string.Join(Environment.NewLine, doubled));
    }

    /// <summary>
    /// A migration a Fix or Shape writes holds what it writes as literals: replayed later, as a fresh database replays every
    /// migration, it must write what it wrote then, never what the app's declaration says by then. Compiling can't tell a
    /// literal from a declaration read live, so this says it: no member of the app's (<c>&lt;YourApp&gt;Credentials.Leads</c>) in one.
    /// </summary>
    [Fact]
    public void A_migration_a_fix_or_shape_writes_reads_nothing_of_the_apps_live()
    {
        var migrations = Texts().SelectMany(t => Migration().Matches(t.Text).Select(m => (t.Where, Code: m.Value + Balanced(t.Text, m.Index + m.Length) + ")"))).ToList();
        Assert.NotEmpty(migrations);

        var live = migrations.Where(m => LiveMember().IsMatch(Quoted().Replace(m.Code, "\"\""))).Select(m => $"{m.Where}: {m.Code}").Distinct(StringComparer.Ordinal).ToList();
        Assert.True(live.Count == 0, string.Join(Environment.NewLine, live));
    }

    /// <summary>
    /// The statement that compiles what <paramref name="start"/> begins: a call with its arguments, balanced; a member named
    /// without a call (<c>LeveeSchema.Grants</c>) as its name; an option said set (<c>LeveePostgresOptions.Plan = ...</c>) as the
    /// options made with it. A Host's own <c>AddLevee</c> is the app's registration, called on its services.
    /// </summary>
    private static string? Statement(string text, Match start)
    {
        var at = start.Index + start.Length;
        var head = start.Value;
        if (head.StartsWith("LeveePostgresOptions.", StringComparison.Ordinal) || (head.StartsWith("LeveeSchema.", StringComparison.Ordinal) && !Next(text, at, '(')))
        {
            var member = head[(head.IndexOf('.', StringComparison.Ordinal) + 1)..];
            var type = head[..head.IndexOf('.', StringComparison.Ordinal)];
            return Assigned().Match(text, at) is { Success: true } assigned && type == "LeveePostgresOptions"
                ? $"_ = new LeveePostgresOptions {{ {member} = {Value(text, at + assigned.Length)} }};"
                : $"_ = nameof({type}.{member});";
        }
        if (head.EndsWith("()", StringComparison.Ordinal))
        {
            return head + ";";
        }
        var call = head.EndsWith('(') ? head : head + "(";
        var arguments = Balanced(text, head.EndsWith('(') ? at : at + 1);
        return head switch
        {
            "AddLevee(" => $"services.AddLevee({arguments});",
            // A module's options, as the app's registration configures them.
            "o.Invitations(" => $"services.AddLeveeOperations(configuration, o => o.Invitations({arguments}));",
            _ when head.StartsWith("LeveeSchema.", StringComparison.Ordinal) => $"_ = {call}{arguments});",
            _ => $"{call}{arguments});",
        };
    }

    private static bool Next(string text, int at, char c) => at < text.Length && text[at] == c;

    /// <summary>A value as prose writes it after an <c>=</c>: up to a comma, a semicolon, a space or a full stop outside its parentheses and quotes.</summary>
    private static string Value(string text, int from)
    {
        var (depth, quoted) = (0, false);
        for (var i = from; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (!quoted && c is '(' or '<')
            {
                depth++;
            }
            else if (!quoted && c is ')' or '>')
            {
                if (depth-- == 0)
                {
                    return text[from..i];
                }
            }
            else if (!quoted && depth == 0 && (c is ',' or ';' || (c == ' ' && text[from..i] != "new") || (c == '.' && (i + 1 == text.Length || text[i + 1] == ' '))))
            {
                return text[from..i];
            }
        }
        return text[from..];
    }

    /// <summary>The text from <paramref name="from"/> up to the parenthesis closing the one opened just before it.</summary>
    private static string Balanced(string text, int from)
    {
        var (depth, quoted) = (0, false);
        for (var i = from; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"' && text[i - 1] != '\\')
            {
                quoted = !quoted;
            }
            else if (!quoted && c == '(')
            {
                depth++;
            }
            else if (!quoted && c == ')' && depth-- == 0)
            {
                return text[from..i];
            }
        }
        return text[from..];
    }

    /// <summary>
    /// <paramref name="code"/> with each placeholder the app fills as the app would: a lambda's whole body a block, the app's
    /// own type (<c>new &lt;YourX&gt;(...)</c>, <c>Webhook&lt;YourSource&gt;</c>, <c>&lt;YourApp&gt;Credentials</c>) and a method
    /// named for its scheme (<c>Add&lt;YourScheme&gt;</c>) the one declared in <see cref="Yours"/>, any other value the app's.
    /// A placeholder in a string is its text.
    /// </summary>
    private static string Fillable(string code)
    {
        var parts = Quoted().Split(code);
        for (var i = 0; i < parts.Length; i += 2)
        {
            var part = parts[i];
            // A lambda's parameter the app names: named so, and so wherever the lambda uses it.
            foreach (Match parameter in LambdaParameter().Matches(part))
            {
                part = part.Replace(parameter.Groups["placeholder"].Value, parameter.Groups["name"].Value, StringComparison.Ordinal);
            }
            part = WholeBody().Replace(part, "=> { }");
            part = Made().Replace(part, m => "new " + m.Groups["type"].Value + "(");
            // A method named for the app's (Add<YourScheme>) is the one Yours declares; any other name's is its type argument.
            part = NamedFor().Replace(part, m => Yours.Contains($" {m.Groups["name"].Value}{m.Groups["placeholder"].Value}(", StringComparison.Ordinal)
                ? m.Groups["name"].Value + m.Groups["placeholder"].Value
                : $"{m.Groups["name"].Value}<global::{m.Groups["placeholder"].Value}>");
            part = Prefixed().Replace(part, m => m.Groups["placeholder"].Value + m.Groups["after"].Value);
            parts[i] = Placeholder().Replace(part, "default!");
        }
        return string.Concat(parts.Select((p, i) => i % 2 == 0 ? p : $"\"{p}\""));
    }

    /// <summary>The fragments compiled in a Host serving every Host side Levee ships, its generated composition among them.</summary>
    private static ImmutableArray<Diagnostic> Compile(SyntaxTree tree)
    {
        var compilation = CSharpCompilation.Create("Fragments.Host", [tree], References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        CSharpGeneratorDriver.Create([new Levee.Analyzers.OperationGenerator().AsSourceGenerator()], [], (CSharpParseOptions)tree.Options, new HostRole())
            .RunGeneratorsAndUpdateCompilation(compilation, out var generated, out _, TestContext.Current.CancellationToken);
        return generated.GetDiagnostics(TestContext.Current.CancellationToken);
    }

    private sealed class HostRole : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Role();

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;

        private sealed class Role : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, out string value)
            {
                value = key == "build_property.LeveeRole" ? "Host" : "";
                return value.Length > 0;
            }
        }
    }

    private static readonly Lazy<MetadataReference[]> References = new(() =>
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return [.. new[]
            {
                AppContext.BaseDirectory,
                Path.GetDirectoryName(typeof(object).Assembly.Location)!,
                Path.GetDirectoryName(typeof(Microsoft.AspNetCore.Builder.WebApplication).Assembly.Location)!,
            }
            .SelectMany(d => Directory.GetFiles(d, "*.dll"))
            .Where(p => !Path.GetFileName(p).StartsWith("Levee.Docs.Tests", StringComparison.Ordinal) && !Path.GetFileName(p).StartsWith("Examples.", StringComparison.Ordinal)
                && seen.Add(Path.GetFileName(p)) && IsAssembly(p))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))];
    });

    private static bool IsAssembly(string path)
    {
        try
        {
            System.Reflection.AssemblyName.GetAssemblyName(path);
            return true;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"F(?<i>\d+)\(")]
    private static partial Regex FragmentLine();

    [GeneratedRegex(@"\G\s*=\s*")]
    private static partial Regex Assigned();

    [GeneratedRegex("\"((?:[^\"\\\\]|\\\\.)*)\"")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"=>\s*<[Yy]our[A-Za-z]+>(?=\s*([,)]|$))")]
    private static partial Regex WholeBody();

    [GeneratedRegex(@"new\s+<(?<type>[Yy]our[A-Za-z]+)>\(")]
    private static partial Regex Made();

    [GeneratedRegex(@"<<[Yy]our[A-Za-z{}0-9]+>")]
    private static partial Regex DoubledBrackets();

    [GeneratedRegex(@"(?<name>[A-Za-z_][A-Za-z0-9_]*)<(?<placeholder>[Yy]our[A-Za-z]+)>")]
    private static partial Regex NamedFor();

    [GeneratedRegex(@"<(?<placeholder>[Yy]our[A-Za-z]+)>(?<after>[A-Za-z_][A-Za-z0-9_]*)")]
    private static partial Regex Prefixed();

    [GeneratedRegex(@"<[Yy]our[A-Za-z]+>")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"migrationBuilder\.Sql\(")]
    private static partial Regex Migration();

    /// <summary>A member of the app's own read live: a placeholder type's (<c>&lt;YourApp&gt;Credentials.Leads</c>) or a declared one's (<c>AcmeCredentials.Leads</c>).</summary>
    [GeneratedRegex(@"<[Yy]our[A-Za-z]*>\w*\.\w+|\b[A-Z]\w*Credentials\.Leads\b")]
    private static partial Regex LiveMember();

    [GeneratedRegex(@"\([A-Za-z_][\w.]* (?<placeholder><(?<name>[Yy]our[A-Za-z]+)>)\)\s*=>")]
    private static partial Regex LambdaParameter();
}
