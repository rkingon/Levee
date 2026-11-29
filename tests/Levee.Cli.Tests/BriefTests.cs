using Levee.Cli;

namespace Levee.Cli.Tests;

/// <summary>
/// The brief is read from the code, so what holds it is the code: a public interface or attribute ships with a brief or a
/// reason it has none, and every doc a brief names is a heading that exists.
/// </summary>
public sealed class BriefTests
{
    /// <summary>Written with a briefed type, whose shape names it.</summary>
    private static readonly Dictionary<string, string> PartOf = new(StringComparer.Ordinal)
    {
        ["Levee.IOperation<TResult>"] = "Levee.OperationAttribute",
        ["Levee.IOperationHandler<TOperation, TResult>"] = "Levee.OperationAttribute",
        ["Levee.ISubscriptionHandler<TSubscription, TItem>"] = "Levee.ISubscription<TItem>",
        ["Levee.IRepository<TAggregate>"] = "Levee.IAggregateRoot",
        ["Levee.AdapterAttribute"] = "Levee.PortAttribute",
        ["Levee.RefusesAttribute"] = "Levee.IAccessPolicy",
    };

    private const string Generated = "The generator's to write on the assembly it builds; written by hand, LEVEE020 refuses it.";

    /// <summary>Public, and no shape of an app's own.</summary>
    private static readonly Dictionary<string, string> Unbriefed = new(StringComparer.Ordinal)
    {
        ["Levee.IOperation"] = "The base IOperation<TResult> and ISubscription<TItem> share, for code over any operation (a request a policy is asked about, a job's input); an app declares one of those.",
        ["Levee.IVersionedOperation"] = "The base IVersionedOperation<TId> shares, which an app implements beside it.",
        ["Levee.LeveeRoleAttribute"] = Generated,
        ["Levee.LeveeRegistrationAttribute"] = Generated,
        ["Levee.LeveeHandlesAttribute"] = Generated,
        ["Levee.LeveeAdaptsAttribute"] = Generated,
        ["Levee.LeveeRefusesAttribute"] = Generated,
        ["Levee.LeveeContractAttribute"] = Generated,
        ["Levee.LeveeServesAttribute"] = Generated,
        ["Levee.LeveeHeldSecretAttribute"] = Generated,
    };

    private static readonly IReadOnlyList<Brief.PublicType> Types = Brief.Types();

    [Fact]
    public void Every_public_interface_and_attribute_has_a_brief_or_a_reason_it_has_none()
    {
        Assert.Empty(Uncovered(Declared(), Types, PartOf, Unbriefed));
    }

    [Fact]
    public void An_unbriefed_shape_a_stale_reason_and_a_companion_its_brief_doesnt_name_all_fail()
    {
        Brief.PublicType Type(string name, bool briefed = false, string shape = "") =>
            new(name, name, IsInterface: true, IsAttribute: false, briefed ? [new("A need", name, shape, "LEVEE001")] : []);
        var types = new[]
        {
            Type("Levee.INew"),
            Type("Levee.IOwner", briefed: true, shape: "Takes nothing else."),
            Type("Levee.ICompanion"),
            Type("Levee.IBriefed", briefed: true),
        };

        var problems = Uncovered(
            ["Levee.INew", "Levee.IOwner", "Levee.ICompanion", "Levee.IBriefed", "Levee.IUnshipped"],
            types,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["Levee.ICompanion"] = "Levee.IOwner" },
            new Dictionary<string, string>(StringComparer.Ordinal) { ["Levee.IBriefed"] = "No longer true.", ["Levee.IGone"] = "Removed." });

        Assert.Equal(5, problems.Count);
        Assert.Contains(problems, p => p.StartsWith("Levee.INew has no [Brief]", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Levee.ICompanion is part of Levee.IOwner's shape, which doesn't name it", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Levee.IBriefed has a [Brief] and a reason it has none", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Levee.IGone is exempted but isn't", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Levee.IUnshipped is in a PublicAPI file but in no package the tool ships", StringComparison.Ordinal));
    }

    [Fact]
    public void Every_doc_a_brief_names_is_a_heading_that_exists()
    {
        Assert.Empty(MissingDocs(Brief.Shapes(Types)));
    }

    [Fact]
    public void A_doc_naming_no_page_no_heading_or_no_rule_fails()
    {
        Brief.Shape Shape(string doc) => new("A need", "IShape", "A shape.", doc);

        var problems = MissingDocs([
            Shape("docs/jobs.md#Scheduled work"),
            Shape("docs/jobs.md#Nightly work"),
            Shape("docs/cron.md"),
            Shape("LEVEE999"),
            Shape("docs/rules.md#LEVEE001: Every Levee project declares its role"),
        ]);

        Assert.Equal(4, problems.Count);
        Assert.Contains(problems, p => p.Contains("docs/jobs.md has no heading \"Nightly work\"", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("docs/cron.md is no page of the site's", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("LEVEE999 is no rule", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("docs/rules.md is no page of the site's", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_brief_names_each_need_with_its_shape_and_doc_then_every_rules_fix()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await Levee.Cli.Cli.RunAsync(["brief"], output, error, Path.GetTempPath());

        Assert.Equal((0, ""), (code, error.ToString()));
        var brief = output.ToString();
        Assert.StartsWith($"# Levee {Levee.Cli.Cli.Version}: an agent's brief", brief, StringComparison.Ordinal);
        // The alpha.3 repair shop trial's agent hand-built an outbox and a hosted loop: each of these has its shape.
        foreach (var (need, shape, doc) in new[]
        {
            ("### An edit two people may make at once", "- `IVersionedOperation<TId>`: ", "`dotnet levee explain LEVEE114`"),
            ("### Work after a commit", "- `IJobs`: A job: IJobs.EnqueueAsync", "https://rkingon.github.io/Levee/jobs/#committed-together"),
            ("### A nightly run over thousands of rows", "- `IProcess<TInput>`: An Oxbow periodic job (AddPeriodicJob", "https://rkingon.github.io/Levee/jobs/#scheduled-work"),
            ("### A record that outlives the operation's rollback", "- `Dispatcher`: An internal operation", "`dotnet levee explain LEVEE021`"),
            ("### A live screen", "- `ISubscription<TItem>`: ", "https://rkingon.github.io/Levee/subscriptions/"),
            ("### A vendor's API over HTTP", "- `[Provider]`: ", "https://rkingon.github.io/Levee/providers/#the-typed-client"),
            ("### Who changed a record, and when", "- `IAggregateHistory`: ", "https://rkingon.github.io/Levee/postgres/#per-operation"),
            // A workflow's shape is briefed on its command: the old scaffold's AGENTS.md said it, and nothing else did.
            ("### A change to an operation clients or queued jobs were built against", "- `dotnet levee diff`: Keep the old shape beside the new", "https://rkingon.github.io/Levee/catalog/#what-strands-whom"),
            ("### Seeing what the platform serves", "- `dotnet levee catalog`: ", "https://rkingon.github.io/Levee/catalog/#whats-in-it"),
        })
        {
            var at = brief.IndexOf(need, StringComparison.Ordinal);
            Assert.True(at >= 0, need);
            var entry = brief[at..brief.IndexOf("\n### ", at + 1, StringComparison.Ordinal)];
            Assert.Contains(shape, entry, StringComparison.Ordinal);
            Assert.Contains(doc, entry, StringComparison.Ordinal);
        }
        // A need two shapes meet is one entry.
        Assert.Single(brief.Split('\n'), l => l == "### A live screen");
        Assert.Contains("- `IChangeSignals`: ", brief[brief.IndexOf("### A live screen", StringComparison.Ordinal)..], StringComparison.Ordinal);
        foreach (var rule in Explain.Rules().Keys)
        {
            Assert.Contains($"\n### {rule}: ", brief, StringComparison.Ordinal);
        }
        Assert.Contains("- Fix: change tracked state and return; take IFlush", brief, StringComparison.Ordinal);
        Assert.Contains("record the change with `dotnet levee catalog --write`, in the same change", brief, StringComparison.Ordinal);
        // What the build found is the finding's, never a placeholder in the brief.
        Assert.DoesNotContain("{0}", brief, StringComparison.Ordinal);
        Assert.Contains("a method on … that enforces its invariants", brief, StringComparison.Ordinal);
        Assert.DoesNotContain("(dotnet levee explain LEVEE", brief, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_rule_the_brief_names_is_one_explain_has()
    {
        Assert.Equal(Explain.Rules().Keys.Order(StringComparer.Ordinal), Brief.Rules().Select(r => r.Id));
    }

    [Theory]
    [InlineData("README.md#An operation", "https://rkingon.github.io/Levee/overview/#an-operation")]
    [InlineData("docs/jobs.md#Long-running work", "https://rkingon.github.io/Levee/jobs/#long-running-work")]
    [InlineData("docs/providers.md#Coming from SafeToRepeat or Repeats", "https://rkingon.github.io/Levee/providers/#coming-from-safetorepeat-or-repeats")]
    [InlineData("docs/catalog.md#What it can't see", "https://rkingon.github.io/Levee/catalog/#what-it-cant-see")]
    [InlineData("docs/subscriptions.md", "https://rkingon.github.io/Levee/subscriptions/")]
    [InlineData("LEVEE021", "`dotnet levee explain LEVEE021`")]
    public void A_doc_is_read_where_the_site_puts_it(string doc, string where)
    {
        Assert.Equal(where, Brief.Where(doc));
    }

    /// <summary>Every type line of every package's PublicAPI.Shipped.txt and PublicAPI.Unshipped.txt.</summary>
    private static List<string> Declared() =>
    [
        .. Directory.GetFiles(Path.Combine(Repo, "src"), "PublicAPI.*.txt", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(File.ReadAllLines)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#') && !l.StartsWith("*REMOVED*", StringComparison.Ordinal) && !l.Contains("->", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal),
    ];

    private static List<string> Uncovered(IEnumerable<string> declared, IReadOnlyList<Brief.PublicType> types,
        IReadOnlyDictionary<string, string> partOf, IReadOnlyDictionary<string, string> unbriefed)
    {
        var problems = new List<string>();
        var byName = types.ToDictionary(t => t.Name, StringComparer.Ordinal);
        var shapes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in declared)
        {
            if (!byName.TryGetValue(name, out var type))
            {
                problems.Add($"{name} is in a PublicAPI file but in no package the tool ships (src/Levee.Cli's LeveeBriefed), so no brief can name it.");
                continue;
            }
            if (!type.IsInterface && !type.IsAttribute)
            {
                continue;
            }
            shapes.Add(name);
            var briefed = type.Briefs.Count > 0;
            if (briefed && (partOf.ContainsKey(name) || unbriefed.ContainsKey(name)))
            {
                problems.Add($"{name} has a [Brief] and a reason it has none: drop the reason.");
            }
            else if (partOf.TryGetValue(name, out var owner))
            {
                var mention = type.IsAttribute ? type.Display.TrimEnd(']') : type.Display.Split('<')[0];
                if (!byName.TryGetValue(owner, out var of) || !of.Briefs.Any(b => b.Text.Contains(mention, StringComparison.Ordinal)))
                {
                    problems.Add($"{name} is part of {owner}'s shape, which doesn't name it ({mention}): name it there, or brief it.");
                }
            }
            else if (!briefed && string.IsNullOrWhiteSpace(unbriefed.GetValueOrDefault(name)))
            {
                problems.Add($"{name} has no [Brief]: put [Brief(need, Shape = ..., Doc = ...)] on it, or give the reason it has none in BriefTests.");
            }
        }
        problems.AddRange(partOf.Keys.Concat(unbriefed.Keys).Where(n => !shapes.Contains(n))
            .Select(n => $"{n} is exempted but isn't a public interface or attribute of Levee's: drop it."));
        return problems;
    }

    private static List<string> MissingDocs(IEnumerable<Brief.Shape> shapes)
    {
        var rules = Explain.Rules();
        var problems = new List<string>();
        foreach (var shape in shapes)
        {
            var at = $"{shape.Type}'s brief ({shape.Need}): ";
            if (Brief.IsRule(shape.Doc))
            {
                if (!rules.ContainsKey(shape.Doc))
                {
                    problems.Add($"{at}{shape.Doc} is no rule docs/rules.md explains.");
                }
                continue;
            }
            var (page, heading) = Brief.Page(shape.Doc);
            // The site's pages: the README and docs/, but rules.md, which is a page per rule, named by its id.
            var published = page == "README.md" || (page.StartsWith("docs/", StringComparison.Ordinal) && page.Count(c => c == '/') == 1 && page != "docs/rules.md");
            var path = Path.Combine(Repo, page);
            if (!published || !File.Exists(path))
            {
                problems.Add($"{at}{page} is no page of the site's (README.md or docs/*.md; a rule by its id).");
                continue;
            }
            if (heading is not null && Headings(path).Count(h => h == heading) != 1)
            {
                problems.Add($"{at}{page} has no heading \"{heading}\", or more than one.");
            }
        }
        return problems;
    }

    /// <summary>A page's ## and ### headings, outside its code.</summary>
    private static IEnumerable<string> Headings(string path)
    {
        var fenced = false;
        foreach (var line in File.ReadLines(path))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                fenced = !fenced;
            }
            else if (!fenced && (line.StartsWith("## ", StringComparison.Ordinal) || line.StartsWith("### ", StringComparison.Ordinal)))
            {
                yield return line[(line.IndexOf(' ', StringComparison.Ordinal) + 1)..];
            }
        }
    }

    private static string Repo { get; } = FindRepo();

    private static string FindRepo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Levee.slnx")))
        {
            dir = dir.Parent;
        }
        return dir.FullName;
    }
}
