using System.Collections.Frozen;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// Every module's <see cref="IAccessGrants"/>, by the word each answers for: composed once, as the dispatcher is first
/// resolved, and refused there where a grant would answer for operations that aren't its module's.
/// </summary>
internal sealed class AccessGrants
{
    public static readonly AccessGrants None = new(FrozenDictionary<string, IAccessGrants>.Empty);

    private readonly FrozenDictionary<string, IAccessGrants> _byWord;

    private AccessGrants(FrozenDictionary<string, IAccessGrants> byWord) => _byWord = byWord;

    /// <summary>The grant that answers for <paramref name="word"/>; null where the app's policy alone decides it.</summary>
    public IAccessGrants? Of(string word) => _byWord.GetValueOrDefault(word);

    public static AccessGrants Compose(IServiceProvider services, OperationCatalog catalog)
    {
        List<(IAccessGrants Grant, string[] Words)> grants;
        // A grant's factory, constructor and Words are its code, so they run as a check's.
        using (AmbientOperation.Check())
        {
            grants = [.. services.GetServices<IAccessGrants>().Select(g => (g, g.Words.ToArray()))];
        }
        if (grants.Count == 0)
        {
            return None;
        }
        var byWord = new Dictionary<string, IAccessGrants>(StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var (grant, words) in grants)
        {
            var name = grant.GetType().Name;
            var handled = Handled(grant.GetType().Assembly);
            foreach (var word in words.Distinct(StringComparer.Ordinal))
            {
                if (byWord.TryGetValue(word, out var first))
                {
                    problems.Add(GrantChecks.GrantedTwice.Format(word, first.GetType().Name, name));
                    continue;
                }
                var declaring = catalog.All.Where(o => string.Equals(o.Access, word, StringComparison.Ordinal)).ToList();
                if (declaring.Count == 0)
                {
                    problems.Add(GrantChecks.GrantedUndeclared.Format(name, word));
                    continue;
                }
                if (declaring.FirstOrDefault(o => !handled.Contains(o.InputType)) is { } elsewhere)
                {
                    problems.Add(GrantChecks.GrantedElsewhere.Format(name, word, elsewhere.Name, grant.GetType().Assembly.GetName().Name));
                    continue;
                }
                byWord[word] = grant;
            }
        }
        return problems.Count > 0
            ? throw new InvalidOperationException(string.Join(" ", problems))
            : new AccessGrants(byWord.ToFrozenDictionary(StringComparer.Ordinal));
    }

    // What the generator says the assembly's handlers handle: a module's own operations, never the app's or Levee's.
    private static HashSet<Type> Handled(Assembly assembly) =>
        [.. assembly.GetCustomAttributes<LeveeHandlesAttribute>().Select(h => h.Operation)];
}

internal static class GrantChecks
{
    private const string Area = "Security";

    public static readonly StartupCheck GrantedTwice = new(Area,
        "The access word '{0}' is answered by {1} and by {2}, and an operation's word is one module's to grant. "
        + "Fix: answer it in one IAccessGrants, the one in the project whose handlers handle its operations.");

    public static readonly StartupCheck GrantedUndeclared = new(Area,
        "{0} answers the access word '{1}', which no operation in the catalog declares, so it would grant nothing. "
        + "Fix: answer the words its module's operations declare, [Operation(\"<your.operation>\", \"{1}\")], and compose that module's operations.");

    public static readonly StartupCheck GrantedElsewhere = new(Area,
        "{0} answers the access word '{1}', and {2} declares it with no handler in {3}: a module's grants answer only for its own operations, "
        + "never the app's or Levee's, which the app's policy decides. Fix: give the module's operations a word they alone declare, "
        + "[Operation(\"<your.operation>\", \"<your-module-access>\")], answered by an IAccessGrants in the project that handles them; "
        + "leave '{1}' to the app's IAccessPolicy.");
}
