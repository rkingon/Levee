using Microsoft.Extensions.Configuration;

namespace Levee.Identity;

/// <summary>
/// The people an app declares for the dev provider's page (<c>Identity:Dev:People</c>), each a choice it offers first, in
/// the order written, and who <c>dotnet levee dev signin --as</c> means where it names one's email or subject. Read as the
/// page is shown, so a person added to the Host's settings is offered without a restart.
/// </summary>
internal static class DevPeople
{
    public const string Setting = "Identity:Dev:People";

    public static (IReadOnlyList<DevIdentity> People, IReadOnlyList<string> Problems) Read(IConfiguration configuration)
    {
        List<(string Key, DevIdentity Who)> people = [];
        List<string> problems = [];
        foreach (var person in configuration.GetSection(Setting).GetChildren())
        {
            var at = $"{Setting}:{person.Key}";
            var (who, problem) = DevSignInPages.Person(person["Email"], person["Subject"], person["Name"], [.. Claims(person.GetSection("Claims"))]);
            if (who is null)
            {
                problems.Add($"{at}: {problem}");
            }
            else if (people.FirstOrDefault(p => p.Who.Subject == who.Subject).Key is { } twin)
            {
                problems.Add($"{at}: its subject {who.Subject} is {Setting}:{twin}'s too, so the two are one login.");
            }
            else
            {
                people.Add((person.Key, who));
            }
        }
        return ([.. people.Select(p => p.Who)], problems);
    }

    /// <summary>The declared person an arm's <c>as</c> names: their email, in any case, or their subject as written.</summary>
    public static DevIdentity? Named(IReadOnlyList<DevIdentity> people, string given) =>
        people.FirstOrDefault(p => string.Equals(p.Subject, given, StringComparison.Ordinal))
        ?? people.FirstOrDefault(p => string.Equals(p.Email, given, StringComparison.OrdinalIgnoreCase));

    // A claim of several values is an array; JSON's true and false reach configuration as "True" and "False".
    private static IEnumerable<KeyValuePair<string, string>> Claims(IConfigurationSection claims) =>
        claims.GetChildren().SelectMany(c => c.Value is { } one ? [KeyValuePair.Create(c.Key, Typed(one))] : c.GetChildren().Select(v => KeyValuePair.Create(c.Key, Typed(v.Value ?? ""))));

    private static string Typed(string value) => value switch
    {
        "True" => "true",
        "False" => "false",
        _ => value,
    };
}
