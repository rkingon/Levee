namespace Levee;

/// <summary>
/// A dev run's choices for its providers, overriding what each declares (<c>dotnet levee dev --real|--off|--record &lt;provider&gt;</c>,
/// <c>--scenario &lt;provider&gt;=&lt;name&gt;</c>), handed to each Host it runs in Development as one variable, and where the
/// checkout keeps what <c>--record</c> saved. The launcher writes it and the Host reads it with this one parser.
/// </summary>
internal sealed record DevProviders(IReadOnlyDictionary<string, string> Ways, IReadOnlyDictionary<string, string> Scenarios)
{
    public const string Variable = "LEVEE_DEV_PROVIDERS";

    public const string RecordingsVariable = "LEVEE_DEV_RECORDINGS";

    /// <summary>The ways a run can choose for a provider, as the variable and the flags name them.</summary>
    public static readonly IReadOnlyList<string> Choosable = ["real", "off", "record"];

    public static readonly DevProviders None = new(new Dictionary<string, string>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.Ordinal));

    /// <summary><c>zip_lookup=real;acme=off;geo=record;zip_lookup:scenario=slow</c>, ordered so a run writes it the same every time.</summary>
    public string Written() => string.Join(';',
        Ways.OrderBy(w => w.Key, StringComparer.Ordinal).Select(w => $"{w.Key}={w.Value}")
            .Concat(Scenarios.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => $"{s.Key}:scenario={s.Value}")));

    /// <summary>The variable read back, or why it can't be: a value only the launcher writes, so anything else is refused, never guessed.</summary>
    public static (DevProviders? Read, string? Problem) Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return (None, null);
        }
        var ways = new Dictionary<string, string>(StringComparer.Ordinal);
        var scenarios = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = entry.Split('=', 2);
            if (pair.Length != 2 || pair[0].Length == 0 || pair[1].Length == 0)
            {
                return (null, $"'{entry}' isn't <provider>=<way> or <provider>:scenario=<name>");
            }
            if (pair[0].EndsWith(":scenario", StringComparison.Ordinal))
            {
                var provider = pair[0][..^":scenario".Length];
                if (provider.Length == 0 || !scenarios.TryAdd(provider, pair[1]))
                {
                    return (null, $"'{entry}' names {(provider.Length == 0 ? "no provider" : $"a second scenario for {provider}")}");
                }
                continue;
            }
            if (!Choosable.Contains(pair[1]))
            {
                return (null, $"'{entry}' chooses {pair[1]}, which isn't one of {string.Join(", ", Choosable)}");
            }
            if (!ways.TryAdd(pair[0], pair[1]))
            {
                return (null, $"'{entry}' chooses a second way for {pair[0]}");
            }
        }
        return (new DevProviders(ways, scenarios), null);
    }
}
