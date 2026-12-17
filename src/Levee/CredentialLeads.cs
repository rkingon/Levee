using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// The leads a kind of credential is written with: <see cref="Current"/>, what Levee issues it under, and
/// <see cref="Retired"/>, leads the app moved off, still read, so what it issued under them keeps working. Each is 3 to 16
/// of <c>a-z</c>, <c>0-9</c> and <c>_</c>, a letter first and <c>_</c> last.
/// </summary>
public sealed class CredentialLead
{
    public CredentialLead(string current, params IReadOnlyList<string> retired)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(retired);
        Current = current;
        // A copy, so a list the app goes on changing can't change what was judged.
        Retired = [.. retired];
    }

    /// <summary>What a credential of this kind is issued under.</summary>
    public string Current { get; }

    /// <summary>The leads still read as this kind's besides <see cref="Current"/>; none is issued.</summary>
    public IReadOnlyList<string> Retired { get; }

    internal IEnumerable<string> All => [Current, .. Retired];

    /// <summary>The listed lead <paramref name="text"/> starts with, or null: at most one, as no lead starts another.</summary>
    internal string? Of(string text) => All.FirstOrDefault(lead => text.StartsWith(lead, StringComparison.Ordinal));
}

/// <summary>
/// The leads of the credentials an app hands out, each kind's the app's own (<see cref="LeveeOptions.CredentialLeads"/>), so a
/// leaked one names the app that issued it and a secret scanner can match it. The database lists the same leads, written by
/// the owner (<c>LeveeSchema.CredentialLeads</c>): a Host whose leads differ doesn't start. A kind the app doesn't use stays unset.
/// </summary>
[Brief("A credential the app hands out (an API key, a client's id and secret), written with the app's own prefix",
    Shape = "Declared once, in Contracts as levee new writes it: public static class <YourApp>Credentials { public static CredentialLeads Leads { get; } = new CredentialLeads { RegisteredClients = new(\"<yourapp>_\"), ThirdPartyClients = new(\"<yourapp>c_\"), ApiKeys = new(\"<yourapp>k_\") }; }. The app composes with it, o.CredentialLeads(<YourApp>Credentials.Leads); the Tool writes it after migrating, every run, LeveeSchema.CredentialLeads(<YourApp>Credentials.Leads), and the pipeline fixture the same (an app whose migrations write the leads instead writes them as literals in a migration per change). Moving off a lead is an edit there: new(\"<new>_\", \"<old>_\"), the old one retired.",
    Index = "`<YourApp>Credentials.Leads`, declared once: `o.CredentialLeads(...)`, and the Tool's `LeveeSchema.CredentialLeads(<YourApp>Credentials.Leads)`",
    Doc = "docs/sign-in.md#Your credentials' prefix")]
public sealed partial class CredentialLeads
{
    /// <summary>An API key's (<see cref="IApiKeys"/>).</summary>
    public CredentialLead? ApiKeys { get; init; }

    /// <summary>A registered client's id and secret (<see cref="IRegisteredClients"/>).</summary>
    public CredentialLead? RegisteredClients { get; init; }

    /// <summary>The id of a client a third party registers at Levee.Identity's <c>connect/register</c>.</summary>
    public CredentialLead? ThirdPartyClients { get; init; }

    internal const string ApiKey = "api_key";

    internal const string RegisteredClient = "registered_client";

    internal const string ThirdPartyClient = "third_party_client";

    /// <summary>Each kind declared, by the name the database's <c>levee_credential_lead</c> gives it.</summary>
    internal IEnumerable<(string Kind, CredentialLead Lead)> Kinds =>
        new (string Kind, CredentialLead? Lead)[] { (ApiKey, ApiKeys), (RegisteredClient, RegisteredClients), (ThirdPartyClient, ThirdPartyClients) }
            .Where(k => k.Lead is not null).Select(k => (k.Kind, k.Lead!));

    /// <summary>Every lead listed, of every kind, as the database lists them: kind, lead, whether it's the current one.</summary>
    internal IEnumerable<(string Kind, string Lead, bool Current)> Rows =>
        Kinds.SelectMany(k => k.Lead.All.Select(l => (k.Kind, l, l == k.Lead.Current)));

    /// <summary>Every lead listed, of every kind.</summary>
    internal IEnumerable<string> All => Kinds.SelectMany(k => k.Lead.All);

    /// <summary>Why these leads can't be used, or null when they can: what the options and the owner's SQL each refuse.</summary>
    internal string? Problem()
    {
        var seen = new List<(string Lead, string Kind)>();
        foreach (var (kind, credential) in Kinds)
        {
            foreach (var lead in credential.All)
            {
                if (lead is null || !Shape().IsMatch(lead))
                {
                    return CredentialLeadChecks.Unshaped.Format(lead ?? "null", kind);
                }
                if (seen.FirstOrDefault(s => s.Lead.StartsWith(lead, StringComparison.Ordinal) || lead.StartsWith(s.Lead, StringComparison.Ordinal)) is { Lead: not null } other)
                {
                    return CredentialLeadChecks.Overlapping.Format(lead, kind, other.Lead, other.Kind);
                }
                seen.Add((lead, kind));
            }
        }
        return null;
    }

    /// <summary>The C# that declares these leads, as a Fix shows it.</summary>
    internal string Declared() =>
        new (string Name, CredentialLead? Lead)[] { (nameof(RegisteredClients), RegisteredClients), (nameof(ThirdPartyClients), ThirdPartyClients), (nameof(ApiKeys), ApiKeys) }
            .Where(k => k.Lead is not null).Select(k => $"{k.Name} = new({string.Join(", ", k.Lead!.All.Select(l => $"\"{l}\""))})").ToList() is { Count: > 0 } kinds
            ? $"new CredentialLeads {{ {string.Join(", ", kinds)} }}"
            : "new CredentialLeads()";

    /// <summary>The leads as the database lists them, each kind's issued one first.</summary>
    internal static CredentialLeads Of(IEnumerable<(string Kind, string Lead, bool Current)> rows)
    {
        var kinds = rows.GroupBy(r => r.Kind, StringComparer.Ordinal).ToDictionary(g => g.Key,
            g => new CredentialLead(g.FirstOrDefault(r => r.Current).Lead ?? "", [.. g.Where(r => !r.Current).Select(r => r.Lead).Order(StringComparer.Ordinal)]),
            StringComparer.Ordinal);
        return new CredentialLeads { ApiKeys = kinds.GetValueOrDefault(ApiKey), RegisteredClients = kinds.GetValueOrDefault(RegisteredClient), ThirdPartyClients = kinds.GetValueOrDefault(ThirdPartyClient) };
    }

    /// <summary>
    /// The leads that keep each of <paramref name="unlisted"/>, as a Fix shows them: each kind's the Host's, else the database's,
    /// else a placeholder for the app's own, with the database's and each unlisted lead retired in its kind; one of the app's that
    /// a kept lead would be read as can't be listed beside it, so a placeholder takes a current one's place and a retired one is left out.
    /// </summary>
    internal static CredentialLeads Keeping(CredentialLeads declared, CredentialLeads installed, IEnumerable<(string Kind, string Lead)> unlisted)
    {
        var legacy = unlisted.ToList();
        var kept = legacy.ToLookup(u => u.Kind, u => u.Lead, StringComparer.Ordinal);
        // Listed with a kept lead it would be read as: the same lead of another kind, or one that starts it or it starts.
        bool Overlaps(string kind, string lead) => legacy.Any(l => l.Lead == lead
            ? l.Kind != kind
            : l.Lead.StartsWith(lead, StringComparison.Ordinal) || lead.StartsWith(l.Lead, StringComparison.Ordinal));
        CredentialLead? Of(string kind, CredentialLead? own, CredentialLead? there, string placeholder)
        {
            var lead = own ?? there;
            var more = kept[kind].Except(lead?.All ?? [], StringComparer.Ordinal).ToList();
            if (lead is null && more.Count == 0)
            {
                return null;
            }
            var current = lead?.Current is { } issued && !Overlaps(kind, issued) ? issued : placeholder;
            // The database's own, which the Host's replace, stay retired too: what was issued under them is the owner's write's to keep.
            IEnumerable<string> retired = [.. lead?.Retired ?? [], .. there?.All ?? []];
            return new CredentialLead(current, [.. retired.Concat(more).Distinct(StringComparer.Ordinal).Where(r => r != current && (more.Contains(r) || !Overlaps(kind, r)))]);
        }
        return new CredentialLeads
        {
            ApiKeys = Of(ApiKey, declared.ApiKeys, installed.ApiKeys, "<your-lead>k_"),
            RegisteredClients = Of(RegisteredClient, declared.RegisteredClients, installed.RegisteredClients, "<your-lead>_"),
            ThirdPartyClients = Of(ThirdPartyClient, declared.ThirdPartyClients, installed.ThirdPartyClients, "<your-lead>c_"),
        };
    }

    /// <summary>Whether these are <paramref name="other"/>'s leads: each kind's issued one, and its retired ones in any order.</summary>
    internal bool Same(CredentialLeads other) => Rows.ToHashSet().SetEquals(other.Rows);

    /// <summary>A lead's shape, as the database's table checks it: Postgres's <c>$</c> is the end of the text, as .NET's <c>\z</c> is.</summary>
    internal const string SqlPattern = "^[a-z][a-z0-9_]{1,14}_$";

    [GeneratedRegex("^[a-z][a-z0-9_]{1,14}_\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Shape();
}

/// <summary>A kind of credential the Host reads or issues by what it registers (<paramref name="By"/>): its leads are declared.</summary>
internal sealed record CredentialKindUsed(string Kind, string Property, string By)
{
    public static IServiceCollection Add(IServiceCollection services, CredentialKindUsed used)
    {
        services.AddSingleton(used);
        return StartChecks.Add(services, CredentialLeadsAtStart.Instance);
    }
}

/// <summary>Each kind the Host uses has its leads declared: a Host with none would issue or read nothing of the app's.</summary>
internal sealed class CredentialLeadsAtStart : ILeveeStartCheck
{
    public static CredentialLeadsAtStart Instance { get; } = new();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var declared = services.GetRequiredService<LeveeOptions>().Leads.Kinds.Select(k => k.Kind).ToHashSet(StringComparer.Ordinal);
        return Task.FromResult<IReadOnlyList<string>>([.. services.GetServices<CredentialKindUsed>().DistinctBy(u => u.Kind)
            .Where(u => !declared.Contains(u.Kind)).Select(u => CredentialLeadChecks.UndeclaredAtStart.Format(u.By, u.Kind, u.Property))]);
    }
}

internal static class CredentialLeadChecks
{
    private const string Area = "Security";

    public static readonly StartupCheck Unshaped = new(Area,
        "The credential lead '{0}' ({1}) isn't one: a lead is 3 to 16 of a-z, 0-9 and '_', a letter first and '_' last, so it's written "
        + "into a URL, a header and a secret scanner's pattern as it is. Fix: new(\"<your-lead>_\"), as acme_ is.");

    public static readonly StartupCheck Overlapping = new(Area,
        "The credential leads '{0}' ({1}) and '{2}' ({3}) are one, or one starts the other, so a credential under one could be read as the "
        + "other's. Fix: a lead of its own for each kind, current and retired alike, none the start of another: new(\"<your-lead>_\").");

    /// <summary>Who writes the leads into the database, as each Fix that names them says it; its <c>{2}</c> the kind undeclared.</summary>
    internal const string OwnerWrites = "the owner writes the same after migrating: its Tool, every run, from that one declaration, "
        + "LeveeSchema.CredentialLeads(<YourApp>Credentials.Leads), or, where the app's migrations write the leads instead, a migration of their own, "
        + "migrationBuilder.Sql(LeveeSchema.CredentialLeads(new CredentialLeads {{ {2} = new(\"<your-lead>_\") }})), each lead written there as a literal, "
        + "never the declaration, which a migration replayed later would read as it is then";

    public static readonly StartupCheck UndeclaredAtStart = new(Area,
        "The Host {0}, and the app declares no lead for those credentials ({1}), so none it hands out or reads carries the app's prefix. "
        + "Fix: declare the app's leads once, in a property the app composes with, o.CredentialLeads(<YourApp>Credentials.Leads), "
        + "public static CredentialLeads Leads {{ get; }} = new CredentialLeads {{ {2} = new(\"<your-lead>_\") }}; and " + OwnerWrites + ".");

    public static readonly RunTimeCheck Undeclared = new(Area,
        "{0} was asked to issue a credential, and the app declares no lead for its kind ({1}), so it has no prefix of the app's to carry. "
        + "Fix: declare the app's leads once, in a property the app composes with, o.CredentialLeads(<YourApp>Credentials.Leads), "
        + "public static CredentialLeads Leads {{ get; }} = new CredentialLeads {{ {2} = new(\"<your-lead>_\") }}; and " + OwnerWrites + ".");
}
