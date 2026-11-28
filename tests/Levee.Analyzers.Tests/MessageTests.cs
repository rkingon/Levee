using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>The build output is the instructions an agent reads: every rule says the fix and where the long form is.</summary>
public sealed class MessageTests
{
    private static readonly DiagnosticDescriptor[] Rules = [.. typeof(OperationGenerator).Assembly.GetType("Levee.Analyzers.Descriptors")!
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => f.GetValue(null)).OfType<DiagnosticDescriptor>()];

    // Whose fix depends on what was found, supplied at the call site.
    private static readonly string[] FixFromCallSite = ["LEVEE008", "LEVEE011", "LEVEE104", "LEVEE108", "LEVEE115"];

    public static TheoryData<string> Ids() => [.. Rules.Select(r => r.Id).Distinct()];

    [Theory]
    [MemberData(nameof(Ids))]
    public void Every_rule_names_its_fix_and_its_explanation(string id)
    {
        // A rule may say different things for different findings: each message is held to it.
        foreach (var rule in Rules.Where(r => r.Id == id))
        {
            var message = rule.MessageFormat.ToString(CultureInfo.InvariantCulture);
            // The site builds one page per section of docs/rules.md, slugged by the lowercased id.
            Assert.Equal($"https://rkingon.github.io/Levee/rules/{id.ToLowerInvariant()}/", rule.HelpLinkUri);
            Assert.EndsWith($"(dotnet levee explain {id})", message, StringComparison.Ordinal);
            Assert.True(FixFromCallSite.Contains(id) || message.Contains("Fix: ", StringComparison.Ordinal), message);
        }
    }

    [Fact]
    public void A_writes_idempotency_names_the_conventional_answer_first_and_None_last()
    {
        var fix = Fix("LEVEE105", "but not its idempotency");

        Assert.Contains("(IVersionedOperation) is Idempotent", fix, StringComparison.Ordinal);
        Assert.Contains("a create whose caller picks the id is Conflicts", fix, StringComparison.Ordinal);
        Assert.Contains("None is only for a write that must never run twice and is never a job", fix, StringComparison.Ordinal);
        Assert.True(fix.IndexOf("None", StringComparison.Ordinal) > fix.IndexOf("Conflicts", StringComparison.Ordinal), fix);
    }

    [Fact]
    public void A_read_secret_tells_the_two_marks_apart()
    {
        var fix = Fix("LEVEE116");

        Assert.Contains("[property: Personal]", fix, StringComparison.Ordinal);
        Assert.Contains("answered only by the write that makes it", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Projections_caller_and_a_Tools_composition_name_their_conventional_shapes()
    {
        var messages = Rules.Select(r => r.MessageFormat.ToString(CultureInfo.InvariantCulture)).ToList();

        Assert.Contains(messages, m => m.Contains("in a Projection project", StringComparison.Ordinal)
            && m.Contains("Func<HttpContext, ValueTask<Principal>> caller", StringComparison.Ordinal) && m.Contains("LinkPrincipal", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("which a Tool may not use", StringComparison.Ordinal)
            && m.Contains("call the Composition's registration alone (AddX), never its mapping (MapX)", StringComparison.Ordinal));
    }

    [Fact]
    public void An_effect_outside_the_platform_is_held_to_Idempotent_by_how_Levee_Http_acts()
    {
        var fix = Fix("LEVEE105", "acts outside the platform");

        Assert.StartsWith("Fix: declare Idempotency = Idempotency.Idempotent", fix, StringComparison.Ordinal);
        Assert.Contains("the vendor's idempotency key taken from this operation's input", fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_check_that_acts_is_told_where_acting_belongs()
    {
        var fix = Fix("LEVEE117");

        Assert.Contains("from the handler of the operation that does it", fix, StringComparison.Ordinal);
    }

    private static string Fix(string id, string? saying = null)
    {
        var message = Rules.Where(r => r.Id == id).Select(r => r.MessageFormat.ToString(CultureInfo.InvariantCulture))
            .Single(m => saying is null || m.Contains(saying, StringComparison.Ordinal));
        return message[message.IndexOf("Fix: ", StringComparison.Ordinal)..];
    }

    [Fact]
    public void Every_rule_is_one_LEVEE006_holds_the_build_configuration_to()
    {
        var held = (string[])typeof(OperationGenerator).Assembly.GetType("Levee.Analyzers.Descriptors")!.GetField("Ids")!.GetValue(null)!;

        Assert.Equal(Rules.Select(r => r.Id).Distinct().Order(StringComparer.Ordinal), held.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_rule_is_explained()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Levee.slnx")))
        {
            dir = dir.Parent;
        }
        var docs = File.ReadAllText(Path.Combine(dir.FullName, "docs", "rules.md"));

        Assert.All(Rules, r => Assert.Contains($"## {r.Id}: {r.Title}", docs, StringComparison.Ordinal));
    }
}
