namespace Levee;

/// <summary>
/// A need an app meets, and the shape this type gives it. <c>dotnet levee brief</c> reads it from the assemblies the tool
/// ships, so the brief an app's pinned tool prints is that version's own, and a test holds every public interface and
/// attribute to one or a reason it has none.
/// </summary>
/// <param name="need">What the app needs, in its own words, not Levee's: "An edit two people may make at once". Briefs
/// naming the same need are listed together.</param>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface | AttributeTargets.Struct | AttributeTargets.Enum, AllowMultiple = true, Inherited = false)]
internal sealed class BriefAttribute(string need) : Attribute
{
    public string Need { get; } = need;

    /// <summary>What to write, in a sentence an agent can act on.</summary>
    public required string Shape { get; init; }

    /// <summary>
    /// Where it's documented: a page and one of its headings (<c>docs/jobs.md#Scheduled work</c>, <c>docs/shape.md#Roles</c>),
    /// a page alone, or a rule (<c>LEVEE021</c>).
    /// </summary>
    public required string Doc { get; init; }

    /// <summary>
    /// The brief's index row, in markdown: what to write, short enough for one line (<c>`[ProviderAction("name",
    /// Acts.ByKey)]`</c>). The type's own name when unset, which is enough only where the name is what's written.
    /// </summary>
    public string? Index { get; init; }
}
